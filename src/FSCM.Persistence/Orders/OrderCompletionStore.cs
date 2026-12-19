using System.Text.Json;
using FSCM.Application.Features.Orders;
using FSCM.Application.Features.Payments;
using FSCM.Application.Features.WarehouseConfiguration;
using FSCM.Domain.Entities;
using FSCM.Persistence.DbContexts;
using Microsoft.EntityFrameworkCore;

namespace FSCM.Persistence.Orders;

public sealed class OrderCompletionStore(AppDbContext dbContext) : IOrderCompletionStore
{
    public async Task<OrderCompletionView?> FindAsync(
        Guid salesOrderId, CancellationToken cancellationToken)
    {
        var order = await dbContext.SalesOrderRecords.AsNoTracking()
            .SingleOrDefaultAsync(item => item.Id == salesOrderId, cancellationToken);
        if (order is null) return null;

        // Paid means the ledger reached Paid, whatever route the money took: a prepaid transfer
        // verified before dispatch and a credit term collected weeks later both land here.
        var payment = await dbContext.PaymentRecords.AsNoTracking()
            .SingleOrDefaultAsync(item => item.SalesOrderId == salesOrderId, cancellationToken);

        // Open means not yet resolved, read from the timestamp rather than the status string, so a
        // new status spelling cannot quietly make disputes invisible.
        var openComplaint = await dbContext.ReceiptDiscrepancyRecords.AsNoTracking()
            .AnyAsync(item => item.SalesOrderId == salesOrderId && item.ResolvedAt == null,
                cancellationToken);

        if (payment != null && payment.ConfirmedAmount > payment.AdjustedAmount && order.ParentSalesOrderId != null)
        {
            var refunded = await dbContext.ManualRefundRecords.AsNoTracking()
                .Where(r => r.PaymentId == payment.Id && r.Status == "Refunded")
                .SumAsync(r => (decimal?)r.Amount, cancellationToken) ?? 0;
            openComplaint |= payment.ConfirmedAmount - payment.AdjustedAmount > refunded;
        }

        DateTimeOffset? deliveredAt = null;
        if (order.Status == OrderStatuses.Delivered)
        {
            deliveredAt = await dbContext.OrderStatusHistoryRecords.AsNoTracking()
                .Where(item => item.SalesOrderId == salesOrderId && item.ToStatus == OrderStatuses.Delivered)
                .OrderByDescending(item => item.ChangedAt)
                .Select(item => (DateTimeOffset?)item.ChangedAt)
                .FirstOrDefaultAsync(cancellationToken) ?? order.UpdatedAt;
        }

        var graceDays = 0;
        var rawGrace = await dbContext.SystemConfigurationRecords.AsNoTracking()
            .Where(item => item.ConfigKey == BusinessConfigurationKeys.OrderCompletionGraceDays && item.IsActive)
            .OrderByDescending(item => item.Version)
            .Select(item => item.ConfigValue)
            .FirstOrDefaultAsync(cancellationToken);
        if (!string.IsNullOrWhiteSpace(rawGrace) && int.TryParse(rawGrace, out var parsed) && parsed > 0)
        {
            graceDays = parsed;
        }

        return new OrderCompletionView(
            salesOrderId,
            order.Status,
            payment is not null && payment.Status == PaymentStatuses.Paid,
            openComplaint,
            deliveredAt,
            graceDays,
            HasCollectedCreditPayment: payment is { ConfirmedAmount: > 0 } &&
                string.Equals(order.PaymentMethod, OrderPaymentMethods.Credit, StringComparison.OrdinalIgnoreCase));
    }

    public async Task<IReadOnlyCollection<Guid>> ListDeliveredOrderIdsAsync(CancellationToken cancellationToken) =>
        await dbContext.SalesOrderRecords.AsNoTracking()
            .Where(item => item.Status == OrderStatuses.Delivered)
            .Select(item => item.Id)
            .ToArrayAsync(cancellationToken);

    public async Task CompleteAsync(
        Guid salesOrderId, Guid? actorUserId, DateTimeOffset now, CancellationToken cancellationToken)
    {
        var order = await dbContext.SalesOrderRecords
            .SingleOrDefaultAsync(item => item.Id == salesOrderId, cancellationToken);
        if (order is null || order.Status != OrderStatuses.Delivered) return;

        var from = order.Status;
        order.Status = OrderStatuses.Completed;
        order.Version++;
        order.UpdatedAt = now;

        dbContext.OrderStatusHistoryRecords.Add(new OrderStatusHistory
        {
            Id = Guid.NewGuid(),
            SalesOrderId = salesOrderId,
            ChangedByUserId = actorUserId,
            FromStatus = from,
            ToStatus = OrderStatuses.Completed,
            Reason = "Đã nhận đủ, đã thanh toán đủ và không còn khiếu nại đang xử lý.",
            ChangedAt = now
        });

        await dbContext.SaveChangesAsync(cancellationToken);
        if (order.ParentSalesOrderId is { } parentId)
            await TryCompleteParentAsync(dbContext, parentId, actorUserId, now, cancellationToken);
    }

    // The last event can be a completed DO or a verified refund on a rejected DO.
    internal static async Task TryCompleteParentAsync(AppDbContext dbContext, Guid parentId, Guid? actorUserId,
        DateTimeOffset now, CancellationToken cancellationToken, bool billingOnly = false)
    {
        var billing = await dbContext.Set<DeliveryBillingAgreement>()
            .AnyAsync(a => a.SalesOrderId == parentId, cancellationToken);
        if (billingOnly && !billing) return;
        if (billing && dbContext.Database.CurrentTransaction != null)
            await dbContext.Database.ExecuteSqlInterpolatedAsync($"SELECT 1 FROM \"SALES_ORDER\" WHERE \"Id\" = {parentId} FOR UPDATE", cancellationToken);
        var parent = await dbContext.SalesOrderRecords.SingleAsync(x => x.Id == parentId, cancellationToken);
        if (parent.Status is OrderStatuses.Completed or OrderStatuses.Withdrawn) return;
        var children = await dbContext.SalesOrderRecords.Where(x => x.ParentSalesOrderId == parentId &&
            x.Status != OrderStatuses.Withdrawn && x.Status != OrderStatuses.QuoteRejected && x.Status != OrderStatuses.QuoteExpired)
            .ToArrayAsync(cancellationToken);
        var received = await (from item in dbContext.ReceiptConfirmationItemRecords
            join line in dbContext.SalesOrderLineRecords on item.SalesOrderLineId equals line.Id
            join child in dbContext.SalesOrderRecords on line.SalesOrderId equals child.Id
            where child.ParentSalesOrderId == parentId
            group item by line.ProductId into g
            select new { ProductId = g.Key, Quantity = g.Sum(x => x.ReceivedQuantity) }).ToArrayAsync(cancellationToken);
        if (billing)
        {
            received = await (from i in dbContext.Set<DeliveryInvoice>()
                join l in dbContext.Set<DeliveryInvoiceLine>() on i.Id equals l.InvoiceId
                where i.SalesOrderId == parentId group l by l.ProductId into g
                select new { ProductId = g.Key, Quantity = g.Sum(x => x.Quantity) }).ToArrayAsync(cancellationToken);
            if (await DeliveryWaves.DeliveryBillingReader.HasOutstandingRefundAsync(dbContext, parentId, cancellationToken)) return;
            children = children.Where(o => o.Status != OrderStatuses.DeliveryRejected).ToArray();
        }
        var demand = await dbContext.SalesOrderLineRecords.Where(x => x.SalesOrderId == parentId).ToArrayAsync(cancellationToken);
        var cancelled = await (from c in dbContext.Set<DeliveryDemandCancellation>()
            join p in dbContext.DeliveryPlans on c.DeliveryPlanId equals p.Id
            where p.SalesOrderId == parentId group c by c.ProductId into g
            select new { ProductId = g.Key, Quantity = g.Sum(c => c.Quantity) }).ToArrayAsync(cancellationToken);
        if ((billing || children.Length > 0) && children.All(x => x.Status == OrderStatuses.Completed) &&
            demand.All(x => received.Where(r => r.ProductId == x.ProductId).Sum(r => r.Quantity) +
                cancelled.Where(c => c.ProductId == x.ProductId).Sum(c => c.Quantity) >= x.OrderedQuantity))
        {
            var previous = parent.Status;
            parent.Status = OrderStatuses.Completed; parent.Version++; parent.UpdatedAt = now;
            var deliveryPlan = await dbContext.DeliveryPlans.SingleOrDefaultAsync(p => p.SalesOrderId == parentId, cancellationToken);
            if (deliveryPlan is not null) { deliveryPlan.Status = "Completed"; deliveryPlan.HoldStatus = "Released"; deliveryPlan.HoldExpiresAt = null; deliveryPlan.Version++; }
            dbContext.OrderStatusHistoryRecords.Add(new() { Id = Guid.NewGuid(), SalesOrderId = parentId,
                FromStatus = previous, ToStatus = OrderStatuses.Completed, ChangedByUserId = actorUserId,
                Reason = "Đã xử lý hết số lượng từng SKU và hoàn tất thanh toán, hoàn tiền cho các đợt giao.", ChangedAt = now });
            await dbContext.SaveChangesAsync(cancellationToken);
            await DeliveryWaves.DeliveryBillingReader.SyncPurchaseAsync(dbContext, parentId, now, cancellationToken);
        }
    }
}
