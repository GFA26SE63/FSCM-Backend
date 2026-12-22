using System.Text.Json;
using System.Globalization;
using FSCM.Application.Features.AllocationRuns;
using FSCM.Application.Features.DeliveryWaves;
using FSCM.Application.Features.Orders;
using FSCM.Application.Features.Picking;
using FSCM.Application.Features.WarehouseConfiguration;
using FSCM.Domain.Authorization;
using FSCM.Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace FSCM.Persistence.DeliveryWaves;

public sealed partial class DeliveryPlanningStore
{
    public Task SweepDeadlinesAsync(CancellationToken ct) => Atomic(SweepOperations, ct);

    public Task<int> ReconcileAsync(CancellationToken ct) => ReconcileCoreAsync(null, 0, null, ct);

    public Task<int> AllocateQueuedNowAsync(Guid actor, string role, CancellationToken ct)
    {
        if (role != SystemRoles.Admin) throw OrderOperationException.Forbidden("Chỉ Admin được phân bổ toàn bộ đơn chờ trước giờ chốt.");
        return ReconcileCoreAsync(null, 0, actor, ct);
    }

    public async Task<DeliveryPlanResult> AllocateNowAsync(Guid orderId, int version, Guid actor, string role, CancellationToken ct)
    {
        if (role != SystemRoles.Admin) throw OrderOperationException.Forbidden("Chỉ Admin được phân bổ trước giờ chốt.");
        await Accessible(orderId, actor, role, ct);
        await ReconcileCoreAsync(orderId, version, actor, ct);
        return await GetAsync(orderId, actor, role, ct);
    }

    private async Task<int> ReconcileCoreAsync(Guid? earlyOrderId, int version, Guid? actor, CancellationToken ct)
    {
        var manualRun = actor.HasValue;
        var changed = 0;
        // Deadlines and hold expiry must commit even while the factory feed is unavailable.
        await SweepDeadlinesAsync(ct);
        try
        {
            await Atomic(async token =>
            {
                // A serialization retry may find an empty queue after the winning run.
                // Do not return the rolled-back attempt's processed count.
                changed = 0;
                if (earlyOrderId.HasValue)
                {
                    var (_, selected) = await LoadPlan(earlyOrderId.Value, token);
                    DeliveryWaveRules.RequireVersion(selected, version);
                    if (selected.Status != "Queued") throw OrderOperationException.Conflict("SO đã được lập phương án. Tải lại để xem lịch giao.");
                }
                var missing = await db.SalesOrderRecords.Where(x => x.IsDemandOrder && x.Status != OrderStatuses.Withdrawn &&
                    x.Status != OrderStatuses.Completed && !db.DeliveryPlans.Any(p => p.SalesOrderId == x.Id)).ToArrayAsync(token);
                if (missing.Length > 0)
                {
                    var slots = await PurchaseOrderCutoffs.ReadAsync(configurations, token);
                    foreach (var order in missing)
                    {
                        var captured = new DeliveryPlan { Id = Guid.NewGuid(), SalesOrderId = order.Id, Status = "Queued",
                            CutoffAt = PurchaseOrderCutoffs.For(order.ServerReceivedAt, slots), CreatedAt = clock.GetUtcNow(), UpdatedAt = clock.GetUtcNow() };
                        await InitializePolicy(captured, order, token); db.DeliveryPlans.Add(captured);
                        db.Add(new DeliveryBillingAgreement { SalesOrderId = order.Id });
                        order.SubtotalAmount = order.DiscountAmount = order.FinalAmount = 0;
                        order.PaymentMethod = null; order.FinalPricePendingAllocation = true;
                    }
                    await db.SaveChangesAsync(token);
                }
                // The feed is read after the common reservation lock: concurrent jobs cannot apply an older snapshot last.
                var queue = await (from plan in db.DeliveryPlans
                    join order in db.SalesOrderRecords on plan.SalesOrderId equals order.Id
                    where order.IsDemandOrder && order.Status != OrderStatuses.Withdrawn && order.Status != OrderStatuses.Completed
                    orderby order.ServerReceivedAt, order.OrderCode, order.Id
                    select new { Plan = plan, Order = order }).ToArrayAsync(token);
                // A manual click advances the entire queued snapshot. Existing proposals remain protected,
                // even if their captured cutoff differs from the current configuration.
                var due = manualRun
                    ? queue.Where(x => x.Plan.Status == "Queued").ToArray()
                    : queue.Where(x => x.Plan.Status == "Queued" ? x.Plan.CutoffAt <= clock.GetUtcNow() : x.Plan.HoldStatus is "Active" or "None").ToArray();
                if (due.Length == 0) return;
                var dueRootIds = due.Select(d => d.Order.Id).ToArray();
                var productIds = await db.SalesOrderLineRecords.Where(x => dueRootIds.Contains(x.SalesOrderId))
                    .Select(x => x.ProductId).Distinct().ToArrayAsync(token);
                // Local stock precedes the factory ACK. Wait before combining it with net forecast.
                if (await HasPendingReceiptSync(productIds, token))
                {
                    if (manualRun) throw OrderOperationException.Conflict("Đang đối soát hàng nhập với nhà máy. Vui lòng thử phân bổ lại sau.");
                    return;
                }
                // A confirmed SO can remain active after its entire demand has moved to DOs.
                // Only positive demand needs a forecast. Manual runs still verify protected claims.
                var remaining = new Dictionary<Guid, DeliveryDemand[]>();
                foreach (var item in due)
                    remaining[item.Order.Id] = (await RemainingDemand(item.Order.Id, token)).Where(x => x.Quantity > 0).ToArray();
                var forecast = manualRun || remaining.Values.Any(lines => lines.Length > 0)
                    ? await factory.ProductionSupplyAsync(Today, token) : [];
                if (forecast.Any(x => x.Id == Guid.Empty || x.ProductId == Guid.Empty || x.DestinationWarehouseId == Guid.Empty || x.Quantity < 0) ||
                    forecast.Select(x => x.Id).Distinct().Count() != forecast.Length)
                    throw PickingOperationException.BadGateway("Nguồn sản xuất có mã trùng hoặc số lượng không hợp lệ.");
                var protectedClaims = (await ProtectedExecutionClaims(token)).ToList();
                protectedClaims.AddRange(await LegacyTentativeClaims(token));
                if (manualRun)
                {
                    var plannedClaims = await ProtectedPlannedClaims(token);
                    // Do not interpret received/cancelled/reduced forecast as newly free stock
                    // while an existing proposal still refers to the old production revision.
                    // The normal coordinator first reconciles those proposals and their reviews.
                    foreach (var group in plannedClaims.Where(x => x.SourceKey.StartsWith("Production:", StringComparison.Ordinal))
                                 .GroupBy(x => x.SourceKey))
                    {
                        var source = forecast.SingleOrDefault(x => $"Production:{x.Id}" == group.Key);
                        if (source is null || source.Status != "Published" || source.Quantity < group.Sum(x => x.Quantity) ||
                            group.Any(x => x.ProductId != source.ProductId || x.WarehouseId != source.DestinationWarehouseId))
                            throw OrderOperationException.Conflict("Nguồn sản xuất của lịch giao hiện có đã thay đổi. Chạy lập lịch đến hạn để đồng bộ rồi thử phân bổ lại.");
                    }
                    protectedClaims.AddRange(plannedClaims);
                }
                var inputs = new List<DeliveryQueueOrder>();
                var pending = new Dictionary<Guid, (DeliveryWave[] Waves, DeliveryWaveLine[] Lines)>();
                foreach (var item in due)
                {
                    var waves = await db.DeliveryWaves.Where(x => x.DeliveryPlanId == item.Plan.Id && x.ExecutionOrderId == null && x.Status != "Cancelled").OrderBy(x => x.Sequence).ToArrayAsync(token);
                    var ids = waves.Select(x => x.Id).ToArray();
                    var lines = await db.DeliveryWaveLines.Where(x => ids.Contains(x.DeliveryWaveId)).ToArrayAsync(token);
                    pending[item.Order.Id] = (waves, lines);
                    var demand = remaining[item.Order.Id];
                    var manual = item.Plan.IsManuallyAdjusted && waves.All(x => !x.DeliveryDate.HasValue || x.DeliveryDate >= Today)
                        ? waves.Select(w => new DeliveryManualWave(w.Id, w.WarehouseId, w.DeliveryDate,
                            lines.Where(x => x.DeliveryWaveId == w.Id).GroupBy(x => x.ProductId).Select(g =>
                                demand.Single(d => d.ProductId == g.Key) with { Quantity = g.Sum(x => x.Quantity) }).ToArray())).ToArray() : null;
                    inputs.Add(new(item.Order.Id, item.Order.ServerReceivedAt, item.Order.OrderCode, demand,
                        await SupplyAsync(item.Order, forecast, token, item.Plan),
                        item.Order.RequestedDeliveryDate > Today ? item.Order.RequestedDeliveryDate : Today, manual));
                }
                var weights = await policy.WeightsAsync(token);
                var proposals = DeliveryQueuePlanner.Propose(inputs, protectedClaims, weights);
                var runId = Guid.NewGuid();
                var traces = new List<DeliveryTraceInput>();
                var byOrder = inputs.ToDictionary(input => input.SalesOrderId);
                var priorityRank = 0;
                foreach (var proposal in proposals)
                {
                    priorityRank++;
                    var item = due.Single(x => x.Order.Id == proposal.SalesOrderId);
                    var old = pending[item.Order.Id];
                    if (await ApplyProposal(item.Plan, item.Order, old.Waves, old.Lines, proposal.Deliveries, token, manualRun))
                    {
                        changed++;
                        traces.Add(new(item.Plan, byOrder[item.Order.Id], priorityRank, proposal));
                    }
                    if (manualRun)
                        db.AuditLogRecords.Add(new() { Id = Guid.NewGuid(), UserAccountId = actor,
                            EntityName = "DeliveryPlan", EntityId = item.Plan.Id, Action = "AdminAllocatedNow",
                            NewValues = JsonSerializer.Serialize(new { scope = "AllQueued", runId, selectedSalesOrderId = earlyOrderId,
                                item.Order.Id, item.Plan.CutoffAt, item.Plan.PlannedAt, item.Plan.Version }),
                            Reason = "Admin phân bổ toàn bộ SO đang chờ theo thứ tự đơn đến trước; vẫn cần duyệt lịch và retailer xác nhận.",
                            CreatedAt = clock.GetUtcNow() });
                }
                await SavePlanningTraces(traces, runId, actor, proposals.Count, weights, token);
                await db.SaveChangesAsync(token);
            }, ct);
        }
        catch (PickingOperationException e) when (!manualRun && (e.Code is "service_unavailable" or "bad_gateway" or "not_found"))
        {
            // A missing feed is not evidence of cancellation or warehouse arrival.
            logger.LogWarning("Production reconciliation deferred ({Code}); existing schedules and holds retained", e.Code);
            return 0;
        }
        return changed;
    }

    private async Task<DeliveryCommitment[]> ProtectedPlannedClaims(CancellationToken ct) =>
        await (from line in db.DeliveryWaveLines
            join wave in db.DeliveryWaves on line.DeliveryWaveId equals wave.Id
            join plan in db.DeliveryPlans on wave.DeliveryPlanId equals plan.Id
            join root in db.SalesOrderRecords on plan.SalesOrderId equals root.Id
            where root.Status != OrderStatuses.Withdrawn && root.Status != OrderStatuses.Completed &&
                (plan.HoldStatus == "Active" || plan.HoldStatus == "None") && (!plan.HoldExpiresAt.HasValue || plan.HoldExpiresAt > clock.GetUtcNow()) &&
                plan.Status != "Queued" && wave.Status != "Cancelled" && wave.ExecutionOrderId == null && line.SourceKey != null
            select new DeliveryCommitment(line.SourceKey!, line.ProductId, line.Quantity, wave.WarehouseId, true)).ToArrayAsync(ct);

    private async Task<bool> HasPendingReceiptSync(Guid[] productIds, CancellationToken ct)
    {
        return await (from sync in db.Set<FactoryReceiptSync>()
            join pallet in db.Set<FactoryPallet>() on sync.PalletId equals pallet.Id
            join batch in db.Set<FactoryProductionBatch>() on pallet.ProductionBatchId equals batch.Id
            where sync.SyncedAt == null && productIds.Contains(batch.ProductId) select sync.PalletId).AnyAsync(ct) ||
            await (from sync in db.Set<FactoryReceiptSupplementSync>()
            join pallet in db.Set<FactoryPallet>() on sync.ReceivedPalletId equals pallet.Id
            join batch in db.Set<FactoryProductionBatch>() on pallet.ProductionBatchId equals batch.Id
            where sync.SyncedAt == null && productIds.Contains(batch.ProductId) select sync.ReceiptDocumentId).AnyAsync(ct);
    }

    private async Task<DeliveryCommitment[]> LegacyTentativeClaims(CancellationToken ct)
    {
        var rows = await (from allocation in db.AllocationRecords
            join line in db.SalesOrderLineRecords on allocation.SalesOrderLineId equals line.Id
            join order in db.SalesOrderRecords on line.SalesOrderId equals order.Id
            where allocation.Status == "Tentative" &&
                (order.Status == OrderStatuses.AwaitingAllocationApproval || order.Status == OrderStatuses.Quoted)
            select new { allocation.BatchId, line.ProductId, allocation.WarehouseId, allocation.AllocatedQuantity }).ToArrayAsync(ct);
        return rows.Select(x => new DeliveryCommitment($"Inventory:{x.BatchId}", x.ProductId, x.AllocatedQuantity, x.WarehouseId, true)).ToArray();
    }

    private async Task<DeliveryCommitment[]> ProtectedExecutionClaims(CancellationToken ct) =>
        await (from line in db.DeliveryWaveLines
            join wave in db.DeliveryWaves on line.DeliveryWaveId equals wave.Id
            join plan in db.DeliveryPlans on wave.DeliveryPlanId equals plan.Id
            join root in db.SalesOrderRecords on plan.SalesOrderId equals root.Id
            join child in db.SalesOrderRecords on wave.ExecutionOrderId equals child.Id
            where root.Status != OrderStatuses.Withdrawn && wave.Status != "Cancelled" && !Cancelled.Contains(child.Status) && line.SourceKey != null &&
                (line.SourceKind == "Production" || child.Status == OrderStatuses.Allocating || child.Status == OrderStatuses.OutOfStock ||
                    child.Status == OrderStatuses.AllocationFailed || child.Status == OrderStatuses.AllocationConflict)
            select new DeliveryCommitment(line.SourceKey!, line.ProductId, line.Quantity, wave.WarehouseId, true)).ToArrayAsync(ct);

    private static string BusinessKey(Guid? warehouse, DateOnly? date, IEnumerable<(Guid Product, decimal Quantity)> lines) =>
        JsonSerializer.Serialize(new { warehouse, date, lines = lines.GroupBy(x => x.Product).OrderBy(x => x.Key)
            .Select(g => new { product = g.Key, quantity = g.Sum(x => x.Quantity).ToString("G29", CultureInfo.InvariantCulture) }).ToArray() });

    private async Task<bool> ApplyProposal(DeliveryPlan plan, SalesOrder order, DeliveryWave[] oldWaves,
        DeliveryWaveLine[] oldLines, IReadOnlyList<ProposedDelivery> parts, CancellationToken ct, bool early = false)
    {
        await EnsureCustomerSnapshot(plan, ct);
        var proposed = parts.GroupBy(x => new { x.GroupId, x.WarehouseId, x.DeliveryDate,
                Kind = x.GroupId.HasValue ? "Manual" : x.SourceKind }).Select(g => new
            { g.Key, Parts = g.ToArray(), Business = BusinessKey(g.Key.WarehouseId, g.Key.DeliveryDate, g.Select(x => (x.ProductId, x.Quantity))) }).ToArray();
        var oldKeys = oldWaves.Select(w => BusinessKey(w.WarehouseId, w.DeliveryDate,
            oldLines.Where(x => x.DeliveryWaveId == w.Id).Select(x => (x.ProductId, x.Quantity)))).Order().ToArray();
        var initial = !plan.PlannedAt.HasValue;
        var businessChanged = !oldKeys.SequenceEqual(proposed.Select(x => x.Business).Order());
        var matched = new HashSet<Guid>();
        var sourceChanged = false;
        var sourceAssignmentChanged = false;
        var next = (await db.DeliveryWaves.Where(x => x.DeliveryPlanId == plan.Id).MaxAsync(x => (int?)x.Sequence, ct) ?? 0) + 1;
        foreach (var group in proposed)
        {
            var wave = oldWaves.FirstOrDefault(w => !matched.Contains(w.Id) &&
                (group.Key.GroupId == null || group.Key.GroupId == w.Id) && BusinessKey(w.WarehouseId, w.DeliveryDate,
                    oldLines.Where(x => x.DeliveryWaveId == w.Id).Select(x => (x.ProductId, x.Quantity))) == group.Business);
            if (wave is null && !plan.CustomerPickup && !group.Key.GroupId.HasValue)
                wave = oldWaves.FirstOrDefault(w => !matched.Contains(w.Id) &&
                    BusinessKey(null, w.DeliveryDate, oldLines.Where(l => l.DeliveryWaveId == w.Id).Select(l => (l.ProductId, l.Quantity))) ==
                    BusinessKey(null, group.Key.DeliveryDate, group.Parts.Select(l => (l.ProductId, l.Quantity))));
            if (wave is null)
            {
                wave = new() { Id = Guid.NewGuid(), DeliveryPlanId = plan.Id, Sequence = next++,
                    WarehouseId = group.Key.WarehouseId, DeliveryDate = group.Key.DeliveryDate,
                    BookingStatus = plan.BookingRequired && group.Key.WarehouseId.HasValue ? "Pending" : "NotRequired" };
                db.DeliveryWaves.Add(wave);
            }
            else matched.Add(wave.Id);
            wave.WarehouseId = group.Key.WarehouseId; wave.DeliveryDate = group.Key.DeliveryDate;
            var before = oldLines.Where(x => x.DeliveryWaveId == wave.Id).ToArray();
            static string Sources(IEnumerable<DeliveryWaveLine> lines) => JsonSerializer.Serialize(lines.OrderBy(x => x.ProductId).ThenBy(x => x.SourceKey)
                .Select(x => new { x.ProductId, Quantity = x.Quantity.ToString("G29", CultureInfo.InvariantCulture), x.SourceKey, x.SourceKind, x.SourceVersion }));
            var after = group.Parts.Select(x => new DeliveryWaveLine { Id = Guid.NewGuid(), DeliveryWaveId = wave.Id,
                ProductId = x.ProductId, Quantity = x.Quantity, SourceKey = x.SourceKey, SourceKind = x.SourceKind, SourceVersion = x.SourceVersion }).ToArray();
            sourceAssignmentChanged |= Sources(before.Select(l => new DeliveryWaveLine { ProductId = l.ProductId, Quantity = l.Quantity, SourceKey = l.SourceKey, SourceKind = l.SourceKind })) !=
                Sources(after.Select(l => new DeliveryWaveLine { ProductId = l.ProductId, Quantity = l.Quantity, SourceKey = l.SourceKey, SourceKind = l.SourceKind }));
            if (Sources(before) != Sources(after))
            {
                db.DeliveryWaveLines.RemoveRange(before); db.DeliveryWaveLines.AddRange(after);
                wave.Version++; sourceChanged = true;
            }
        }
        foreach (var removed in oldWaves.Where(x => !matched.Contains(x.Id)))
            CancelWave(removed, "Nguồn thay đổi; đợt chưa thực hiện được thay bằng phương án mới.");
        if (!initial && !businessChanged && !sourceChanged) return false;
        var oldStatus = plan.Status;
        plan.PlannedAt = clock.GetUtcNow();
        if (initial || businessChanged || sourceAssignmentChanged)
        {
            await db.SaveChangesAsync(ct);
            await UpdateCustomerImpact(plan, ct);
            plan.ImpactReason = initial ? null : "Nguồn hàng, tồn kho hoặc kế hoạch sản xuất thay đổi; lịch giao còn lại cần được duyệt lại.";
            ResetReview(plan, plan.Note);
            StartHold(plan, parts.Any(x => x.SourceKey != null));
            if (!parts.Any(x => x.GroupId.HasValue)) plan.IsManuallyAdjusted = false;
            await AddPlanningNotifications(plan, order, !initial && plan.RequiresReconfirmation, ct);
        }
        else { plan.Version++; plan.UpdatedAt = clock.GetUtcNow(); }
        db.AuditLogRecords.Add(new() { Id = Guid.NewGuid(), EntityName = "DeliveryPlan", EntityId = plan.Id,
            Action = initial ? early ? "EarlyPlanned" : "CutoffPlanned" : businessChanged ? "SupplyReplanned" : "SourcesRefreshed",
            OldValues = JsonSerializer.Serialize(new { status = oldStatus, waves = oldKeys }),
            NewValues = JsonSerializer.Serialize(new { plan.Status, plan.Version, waves = proposed.Select(x => x.Business) }),
            Reason = plan.ImpactReason, CreatedAt = clock.GetUtcNow() });
        return true;
    }

    private async Task AddPlanningNotifications(DeliveryPlan plan, SalesOrder order, bool retailerToo, CancellationToken ct)
    {
        var staff = await db.UserAccountRecords.Where(x => x.IsActive && (x.Role == SystemRoles.Admin || x.Role == SystemRoles.Operator))
            .Select(x => x.Id).ToArrayAsync(ct);
        var retailer = retailerToo ? await db.RetailerRecords.Where(x => x.Id == order.RetailerId).Select(x => x.UserAccountId).SingleAsync(ct) : null;
        foreach (var user in staff.Concat(retailer.HasValue ? [retailer.Value] : []).Distinct())
        {
            db.NotificationRecords.Add(new() { Id = Guid.NewGuid(), UserAccountId = user, SalesOrderId = order.Id,
                RelatedEntityType = "DeliveryPlan", RelatedEntityId = plan.Id, Type = $"DeliveryPlanReviewV{plan.Version}",
                Title = retailer == user ? "Lịch giao cần xác nhận lại" : "Lịch giao chờ duyệt",
                Message = plan.ImpactReason ?? $"{order.OrderCode} đã có phương án phân bổ; kiểm tra và duyệt lịch giao.",
                DeepLink = retailer == user ? $"/retailer/orders/{order.Id}" : $"/admin/orders/{order.Id}", CreatedAt = clock.GetUtcNow() });
        }
    }

    public async Task<IReadOnlyCollection<DeliveryPlanningBatch>> ListBatchesAsync(Guid actor, string role, CancellationToken ct)
    {
        DeliveryWaveRules.RequireStaff(role);
        var rows = await (from plan in db.DeliveryPlans.AsNoTracking()
            join order in db.SalesOrderRecords on plan.SalesOrderId equals order.Id
            where order.Status != OrderStatuses.Withdrawn && order.Status != OrderStatuses.Completed
            orderby order.ServerReceivedAt, order.OrderCode, order.Id
            select new { Plan = plan, Order = order }).ToArrayAsync(ct);
        var ids = rows.Select(x => x.Plan.Id).ToArray();
        var quantities = await (from line in db.DeliveryWaveLines.AsNoTracking()
            join wave in db.DeliveryWaves on line.DeliveryWaveId equals wave.Id
            where ids.Contains(wave.DeliveryPlanId) && wave.ExecutionOrderId == null && wave.Status != "Cancelled"
            select new { wave.DeliveryPlanId, line.SourceKind, line.Quantity }).ToArrayAsync(ct);
        var rootIds = rows.Select(x => x.Order.Id).ToArray();
        var totals = await db.SalesOrderLineRecords.Where(x => rootIds.Contains(x.SalesOrderId)).GroupBy(x => x.SalesOrderId)
            .Select(g => new { Id = g.Key, Quantity = g.Sum(x => x.OrderedQuantity) }).ToDictionaryAsync(x => x.Id, x => x.Quantity, ct);
        return rows.GroupBy(x => x.Plan.CutoffAt).OrderByDescending(g => g.Key).Select(g => new DeliveryPlanningBatch(g.Key,
            g.Select(x => new DeliveryPlanningBatchOrder(x.Order.Id, x.Order.OrderCode, x.Order.RetailerNameSnapshot,
                x.Plan.Status, x.Plan.Version, totals.GetValueOrDefault(x.Order.Id),
                quantities.Where(q => q.DeliveryPlanId == x.Plan.Id && q.SourceKind == "Inventory").Sum(q => q.Quantity),
                quantities.Where(q => q.DeliveryPlanId == x.Plan.Id && q.SourceKind == "Production").Sum(q => q.Quantity),
                quantities.Where(q => q.DeliveryPlanId == x.Plan.Id && q.SourceKind == "Unscheduled").Sum(q => q.Quantity), x.Plan.ImpactReason)).ToArray())).ToArray();
    }
}
