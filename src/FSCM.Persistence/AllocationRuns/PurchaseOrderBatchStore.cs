using System.Data;
using System.Text.Json;
using FSCM.Application.Features.AllocationRuns;
using FSCM.Application.Features.Notifications;
using FSCM.Application.Features.Orders;
using FSCM.Application.Features.Quotes;
using FSCM.Application.Features.WarehouseConfiguration;
using FSCM.Domain.Entities;
using FSCM.Persistence.DbContexts;
using Microsoft.EntityFrameworkCore;

namespace FSCM.Persistence.AllocationRuns;

public sealed class PurchaseOrderBatchStore(AppDbContext db, TimeProvider clock,
    IWarehouseConfigurationStore configurations, OrderNotificationService notifications) : IPurchaseOrderBatches
{
    private IQueryable<SalesOrder> Queued => db.SalesOrderRecords.Where(order =>
        order.OrderCode.StartsWith("PO-") && order.Status == OrderStatuses.Allocating);

    public async Task<QueuedPurchaseOrder[]> ListDueAsync(DateTimeOffset now, CancellationToken ct)
    {
        var queued = await Queued.AsNoTracking().Where(order => order.UpdatedAt <= now)
            .OrderBy(order => order.UpdatedAt).ThenBy(order => order.Id).Take(100)
            .Select(order => new QueuedPurchaseOrder(order.Id, order.CreatedByUserId, order.UpdatedAt)).ToArrayAsync(ct);
        return queued.Where(order => PurchaseOrderCutoffs.For(order.QueuedAt) <= now).ToArray();
    }

    public async Task<PurchaseOrderBatch[]> ListAsync(CancellationToken ct)
    {
        var cutoffs = await db.AllocationRunRecords.AsNoTracking().Where(x => x.BatchCutoffAt.HasValue)
            .Select(x => x.BatchCutoffAt!.Value).Distinct().OrderByDescending(x => x).Take(30).ToArrayAsync(ct);
        if (cutoffs.Length == 0) return [];
        var queued = await Queued.MinAsync(order => (DateTimeOffset?)order.UpdatedAt, ct);
        var rows = await (from run in db.AllocationRunRecords.AsNoTracking()
            join po in db.PurchaseOrderRecords on run.SalesOrderId equals po.SalesOrderId
            join order in db.SalesOrderRecords on run.SalesOrderId equals order.Id
            where run.BatchCutoffAt.HasValue && cutoffs.Contains(run.BatchCutoffAt.Value)
            select new { Cutoff = run.BatchCutoffAt!.Value, run.ApprovedAt, run.FailureReason, run.Status,
                OrderStatus = order.Status, order.Id, po.PurchaseOrderCode, order.RetailerNameSnapshot, order.FinalAmount })
            .ToArrayAsync(ct);
        return rows.GroupBy(row => row.Cutoff).OrderByDescending(group => group.Key)
            .Select(group => new PurchaseOrderBatch(group.Key,
                (queued is null || queued > group.Key) && group.Any(row =>
                    row.ApprovedAt is null && row.Status == AllocationRunStatuses.Succeeded &&
                    row.OrderStatus == OrderStatuses.AwaitingAllocationApproval),
                group.OrderBy(row => row.PurchaseOrderCode).Select(row => new PurchaseOrderBatchLine(row.Id,
                    row.PurchaseOrderCode, row.RetailerNameSnapshot,
                    row.Status == AllocationRunStatuses.Succeeded ? row.OrderStatus : row.Status,
                    row.FailureReason, row.FinalAmount)).ToArray())).ToArray();
    }

    public async Task<int> ApproveAsync(DateTimeOffset cutoff, Guid actor, CancellationToken ct)
    {
        cutoff = cutoff.ToUniversalTime();
        if (!PurchaseOrderCutoffs.IsCutoff(cutoff) || cutoff > clock.GetUtcNow())
            throw AllocationRunOperationException.Validation("Giờ chốt phân bổ không hợp lệ.");
        var setting = await configurations.FindCurrentConfigurationAsync(BusinessConfigurationKeys.QuoteResponseWindowMinutes, ct);
        var minutes = setting is null ? BusinessConfigurationKeys.DefaultQuoteResponseWindowMinutes :
            JsonSerializer.Deserialize<int>(setting.ConfigValue);
        return await db.Database.CreateExecutionStrategy().ExecuteAsync(async () =>
        {
            db.ChangeTracker.Clear();
            await using var transaction = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable, ct);
            if (await Queued.AnyAsync(order => order.UpdatedAt <= cutoff, ct))
                throw AllocationRunOperationException.Conflict("Đợt chưa chạy xong.");
            var rows = await (from run in db.AllocationRunRecords
                join order in db.SalesOrderRecords on run.SalesOrderId equals order.Id
                join po in db.PurchaseOrderRecords on order.Id equals po.SalesOrderId
                where run.BatchCutoffAt == cutoff && run.Status == AllocationRunStatuses.Succeeded &&
                    run.ApprovedAt == null && order.Status == OrderStatuses.AwaitingAllocationApproval
                select new { Run = run, Order = order, Po = po }).ToArrayAsync(ct);
            var now = clock.GetUtcNow();
            var orderIds = rows.Select(row => row.Order.Id).ToArray();
            var lines = (await db.SalesOrderLineRecords.Where(line => orderIds.Contains(line.SalesOrderId))
                .ToArrayAsync(ct)).ToLookup(line => line.SalesOrderId);
            var sent = new List<(Guid OrderId, string Code, Guid QuoteId)>();
            foreach (var row in rows)
            {
                var revision = (await db.SalesOrderQuoteRecords.Where(quote => quote.SalesOrderId == row.Order.Id)
                    .MaxAsync(quote => (int?)quote.RevisionNumber, ct) ?? 0) + 1;
                var quote = new SalesOrderQuote
                {
                    Id = Guid.NewGuid(), SalesOrderId = row.Order.Id, AllocationRunId = row.Run.Id,
                    PurchaseOrderId = row.Po.Id, RevisionNumber = revision, Status = SalesOrderQuoteStatuses.Issued,
                    TotalAmount = row.Order.FinalAmount, IssuedAt = now, ExpiresAt = now.AddMinutes(minutes),
                    Version = 1, CreatedAt = now, UpdatedAt = now
                };
                db.SalesOrderQuoteRecords.Add(quote);
                row.Run.ApprovedByUserId = actor;
                row.Run.ApprovedAt = now;
                row.Run.UpdatedAt = now;
                row.Order.Status = OrderStatuses.Quoted;
                row.Order.FinalPricePendingAllocation = false;
                foreach (var line in lines[row.Order.Id]) line.FinalPricePendingAllocation = false;
                row.Order.UpdatedAt = now;
                row.Order.Version++;
                db.OrderStatusHistoryRecords.Add(new()
                {
                    Id = Guid.NewGuid(), SalesOrderId = row.Order.Id, ChangedByUserId = actor, ChangedAt = now,
                    FromStatus = OrderStatuses.AwaitingAllocationApproval, ToStatus = OrderStatuses.Quoted,
                    Reason = "Đã duyệt phương án và phát hành báo giá."
                });
                sent.Add((row.Order.Id, row.Po.PurchaseOrderCode, quote.Id));
            }
            await db.SaveChangesAsync(ct);
            foreach (var row in sent)
                await notifications.PublishRetailerAsync(row.OrderId, "QuoteIssued", "Báo giá mới đã sẵn sàng",
                    $"PO {row.Code} đã được duyệt phân bổ và đang chờ bạn xác nhận.", row.QuoteId, null, ct);
            await transaction.CommitAsync(ct);
            return rows.Length;
        });
    }
}
