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
        (order.OrderCode.StartsWith(OrderRequestCodes.Prefix) || order.OrderCode.StartsWith(OrderRequestCodes.LegacyPrefix)) &&
        order.Status == OrderStatuses.Allocating);

    public Task<string[]> GetCutoffTimesAsync(CancellationToken ct) => PurchaseOrderCutoffs.ReadAsync(configurations, ct);

    public async Task<QueuedPurchaseOrder[]> ListDueAsync(DateTimeOffset now, CancellationToken ct)
    {
        var slots = await GetCutoffTimesAsync(ct);
        var queued = await Queued.AsNoTracking().Where(order => order.UpdatedAt <= now)
            .OrderBy(order => order.UpdatedAt).ThenBy(order => order.Id).Take(100)
            .Select(order => new { order.Id, order.CreatedByUserId, order.UpdatedAt }).ToArrayAsync(ct);
        return queued.Select(order => new QueuedPurchaseOrder(order.Id, order.CreatedByUserId,
                order.UpdatedAt, PurchaseOrderCutoffs.For(order.UpdatedAt, slots)))
            .Where(order => order.CutoffAt <= now).ToArray();
    }

    public async Task<QueuedPurchaseOrder[]> ListQueuedAsync(DateTimeOffset cutoff, CancellationToken ct) =>
        (await Queued.AsNoTracking().Where(order => order.UpdatedAt <= cutoff)
            .OrderBy(order => order.UpdatedAt).ThenBy(order => order.Id).Take(100)
            .Select(order => new { order.Id, order.CreatedByUserId }).ToArrayAsync(ct))
        .Select(order => new QueuedPurchaseOrder(order.Id, order.CreatedByUserId, cutoff, cutoff)).ToArray();

    public async Task<PurchaseOrderBatch[]> ListAsync(CancellationToken ct)
    {
        var cutoffs = await db.AllocationRunRecords.AsNoTracking().Where(x => x.BatchCutoffAt.HasValue)
            .Select(x => x.BatchCutoffAt!.Value).Distinct().OrderByDescending(x => x).Take(30).ToArrayAsync(ct);
        if (cutoffs.Length == 0) return [];
        var queued = await Queued.MinAsync(order => (DateTimeOffset?)order.UpdatedAt, ct);
        var rows = await (from run in db.AllocationRunRecords.AsNoTracking()
            join order in db.SalesOrderRecords on run.SalesOrderId equals order.Id
            where run.BatchCutoffAt.HasValue && cutoffs.Contains(run.BatchCutoffAt.Value)
            select new { Cutoff = run.BatchCutoffAt!.Value, RunId = run.Id, run.ApprovedAt, run.FailureReason, run.Status,
                OrderStatus = order.Status, order.Id, order.OrderCode, order.RetailerNameSnapshot, order.FinalAmount })
            .ToArrayAsync(ct);
        return rows.GroupBy(row => row.Cutoff).OrderByDescending(group => group.Key)
            .Select(group => new PurchaseOrderBatch(group.Key,
                (queued is null || queued > group.Key) && group.Any(row =>
                    row.ApprovedAt is null && row.Status == AllocationRunStatuses.Succeeded &&
                    row.OrderStatus == OrderStatuses.AwaitingAllocationApproval),
                group.OrderBy(row => row.OrderCode).Select(row => new PurchaseOrderBatchLine(row.Id,
                    OrderRequestCodes.Create(row.OrderCode), row.RetailerNameSnapshot,
                    row.Status == AllocationRunStatuses.Succeeded ? row.OrderStatus : row.Status,
                    row.FailureReason, row.FinalAmount, row.RunId)).ToArray())).ToArray();
    }

    public async Task<AllocationAttemptTrace> TraceAsync(Guid runId, CancellationToken ct)
    {
        // Query this attempt directly. A retry may have changed the current order and its allocations.
        var row = await (from run in db.AllocationRunRecords.AsNoTracking()
            join order in db.SalesOrderRecords on run.SalesOrderId equals order.Id
            where run.Id == runId
            select new { run.RunCode, run.SalesOrderId, run.AttemptNumber, run.BatchCutoffAt,
                run.StartedAt, run.CompletedAt, run.ApprovedAt, run.Status, run.FailureReason,
                run.AlgorithmSettings, order.OrderCode, order.RetailerNameSnapshot, order.ServerReceivedAt })
            .SingleOrDefaultAsync(ct)
            ?? throw AllocationRunOperationException.NotFound("Không tìm thấy lần phân bổ này.");

        var attempts = await db.AllocationRunRecords.AsNoTracking()
            .Where(run => run.SalesOrderId == row.SalesOrderId)
            .OrderByDescending(run => run.AttemptNumber)
            .Select(run => new AllocationAttempt(run.Id, run.RunCode, run.AttemptNumber,
                run.BatchCutoffAt, run.StartedAt, run.Status)).ToArrayAsync(ct);
        var batchOrders = row.BatchCutoffAt is DateTimeOffset cutoff
            ? await (from run in db.AllocationRunRecords.AsNoTracking()
                join order in db.SalesOrderRecords on run.SalesOrderId equals order.Id
                where run.BatchCutoffAt == cutoff
                orderby run.StartedAt, run.Id
                select new AllocationBatchMember(run.Id, OrderRequestCodes.Create(order.OrderCode),
                    run.StartedAt, run.Status)).ToArrayAsync(ct)
            : [];
        return new AllocationAttemptTrace(runId, row.RunCode, row.SalesOrderId,
            row.BatchCutoffAt.HasValue ? OrderRequestCodes.Create(row.OrderCode) : row.OrderCode,
            row.RetailerNameSnapshot, row.ServerReceivedAt, row.AttemptNumber, row.BatchCutoffAt,
            row.StartedAt, row.CompletedAt, row.ApprovedAt, row.Status, row.FailureReason,
            attempts, batchOrders, AllocationRunAudit.Read(row.AlgorithmSettings));
    }

    public async Task<int> ApproveAsync(DateTimeOffset cutoff, Guid actor, CancellationToken ct)
    {
        cutoff = cutoff.ToUniversalTime();
        if (cutoff > clock.GetUtcNow())
            throw AllocationRunOperationException.Validation("Giờ chốt phân bổ không hợp lệ.");
        var setting = await configurations.FindCurrentConfigurationAsync(BusinessConfigurationKeys.QuoteResponseWindowMinutes, ct);
        var minutes = setting is null ? BusinessConfigurationKeys.DefaultQuoteResponseWindowMinutes :
            JsonSerializer.Deserialize<int>(setting.ConfigValue);
        return await db.Database.CreateExecutionStrategy().ExecuteAsync(async () =>
        {
            db.ChangeTracker.Clear();
            await using var transaction = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable, ct);
            // A published schedule change must not invalidate a batch already planned.
            if (!await db.AllocationRunRecords.AnyAsync(run => run.BatchCutoffAt == cutoff, ct))
                throw AllocationRunOperationException.Validation("Không tìm thấy đợt phân bổ cho giờ chốt này.");
            if (await Queued.AnyAsync(order => order.UpdatedAt <= cutoff, ct))
                throw AllocationRunOperationException.Conflict("Đợt chưa chạy xong.");
            var rows = await (from run in db.AllocationRunRecords
                join order in db.SalesOrderRecords on run.SalesOrderId equals order.Id
                where run.BatchCutoffAt == cutoff && run.Status == AllocationRunStatuses.Succeeded &&
                    run.ApprovedAt == null && order.Status == OrderStatuses.AwaitingAllocationApproval
                select new { Run = run, Order = order }).ToArrayAsync(ct);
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
                    RevisionNumber = revision, Status = SalesOrderQuoteStatuses.Issued,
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
                sent.Add((row.Order.Id, OrderRequestCodes.Create(row.Order.OrderCode), quote.Id));
            }
            await db.SaveChangesAsync(ct);
            foreach (var row in sent)
                await notifications.PublishRetailerAsync(row.OrderId, "QuoteIssued", "Báo giá mới đã sẵn sàng",
                    $"Yêu cầu {row.Code} đã được duyệt phân bổ và đang chờ bạn xác nhận.", row.QuoteId, null, ct);
            await transaction.CommitAsync(ct);
            return rows.Length;
        });
    }
}
