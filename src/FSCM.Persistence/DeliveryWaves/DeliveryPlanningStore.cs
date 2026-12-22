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
            await InitializePolicy(plan, order, token);
            db.DeliveryPlans.Add(plan);
            db.Add(new DeliveryBillingAgreement { SalesOrderId = orderId });
            // Demand is not a second sale. Financial amounts belong exclusively to its DOs.
            order.SubtotalAmount = order.DiscountAmount = order.FinalAmount = 0;
            order.PaymentMethod = null; order.FinalPricePendingAllocation = true;
            await db.SaveChangesAsync(token);
        }, ct);
    }

    public async Task<DeliveryPlanResult> GetAsync(Guid orderId, Guid actor, string role, CancellationToken ct)
    {
        var order = await Accessible(orderId, actor, role, ct);
        var billing = await BillingForAccessibleAsync(order, actor, role, ct);
        if (!order.IsDemandOrder)
            return new(order.Id, false, order.ParentSalesOrderId, null, "Execution", 0, null, 0, 0, 0, []) { Billing = billing };
        var plan = await db.DeliveryPlans.AsNoTracking().SingleOrDefaultAsync(x => x.SalesOrderId == orderId, ct);
        var total = await db.SalesOrderLineRecords.Where(x => x.SalesOrderId == orderId).SumAsync(x => x.OrderedQuantity, ct);
        if (plan is null) return new(orderId, true, null, null, "AwaitingPlanning", 0, null, total, 0, total, []);
        var preparation = await DeliveryPreparationSettings.ReadAsync(configurations, ct);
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
        var cancelledRows = await db.Set<DeliveryDemandCancellation>().AsNoTracking().Where(c => c.DeliveryPlanId == plan.Id).ToArrayAsync(ct);
        var cancelledQuantity = cancelledRows.Sum(c => c.Quantity);
        var customerDraftHidden = role == SystemRoles.Retailer && plan.Status is "Queued" or "AwaitingApproval";
        var proposed = customerDraftHidden ? [] : ProposedCancellations(plan);
        var demandRows = await db.SalesOrderLineRecords.AsNoTracking().Where(l => l.SalesOrderId == orderId).ToArrayAsync(ct);
        var outstanding = await RemainingDemand(orderId, ct, includeProposed: false);
        var demandView = demandRows.Select(l => {
            var cancelled = cancelledRows.Where(c => c.ProductId == l.ProductId).Sum(c => c.Quantity);
            var remaining = outstanding.Single(d => d.ProductId == l.ProductId).Quantity;
            var pendingCancel = proposed.Where(c => c.ProductId == l.ProductId).Sum(c => c.Quantity);
            return new DeliveryDemandLineResult(l.ProductId, l.SkuSnapshot, l.ProductNameSnapshot, l.OrderedQuantity,
                l.OrderedQuantity - cancelled - remaining, cancelled, pendingCancel, remaining - pendingCancel);
        }).ToArray();
        var received = await db.ShipmentRecords.Where(x => executionIds.Contains(x.SalesOrderId) && x.ReplacementCaseId == null && x.RetryOfShipmentId == null)
            .SumAsync(x => (decimal?)x.ReceivedQuantity, ct) ?? 0;
        if (billing != null)
            received = billing.Invoices.Sum(i => i.Lines.Sum(l => l.Quantity));
        received = Math.Min(total, received);
        var physical = await (from batch in db.BatchRecords.AsNoTracking()
            join balance in db.InventoryBalanceRecords on batch.Id equals balance.BatchId
            join warehouse in db.WarehouseRecords on batch.WarehouseId equals warehouse.Id
            where warehouseIds.Contains(warehouse.Id) && warehouse.IsActive
            select new { batch.Id, batch.ProductId, batch.WarehouseId, batch.ExpirationDate,
                Available = balance.AvailableQuantity - (db.RecallHeldBatches.Any(x => x.Id == batch.Id) ? balance.PhysicalQuantity :
                    db.InventoryLockRecords.Where(x => x.BatchId == batch.Id && x.Status == "Active").Sum(x => (decimal?)x.LockedQuantity) ?? 0m) }).ToArrayAsync(ct);
        var held = await DeliveryInventoryHolds.ReadAsync(db, null, ct, clock.GetUtcNow());
        bool HasPhysicalStock(DeliveryWave wave) => lines.Where(x => x.DeliveryWaveId == wave.Id).GroupBy(x => x.Data.SourceKey).All(g =>
            physical.Any(p => $"Inventory:{p.Id}" == g.Key && p.WarehouseId == wave.WarehouseId && p.ExpirationDate >= Today &&
                p.Available >= held.Where(h => h.BatchId == p.Id).Sum(h => h.Quantity)));
        var visible = role == SystemRoles.Retailer && (plan.Status == "Queued" || plan.Status == "AwaitingApproval" && (plan.ConfirmedAt is null || plan.RequiresReconfirmation))
            ? waves.Where(x => x.ExecutionOrderId.HasValue) : role == SystemRoles.Retailer ? waves.Where(x => x.Status != "Cancelled") : waves;
        return new(orderId, true, null, plan.Id, order.Status == OrderStatuses.Withdrawn ? "Withdrawn" : order.Status == OrderStatuses.Completed ? "Completed" : plan.Status, plan.Version,
            role == SystemRoles.Retailer ? null : plan.Note, total, received, Math.Max(0, total - received - cancelledQuantity),
            visible.Select(w =>
            {
                var execution = executions.SingleOrDefault(x => x.Id == w.ExecutionOrderId);
                var reviewed = execution is not null && (role != SystemRoles.Retailer || DeliveryWaveRules.IsQuoteVisible(execution));
                var block = PreparationBlock(plan, w, execution, lines.Where(x => x.DeliveryWaveId == w.Id).Select(x => x.Data).ToArray(),
                    HasPhysicalStock(w), preparation);
                return new DeliveryWaveResult(w.Id, w.Sequence, w.WarehouseId,
                    w.WarehouseId.HasValue ? warehouses.GetValueOrDefault(w.WarehouseId.Value) : null,
                    w.DeliveryDate, w.Status, reviewed ? w.ExecutionOrderId : null, reviewed ? execution?.OrderCode : null,
                    execution is null ? null : reviewed ? execution.Status : "AwaitingStaffReview",
                    reviewed && !execution!.FinalPricePendingAllocation ?
                        billing?.Invoices.SingleOrDefault(i => i.ExecutionOrderId == execution.Id)?.Amount ?? execution.FinalAmount : null,
                    execution is null ? null : payments.GetValueOrDefault(execution.Id)?.Status, w.Version,
                    lines.Where(x => x.DeliveryWaveId == w.Id).Select(x => x.Data).ToArray())
                { Booking = new(w.BookingStatus, w.BookingReference, w.SlotStart, w.SlotEnd), CancellationReason = role == SystemRoles.Retailer ? null : w.CancellationReason,
                    CanPrepare = block is null && order.Status is not (OrderStatuses.Withdrawn or OrderStatuses.Completed),
                    PreparationOpensAt = preparation.OpensAt(w.DeliveryDate, w.SlotStart),
                    PreparationBlockReason = role == SystemRoles.Retailer ? null : block,
                    PreparationError = role == SystemRoles.Retailer ? null : w.PreparationError,
                    NextPreparationAttemptAt = role == SystemRoles.Retailer ? null : w.NextPreparationAttemptAt };

            }).ToArray())
        { Billing = billing, CutoffAt = plan.CutoffAt, PlannedAt = plan.PlannedAt, ImpactReason = plan.ImpactReason,
            RequiresReconfirmation = plan.RequiresReconfirmation,
            CustomerConfirmationValid = plan.ConfirmedAt.HasValue && !plan.RequiresReconfirmation,
            CustomerConfirmedAt = plan.ConfirmedAt,
            Terms = customerDraftHidden ? AcceptedTerms(plan) : TermsFor(plan), AcceptedLatestArrivalDate = AcceptedTerms(plan).LatestArrivalDate,
            HoldStatus = plan.HoldStatus, HoldExpiresAt = plan.HoldExpiresAt, ShortageState = plan.ShortageState,
            ShortageDisposition = customerDraftHidden ? "Backorder" : plan.ShortageDisposition, ShortageReason = customerDraftHidden ? null : plan.ShortageReason,
            CancelledQuantity = cancelledQuantity, ProposedCancelledQuantity = proposed.Sum(c => c.Quantity),
            DemandLines = demandView, TermsAcknowledgement = await AcknowledgementToken(plan, ct),
            Issues = customerDraftHidden || plan.Status == "Completed" || order.Status is OrderStatuses.Completed or OrderStatuses.Withdrawn ? [] : await OperationIssues(plan, ct),
            Warehouses = role is SystemRoles.Admin or SystemRoles.Operator
                ? await db.WarehouseRecords.AsNoTracking().Where(w => w.IsActive).OrderBy(w => w.Code)
                    .Select(w => new DeliveryWarehouseOption(w.Id, w.Code, w.Name)).ToArrayAsync(ct) : [],
            CanWithdraw = billing?.PurchaseOrderCode == null && order.Status != OrderStatuses.Withdrawn && order.Status != OrderStatuses.Completed &&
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
            if (!HoldCurrent(plan, clock.GetUtcNow())) throw OrderOperationException.Conflict("Cần giữ lại nguồn trước khi đề xuất tiếp.");
            await EnsureCustomerSnapshot(plan, token);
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

    public Task<DeliveryPlanResult> UpdateAsync(Guid orderId, UpdateDeliveryPlan request,
        Guid actor, string role, CancellationToken ct) => SaveDraftAsync(orderId, request, actor, role, ct);

    public async Task<DeliveryPlanResult> ApproveAsync(Guid orderId, int version, Guid actor, string role, CancellationToken ct, string? warningOverrideReason = null)
    {
        await Accessible(orderId, actor, role, ct);
        await ReconcileAsync(ct);
        await Atomic(async token =>
        {
            var (order, plan) = await LoadPlan(orderId, token);
            DeliveryWaveRules.RequireApproval(plan, version, role);
            await ValidatePlanAsync(plan, order, token);
            await ValidateApprovalOperations(plan, warningOverrideReason, token);
            await BillingSnapshots.OfferAsync(db, plan, new DeliveryQuotePricing(db, factory), clock.GetUtcNow(), token);
            plan.Status = plan.ConfirmedAt.HasValue && !plan.RequiresReconfirmation ? "Confirmed" : "Approved";
            plan.ApprovedByUserId = actor; plan.ApprovedAt = clock.GetUtcNow();
            if (plan.Status == "Confirmed") plan.HoldExpiresAt = null;
            else StartHold(plan, plan.HoldStatus == "Active", restart: true);
            plan.Version++; plan.UpdatedAt = clock.GetUtcNow();
            AddOperationAudit(plan, actor, "StaffApproved", new { plan.Version, plan.Status, plan.MinimumDeliveryOverrideReason });
            await db.SaveChangesAsync(token);
        }, ct);
        var result = await GetAsync(orderId, actor, role, ct);
        if (result.Status == "Approved") await notifications.PublishRetailerAsync(orderId, $"DeliveryPlanApprovedV{result.Version}",
            "Lịch giao nhiều đợt chờ xác nhận", "Mở SO để xem lịch giao, giá trần từng nguồn và xác nhận điều kiện giao hàng.",
            result.PlanId, $"/retailer/orders/{orderId}", ct);
        return result;
    }

    public async Task<DeliveryPlanResult> ConfirmAsync(Guid orderId, int version, Guid actor, string role, CancellationToken ct, string? termsAcknowledgement = null)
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
            await ValidateApprovalOperations(plan, plan.MinimumDeliveryOverrideReason, token);
            var acknowledgement = await AcknowledgementToken(plan, token);
            if (acknowledgement is not null && acknowledgement != termsAcknowledgement)
                throw OrderOperationException.Conflict("Vui lòng xem và xác nhận điều kiện giao mới trước khi tiếp tục.");
            await BillingSnapshots.AcceptAsync(db, order, actor, clock.GetUtcNow(), token);
            plan.ConfirmedCustomerKey = await CustomerKey(plan, token);
            plan.AcceptedTermsJson = System.Text.Json.JsonSerializer.Serialize(TermsFor(plan));
            plan.RequiresReconfirmation = false; plan.HoldExpiresAt = null;
            plan.Status = "Confirmed"; plan.ConfirmedByUserId = actor; plan.ConfirmedAt = clock.GetUtcNow();
            plan.Version++; plan.UpdatedAt = clock.GetUtcNow();
            await ApplyProposedCancellations(plan, order, actor, token);
            AddOperationAudit(plan, actor, "CustomerConfirmed", new { plan.Version, plan.Status, Terms = TermsFor(plan) });
            await db.SaveChangesAsync(token);
        }, ct);
        return await GetAsync(orderId, actor, role, ct);
    }

    public async Task<Guid> PrepareAsync(Guid orderId, Guid waveId, int version, Guid actor, string role,
        Func<SalesOrder, DeliveryWave, DeliveryWaveLine[], CancellationToken, Task<Guid>> capture, CancellationToken ct, bool automatic = false)
    {
        DeliveryWaveRules.RequireStaff(role);
        await Accessible(orderId, actor, role, ct);
        // Automatic batches already reconciled the queue once. Each wave is still
        // checked against current holds, order version and physical stock under lock.
        if (!automatic) await ReconcileAsync(ct);
        Guid executionId = default;
        await Atomic(async token =>
        {
            var (order, plan) = await LoadPlan(orderId, token);
            var wave = await db.DeliveryWaves.SingleOrDefaultAsync(x => x.Id == waveId && x.DeliveryPlanId == plan.Id, token)
                ?? throw OrderOperationException.NotFound("Không tìm thấy đợt giao.");
            if (wave.Version != version) throw OrderOperationException.Conflict("Đợt giao đã thay đổi, hãy tải lại.");
            if (wave.Status == "Cancelled") throw OrderOperationException.Conflict("Đợt giao đã hủy.");
            DeliveryWaveRules.RequirePreparation(plan, wave);
            var preparation = await DeliveryPreparationSettings.ReadAsync(configurations, token);
            if (preparation.OpensAt(wave.DeliveryDate, wave.SlotStart) > clock.GetUtcNow() || wave.DeliveryDate < Today)
                throw OrderOperationException.Conflict("Chưa tới thời điểm chuẩn bị DO hoặc ngày giao đã qua.");
            if (automatic && (!preparation.Enabled || wave.NextPreparationAttemptAt > clock.GetUtcNow()))
                throw OrderOperationException.Conflict("Tự động chuẩn bị đang tắt hoặc chưa tới thời điểm thử lại.");
            ValidatePreparationOperations(plan, wave, existingExecution: wave.ExecutionOrderId.HasValue);
            if (wave.ExecutionOrderId.HasValue) {
                executionId = wave.ExecutionOrderId.Value;
                wave.PreparationAttemptedAt = clock.GetUtcNow();
                wave.NextPreparationAttemptAt = clock.GetUtcNow().AddMinutes(preparation.RetryMinutes);
                await db.SaveChangesAsync(token); return;
            }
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
            wave.PreparationAttemptedAt = clock.GetUtcNow();
            wave.NextPreparationAttemptAt = clock.GetUtcNow().AddMinutes(preparation.RetryMinutes);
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

    private async Task<DeliveryDemand[]> RemainingDemand(Guid rootId, CancellationToken ct, bool includeProposed = true)
    {
        var demand = await db.SalesOrderLineRecords.Where(x => x.SalesOrderId == rootId).ToArrayAsync(ct);
        // Until a DO is closed it owns its full quantity, including any active retries.
        // Once settled only the accepted, undamaged POD quantity consumes demand.
        var consumed = await (from line in db.SalesOrderLineRecords
            join child in db.SalesOrderRecords on line.SalesOrderId equals child.Id
            where child.ParentSalesOrderId == rootId && !Cancelled.Contains(child.Status)
            let settled = db.Set<DeliveryInvoice>().Any(i => i.ExecutionOrderId == child.Id) ||
                child.Status == OrderStatuses.DeliveryRejected &&
                db.Set<DeliveryBillingAgreement>().Any(a => a.SalesOrderId == rootId)
            select new { line.ProductId, Quantity = settled ?
                db.Set<DeliveryInvoiceLine>().Where(i => i.SalesOrderLineId == line.Id).Sum(i => (decimal?)i.Quantity) ?? 0m
                : line.OrderedQuantity - ((from pick in db.PickingItemRecords
                    join allocation in db.AllocationRecords on pick.AllocationId equals allocation.Id
                    join shipment in db.ShipmentRecords on pick.PickingListId equals shipment.PickingListId
                    where shipment.SalesOrderId == child.Id && shipment.BackorderPart > 0 &&
                        shipment.Status == "ClosedUndelivered" && shipment.RetryOfShipmentId == null &&
                        pick.Status == PickingItemStatuses.Cancelled && allocation.SalesOrderLineId == line.Id &&
                        allocation.BillingPricePartsJson != null
                    select (decimal?)pick.RequestedQuantity).Sum() ?? 0m) }).ToArrayAsync(ct);
        var deliveryPlan = await db.DeliveryPlans.AsNoTracking().SingleOrDefaultAsync(p => p.SalesOrderId == rootId, ct);
        var cancelled = deliveryPlan is null ? [] : await db.Set<DeliveryDemandCancellation>()
            .Where(c => c.DeliveryPlanId == deliveryPlan.Id).Select(c => new DeliveryCancellationInput(c.ProductId, c.Quantity)).ToArrayAsync(ct);
        var trackedPlan = db.ChangeTracker.Entries<DeliveryPlan>().FirstOrDefault(e => e.Entity.SalesOrderId == rootId)?.Entity ?? deliveryPlan;
        var proposed = includeProposed && trackedPlan is not null ? ProposedCancellations(trackedPlan) : [];
        var productIds = demand.Select(x => x.ProductId).ToArray();
        var products = await db.ProductRecords.Where(x => productIds.Contains(x.Id)).ToDictionaryAsync(x => x.Id, x => x.ShelfLifeHours, ct);
        return demand.Select(x =>
        {
            var balance = new DeliveryDemandBalance(x.OrderedQuantity,
                consumed.Where(c => c.ProductId == x.ProductId).Sum(c => c.Quantity),
                cancelled.Where(c => c.ProductId == x.ProductId).Sum(c => c.Quantity),
                proposed.Where(c => c.ProductId == x.ProductId).Sum(c => c.Quantity));
            return new DeliveryDemand(x.ProductId, balance.Remaining, x.SkuSnapshot, products[x.ProductId],
                x.MlorMinimumLifeRatio, x.MlorMinimumLifeHours) { Balance = balance };
        }).ToArray();
    }

    private async Task<DeliveryCommitment[]> Commitments(Guid excludePlan, CancellationToken ct) =>
        await (from line in db.DeliveryWaveLines
            join wave in db.DeliveryWaves on line.DeliveryWaveId equals wave.Id
            join plan in db.DeliveryPlans on wave.DeliveryPlanId equals plan.Id
            join order in db.SalesOrderRecords on plan.SalesOrderId equals order.Id
            let unreserved = db.SalesOrderRecords.Any(child => child.Id == wave.ExecutionOrderId &&
                (child.Status == OrderStatuses.Allocating || child.Status == OrderStatuses.OutOfStock ||
                 child.Status == OrderStatuses.AllocationFailed || child.Status == OrderStatuses.AllocationConflict))
            where order.Status != OrderStatuses.Withdrawn && wave.Status != "Cancelled" && line.SourceKey != null &&
                !db.SalesOrderRecords.Any(child => child.Id == wave.ExecutionOrderId && Cancelled.Contains(child.Status)) &&
                ((wave.ExecutionOrderId != null && (line.SourceKind == "Production" || unreserved)) ||
                 (plan.Id != excludePlan && plan.Status != "Queued" && (plan.HoldStatus == "Active" || plan.HoldStatus == "None") && (!plan.HoldExpiresAt.HasValue || plan.HoldExpiresAt > clock.GetUtcNow()) && wave.ExecutionOrderId == null))
            select new DeliveryCommitment(line.SourceKey!, line.ProductId, line.Quantity, wave.WarehouseId,
                true)).ToArrayAsync(ct);

    private async Task<DeliverySupply[]> SupplyAsync(SalesOrder order, ProductionDeliverySupply[] forecast, CancellationToken ct, DeliveryPlan? deliveryPlan = null)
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
        return result.Where(x => deliveryPlan is null || !deliveryPlan.LatestArrivalDate.HasValue || x.AvailableDate <= deliveryPlan.LatestArrivalDate).ToArray();
    }

    private async Task ValidatePlanAsync(DeliveryPlan plan, SalesOrder order, CancellationToken ct, Guid? onlyWave = null)
    {
        var allPending = await db.DeliveryWaves.Where(x => x.DeliveryPlanId == plan.Id && x.ExecutionOrderId == null && x.Status != "Cancelled").ToArrayAsync(ct);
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
        var sources = await SupplyAsync(order, forecast, ct, plan);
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
                    plan.LatestArrivalDate.HasValue && wave.DeliveryDate > plan.LatestArrivalDate ||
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
        DeliveryWaveRules.RequireCoordination(plan);
        return (order, plan);
    }

    private void ResetReview(DeliveryPlan plan, string? note)
    {
        plan.Status = "AwaitingApproval"; plan.Version++; plan.Note = note;
        plan.ApprovedAt = null; plan.ApprovedByUserId = null;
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
            catch (DbUpdateException e) when (e.InnerException is Npgsql.PostgresException { SqlState: "23505", ConstraintName: "IX_DELIVERY_WAVE_BookingKey" })
            { throw OrderOperationException.Conflict("Mã booking đã được dùng cho một đợt giao khác tại điểm nhận này."); }
            catch (DbUpdateConcurrencyException) { throw OrderOperationException.Conflict("Dữ liệu đã thay đổi. Tải lại để thử lại."); }
        });
        db.ChangeTracker.Clear();
    }
}
