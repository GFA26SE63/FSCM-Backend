using System.Data;
using System.Text.Json;
using FSCM.Application.Features.DeliveryWaves;
using FSCM.Application.Features.Orders;
using FSCM.Domain.Entities;
using FSCM.Persistence.DbContexts;
using FSCM.Persistence.DeliveryWaves;
using Microsoft.EntityFrameworkCore;

namespace FSCM.Persistence.Orders;

public static class DemandOrderLifecycle
{
    public static async Task ReconcileAsync(AppDbContext db, Guid root, Guid? actor,
        DateTimeOffset now, CancellationToken ct)
    {
        if (db.Database.CurrentTransaction is null)
        {
            if (db.ChangeTracker.HasChanges())
                throw new InvalidOperationException("Save delivery facts or supply their transaction before reconciling demand.");
            await db.Database.CreateExecutionStrategy().ExecuteAsync(async () =>
            {
                // A serialization retry must not reuse changes accepted by a rolled-back SaveChanges.
                db.ChangeTracker.Clear();
                await using var transaction = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable, ct);
                await ReconcileAsync(db, root, actor, now, ct);
                await transaction.CommitAsync(ct);
            });
            return;
        }

        // Serialize sibling receipt/payment events before reading their committed aggregate.
        await db.Database.ExecuteSqlInterpolatedAsync($"SELECT 1 FROM \"SALES_ORDER\" WHERE \"Id\" = {root} FOR UPDATE", ct);
        var order = await db.SalesOrderRecords.AsTracking().SingleOrDefaultAsync(o => o.Id == root, ct);
        if (order is null || !order.IsDemandOrder || order.Status == OrderStatuses.Withdrawn) return;
        var plan = await db.DeliveryPlans.AsTracking().SingleOrDefaultAsync(p => p.SalesOrderId == root, ct);
        if (plan is null) return;
        var children = await db.SalesOrderRecords.Where(o => o.ParentSalesOrderId == root &&
            o.Status != OrderStatuses.Withdrawn && o.Status != OrderStatuses.QuoteRejected && o.Status != OrderStatuses.QuoteExpired)
            .Select(o => new { o.Id, o.Status }).ToArrayAsync(ct);
        var childIds = children.Select(o => o.Id).ToArray();
        var billing = await db.Set<DeliveryBillingAgreement>().AnyAsync(a => a.SalesOrderId == root, ct);
        var quantities = billing
            ? await (from invoice in db.Set<DeliveryInvoice>()
                join line in db.Set<DeliveryInvoiceLine>() on invoice.Id equals line.InvoiceId
                where invoice.SalesOrderId == root && childIds.Contains(invoice.ExecutionOrderId)
                group line by line.ProductId into g select new { ProductId = g.Key, Quantity = g.Sum(l => l.Quantity) }).ToArrayAsync(ct)
            : await (from receipt in db.ReceiptConfirmationItemRecords
                join line in db.SalesOrderLineRecords on receipt.SalesOrderLineId equals line.Id
                where childIds.Contains(line.SalesOrderId)
                group receipt by line.ProductId into g select new { ProductId = g.Key, Quantity = g.Sum(l => l.ReceivedQuantity) }).ToArrayAsync(ct);
        var cancellations = await db.Set<DeliveryDemandCancellation>().Where(c => c.DeliveryPlanId == plan.Id)
            .GroupBy(c => c.ProductId).Select(g => new { ProductId = g.Key, Quantity = g.Sum(c => c.Quantity) }).ToArrayAsync(ct);
        var ordered = await db.SalesOrderLineRecords.Where(l => l.SalesOrderId == root)
            .GroupBy(l => l.ProductId).Select(g => new { ProductId = g.Key, Quantity = g.Sum(l => l.OrderedQuantity) }).ToArrayAsync(ct);
        var blocked = await DeliveryBillingReader.HasOutstandingRefundAsync(db, root, ct) ||
            await db.ReceiptDiscrepancyRecords.AnyAsync(c => (c.SalesOrderId == root || childIds.Contains(c.SalesOrderId)) && c.ResolvedAt == null, ct);
        var status = DemandOrderCompletion.Status(ordered.Select(d => new DemandReceipt(d.ProductId, d.Quantity,
                quantities.Where(q => q.ProductId == d.ProductId).Sum(q => q.Quantity),
                cancellations.Where(q => q.ProductId == d.ProductId).Sum(q => q.Quantity))).ToArray(),
            children.Where(c => !billing || c.Status != OrderStatuses.DeliveryRejected).Select(c => c.Status).ToArray(), blocked);
        if (status is null) return;
        // Historical completion is never undone by a later claim.
        if (order.Status == OrderStatuses.Completed) status = OrderStatuses.Completed;
        var previous = order.Status;
        var planChanged = plan.Status != "Completed" || plan.HoldStatus != "Released" || plan.HoldExpiresAt != null ||
            plan.RequiresReconfirmation || plan.ImpactReason != null || plan.ProposedCancellationsJson != null;
        if (previous == status && !planChanged) return;
        if (previous != status)
        {
            order.Status = status; order.Version++; order.UpdatedAt = now;
            db.OrderStatusHistoryRecords.Add(new() { Id = Guid.NewGuid(), SalesOrderId = root,
                FromStatus = previous, ToStatus = status, ChangedByUserId = actor, ChangedAt = now,
                Reason = status == OrderStatuses.Completed ? "Đã xử lý hết nhu cầu và hoàn tất các DO, thanh toán, hoàn tiền."
                    : "Đã nhận đủ phần giao và ghi nhận phần hủy; tài chính tiếp tục được theo dõi trên các DO." });
        }
        if (planChanged)
        {
            // Completed here closes the delivery plan; the SO may still be Delivered awaiting payment.
            plan.Status = "Completed"; plan.HoldStatus = "Released"; plan.HoldExpiresAt = null;
            plan.RequiresReconfirmation = false; plan.ImpactReason = null; plan.ProposedCancellationsJson = null;
            plan.Version++; plan.UpdatedAt = now;
            db.AuditLogRecords.Add(new() { Id = Guid.NewGuid(), EntityName = nameof(DeliveryPlan), EntityId = plan.Id,
                Action = "DemandFulfillmentClosed", UserAccountId = actor, CreatedAt = now,
                NewValues = JsonSerializer.Serialize(new { plan.Status, plan.HoldStatus, SalesOrderStatus = status }),
                Reason = "Nhu cầu từng SKU đã nhận hoặc hủy hợp lệ; đóng điều phối và nhả nguồn giữ." });
        }
        await db.SaveChangesAsync(ct);
        await DeliveryBillingReader.SyncPurchaseAsync(db, root, now, ct);
    }
}
