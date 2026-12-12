using System.Data;
using FSCM.Application.Features.WarehouseConfiguration;
using FSCM.Application.Features.AllocationRuns;
using FSCM.Application.Features.DeliveryEta;
using FSCM.Application.Features.TransitTables;
using FSCM.Application.Features.DeliveryWaves;
using FSCM.Application.Features.Orders;
using FSCM.Application.Features.Notifications;
using FSCM.Application.Features.Picking;
using FSCM.Domain.Allocation;
using FSCM.Domain.Authorization;
using FSCM.Domain.Entities;
using FSCM.Persistence.DbContexts;
using FSCM.Persistence.WarehouseWork;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace FSCM.Persistence.DeliveryWaves;

public sealed partial class DeliveryPlanningStore(AppDbContext db, IOrderStore orders,
    IRealTimeAllocationStore inventory, AllocationPolicyService policy, DeliveryEtaService eta,
    IFactoryGateway factory, TimeProvider clock, ILogger<DeliveryPlanningStore> logger,
    OrderNotificationService notifications, AllocationDeliveryGuard deliveryGuard,
    IWarehouseConfigurationStore configurations) : IDeliveryPlanCapture, IDeliveryPlanningCoordinator
{
    private static readonly string[] Cancelled = [OrderStatuses.Withdrawn, OrderStatuses.QuoteRejected, OrderStatuses.QuoteExpired];
    private DateOnly Today => DateOnly.FromDateTime(clock.GetUtcNow().ToOffset(TimeSpan.FromHours(7)).DateTime);

    public async Task CaptureAsync(Guid orderId, CancellationToken ct)
    {
        if (await db.DeliveryPlans.AnyAsync(x => x.SalesOrderId == orderId, ct)) return;
        await Atomic(async token =>
        {
            if (await db.DeliveryPlans.AnyAsync(x => x.SalesOrderId == orderId, token)) return;
            var order = await db.SalesOrderRecords.SingleAsync(x => x.Id == orderId, token);
            if (!order.IsDemandOrder || order.Status == OrderStatuses.Withdrawn) return;
            var plan = new DeliveryPlan { Id = Guid.NewGuid(), SalesOrderId = orderId,
                CreatedAt = clock.GetUtcNow(), UpdatedAt = clock.GetUtcNow(), Status = "Queued",
                CutoffAt = PurchaseOrderCutoffs.For(order.ServerReceivedAt, await PurchaseOrderCutoffs.ReadAsync(configurations, token)) };
            db.DeliveryPlans.Add(plan);
            // Demand is not a second sale. Financial amounts belong exclusively to its DOs.
            order.SubtotalAmount = order.DiscountAmount = order.FinalAmount = 0;
            order.PaymentMethod = null; order.FinalPricePendingAllocation = true;
            await db.SaveChangesAsync(token);
        }, ct);
    }

    public async Task<DeliveryPlanResult> GetAsync(Guid orderId, Guid actor, string role, CancellationToken ct)
    {
        var order = await Accessible(orderId, actor, role, ct);
        if (!order.IsDemandOrder)
            return new(order.Id, false, order.ParentSalesOrderId, null, "Execution", 0, null, 0, 0, 0, []);
        var plan = await db.DeliveryPlans.AsNoTracking().SingleOrDefaultAsync(x => x.SalesOrderId == orderId, ct);
        var total = await db.SalesOrderLineRecords.Where(x => x.SalesOrderId == orderId).SumAsync(x => x.OrderedQuantity, ct);
        if (plan is null) return new(orderId, true, null, null, "AwaitingPlanning", 0, null, total, 0, total, []);
        var waves = await db.DeliveryWaves.AsNoTracking().Where(x => x.DeliveryPlanId == plan.Id).OrderBy(x => x.Sequence).ToArrayAsync(ct);
        var ids = waves.Select(x => x.Id).ToArray();
        var lines = await (from line in db.DeliveryWaveLines.AsNoTracking()
            join product in db.ProductRecords.AsNoTracking() on line.ProductId equals product.Id
            where ids.Contains(line.DeliveryWaveId)
            select new { line.DeliveryWaveId, Data = new DeliveryWaveLineResult(line.ProductId, product.Sku,
                line.Quantity, line.SourceKey, line.SourceKind) }).ToArrayAsync(ct);
        var warehouseIds = waves.Where(x => x.WarehouseId.HasValue).Select(x => x.WarehouseId!.Value).Distinct().ToArray();
        var warehouses = await db.WarehouseRecords.AsNoTracking().Where(x => warehouseIds.Contains(x.Id)).ToDictionaryAsync(x => x.Id, x => x.Code, ct);
        var executions = await db.SalesOrderRecords.AsNoTracking().Where(x => x.ParentSalesOrderId == orderId).ToArrayAsync(ct);
        var executionIds = executions.Select(x => x.Id).ToArray();
        var payments = await db.PaymentRecords.AsNoTracking().Where(x => executionIds.Contains(x.SalesOrderId)).ToDictionaryAsync(x => x.SalesOrderId, ct);
        var received = await db.ShipmentRecords.Where(x => executionIds.Contains(x.SalesOrderId) && x.ReplacementCaseId == null && x.RetryOfShipmentId == null)
            .SumAsync(x => (decimal?)x.ReceivedQuantity, ct) ?? 0;
        received = Math.Min(total, received);
        var physical = await (from batch in db.BatchRecords.AsNoTracking()
            join balance in db.InventoryBalanceRecords on batch.Id equals balance.BatchId
            join warehouse in db.WarehouseRecords on batch.WarehouseId equals warehouse.Id
            where warehouseIds.Contains(warehouse.Id) && warehouse.IsActive
            select new { batch.Id, batch.ProductId, batch.WarehouseId, batch.ExpirationDate,
                Available = balance.AvailableQuantity - (db.RecallHeldBatches.Any(x => x.Id == batch.Id) ? balance.PhysicalQuantity :
                    db.InventoryLockRecords.Where(x => x.BatchId == batch.Id && x.Status == "Active").Sum(x => (decimal?)x.LockedQuantity) ?? 0m) }).ToArrayAsync(ct);
        var held = await DeliveryInventoryHolds.ReadAsync(db, null, ct);
        bool HasPhysicalStock(DeliveryWave wave) => lines.Where(x => x.DeliveryWaveId == wave.Id).GroupBy(x => x.Data.SourceKey).All(g =>
            physical.Any(p => $"Inventory:{p.Id}" == g.Key && p.WarehouseId == wave.WarehouseId && p.ExpirationDate >= Today &&
                p.Available >= held.Where(h => h.BatchId == p.Id).Sum(h => h.Quantity)));
        var visible = role == SystemRoles.Retailer && plan.Status is "AwaitingApproval" or "Queued"
            ? waves.Where(x => x.ExecutionOrderId.HasValue) : waves;
        return new(orderId, true, null, plan.Id, order.Status == OrderStatuses.Withdrawn ? "Withdrawn" : order.Status == OrderStatuses.Completed ? "Completed" : plan.Status, plan.Version,
            role == SystemRoles.Retailer ? null : plan.Note, total, received, total - received,
            visible.Select(w =>
            {
                var execution = executions.SingleOrDefault(x => x.Id == w.ExecutionOrderId);
                var reviewed = execution is not null && (role != SystemRoles.Retailer || DeliveryWaveRules.IsQuoteVisible(execution));
                return new DeliveryWaveResult(w.Id, w.Sequence, w.WarehouseId,
                    w.WarehouseId.HasValue ? warehouses.GetValueOrDefault(w.WarehouseId.Value) : null,
                    w.DeliveryDate, w.Status, reviewed ? w.ExecutionOrderId : null, reviewed ? execution?.OrderCode : null,
                    execution is null ? null : reviewed ? execution.Status : "AwaitingStaffReview",
                    reviewed && !execution!.FinalPricePendingAllocation ? execution.FinalAmount : null,
                    execution is null ? null : payments.GetValueOrDefault(execution.Id)?.Status, w.Version,
                    lines.Where(x => x.DeliveryWaveId == w.Id).Select(x => x.Data).ToArray())
                { CanPrepare = w.WarehouseId.HasValue && w.DeliveryDate >= Today &&
                    HasPhysicalStock(w) && lines.Any(x => x.DeliveryWaveId == w.Id) && lines.Where(x => x.DeliveryWaveId == w.Id).All(x => x.Data.SourceKind == "Inventory") &&
                    (execution == null ? plan.Status == "Confirmed" : execution.Status is OrderStatuses.Allocating or OrderStatuses.OutOfStock or OrderStatuses.AllocationFailed or OrderStatuses.AllocationConflict) &&
                    order.Status != OrderStatuses.Withdrawn };

            }).ToArray())
        { CutoffAt = plan.CutoffAt, PlannedAt = plan.PlannedAt, ImpactReason = plan.ImpactReason,
            RequiresReconfirmation = plan.RequiresReconfirmation,
            CanWithdraw = order.Status != OrderStatuses.Withdrawn && order.Status != OrderStatuses.Completed &&
                executions.All(x => Cancelled.Contains(x.Status)) };

    }

    public async Task<DeliveryPlanResult> ProposeAsync(Guid orderId, int version, Guid actor, string role, CancellationToken ct)
    {
        DeliveryWaveRules.RequireStaff(role);
        await Accessible(orderId, actor, role, ct);
        await ReconcileAsync(ct);
        await Atomic(async token =>
        {
            var (order, plan) = await LoadPlan(orderId, token);
            DeliveryWaveRules.RequireVersion(plan, version);
            if (plan.Status == "Queued") throw OrderOperationException.Conflict("SO đang chờ giờ chốt phân bổ.");
            if (plan.IsManuallyAdjusted)
            {
                plan.IsManuallyAdjusted = false;
                ResetReview(plan, "Hệ thống đề xuất lại từ tồn kho và kế hoạch sản xuất đã công bố.");
            }
            await db.SaveChangesAsync(token);
        }, ct);
        await ReconcileAsync(ct);
        return await GetAsync(orderId, actor, role, ct);
    }

    public async Task<DeliveryPlanResult> UpdateAsync(Guid orderId, UpdateDeliveryPlan request,
        Guid actor, string role, CancellationToken ct)
    {
        DeliveryWaveRules.RequireStaff(role);
        await Accessible(orderId, actor, role, ct);
        await ReconcileAsync(ct);
        if (request.Waves is null || request.Waves.Count is < 1 or > 100 || request.Note?.Length > 1000)
            throw OrderOperationException.Validation("Kế hoạch cần 1–100 đợt; ghi chú tối đa 1.000 ký tự.");
        await Atomic(async token =>
        {
            var (order, plan) = await LoadPlan(orderId, token);
            DeliveryWaveRules.RequireVersion(plan, request.ExpectedVersion);
            if (plan.Status == "Queued") throw OrderOperationException.Conflict("SO đang chờ giờ chốt phân bổ.");
            var old = await db.DeliveryWaves.Where(x => x.DeliveryPlanId == plan.Id && x.ExecutionOrderId == null).ToArrayAsync(token);
            db.DeliveryWaves.RemoveRange(old);
            await db.SaveChangesAsync(token);
            var next = (await db.DeliveryWaves.Where(x => x.DeliveryPlanId == plan.Id).MaxAsync(x => (int?)x.Sequence, token) ?? 0) + 1;
            foreach (var edit in request.Waves)
            {
                if (edit.Lines is null || edit.Lines.Count == 0 || edit.Lines.Any(x => x.Quantity <= 0 || decimal.Truncate(x.Quantity) != x.Quantity) ||
                    edit.WarehouseId.HasValue != edit.DeliveryDate.HasValue)
                    throw OrderOperationException.Validation("Mỗi đợt cần số thùng nguyên dương và đủ cả kho/ngày giao, hoặc để chờ xác định lịch.");
                var wave = new DeliveryWave { Id = Guid.NewGuid(), DeliveryPlanId = plan.Id, Sequence = next++,
                    WarehouseId = edit.WarehouseId, DeliveryDate = edit.DeliveryDate };
                db.DeliveryWaves.Add(wave);
                db.DeliveryWaveLines.AddRange(edit.Lines.Select(x => new DeliveryWaveLine { Id = Guid.NewGuid(), DeliveryWaveId = wave.Id,
                    ProductId = x.ProductId, Quantity = x.Quantity, SourceKey = x.SourceKey, SourceKind = x.SourceKind }));
            }
            await db.SaveChangesAsync(token);
            await ValidatePlanAsync(plan, order, token);
            var previouslyAccepted = plan.Status is "Approved" or "Confirmed";
            plan.IsManuallyAdjusted = true;
            plan.RequiresReconfirmation = previouslyAccepted || plan.RequiresReconfirmation;
            ResetReview(plan, request.Note?.Trim());
            plan.ImpactReason = "Admin/Operator đã điều chỉnh lịch giao còn lại.";
            await AddPlanningNotifications(plan, order, plan.RequiresReconfirmation, token);
            db.AuditLogRecords.Add(new() { Id = Guid.NewGuid(), EntityName = "DeliveryPlan", EntityId = plan.Id,
                UserAccountId = actor, Action = "ManuallyAdjusted", NewValues = System.Text.Json.JsonSerializer.Serialize(request),
                Reason = plan.ImpactReason, CreatedAt = clock.GetUtcNow() });
            await db.SaveChangesAsync(token);
        }, ct);
        return await GetAsync(orderId, actor, role, ct);
    }

    public async Task<DeliveryPlanResult> ApproveAsync(Guid orderId, int version, Guid actor, string role, CancellationToken ct)
    {
        await Accessible(orderId, actor, role, ct);
        await ReconcileAsync(ct);
        await Atomic(async token =>
        {
            var (order, plan) = await LoadPlan(orderId, token);
            DeliveryWaveRules.RequireApproval(plan, version, role);
            await ValidatePlanAsync(plan, order, token);
            plan.Status = "Approved"; plan.ApprovedByUserId = actor; plan.ApprovedAt = clock.GetUtcNow();
            plan.Version++; plan.UpdatedAt = clock.GetUtcNow();
            await db.SaveChangesAsync(token);
        }, ct);
        var result = await GetAsync(orderId, actor, role, ct);
        await notifications.PublishRetailerAsync(orderId, $"DeliveryPlanApprovedV{result.Version}",
            "Lịch giao nhiều đợt chờ xác nhận", "Admin/Operator đã duyệt lịch giao dự kiến. Mở SO để xem và xác nhận lịch.",
            result.PlanId, $"/retailer/orders/{orderId}", ct);
        return result;
    }

    public async Task<DeliveryPlanResult> ConfirmAsync(Guid orderId, int version, Guid actor, string role, CancellationToken ct)
    {
        if (role != SystemRoles.Retailer) throw OrderOperationException.Forbidden("Retailer xác nhận lịch giao của chính mình.");
        await Accessible(orderId, actor, role, ct);
        await ReconcileAsync(ct);
        await Atomic(async token =>
        {
            var (order, plan) = await LoadPlan(orderId, token);
            DeliveryWaveRules.RequireVersion(plan, version);
            if (plan.Status != "Approved") throw OrderOperationException.Conflict("Chỉ xác nhận lịch đã được Admin/Operator duyệt.");
            await ValidatePlanAsync(plan, order, token);
            plan.RequiresReconfirmation = false;
            plan.Status = "Confirmed"; plan.ConfirmedByUserId = actor; plan.ConfirmedAt = clock.GetUtcNow();
            plan.Version++; plan.UpdatedAt = clock.GetUtcNow();
            await db.SaveChangesAsync(token);
        }, ct);
        return await GetAsync(orderId, actor, role, ct);
    }

    public async Task<Guid> PrepareAsync(Guid orderId, Guid waveId, int version, Guid actor, string role,
        Func<SalesOrder, DeliveryWave, DeliveryWaveLine[], CancellationToken, Task<Guid>> capture, CancellationToken ct)
    {
        DeliveryWaveRules.RequireStaff(role);
        await Accessible(orderId, actor, role, ct);
        await ReconcileAsync(ct);
        Guid executionId = default;
        await Atomic(async token =>
        {
            var (order, plan) = await LoadPlan(orderId, token);
            var wave = await db.DeliveryWaves.SingleOrDefaultAsync(x => x.Id == waveId && x.DeliveryPlanId == plan.Id, token)
                ?? throw OrderOperationException.NotFound("Không tìm thấy đợt giao.");
            if (wave.Version != version) throw OrderOperationException.Conflict("Đợt giao đã thay đổi, hãy tải lại.");
            if (wave.ExecutionOrderId.HasValue) { executionId = wave.ExecutionOrderId.Value; return; }
            DeliveryWaveRules.RequirePreparation(plan, wave);
            var lines = await db.DeliveryWaveLines.Where(x => x.DeliveryWaveId == waveId).ToArrayAsync(token);
            if (lines.Length == 0 || lines.Any(x => x.SourceKind != "Inventory" || x.SourceKey == null))
                throw OrderOperationException.Conflict("Đợt giao chưa có đủ lô tồn kho thực tế. Chờ nhập kho và điều phối lại.");
            await ValidatePlanAsync(plan, order, token, waveId);
            executionId = await capture(order, wave, lines, token);
            // Order capture clears tracking. Re-read both entities inside this same transaction.
            wave = await db.DeliveryWaves.SingleAsync(x => x.Id == waveId, token);
            plan = await db.DeliveryPlans.SingleAsync(x => x.Id == wave.DeliveryPlanId, token);
            wave.ExecutionOrderId = executionId; wave.Status = "Prepared"; wave.Version++;
            plan.Version++; plan.UpdatedAt = clock.GetUtcNow();
            await db.SaveChangesAsync(token);
        }, ct);
        return executionId;
    }

    public async Task<DeliveryPlanResult> ApproveQuoteAsync(Guid rootId, Guid waveId, int version,
        Guid actor, string role, CancellationToken ct)
    {
        DeliveryWaveRules.RequireStaff(role); await Accessible(rootId, actor, role, ct);
        await Atomic(async token =>
        {
            var (_, plan) = await LoadPlan(rootId, token);
            var wave = await db.DeliveryWaves.SingleOrDefaultAsync(x => x.Id == waveId && x.DeliveryPlanId == plan.Id, token)
                ?? throw OrderOperationException.NotFound("Không tìm thấy đợt giao.");
            if (wave.Version != version || !wave.ExecutionOrderId.HasValue)
                throw OrderOperationException.Conflict("DO chưa sẵn sàng hoặc phiên bản đã thay đổi.");
            var execution = await db.SalesOrderRecords.SingleAsync(x => x.Id == wave.ExecutionOrderId, token);
            if (execution.Status != OrderStatuses.Quoted || execution.FinalPricePendingAllocation)
                throw OrderOperationException.Conflict("Chỉ duyệt báo giá đã phân bổ đủ lô thực tế.");
            if (execution.ReviewedAt.HasValue) return;
            var quote = await db.SalesOrderQuoteRecords.SingleAsync(x => x.SalesOrderId == execution.Id, token);
            await deliveryGuard.ValidateAsync(execution.Id, token);
            var responseWindow = quote.ExpiresAt - quote.IssuedAt;
            execution.ReviewedByUserId = actor; execution.ReviewedAt = clock.GetUtcNow();
            execution.Version++; execution.UpdatedAt = clock.GetUtcNow();
            quote.IssuedAt = clock.GetUtcNow(); quote.ExpiresAt = quote.IssuedAt.Add(responseWindow); quote.Version++; quote.UpdatedAt = clock.GetUtcNow();
            wave.Status = "Quoted"; wave.Version++;
            db.OrderStatusHistoryRecords.Add(new() { Id = Guid.NewGuid(), SalesOrderId = execution.Id,
                FromStatus = execution.Status, ToStatus = execution.Status, ChangedByUserId = actor,
                Reason = "Admin/Operator duyệt lô và giá HSD của đợt giao trước khi gửi retailer.", ChangedAt = clock.GetUtcNow() });
            await db.SaveChangesAsync(token);
        }, ct);
        var result = await GetAsync(rootId, actor, role, ct);
        var approved = result.Waves.Single(x => x.Id == waveId);
        await notifications.PublishRetailerAsync(approved.ExecutionOrderId!.Value, "QuoteIssued", "Báo giá DO chờ xác nhận",
            $"Đợt {approved.Sequence} đã được duyệt lô và giá HSD. Xác nhận báo giá và phương thức thanh toán cho DO này.",
            waveId, $"/retailer/orders/{approved.ExecutionOrderId}", ct);
        return result;
    }

    private async Task<DeliveryDemand[]> RemainingDemand(Guid rootId, CancellationToken ct)
    {
        var demand = await db.SalesOrderLineRecords.Where(x => x.SalesOrderId == rootId).ToArrayAsync(ct);
        var consumed = await (from line in db.SalesOrderLineRecords
            join child in db.SalesOrderRecords on line.SalesOrderId equals child.Id
            where child.ParentSalesOrderId == rootId && !Cancelled.Contains(child.Status)
            group line by line.ProductId into g select new { ProductId = g.Key, Quantity = g.Sum(x => x.OrderedQuantity) }).ToArrayAsync(ct);
        var productIds = demand.Select(x => x.ProductId).ToArray();
        var products = await db.ProductRecords.Where(x => productIds.Contains(x.Id)).ToDictionaryAsync(x => x.Id, x => x.ShelfLifeHours, ct);
        return demand.Select(x => new DeliveryDemand(x.ProductId,
            Math.Max(0, x.OrderedQuantity - (consumed.SingleOrDefault(c => c.ProductId == x.ProductId)?.Quantity ?? 0)),
            x.SkuSnapshot, products[x.ProductId], x.MlorMinimumLifeRatio, x.MlorMinimumLifeHours)).ToArray();
    }

    private async Task<DeliveryCommitment[]> Commitments(Guid excludePlan, CancellationToken ct) =>
        await (from line in db.DeliveryWaveLines
            join wave in db.DeliveryWaves on line.DeliveryWaveId equals wave.Id
            join plan in db.DeliveryPlans on wave.DeliveryPlanId equals plan.Id
            join order in db.SalesOrderRecords on plan.SalesOrderId equals order.Id
            let unreserved = db.SalesOrderRecords.Any(child => child.Id == wave.ExecutionOrderId &&
                (child.Status == OrderStatuses.Allocating || child.Status == OrderStatuses.OutOfStock ||
                 child.Status == OrderStatuses.AllocationFailed || child.Status == OrderStatuses.AllocationConflict))
            where order.Status != OrderStatuses.Withdrawn && line.SourceKey != null &&
                !db.SalesOrderRecords.Any(child => child.Id == wave.ExecutionOrderId && Cancelled.Contains(child.Status)) &&
                ((wave.ExecutionOrderId != null && (line.SourceKind == "Production" || unreserved)) ||
                 (plan.Id != excludePlan && plan.Status != "Queued" && wave.ExecutionOrderId == null))
            select new DeliveryCommitment(line.SourceKey!, line.ProductId, line.Quantity, wave.WarehouseId,
                true)).ToArrayAsync(ct);

    private async Task<DeliverySupply[]> SupplyAsync(SalesOrder order, ProductionDeliverySupply[] forecast, CancellationToken ct)
    {
        var context = await inventory.LoadForUpdateAsync(order.Id, ct)
            ?? throw OrderOperationException.NotFound("Không tìm thấy SO.");
        var engine = new AllocationEngine(await policy.WeightsAsync(ct));
        var result = new List<DeliverySupply>();
        using var routes = policy.CacheRoutes();
        foreach (var line in context.Lines)
        {
            var positions = context.Candidates.Where(x => x.Product.Id == line.ProductId).ToArray();
            if (positions.Length == 0) continue;
            var candidates = await policy.CandidatesAsync(order.RetailerId, positions, clock.GetUtcNow(), ct);
            // Execution deliberately rejects partial allocations. Planning inspects each eligible
            // source independently so a 48-carton batch can supply part of a 96-carton demand.
            foreach (var candidate in candidates.Where(x => x.AvailableQuantity >= 1))
            {
                var quantity = decimal.Floor(candidate.AvailableQuantity);
                var allocation = engine.Allocate(new(line.SkuSnapshot, quantity, positions[0].Product.ShelfLifeHours,
                    line.MlorMinimumLifeRatio, order.RequestedDeliveryDate, line.MlorMinimumLifeHours), [candidate]);
                foreach (var part in allocation.Allocations)
                {
                    var batch = positions.Single(x => x.Batch.Id == part.BatchId).Batch;
                    var minimumHours = Math.Max(positions[0].Product.ShelfLifeHours * line.MlorMinimumLifeRatio,
                        line.MlorMinimumLifeHours ?? 0);
                    var limit = BatchExpiration.ExclusiveEnd(batch.ExpirationDate).AddHours(-(double)minimumHours)
                        .ToOffset(TimeSpan.FromHours(7));
                    var lastWholeDay = DateOnly.FromDateTime(limit.DateTime).AddDays(-1);
                    // Dates are day-level promises: only offer a day whose end still satisfies MLOR.
                    result.Add(new($"Inventory:{part.BatchId}", line.ProductId, part.WarehouseId, part.Quantity,
                        DateOnly.FromDateTime(part.EstimatedArrivalAt.ToOffset(TimeSpan.FromHours(7)).DateTime),
                        "Inventory", lastWholeDay) { Candidate = candidate });
                }
            }
        }
        var productIds = context.Lines.Select(x => x.ProductId).ToHashSet();
        foreach (var source in forecast.Where(x => productIds.Contains(x.ProductId) && x.Quantity > 0 && x.Status == "Published" && x.ReadyAtWarehouseDate >= Today))
        {
            try
            {
                var at = new DateTimeOffset(source.ReadyAtWarehouseDate.ToDateTime(TimeOnly.MinValue), TimeSpan.FromHours(7));
                // Match inventory's same-coordinate stale-route fallback; a TTL alone must not erase accepted future supply.
                var route = await eta.EstimateAsync(new(source.DestinationWarehouseId, order.RetailerId, at, AllowStaleDistance: true), ct);
                if (!route.IsWithinServingDistance) continue;
                result.Add(new($"Production:{source.Id}", source.ProductId, source.DestinationWarehouseId, source.Quantity,
                    DateOnly.FromDateTime(route.EstimatedArrivalAt.ToOffset(TimeSpan.FromHours(7)).DateTime), "Production") { SourceVersion = source.Version });
            }
            catch (DeliveryEtaOperationException e) when (e.Code is "not_found" or "conflict") { }
            // A source outside the published transit table cannot promise a delivery date.
            // Preserve eligible sources, just as the inventory allocation policy does.
            catch (TransitTableOperationException e) when (e.Code == "not_found") { }
        }
        return result.ToArray();
    }

    private async Task ValidatePlanAsync(DeliveryPlan plan, SalesOrder order, CancellationToken ct, Guid? onlyWave = null)
    {
        var allPending = await db.DeliveryWaves.Where(x => x.DeliveryPlanId == plan.Id && x.ExecutionOrderId == null).ToArrayAsync(ct);
        var pending = allPending.Where(x => !onlyWave.HasValue || x.Id == onlyWave).ToArray();
        var ids = pending.Select(x => x.Id).ToArray();
        var lines = await db.DeliveryWaveLines.Where(x => ids.Contains(x.DeliveryWaveId)).ToArrayAsync(ct);
        var remaining = await RemainingDemand(order.Id, ct);
        if (!onlyWave.HasValue && (lines.Any(x => remaining.All(d => d.ProductId != x.ProductId)) ||
            remaining.Any(x => lines.Where(l => l.ProductId == x.ProductId).Sum(l => l.Quantity) != x.Quantity)))
            throw OrderOperationException.Conflict("Tổng từng SKU trong các đợt phải bằng số lượng SO còn chưa lập DO.");
        if (lines.Any(x => x.SourceKind == "Production") && await HasPendingReceiptSync(lines.Select(x => x.ProductId).Distinct().ToArray(), ct))
            throw OrderOperationException.Conflict("Đang đồng bộ hàng nhập với nhà máy; tải lại sau khi đồng bộ để không tính trùng nguồn hàng.");
        var forecast = lines.Any(x => x.SourceKind == "Production") ? await factory.ProductionSupplyAsync(Today, ct) : [];
        var sources = await SupplyAsync(order, forecast, ct);
        var commitments = (await Commitments(plan.Id, ct)).Concat(await LegacyTentativeClaims(ct)).ToList();
        if (onlyWave.HasValue)
        {
            var others = allPending.Where(x => x.Id != onlyWave).Select(x => x.Id).ToArray();
            var claims = await db.DeliveryWaveLines.Where(x => others.Contains(x.DeliveryWaveId) && x.SourceKey != null).ToArrayAsync(ct);
            commitments.AddRange(claims.Select(x => new DeliveryCommitment(x.SourceKey!, x.ProductId, x.Quantity, IsMaterialized: true)));
        }
        var available = DeliveryWavePlanner.AvailableSupply(sources, commitments);
        if (plan.Status == "Queued") throw OrderOperationException.Conflict("SO đang chờ giờ chốt phân bổ.");
        foreach (var wave in pending)
        {
            foreach (var line in lines.Where(x => x.DeliveryWaveId == wave.Id))
            {
                if (line.SourceKey is null)
                {
                    if (wave.WarehouseId.HasValue || wave.DeliveryDate.HasValue || line.SourceKind != "Unscheduled")
                        throw OrderOperationException.Conflict("Hàng chưa có nguồn phải để chờ xác định lịch.");
                    continue;
                }
                var source = available.SingleOrDefault(x => x.Key == line.SourceKey && x.ProductId == line.ProductId);
                if (source is null || source.WarehouseId != wave.WarehouseId || source.Kind != line.SourceKind ||
                    !wave.DeliveryDate.HasValue || wave.DeliveryDate < source.AvailableDate || wave.DeliveryDate < Today ||
                    source.UsableThroughDate.HasValue && wave.DeliveryDate > source.UsableThroughDate ||
                    lines.Where(x => x.SourceKey == source.Key).Sum(x => x.Quantity) > source.Quantity)
                    throw OrderOperationException.Conflict("Nguồn hàng, số lượng hoặc ngày giao không còn đủ điều kiện. Đề xuất lại kế hoạch.");
                line.SourceVersion = source.SourceVersion;
            }
        }
    }

    private async Task<SalesOrder> Accessible(Guid id, Guid actor, string role, CancellationToken ct)
    {
        var view = await orders.FindAsync(id, false, ct) ?? throw OrderOperationException.NotFound("Không tìm thấy đơn.");
        if (!await orders.CanViewAsync(view, actor, role, ct)) throw OrderOperationException.Forbidden("Không được truy cập đơn này.");
        return view.Order;
    }

    private async Task<(SalesOrder Order, DeliveryPlan Plan)> LoadPlan(Guid id, CancellationToken ct)
    {
        var order = await db.SalesOrderRecords.SingleOrDefaultAsync(x => x.Id == id, ct)
            ?? throw OrderOperationException.NotFound("Không tìm thấy SO.");
        if (!order.IsDemandOrder || order.Status is OrderStatuses.Withdrawn or OrderStatuses.Completed)
            throw OrderOperationException.Conflict("SO không còn cho phép điều phối.");
        var plan = await db.DeliveryPlans.SingleOrDefaultAsync(x => x.SalesOrderId == id, ct)
            ?? throw OrderOperationException.Conflict("SO chưa có kế hoạch giao.");
        return (order, plan);
    }

    private void ResetReview(DeliveryPlan plan, string? note)
    {
        plan.Status = "AwaitingApproval"; plan.Version++; plan.Note = note;
        plan.ApprovedAt = plan.ConfirmedAt = null; plan.ApprovedByUserId = plan.ConfirmedByUserId = null;
        plan.UpdatedAt = clock.GetUtcNow();
    }

    private async Task Atomic(Func<CancellationToken, Task> operation, CancellationToken ct)
    {
        await db.Database.CreateExecutionStrategy().ExecuteAsync(async () =>
        {
            db.ChangeTracker.Clear();
            await using var transaction = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable, ct);
            await db.Database.ExecuteSqlRawAsync("SELECT pg_advisory_xact_lock(867530912)", ct);
            try { await operation(ct); await transaction.CommitAsync(ct); }
            catch (DbUpdateConcurrencyException) { throw OrderOperationException.Conflict("Dữ liệu đã thay đổi. Tải lại để thử lại."); }
        });
        db.ChangeTracker.Clear();
    }
}
