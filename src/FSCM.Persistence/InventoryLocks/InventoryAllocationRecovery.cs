using System.Data;
using System.Globalization;
using System.Text.Json;
using FSCM.Application.Features.AllocationRuns;
using FSCM.Application.Features.Complaints;
using FSCM.Application.Features.Inventory;
using FSCM.Application.Features.DeliveryWaves;
using FSCM.Application.Features.InventoryLocks;
using FSCM.Application.Features.Notifications;
using FSCM.Application.Features.Orders;
using FSCM.Application.Features.Payments;
using FSCM.Application.Features.Picking;
using FSCM.Application.Features.Quotes;
using FSCM.Application.Features.Refunds;
using FSCM.Application.Features.Shipments;
using FSCM.Domain.Allocation;
using FSCM.Domain.Entities;
using FSCM.Persistence.DbContexts;
using Microsoft.EntityFrameworkCore;

namespace FSCM.Persistence.InventoryLocks;

/// <summary>Repairs only the held stock made unissuable by a lock; the original invoice remains immutable.</summary>
public sealed partial class InventoryAllocationRecovery(AppDbContext db, IInventoryLockStore locks,
    IRealTimeAllocationStore allocationStore, AllocationPolicyService policy, AllocationPricingService pricing,
    RefundService refunds, OrderNotificationService notifications, TimeProvider clock,
    IShipmentStore shipmentStore) : IInventoryAllocationRecovery
{
    internal const string Recovered = "LockedAllocationRecovered";
    private const string CollectionRefunded = "AllocationRecoveryCollectionRefunded";
    private sealed record Held(Reservation Hold, Allocation Allocation, SalesOrderLine Line, SalesOrder Order);
    private sealed record Selected(Held Source, decimal Quantity);
    private sealed record Planned(Selected Source, RealTimeInventoryCandidate Candidate,
        AllocationDecision Decision, PricedPart Price);

    public async Task<IReadOnlyList<AllocationRecoveryResult>> ListAsync(Guid lockId, Guid actor, string role, CancellationToken ct)
    {
        await RequireAccessAsync(lockId, actor, role, ct);
        return await HistoryAsync(lockId, ct);
    }

    public async Task<IReadOnlyList<AllocationRecoveryResult>> RecoverAsync(Guid lockId, Guid actor, string role, CancellationToken ct)
    {
        await RequireAccessAsync(lockId, actor, role, ct);
        await db.Database.CreateExecutionStrategy().ExecuteAsync(async () =>
        {
            db.ChangeTracker.Clear();
            await using var transaction = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable, ct);
            var inventoryLock = await db.InventoryLockRecords.SingleAsync(row => row.Id == lockId, ct);
            if (inventoryLock.Status == InventoryLockStatuses.Active && inventoryLock.Reason != InventoryLockReasons.PickingQuarantine)
            {
                var balance = await db.InventoryBalanceRecords.SingleAsync(row => row.BatchId == inventoryLock.BatchId, ct);
                var locked = await db.InventoryLockRecords.Where(row => row.BatchId == inventoryLock.BatchId &&
                    row.Status == InventoryLockStatuses.Active).SumAsync(row => row.LockedQuantity, ct);
                var needed = Math.Max(0, balance.ReservedQuantity - Math.Max(0, balance.PhysicalQuantity - locked));
                var held = await HeldAsync(null, inventoryLock.BatchId, ct);
                foreach (var group in held.OrderByDescending(row => row.Order.ServerReceivedAt)
                             .ThenBy(row => row.Allocation.AllocationSequence).GroupBy(row => row.Order.Id))
                {
                    if (needed <= 0) break;
                    var current = await HeldAsync(group.Key, inventoryLock.BatchId, ct);
                    var selected = new List<Selected>();
                    var quantity = Math.Min(needed, current.Sum(row => row.Hold.Quantity));
                    var outstanding = quantity;
                    foreach (var row in current)
                    {
                        var take = Math.Min(outstanding, row.Hold.Quantity);
                        if (take > 0) selected.Add(new(row, take));
                        outstanding -= take;
                    }
                    if (selected.Count > 0 && await RecoverOrderAsync(inventoryLock.Id, selected, actor, role, ct)) needed -= quantity;
                    // RefundService clears tracking after saving. Always reload before continuing.
                }
                await RefreshResolutionAsync(inventoryLock.BatchId, ct);
                await db.SaveChangesAsync(ct);
            }
            await transaction.CommitAsync(ct);
        });
        db.ChangeTracker.Clear();
        return await HistoryAsync(lockId, ct);
    }

    private async Task RequireAccessAsync(Guid id, Guid actor, string role, CancellationToken ct)
    {
        var inventoryLock = await locks.FindAsync(id, ct)
            ?? throw InventoryLockOperationException.NotFound("Không tìm thấy khóa tồn kho.");
        if (!await locks.CanAccessWarehouseAsync(actor, role, inventoryLock.Lock.WarehouseId, ct))
            throw InventoryLockOperationException.Forbidden("Bạn không có quyền xử lý khóa tồn tại kho này.");
    }

    private async Task<AllocationRecoveryResult[]> HistoryAsync(Guid lockId, CancellationToken ct)
    {
        var values = await db.AuditLogRecords.AsNoTracking().Where(row => (row.Action == Recovered || row.Action == CollectionRefunded) &&
                row.Reason == "lock:" + lockId.ToString("N"))
            .OrderByDescending(row => row.CreatedAt).ThenByDescending(row => row.Action == CollectionRefunded)
            .Select(row => row.NewValues!).ToArrayAsync(ct);
        return values.Select(value => JsonSerializer.Deserialize<AllocationRecoveryResult>(value)!).DistinctBy(row => row.Id).ToArray();
    }

    private async Task<Held[]> HeldAsync(Guid? orderId, Guid? batchId, CancellationToken ct) =>
        await (from hold in db.ReservationRecords
               join allocation in db.AllocationRecords on hold.AllocationId equals (Guid?)allocation.Id
               join line in db.SalesOrderLineRecords on allocation.SalesOrderLineId equals line.Id
               join order in db.SalesOrderRecords on line.SalesOrderId equals order.Id
               where hold.Status == ReservationStatuses.Active && (!orderId.HasValue || order.Id == orderId) &&
                   (!batchId.HasValue || hold.BatchId == batchId)
               select new Held(hold, allocation, line, order)).ToArrayAsync(ct);

    private async Task<bool> RecoverOrderAsync(Guid lockId, IReadOnlyList<Selected> selected, Guid actor, string role, CancellationToken ct)
    {
        var order = await db.SalesOrderRecords.SingleAsync(row => row.Id == selected[0].Source.Order.Id, ct);
        var reportId = Guid.NewGuid();
        var now = clock.GetUtcNow();
        var oldAmount = selected.Sum(row => row.Source.Allocation.NetAmount / row.Source.Allocation.AllocatedQuantity * row.Quantity);
        var report = new AllocationRecoveryResult(reportId, lockId, order.Id, order.OrderCode, "NeedsHandling",
            oldAmount, 0, oldAmount, 0, 0, 0, null, "", now, [])
        {
            AffectedSkus = selected.Select(row => row.Source.Line.SkuSnapshot).Distinct().Order().ToArray()
        };
        if (order.Status is not (OrderStatuses.Quoted or OrderStatuses.PaymentPending or OrderStatuses.ConvertedToPo or OrderStatuses.Picking) ||
            !await CanChangeAsync(selected.Select(row => row.Source.Allocation.Id).ToArray(), ct))
        {
            await RecordAsync(report with { Message = "Hàng đã soạn/xuất hoặc chứng từ đã chuyển bước; kho cần xử lý hàng trước khi phân bổ lại." }, actor, ct);
            return false;
        }

        var planned = await PlanAsync(order, selected, ct);
        if (planned is null)
        {
            var allHeld = await HeldAsync(order.Id, null, ct);
            if (!await CanCancelAsync(order, allHeld, ct))
            {
                await RecordAsync(report with { Message = "Không đủ lô thay thế; đơn đã bắt đầu xử lý, cần kho đối soát trước khi hủy." }, actor, ct);
                return false;
            }
            await CancelAsync(order, allHeld, actor, ct);
            var obligation = await db.PaymentRecords.Where(row => row.SalesOrderId == order.Id)
                .Select(row => (decimal?)row.AdjustedAmount).SingleOrDefaultAsync(ct) ?? order.FinalAmount;
            report = report with { Outcome = "Cancelled", PreviousAmount = obligation, ChargedAmount = 0,
                Message = "Không đủ hàng thay thế. Đơn đã hủy và giải phóng toàn bộ tồn giữ." };
            report = await SettleAsync(report, obligation, actor, role, ct);
        }
        else
        {
            var parts = await ApplyAsync(order, selected, planned, actor, ct);
            var deliveryBilling = selected.All(x => x.Source.Allocation.BillingPricePartsJson is not null);
            var reduction = parts.Sum(row => row.PreviousAmount - row.ChargedAmount);
            var payment = await db.PaymentRecords.SingleOrDefaultAsync(row => row.SalesOrderId == order.Id, ct);
            if (payment is null)
            {
                // Pending quotes may have no picking rows to flush the replacement allocations.
                await db.SaveChangesAsync(ct);
                await RevisePendingQuoteAsync(order, reduction, ct);
            }
            order.Version++; order.UpdatedAt = now;
            report = report with { Outcome = "Replaced", Parts = parts, AdjustsAcceptedPrice = !deliveryBilling && payment is not null,
                PreviousAmount = parts.Sum(row => row.PreviousAmount),
                ReplacementAmount = parts.Sum(row => row.ReplacementAmount), ChargedAmount = parts.Sum(row => row.ChargedAmount),
                CompanyDifference = parts.Sum(row => row.CompanyDifference),
                Message = deliveryBilling
                    ? "Đã thay lô và giữ giá trần PO. Tiền hàng được đối chiếu theo số lượng và hạn dùng khi thực nhận."
                    : "Lô đã chọn không thể giao nên hệ thống đã phân bổ lô thay thế; giá không tăng so với giá đã chấp nhận." };
            // The payment is still a prepayment until the POD. Settling a provisional lot now
            // could refund twice or incorrectly increase a payment if the next tier costs more.
            if (deliveryBilling) await db.SaveChangesAsync(ct);
            else report = await SettleAsync(report, reduction, actor, role, ct);
        }
        await RecordAsync(report, actor, ct);
        return true;
    }

    private async Task<Planned[]?> PlanAsync(SalesOrder order, IReadOnlyList<Selected> selected, CancellationToken ct)
    {
        var context = await allocationStore.LoadForUpdateAsync(order.Id, ct)
            ?? throw InventoryLockOperationException.Conflict("Không tìm thấy dữ liệu phân bổ của đơn.");
        var now = clock.GetUtcNow();
        var weights = await policy.WeightsAsync(ct);
        var engine = new AllocationEngine(weights);
        var quoted = selected.All(x => x.Source.Allocation.BillingPricePartsJson is not null);
        // Only the original preparation is limited to the exact inventory source. A replacement
        // may use other free stock of this warehouse, still excluding reservations and plan holds.
        var candidates = context.Candidates.Select(row => quoted ? row with { QuantityLimit = null } : row)
            .Where(row => row.ActiveLockedQuantity == 0 && row.IssuableQuantityAt(now) > 0).ToArray();
        var remaining = candidates.ToDictionary(row => row.Batch.Id, row => row.IssuableQuantityAt(now));
        var choices = new List<(Selected Source, RealTimeInventoryCandidate Candidate, AllocationDecision Decision)>();
        using var routes = policy.CacheRoutes();
        foreach (var source in selected)
        {
            var positions = candidates.Where(row => row.Product.Id == source.Source.Line.ProductId && remaining[row.Batch.Id] > 0).ToArray();
            var options = (await policy.CandidatesAsync(order.RetailerId, positions, now, ct))
                .Select(row => row with { AvailableQuantity = remaining[row.BatchId] })
                .Select(row => quoted && row.EstimatedArrivalAt < source.Source.Allocation.EstimatedArrivalAt
                    ? row with { EstimatedArrivalAt = source.Source.Allocation.EstimatedArrivalAt,
                        EstimatedArrivalDate = order.RequestedDeliveryDate } : row).ToArray();
            if (positions.Length == 0) return null;
            var line = source.Source.Line;
            var result = engine.Allocate(new AllocationRequest(line.SkuSnapshot, source.Quantity,
                positions[0].Product.ShelfLifeHours, line.MlorMinimumLifeRatio, order.RequestedDeliveryDate,
                line.MlorMinimumLifeHours), options);
            if (!result.IsFullyAllocated) return null;
            foreach (var decision in result.Allocations)
            {
                choices.Add((source, positions.Single(row => row.Batch.Id == decision.BatchId), decision));
                remaining[decision.BatchId] -= decision.Quantity;
            }
        }
        var inputs = choices.Select(row =>
        {
            var allocation = row.Source.Source.Allocation;
            var baseUnit = allocation.PostPromotionUnitPrice ??
                (allocation.ShelfLifeDiscountPerUnit.HasValue ? allocation.NetAmount / allocation.AllocatedQuantity + allocation.ShelfLifeDiscountPerUnit.Value :
                    throw InventoryLockOperationException.Conflict("Thiếu giá trước giảm HSD của phân bổ gốc; cần đối soát trước khi thay lô."));
            return new PricingPart(allocation.SalesOrderLineId, row.Candidate.Batch.Id, row.Candidate.Warehouse.Id,
                row.Candidate.Product.Id, row.Candidate.Product.ProductCategoryId, row.Source.Source.Line.SkuSnapshot,
                row.Decision.Quantity, BatchExpiration.ExclusiveEnd(row.Candidate.Batch.ExpirationDate),
                row.Candidate.Product.ShelfLifeHours, allocation.UnitPrice, baseUnit);
        }).ToArray();
        if (quoted)
        {
            var offsets = selected.ToDictionary(x => x.Source.Allocation.Id, x => x.Source.Allocation.AllocatedQuantity - x.Quantity);
            return choices.Select((row, index) =>
            {
                var allocation = row.Source.Source.Allocation;
                var price = DeliveryAllocationPricing.Replacement(inputs[index], allocation, offsets[allocation.Id]);
                offsets[allocation.Id] += row.Decision.Quantity;
                return new Planned(row.Source, row.Candidate, row.Decision, price);
            }).ToArray();
        }
        var priced = (await pricing.PriceAsync(now, [new(order.Id, order.OrderCode, inputs)], ct)).Orders.Single().Parts;
        return choices.Select((row, index) => new Planned(row.Source, row.Candidate, row.Decision, priced[index])).ToArray();
    }

    private async Task<AllocationRecoveryResult> SettleAsync(AllocationRecoveryResult report, decimal reduction,
        Guid actor, string role, CancellationToken ct)
    {
        var payment = await db.PaymentRecords.SingleOrDefaultAsync(row => row.SalesOrderId == report.OrderId, ct);
        if (payment is null || reduction == 0) { await db.SaveChangesAsync(ct); return report; }
        var refunded = await db.ManualRefundRecords.Where(row => row.SalesOrderId == report.OrderId && row.Status == RefundStatuses.Refunded)
            .SumAsync(row => (decimal?)row.Amount, ct) ?? 0;
        var split = RequestSettlement.Calculate(reduction, payment.AdjustedAmount, payment.ConfirmedAmount, refunded);
        var before = payment.AdjustedAmount;
        payment.AdjustedAmount -= reduction;
        payment.Status = report.Outcome == "Cancelled" ? PaymentStatuses.Cancelled :
            payment.ConfirmedAmount >= payment.AdjustedAmount ? PaymentStatuses.Paid :
            payment.ConfirmedAmount > 0 ? PaymentStatuses.PartiallyPaid : PaymentStatuses.Unpaid;
        payment.Version++; payment.UpdatedAt = clock.GetUtcNow();
        payment.Note = $"Phân bổ lại do khóa lô; tham chiếu {report.Id:N}";
        db.AuditLogRecords.Add(new AuditLog { Id = Guid.NewGuid(), EntityName = nameof(Payment), EntityId = payment.Id,
            Action = "AllocationReceivableAdjusted", UserAccountId = actor, CreatedAt = clock.GetUtcNow(),
            OldValues = JsonSerializer.Serialize(new { AdjustedAmount = before }),
            NewValues = JsonSerializer.Serialize(new { payment.AdjustedAmount, RecoveryId = report.Id }), Reason = payment.Note });
        await db.SaveChangesAsync(ct);
        Guid? refundId = null;
        if (split.Refund > 0)
        {
            var recipient = await db.SalesOrderRecords.Where(row => row.Id == report.OrderId)
                .Select(row => row.RetailerNameSnapshot).SingleAsync(ct);
            var refund = await refunds.CreateAsync(new(report.OrderId, split.Refund, recipient,
                $"{report.OrderCode}: hoàn tiền do {(report.Outcome == "Cancelled" ? "hủy đơn thiếu hàng" : "giá lô thay thế thấp hơn")}; {report.Id:N}"),
                $"allocation-refund:{report.Id:N}", actor, role, ct);
            refundId = refund.Id;
        }
        return report with { DebtReduction = split.DebtOffset, RefundAmount = split.Refund, RefundId = refundId };
    }

    private async Task RecordAsync(AllocationRecoveryResult report, Guid actor, CancellationToken ct)
    {
        // Identical handling attempts produce one notice; successful retries get their own report.
        var prior = await HistoryAsync(report.LockId, ct);
        if (report.Outcome == "NeedsHandling" && prior.Any(row => row.OrderId == report.OrderId && row.Outcome == report.Outcome && row.Message == report.Message)) return;
        db.AuditLogRecords.Add(new AuditLog { Id = report.Id, EntityName = nameof(SalesOrder), EntityId = report.OrderId,
            Action = Recovered, Reason = "lock:" + report.LockId.ToString("N"), UserAccountId = actor,
            CreatedAt = report.OccurredAt, NewValues = JsonSerializer.Serialize(report) });
        await db.SaveChangesAsync(ct);
        await notifications.PublishRetailerAsync(report.OrderId,
            EventType(report.Outcome),
            report.Outcome == "Replaced" ? "Đơn hàng đã được thay lô" : report.Outcome == "Cancelled" ? "Đơn hàng đã hủy do thiếu hàng thay thế" : "Lô hàng cần được xử lý",
            $"Đơn {report.OrderCode}: {Describe(report)}" +
            (report.DebtReduction > 0 ? $" Giảm công nợ {report.DebtReduction:0} VND." : ""), report.Id, null, ct);
        if (report.RefundId.HasValue)
            await notifications.PublishRetailerAsync(report.OrderId, "AllocationRefundCreated", "Đã lập phiếu hoàn tiền",
                $"Đơn {report.OrderCode} được hoàn {report.RefundAmount:0} VND. Phiếu hoàn đang chờ xử lý và xác minh.", report.RefundId, null, ct);
    }

    internal static string EventType(string outcome) => outcome switch
    {
        "Replaced" => "AllocationReplaced",
        "Cancelled" => "AllocationCancelled",
        _ => "AllocationNeedsHandling"
    };

    internal static string Describe(AllocationRecoveryResult report)
    {
        if (report.Parts.Count == 0)
            return report.AffectedSkus.Count == 0 ? report.Message :
                $"{report.Message} SKU bị ảnh hưởng: {string.Join(", ", report.AffectedSkus)}.";

        var changes = report.Parts
            .GroupBy(row => (row.Sku, row.OriginalBatchCode, row.ReplacementBatchCode))
            .Select(group => FormattableString.Invariant(
                $"{group.Key.Sku}: {group.Key.OriginalBatchCode} → {group.Key.ReplacementBatchCode} ({group.Sum(row => row.Quantity):0.##} thùng)"));
        var reduction = report.PreviousAmount - report.ChargedAmount;
        return $"{report.Message} {string.Join(" · ", changes)}." +
            (reduction > 0 ? $" Giảm giá {reduction.ToString("N0", CultureInfo.GetCultureInfo("vi-VN"))} ₫." : "");
    }

    private async Task RefreshResolutionAsync(Guid batchId, CancellationToken ct)
    {
        var balance = await db.InventoryBalanceRecords.SingleAsync(row => row.BatchId == batchId, ct);
        var active = await db.InventoryLockRecords.Where(row => row.BatchId == batchId && row.Status == InventoryLockStatuses.Active).ToArrayAsync(ct);
        var overlaps = balance.ReservedQuantity > Math.Max(0, balance.PhysicalQuantity - active.Sum(row => row.LockedQuantity));
        foreach (var hold in active.Where(row => row.Reason != InventoryLockReasons.PickingQuarantine && row.RequiresResolution != overlaps))
        { hold.RequiresResolution = overlaps; hold.Version++; hold.UpdatedAt = clock.GetUtcNow(); }
    }
}
