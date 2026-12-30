using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using FSCM.Application.Features.AllocationRuns;
using FSCM.Application.Features.DeliveryWaves;
using FSCM.Application.Features.Inventory;
using FSCM.Application.Features.Picking;
using FSCM.Application.Features.Payments;
using FSCM.Application.Features.Notifications;
using FSCM.Application.Features.Loyalty;
using FSCM.Domain.Authorization;
using FSCM.Domain.Entities;

namespace FSCM.Application.Features.Orders;

public sealed class OrderService(
    IOrderStore store,
    IOrderPricingService pricingService,
    IInventoryLifecycleService inventoryLifecycleService,
    IPickingPlanService pickingPlanService,
    OrderReleaseService releaseService,
    TimeProvider timeProvider,
    IRealTimeAllocationService? realTimeAllocationService = null,
    PaymentPlanService? paymentPlanService = null,
    OrderNotificationService? notifications = null,
    AllocationPolicyService? allocationPolicy = null,
    IDeliveryPlanCapture? deliveryPlanCapture = null)
{
    private const string OrderStepKey = "order.order_step_cartons";
    private static readonly TimeZoneInfo VietnamTimeZone = TimeZoneInfo.FindSystemTimeZoneById("Asia/Ho_Chi_Minh");
    private static readonly JsonSerializerOptions TraceJsonOptions = new(JsonSerializerDefaults.Web);

    public async Task<OrderDetailResult> CreateAsync(
        CreateAssistedOrderData data,
        Guid salesUserId,
        CancellationToken cancellationToken,
        string actorRole = SystemRoles.Sales)
    {
        var normalized = Normalize(data);
        var requestHash = ComputeRequestHash(normalized, salesUserId);
        var existing = await store.FindByClientOrderKeyAsync(normalized.ClientOrderKey, cancellationToken);
        if (existing is not null)
        {
            if (existing.CreatedByUserId != salesUserId || existing.RequestHash != requestHash)
            {
                throw OrderOperationException.Conflict("Client order key was already used for a different request.");
            }

            await ResumeAllocationAsync(existing, salesUserId, cancellationToken);
            return await GetAsync(existing.Id, salesUserId, actorRole, cancellationToken);
        }

        var retailerContext = await (actorRole == SystemRoles.Admin
            ? store.FindAnyRetailerContextAsync(normalized.RetailerId, cancellationToken)
            : actorRole == SystemRoles.Retailer
                ? store.FindLinkedRetailerContextAsync(salesUserId, normalized.RetailerId, cancellationToken)
                : store.FindRetailerContextAsync(salesUserId, normalized.RetailerId, cancellationToken))
            ?? throw OrderOperationException.Forbidden(
                "Sales can only create orders for an active retailer in the assigned territory.");
        if (retailerContext.Retailer.Status != "Active")
        {
            throw OrderOperationException.Conflict("Retailer is not active.");
        }

        ValidatePayment(normalized.PaymentMethod, retailerContext.Retailer.CreditTermDays);
        var now = timeProvider.GetUtcNow();
        var today = GetVietnamDate(now);
        if (normalized.RequestedDeliveryDate < today)
        {
            throw OrderOperationException.Validation("Requested delivery date cannot be in the past.");
        }
        if (deliveryPlanCapture is null || normalized.Execution is not null)
            await EnsureServiceRadiusAsync(normalized.RetailerId, normalized.Lines, cancellationToken);

        var orderCode = normalized.Execution?.DocumentCode ?? await store.NextOrderCodeAsync(cancellationToken);
        var retailerRequest = deliveryPlanCapture is null && actorRole == SystemRoles.Retailer;
        if (retailerRequest) orderCode = OrderRequestCodes.Create(orderCode);
        var plan = await BuildCaptureAsync(
            normalized, retailerContext, salesUserId, orderCode, requestHash, now, cancellationToken,
            actorRole == SystemRoles.Sales ? salesUserId : retailerContext.ResponsibleSalesUserId);
        try
        {
            await store.ExecuteInTransactionAsync(async transactionCancellationToken =>
            {
                Persist(plan);
                await store.SaveChangesAsync(transactionCancellationToken);
            }, cancellationToken);
        }
        catch (OrderOperationException exception) when (exception.Code == "conflict")
        {
            store.ClearTracking();
            var concurrent = await store.FindByClientOrderKeyAsync(normalized.ClientOrderKey, cancellationToken);
            if (concurrent is null || concurrent.CreatedByUserId != salesUserId || concurrent.RequestHash != requestHash)
                throw;
            await ResumeAllocationAsync(concurrent, salesUserId, cancellationToken);
            return await GetAsync(concurrent.Id, salesUserId, actorRole, cancellationToken);
        }

        store.ClearTracking();
        if (plan.Order.IsDemandOrder && deliveryPlanCapture is not null)
            await deliveryPlanCapture.CaptureAsync(plan.Order.Id, cancellationToken);
        else if (!retailerRequest && normalized.Execution?.DeferAllocation != true && realTimeAllocationService is not null)
            await realTimeAllocationService.AllocateAsync(plan.Order.Id, salesUserId, cancellationToken);
        return await GetAsync(plan.Order.Id, salesUserId, actorRole, cancellationToken);
    }

    /// <summary>
    /// F30: accepts an offline-drafted order a Sales rep submits once back online. Resubmission with
    /// the same client key is idempotent (no duplicate order). Permission, MLOR and base price are
    /// re-checked; a gap between the offline estimate and the server total is flagged for Sales to
    /// confirm. The server-accept time is stamped as the cutoff; momentary stock is not reserved or
    /// used to reject the order.
    /// </summary>
    public async Task<OrderDetailResult> SubmitOfflineAsync(
        SubmitOfflineOrderData data,
        Guid salesUserId,
        CancellationToken cancellationToken,
        string actorRole = SystemRoles.Sales)
    {
        if (data.OfflineEstimatedAmount < 0)
            throw OrderOperationException.Validation("Offline estimated amount cannot be negative.");
        var assisted = new CreateAssistedOrderData(
            data.ClientOrderKey, data.RetailerId, data.PaymentMethod, data.RequestedDeliveryDate,
            data.DeliveryAddress, data.Note, data.Lines);
        var normalized = Normalize(assisted);
        var requestHash = ComputeOfflineRequestHash(normalized, data, salesUserId);
        var existing = await store.FindByClientOrderKeyAsync(normalized.ClientOrderKey, cancellationToken);
        if (existing is not null)
        {
            var legacyOfflineHash = ComputeRequestHash(normalized, salesUserId);
            if (existing.CreatedByUserId != salesUserId ||
                existing.RequestHash != requestHash &&
                !(existing.Source == OrderSources.Offline && existing.RequestHash == legacyOfflineHash))
                throw OrderOperationException.Conflict("Client order key was already used for a different request.");
            await ResumeAllocationAsync(existing, salesUserId, cancellationToken);
            return await GetAsync(existing.Id, salesUserId, actorRole, cancellationToken);
        }

        var retailerContext = await (actorRole == SystemRoles.Admin
            ? store.FindAnyRetailerContextAsync(normalized.RetailerId, cancellationToken)
            : actorRole == SystemRoles.Retailer
                ? store.FindLinkedRetailerContextAsync(salesUserId, normalized.RetailerId, cancellationToken)
                : store.FindRetailerContextAsync(salesUserId, normalized.RetailerId, cancellationToken))
            ?? throw OrderOperationException.Forbidden(
                "Sales can only create orders for an active retailer in the assigned territory.");
        if (retailerContext.Retailer.Status != "Active")
            throw OrderOperationException.Conflict("Retailer is not active.");

        ValidatePayment(normalized.PaymentMethod, retailerContext.Retailer.CreditTermDays);
        var now = timeProvider.GetUtcNow();
        var today = GetVietnamDate(now);
        if (normalized.RequestedDeliveryDate < today)
            throw OrderOperationException.Validation("Requested delivery date cannot be in the past.");
        if (deliveryPlanCapture is null)
            await EnsureServiceRadiusAsync(normalized.RetailerId, normalized.Lines, cancellationToken);

        var orderCode = await store.NextOrderCodeAsync(cancellationToken);
        var plan = await BuildCaptureAsync(
            normalized, retailerContext, salesUserId, orderCode, requestHash, now, cancellationToken,
            actorRole == SystemRoles.Sales ? salesUserId : retailerContext.ResponsibleSalesUserId,
            OrderSources.Offline, data.OfflineEstimatedAmount);
        var expectedConditions = data.ExpectedConditions ?? [];
        if (expectedConditions.Any(item => item.ProductId == Guid.Empty ||
            item.ExpectedBaseUnitPrice < 0 || item.ExpectedMlorVersion < 1 ||
            item.ExpectedMlorRatio is <= 0 or >= 1) ||
            expectedConditions.GroupBy(item => item.ProductId).Any(group => group.Count() != 1))
        {
            throw OrderOperationException.Validation("Expected offline price and MLOR conditions are invalid.");
        }
        var expectedByProduct = expectedConditions.ToDictionary(item => item.ProductId);
        if (expectedByProduct.Count != plan.Lines.Count)
            throw OrderOperationException.Validation(
                "Expected conditions must contain exactly one entry for every submitted product.");
        var differences = plan.Lines.Select(line =>
        {
            if (!expectedByProduct.TryGetValue(line.ProductId, out var expected)) return null;
            var currentBaseUnitPrice = line.OrderedQuantity == 0 ? 0 :
                decimal.Round(line.NetAmount / line.OrderedQuantity, 2, MidpointRounding.AwayFromZero);
            return expected.ExpectedBaseUnitPrice == currentBaseUnitPrice &&
                   expected.ExpectedMlorVersion == line.MlorSourceVersion &&
                   expected.ExpectedMlorRatio == line.MlorMinimumLifeRatio
                ? null
                : new OfflineConditionDifference(line.ProductId, line.SkuSnapshot,
                    expected.ExpectedBaseUnitPrice, currentBaseUnitPrice,
                    expected.ExpectedMlorVersion, line.MlorSourceVersion,
                    expected.ExpectedMlorRatio, line.MlorMinimumLifeRatio);
        }).Where(item => item is not null).Cast<OfflineConditionDifference>().ToArray();
        var totalChanged = data.OfflineEstimatedAmount != plan.Order.FinalAmount;
        if ((totalChanged || differences.Length != 0) && !data.ConfirmConditionChanges)
        {
            throw OrderOperationException.Conflict(
                "Base-price or MLOR conditions changed. Sales must explicitly confirm before the draft is accepted.",
                new OfflineConditionConflictResult(data.ClientOrderKey, data.SnapshotVersion,
                    data.OfflineEstimatedAmount, plan.Order.FinalAmount, differences));
        }
        try
        {
            await store.ExecuteInTransactionAsync(async transactionCancellationToken =>
            {
                Persist(plan);
                await store.SaveChangesAsync(transactionCancellationToken);
            }, cancellationToken);
        }
        catch (OrderOperationException exception) when (exception.Code == "conflict")
        {
            store.ClearTracking();
            var concurrent = await store.FindByClientOrderKeyAsync(normalized.ClientOrderKey, cancellationToken);
            if (concurrent is null || concurrent.CreatedByUserId != salesUserId || concurrent.RequestHash != requestHash)
                throw;
            await ResumeAllocationAsync(concurrent, salesUserId, cancellationToken);
            return await GetAsync(concurrent.Id, salesUserId, actorRole, cancellationToken);
        }

        store.ClearTracking();
        if (plan.Order.IsDemandOrder && deliveryPlanCapture is not null)
            await deliveryPlanCapture.CaptureAsync(plan.Order.Id, cancellationToken);
        else if (realTimeAllocationService is not null)
            await realTimeAllocationService.AllocateAsync(plan.Order.Id, salesUserId, cancellationToken);
        return await GetAsync(plan.Order.Id, salesUserId, actorRole, cancellationToken);
    }

    public async Task<OrderDetailResult> ReviseShortageAsync(Guid id, int expectedVersion,
        CreateAssistedOrderData data, Guid actor, string role, CancellationToken ct)
    {
        var normalized = Normalize(data);
        var hash = ComputeRequestHash(normalized, actor);
        await store.ExecuteInTransactionAsync(async token =>
        {
            await store.LockOrderAsync(id, token);
            var view = await store.FindAsync(id, true, token)
                ?? throw OrderOperationException.NotFound("Không tìm thấy đơn hàng.");
            if (role is not (SystemRoles.Sales or SystemRoles.Retailer) ||
                view.Order.CreatedByUserId != actor ||
                !await store.CanViewAsync(view, actor, role, token))
                throw OrderOperationException.Forbidden("Chỉ người đặt được điều chỉnh đơn thiếu hàng của mình.");
            var previous = await store.FindShortageRevisionAsync(id, normalized.ClientOrderKey, token);
            if (previous is not null)
            {
                using var saved = JsonDocument.Parse(previous.NewValues!);
                if (saved.RootElement.GetProperty("requestHash").GetString() != hash ||
                    saved.RootElement.GetProperty("expectedVersion").GetInt32() != expectedVersion)
                    throw OrderOperationException.Conflict("Mã lần gửi đã được dùng với nội dung khác.");
                return;
            }
            EnsureOrderVersion(view.Order, expectedVersion);
            if (view.Order.Status != OrderStatuses.OutOfStock || view.Payment is not null || view.Shipments.Count != 0 ||
                view.Lines.Any(x => x.Allocations.Count != 0) || normalized.RetailerId != view.Order.RetailerId)
                throw OrderOperationException.Conflict("Chỉ được điều chỉnh đơn thiếu hàng chưa có giữ tồn, báo giá hoặc thanh toán.");
            var context = role == SystemRoles.Retailer
                ? await store.FindLinkedRetailerContextAsync(actor, normalized.RetailerId, token)
                : await store.FindRetailerContextAsync(actor, normalized.RetailerId, token);
            if (context is null || context.Retailer.Status != "Active")
                throw OrderOperationException.Forbidden("Điểm bán không còn thuộc phạm vi được đặt hàng.");
            ValidatePayment(view.Order.PaymentMethod, context.Retailer.CreditTermDays);
            var now = timeProvider.GetUtcNow();
            if (view.Order.RequestedDeliveryDate < GetVietnamDate(now))
                throw OrderOperationException.Validation("Ngày giao dự kiến không được trong quá khứ.");
            await EnsureServiceRadiusAsync(normalized.RetailerId, normalized.Lines, token);
            var revision = normalized with { PaymentMethod = view.Order.PaymentMethod,
                RequestedDeliveryDate = view.Order.RequestedDeliveryDate,
                DeliveryAddress = view.Order.DeliveryAddress, Note = view.Order.Note };
            var plan = await BuildCaptureAsync(revision, context, actor, view.Order.OrderCode, hash, now, token, view.Order.ResponsibleSalesUserIdAtOrder);
            var before = JsonSerializer.Serialize(view.Lines.Select(x => new {
                x.Line.ProductId, x.Line.SkuSnapshot, x.Line.OrderedQuantity, x.Line.NetAmount
            }), TraceJsonOptions);
            await store.ReplaceUnallocatedLinesAsync(id, token);
            foreach (var line in plan.Lines) { line.SalesOrderId = id; store.AddLine(line); }
            foreach (var promotion in plan.Promotions) store.AddPromotion(promotion);
            view.Order.SubtotalAmount = plan.Order.SubtotalAmount;
            view.Order.DiscountAmount = plan.Order.DiscountAmount;
            view.Order.FinalAmount = plan.Order.FinalAmount;
            view.Order.SalesGroupId = context.SalesGroupId;
            view.Order.DeliveryAddress = plan.Order.DeliveryAddress;
            view.Order.RequestedDeliveryDate = revision.RequestedDeliveryDate;
            view.Order.PaymentMethod = plan.Order.PaymentMethod;
            view.Order.CreditTermDays = plan.Order.CreditTermDays;
            view.Order.Note = plan.Order.Note;
            view.Order.FinalPricePendingAllocation = true;
            view.Order.RejectionReason = null;
            // Keep the original capture key/hash and loyalty eligibility snapshot intact.
            ApplyTransition(view.Order, OrderStatuses.Allocating, actor, null, now);
            store.AddHistory(NewHistory(id, OrderStatuses.OutOfStock, OrderStatuses.Allocating,
                actor, "Người đặt điều chỉnh giỏ hàng sau khi thiếu hàng.", now));
            store.AddAuditLog(new AuditLog { Id = Guid.NewGuid(), UserAccountId = actor,
                EntityName = nameof(SalesOrder), EntityId = id, Action = "OrderShortageRevised",
                Reason = "shortage:" + normalized.ClientOrderKey.ToString("N"), OldValues = before,
                NewValues = JsonSerializer.Serialize(new { RequestHash = hash, normalized.Lines, expectedVersion }, TraceJsonOptions),
                CreatedAt = now });
            await store.SaveChangesAsync(token);
        }, ct);
        store.ClearTracking();
        var updated = await store.FindAsync(id, false, ct)
            ?? throw OrderOperationException.NotFound("Không tìm thấy đơn hàng.");
        await ResumeAllocationAsync(updated.Order, actor, ct);
        return await GetAsync(id, actor, role, ct);
    }

    private async Task ResumeAllocationAsync(SalesOrder order, Guid actor, CancellationToken ct)
    {
        if (order.IsDemandOrder)
        {
            if (deliveryPlanCapture is not null) await deliveryPlanCapture.CaptureAsync(order.Id, ct);
            return;
        }
        if (!OrderRequestCodes.IsPending(order.OrderCode) && realTimeAllocationService is not null && order.Status is
            (OrderStatuses.Allocating or OrderStatuses.AllocationFailed or OrderStatuses.AllocationConflict))
        {
            store.ClearTracking();
            await realTimeAllocationService.AllocateAsync(order.Id, actor, ct);
        }
    }

    public async Task<OrderDetailResult> RetryAllocationAsync(Guid orderId, int version, Guid actor, string role, CancellationToken ct)
    {
        var view = await GetViewableAsync(orderId, actor, role, ct);
        if (view.Order.ParentSalesOrderId.HasValue && view.Order.Status == OrderStatuses.OutOfStock)
        {
            EnsureOrderVersion(view.Order, version);
            await store.ExecuteInTransactionAsync(async token =>
            {
                await store.LockOrderAsync(orderId, token);
                var current = await store.FindAsync(orderId, true, token)
                    ?? throw OrderOperationException.NotFound("Không tìm thấy DO.");
                EnsureOrderVersion(current.Order, version);
                if (current.Order.Status != OrderStatuses.OutOfStock)
                    throw OrderOperationException.Conflict("DO đã thay đổi. Tải lại trước khi thử phân bổ.");
                var now = timeProvider.GetUtcNow();
                ApplyTransition(current.Order, OrderStatuses.Allocating, actor, null, now);
                store.AddHistory(NewHistory(orderId, OrderStatuses.OutOfStock, OrderStatuses.Allocating,
                    actor, "Thử chuẩn bị DO sau khi nguồn hàng được bổ sung.", now));
                await store.SaveChangesAsync(token);
            }, ct);
            store.ClearTracking();
            var current = await store.FindAsync(orderId, false, ct)
                ?? throw OrderOperationException.NotFound("Không tìm thấy DO.");
            await ResumeAllocationAsync(current.Order, actor, ct);
            return await GetAsync(orderId, actor, role, ct);
        }
        if (view.Order.Status is not (OrderStatuses.Allocating or OrderStatuses.AllocationFailed or OrderStatuses.AllocationConflict))
            return MaskForRole(ToDetail(view), role);
        EnsureOrderVersion(view.Order, version);
        if (OrderRequestCodes.IsPending(view.Order.OrderCode))
        {
            if (view.Order.Status == OrderStatuses.Allocating) return MaskForRole(ToDetail(view), role);
            await store.ExecuteInTransactionAsync(async token =>
            {
                await store.LockOrderAsync(orderId, token);
                var tracked = await store.FindAsync(orderId, true, token)
                    ?? throw OrderOperationException.NotFound("Không tìm thấy PO.");
                EnsureOrderVersion(tracked.Order, version);
                var fromStatus = tracked.Order.Status;
                var now = timeProvider.GetUtcNow();
                ApplyTransition(tracked.Order, OrderStatuses.Allocating, actor, null, now);
                store.AddHistory(NewHistory(orderId, fromStatus, OrderStatuses.Allocating, actor, "Đưa PO về đợt phân bổ kế tiếp.", now));
                await store.SaveChangesAsync(token);
            }, ct);
            store.ClearTracking();
            return await GetAsync(orderId, actor, role, ct);
        }
        if (realTimeAllocationService is null) throw OrderOperationException.Conflict("Allocation service is unavailable.");
        await ResumeAllocationAsync(view.Order, actor, ct);
        return await GetAsync(orderId, actor, role, ct);
    }

    public async Task<PagedOrderResult> ListAsync(
        Guid actorUserId,
        string actorRole,
        OrderListQuery query,
        CancellationToken cancellationToken)
    {
        if (!string.IsNullOrWhiteSpace(query.Status) && !OrderStatusSet.Contains(query.Status) &&
            !DeliveryWaves.DeliveryFulfillmentStatuses.IsKnown(query.Status) &&
            query.Status is not (OrderListGroups.Active or OrderListGroups.History))
        {
            throw OrderOperationException.Validation("Order status filter is invalid.");
        }
        if (query.Page < 1 || query.PageSize is < 1 or > 100)
            throw OrderOperationException.Validation("Page must be at least 1 and pageSize must be between 1 and 100.");
        if (query.Search?.Length > 200)
            throw OrderOperationException.Validation("Search cannot exceed 200 characters.");
        if (query.Sort is not ("asc" or "desc"))
            throw OrderOperationException.Validation("Order sort must be asc or desc.");

        var result = await store.ListAsync(actorUserId, actorRole, query, cancellationToken);
        return new(result.Items.Select(ToSummary).ToArray(), query.Page, query.PageSize, result.TotalCount);
    }

    public async Task<OrderDetailResult> GetAsync(
        Guid orderId,
        Guid actorUserId,
        string actorRole,
        CancellationToken cancellationToken)
    {
        var view = await store.FindAsync(orderId, false, cancellationToken)
            ?? throw OrderOperationException.NotFound("Order was not found.");
        if (!await store.CanViewAsync(view, actorUserId, actorRole, cancellationToken))
        {
            throw OrderOperationException.Forbidden("User cannot access this order.");
        }

        return MaskForRole(ToDetail(view), actorRole);
    }

    public async Task<OrderDetailResult> GetByCodeAsync(
        string orderCode,
        Guid actorUserId,
        string actorRole,
        CancellationToken cancellationToken)
    {
        var normalizedCode = orderCode.Trim().ToUpperInvariant();
        if (normalizedCode.Length is < 3 or > 50)
            throw OrderOperationException.Validation("Order code is invalid.");
        var view = await store.FindByCodeAsync(normalizedCode, false, cancellationToken)
            ?? throw OrderOperationException.NotFound("Order was not found.");
        if (!await store.CanViewAsync(view, actorUserId, actorRole, cancellationToken))
            throw OrderOperationException.Forbidden("User cannot access this order.");
        return MaskForRole(ToDetail(view), actorRole);
    }

    public async Task<OrderTimelineResult> GetTimelineAsync(
        Guid orderId,
        Guid actorUserId,
        string actorRole,
        CancellationToken cancellationToken)
    {
        var view = await GetViewableAsync(orderId, actorUserId, actorRole, cancellationToken);
        return new(view.Order.Id, view.Order.OrderCode, view.Order.Status, AllocationState(view),
            view.AllocationContext?.RunId, view.AllocationContext?.OrderResult,
            ToHistory(view.History), ToShipments(view.Shipments));
    }

    public async Task EnsurePricingScopeAsync(
        Guid? retailerId,
        Guid actorUserId,
        string actorRole,
        CancellationToken cancellationToken)
    {
        if (actorRole is SystemRoles.Admin or SystemRoles.Operator) return;
        if (actorRole == SystemRoles.Retailer && !retailerId.HasValue)
            throw OrderOperationException.Forbidden("Retailer pricing requires the linked store.");
        if (!retailerId.HasValue) return;
        if (await (actorRole == SystemRoles.Retailer
            ? store.FindLinkedRetailerContextAsync(actorUserId, retailerId.Value, cancellationToken)
            : store.FindRetailerContextAsync(actorUserId, retailerId.Value, cancellationToken)) is null)
            throw OrderOperationException.Forbidden(
                "Sales can only request retailer pricing inside the assigned territory.");
    }

    // Review 2: there is no Admin/Operator approval or rejection of a sales order. After validation
    // the order goes straight to Allocating and real-time allocation runs; the only pre-commit exit
    // for the retailer/sales side is Withdraw (see CancelAsync), including a Sales-owned OutOfStock
    // order that could not reserve its full quantity; after Quoted it is quote
    // rejection (QuotesController). The former ApproveAsync/RejectAsync/TransitionAsync were removed.

    public async Task<OrderDetailResult> CancelAsync(
        Guid orderId,
        int expectedVersion,
        Guid actorUserId,
        string actorRole,
        string? reason,
        CancellationToken cancellationToken)
    {

        reason = CleanOptional(reason, 1_000);
        await store.ExecuteInTransactionAsync(async transactionCancellationToken =>
        {
            var view = await store.FindAsync(orderId, true, transactionCancellationToken)
                ?? throw OrderOperationException.NotFound("Order was not found.");
            if (!await store.CanViewAsync(view, actorUserId, actorRole, transactionCancellationToken))
                throw OrderOperationException.Forbidden("User cannot access this order.");
            // Withdraw is idempotent and only valid before allocation commits a reservation.
            if (view.Order.Status == OrderStatuses.Withdrawn) return;
            if (view.Order.IsDemandOrder && await store.DemandHasExecutionAsync(orderId, transactionCancellationToken))
                throw OrderOperationException.Conflict("SO đã có PO hoặc DO. Hãy điều chỉnh phần chưa giao và yêu cầu retailer xác nhận.");
            var salesShortage = actorRole == SystemRoles.Sales &&
                view.Order.CreatedByUserId == actorUserId && view.Order.Status == OrderStatuses.OutOfStock;
            if (actorRole == SystemRoles.Sales &&
                (view.Order.CreatedByUserId != actorUserId ||
                 view.Order.Status != OrderStatuses.Allocating && !salesShortage))
            {
                throw OrderOperationException.Forbidden("Sales can only withdraw their own allocating or out-of-stock order.");
            }

            var abandonedDelivery = view.Order.ParentSalesOrderId.HasValue &&
                actorRole is SystemRoles.Admin or SystemRoles.Operator &&
                view.Order.Status is OrderStatuses.OutOfStock or OrderStatuses.AllocationFailed or OrderStatuses.AllocationConflict &&
                view.Order.ReviewedAt is null && view.Payment is null && view.Shipments.Count == 0;
            if (view.Order.Status is not (OrderStatuses.Allocating or OrderStatuses.AwaitingAllocationApproval) && !salesShortage && !abandonedDelivery)
            {
                throw OrderOperationException.Conflict(
                    "Only an order that has not been quoted can be withdrawn; reject the quote instead.");
            }

            EnsureOrderVersion(view.Order, expectedVersion);
            await pickingPlanService.CancelForOrderAsync(
                view.Order.Id, timeProvider.GetUtcNow(), transactionCancellationToken);
            // Release any stock held for the order under either model (legacy per-order hold and the
            // run-based reservation), inside this transaction so a withdrawn order never leaves
            // stock held with no screen to explain it.
            await ReleaseInventoryAsync(view, actorUserId, transactionCancellationToken);
            await releaseService.ReleaseAsync(
                view.Order.Id, actorUserId, view.Order.OrderCode, transactionCancellationToken);
            if (paymentPlanService is not null)
            {
                await paymentPlanService.CancelUnpaidAsync(view.Order.Id,
                    reason ?? "Order was cancelled before PO conversion.",
                    timeProvider.GetUtcNow(), transactionCancellationToken);
            }
            var fromStatus = view.Order.Status;
            var now = timeProvider.GetUtcNow();
            ApplyTransition(view.Order, OrderStatuses.Withdrawn, actorUserId, reason, now);
            store.AddHistory(NewHistory(view.Order.Id, fromStatus, OrderStatuses.Withdrawn,
                actorUserId, reason, now));
            await store.SaveChangesAsync(transactionCancellationToken);
        }, cancellationToken);

        store.ClearTracking();
        var result = await GetAsync(orderId, actorUserId, actorRole, cancellationToken);
        if (notifications is not null)
        {
            await notifications.PublishRetailerAsync(orderId, "OrderCancelled",
                "Đơn hàng đã bị hủy",
                $"Đơn {result.OrderCode} đã được hủy trước khi phát hành PO; lượng hàng giữ trước đã được trả về tồn khả dụng.",
                orderId, $"/retailer/orders/{orderId}", cancellationToken);
        }
        return result;
    }

    private async Task ReleaseInventoryAsync(
        OrderView view,
        Guid actorUserId,
        CancellationToken cancellationToken)
    {
        foreach (var allocation in view.Lines.SelectMany(item => item.Allocations)
                     .OrderBy(item => item.AllocationSequence))
        {
            await inventoryLifecycleService.ReleaseAsync(
                allocation.Id,
                actorUserId,
                view.InventoryVersions[allocation.BatchId],
                cancellationToken);
        }
    }

    private static OrderPriceSnapshot OriginalPrice(OrderLineView view, decimal quantity)
    {
        var line = view.Line;
        var promotion = view.OrdinaryPromotion;
        if (quantity <= 0 || quantity > line.OrderedQuantity)
            throw OrderOperationException.Conflict("Số lượng DO vượt số lượng trên PO.");
        var gross = decimal.Round(line.UnitPrice * quantity, 0, MidpointRounding.AwayFromZero);
        var net = decimal.Round(line.NetAmount / line.OrderedQuantity * quantity, 0, MidpointRounding.AwayFromZero);
        return new(line.UnitPrice, gross, line.DiscountPercent, gross - net, net, line.ProductPriceId,
            line.ProductPriceEffectiveFrom, line.ProductPriceEffectiveTo, promotion?.PromotionId,
            line.DiscountSourceType, line.DiscountSourceCode, promotion?.PromotionNameSnapshot,
            promotion?.MinimumQuantitySnapshot, promotion?.EffectiveFromSnapshot, promotion?.EffectiveToSnapshot);
    }

    private async Task<CapturePlan> BuildCaptureAsync(
        CreateAssistedOrderData data,
        OrderRetailerContext retailerContext,
        Guid salesUserId,
        string orderCode,
        string requestHash,
        DateTimeOffset now,
        CancellationToken cancellationToken,
        Guid? creditedSalesUserId,
        string source = OrderSources.Assisted,
        decimal? offlineEstimatedAmount = null)
    {
        var orderStep = await GetPositiveConfigurationAsync(OrderStepKey, 1, allowZero: false, cancellationToken);
        var deliveryAddress = data.DeliveryAddress ?? CleanOptional(retailerContext.Retailer.Address, 1_000)
            ?? throw OrderOperationException.Validation(
                "Delivery address is required when the retailer has no registered address.");
        var order = new SalesOrder
        {
            Id = Guid.NewGuid(),
            IsDemandOrder = deliveryPlanCapture is not null && data.Execution is null,
            ParentSalesOrderId = data.Execution?.ParentSalesOrderId,
            DeliveryWaveId = data.Execution?.WaveId,
            FulfillmentWarehouseId = data.Execution?.WarehouseId,
            OrderCode = orderCode,
            RetailerId = retailerContext.Retailer.Id,
            RetailerCodeSnapshot = retailerContext.Retailer.Code,
            RetailerNameSnapshot = retailerContext.Retailer.Name,
            SalesGroupId = retailerContext.SalesGroupId,
            CreatedByUserId = salesUserId,
            ResponsibleSalesUserIdAtOrder = data.Execution?.ResponsibleSalesUserId ?? creditedSalesUserId,
            ResponsibleSalesGroupIdAtOrder = (data.Execution?.ResponsibleSalesUserId ?? creditedSalesUserId).HasValue ? retailerContext.SalesGroupId : null,
            ClientOrderKey = data.ClientOrderKey,
            RequestHash = requestHash,
            Source = source,
            Status = OrderStatuses.Allocating,
            PaymentMethod = data.PaymentMethod,
            CreditTermDays = data.PaymentMethod == OrderPaymentMethods.Credit
                ? retailerContext.Retailer.CreditTermDays
                : 0,
            DeliveryAddress = deliveryAddress,
            RequestedDeliveryDate = data.RequestedDeliveryDate,
            Note = data.Note,
            FinalPricePendingAllocation = true,
            ServerReceivedAt = now,
            AcceptedAt = now,
            CreatedAt = now,
            UpdatedAt = now
        };
        var lines = new List<SalesOrderLine>();
        var promotions = new List<OrderPromotion>();
        var lineNumber = 0;
        var requestedLines = data.Lines.Select(item => (item.ProductId, item.Quantity)).ToArray();
        // An accepted delivery quotation keeps the original trade promotion and MLOR even
        // if the DO is smaller than the promotion threshold or the campaign has since expired.
        var original = data.Execution is null ? null :
            (await store.AcceptedBillingLinesAsync(data.Execution.ParentSalesOrderId, cancellationToken))
                ?.ToDictionary(x => x.Line.ProductId);
        var prices = original is null
            ? await pricingService.CalculateAsync(requestedLines, data.RetailerId, now, cancellationToken)
            : requestedLines.ToDictionary(x => x.ProductId, x => OriginalPrice(
                original.TryGetValue(x.ProductId, out var view) ? view :
                    throw OrderOperationException.Conflict("SKU chưa được chấp nhận trên PO."), x.Quantity));

        foreach (var requestedLine in data.Lines.OrderBy(item => item.ProductId))
        {
            lineNumber++;
            if (data.Execution is null && requestedLine.Quantity % orderStep != 0)
            {
                throw OrderOperationException.Validation(
                    $"Order quantity must be a multiple of the configured order step ({orderStep}).");
            }

            var product = await store.FindPublishedProductAsync(requestedLine.ProductId, cancellationToken)
                ?? throw OrderOperationException.NotFound("Published product was not found.");
            var accepted = original?[product.Id].Line;
            var mlor = accepted is not null
                ? new OrderMlorSnapshot(accepted.MlorSourceScope, accepted.MlorSourceRuleId,
                    accepted.MlorSourceVersion, accepted.MlorProductCategoryId, accepted.MlorMinimumLifeRatio,
                    accepted.MlorMinimumLifeHours, accepted.MlorResolvedAt)
                : await store.ResolveMlorAsync(data.RetailerId, product.Id, now, cancellationToken)
                    ?? throw OrderOperationException.Conflict(
                        $"No effective MLOR configuration exists for SKU '{product.Sku}'.");
            var price = prices[product.Id];

            var line = new SalesOrderLine
            {
                Id = Guid.NewGuid(),
                SalesOrderId = order.Id,
                ProductId = product.Id,
                LineNumber = lineNumber,
                SkuSnapshot = product.Sku,
                ProductNameSnapshot = product.Name,
                OrderedQuantity = requestedLine.Quantity,
                UnitPrice = price.UnitPrice,
                ProductPriceId = price.ProductPriceId,
                ProductPriceEffectiveFrom = price.ProductPriceEffectiveFrom,
                ProductPriceEffectiveTo = price.ProductPriceEffectiveTo,
                PricedAt = accepted?.PricedAt ?? now,
                GrossAmount = price.GrossAmount,
                DiscountPercent = price.DiscountPercent,
                DiscountAmount = price.DiscountAmount,
                NetAmount = price.NetAmount,
                DiscountSourceType = price.DiscountSourceType,
                DiscountSourceCode = price.DiscountSourceCode,
                FinalPricePendingAllocation = true,
                MlorSourceScope = mlor.SourceScope,
                MlorSourceRuleId = mlor.SourceRuleId,
                MlorSourceVersion = mlor.SourceVersion,
                MlorProductCategoryId = mlor.ProductCategoryId,
                MlorMinimumLifeRatio = mlor.MinimumLifeRatio,
                MlorMinimumLifeHours = mlor.MinimumLifeHours,
                MlorResolvedAt = mlor.ResolvedAt,
                CreatedAt = now
            };
            if (price.PromotionId.HasValue)
            {
                promotions.Add(new OrderPromotion
                {
                    Id = Guid.NewGuid(),
                    SalesOrderLineId = line.Id,
                    PromotionId = price.PromotionId.Value,
                    PromotionCodeSnapshot = price.DiscountSourceCode!,
                    PromotionNameSnapshot = price.PromotionName!,
                    PromotionTypeSnapshot = price.DiscountSourceType!,
                    MinimumQuantitySnapshot = price.PromotionMinimumQuantity!.Value,
                    EffectiveFromSnapshot = price.PromotionEffectiveFrom!.Value,
                    EffectiveToSnapshot = price.PromotionEffectiveTo!.Value,
                    DiscountPercent = price.DiscountPercent,
                    DiscountAmount = price.DiscountAmount,
                    IsServerFinal = false,
                    AppliedAt = now
                });
            }
            lines.Add(line);
        }

        order.SubtotalAmount = lines.Sum(item => item.GrossAmount);
        order.DiscountAmount = lines.Sum(item => item.DiscountAmount);
        order.FinalAmount = lines.Sum(item => item.NetAmount);
        if (source == OrderSources.Offline)
        {
            // F30: keep the offline quote and flag any gap vs the server-repriced indicative total,
            // so Sales confirms the condition change. The indicative amount is pre-allocation; the
            // final HSD-adjusted price is still computed later at allocation, so this is only a hint.
            order.OfflineEstimatedAmount = offlineEstimatedAmount;
            order.HasOfflineDifference =
                offlineEstimatedAmount.HasValue && offlineEstimatedAmount.Value != order.FinalAmount;
        }
        var history = NewHistory(order.Id, null, OrderStatuses.Allocating,
            salesUserId, source == OrderSources.Offline ? "Sales gửi đơn nháp offline" : "Sales tạo đơn hỗ trợ", now);
        var loyaltyEligibility = OrderLoyaltyEligibility.Capture(order.RetailerId, order.ServerReceivedAt,
            await store.ListEligibleLoyaltyProgramsAsync(order.RetailerId, order.ServerReceivedAt, cancellationToken));
        var audit = new AuditLog
        {
            Id = Guid.NewGuid(),
            UserAccountId = salesUserId,
            EntityName = nameof(SalesOrder),
            EntityId = order.Id,
            Action = "OrderCaptured",
            NewValues = JsonSerializer.Serialize(new
            {
                order.OrderCode,
                order.RetailerId,
                LoyaltyEligibility = loyaltyEligibility,
                order.PaymentMethod,
                order.RequestedDeliveryDate,
                order.SubtotalAmount,
                order.DiscountAmount,
                IndicativeAmount = order.FinalAmount,
                order.FinalPricePendingAllocation,
                Lines = lines.Select(item => new
                {
                    item.ProductId,
                    item.ProductPriceId,
                    item.PricedAt,
                    item.MlorSourceScope,
                    item.MlorSourceRuleId,
                    item.MlorSourceVersion,
                    item.MlorMinimumLifeRatio
                })
            }, TraceJsonOptions),
            Reason = "Sales tạo đơn trước phân bổ; chưa chọn lô hoặc thay đổi tồn kho.",
            CreatedAt = now
        };
        return new(order, lines, promotions, history, audit);
    }

    private void Persist(CapturePlan plan)
    {
        store.AddOrder(plan.Order);
        foreach (var line in plan.Lines) store.AddLine(line);
        foreach (var promotion in plan.Promotions) store.AddPromotion(promotion);
        store.AddHistory(plan.History);
        store.AddAuditLog(plan.Audit);
    }

    private async Task<OrderView> GetViewableAsync(
        Guid orderId,
        Guid actorUserId,
        string actorRole,
        CancellationToken cancellationToken)
    {
        var order = await store.FindAsync(orderId, false, cancellationToken)
            ?? throw OrderOperationException.NotFound("Order was not found.");
        if (!await store.CanViewAsync(order, actorUserId, actorRole, cancellationToken))
        {
            throw OrderOperationException.Forbidden("User cannot access this order.");
        }

        return order;
    }

    private async Task EnsureServiceRadiusAsync(Guid retailerId, IReadOnlyCollection<CreateOrderLineData> lines,
        CancellationToken cancellationToken)
    {
        if (allocationPolicy is not null)
        {
            // Submission and allocation consult the same published radius and cached routes.
            var engine = new FSCM.Domain.Allocation.AllocationEngine(await allocationPolicy.WeightsAsync(cancellationToken));
            foreach (var line in lines)
            {
                var product = await store.FindPublishedProductAsync(line.ProductId, cancellationToken)
                    ?? throw OrderOperationException.NotFound("Published product was not found.");
                var positions = (await store.ListCandidatesAsync(line.ProductId, cancellationToken))
                    .Select(p => new RealTimeInventoryCandidate(p.Batch, p.Balance, p.Warehouse, product,
                        p.WarehouseLatitude, p.WarehouseLongitude, p.ActiveLockedQuantity)).ToArray();
                var routes = await allocationPolicy.CandidatesAsync(retailerId, positions, timeProvider.GetUtcNow(), cancellationToken);
                if (!routes.Any(c => c.EstimatedArrivalAt.HasValue && !engine.IsOutsideServiceRadius(c)))
                    throw OrderOperationException.Conflict($"Không có tuyến giao còn hiệu lực trong bán kính phục vụ cho {product.Sku}.");
            }
            return;
        }
        var retailer = await store.FindRetailerLocationAsync(retailerId, cancellationToken)
            ?? throw OrderOperationException.Conflict("Retailer location must be geocoded before order submission.");
        var radius = await GetPositiveConfigurationAsync("allocation.service_radius_meters", 20_000, false, cancellationToken);
        var candidates = new List<OrderInventoryCandidate>();
        foreach (var productId in lines.Select(item => item.ProductId).Distinct())
            candidates.AddRange(await store.ListCandidatesAsync(productId, cancellationToken));
        if (!candidates.Any(item => item.WarehouseLatitude.HasValue && item.WarehouseLongitude.HasValue &&
            HaversineMeters(retailer.Latitude, retailer.Longitude, item.WarehouseLatitude.Value, item.WarehouseLongitude.Value) <= radius))
            throw OrderOperationException.Conflict("Delivery address is outside every active warehouse service radius.");
    }

    private static decimal HaversineMeters(decimal latitude1, decimal longitude1, decimal latitude2, decimal longitude2)
    {
        const double radius = 6_371_000;
        static double Radians(decimal value) => (double)value * Math.PI / 180d;
        var lat1 = Radians(latitude1); var lat2 = Radians(latitude2);
        var dLat = lat2 - lat1; var dLon = Radians(longitude2 - longitude1);
        var a = Math.Sin(dLat / 2) * Math.Sin(dLat / 2) + Math.Cos(lat1) * Math.Cos(lat2) * Math.Sin(dLon / 2) * Math.Sin(dLon / 2);
        return (decimal)(radius * 2 * Math.Atan2(Math.Sqrt(a), Math.Sqrt(1 - a)));
    }

    private async Task<int> GetPositiveConfigurationAsync(
        string key,
        int fallback,
        bool allowZero,
        CancellationToken cancellationToken)
    {
        var raw = await store.FindConfigurationAsync(key, cancellationToken);
        if (raw is null) return fallback;
        if (!int.TryParse(raw, NumberStyles.Integer, CultureInfo.InvariantCulture, out var value) ||
            (allowZero ? value < 0 : value <= 0))
        {
            throw OrderOperationException.Conflict($"Configuration '{key}' is invalid.");
        }

        return value;
    }

    private static CreateAssistedOrderData Normalize(CreateAssistedOrderData data)
    {
        if (data.ClientOrderKey == Guid.Empty || data.RetailerId == Guid.Empty)
            throw OrderOperationException.Validation("Client order key and retailer are required.");
        var paymentMethod = string.IsNullOrWhiteSpace(data.PaymentMethod)
            ? null
            : NormalizePaymentMethod(data.PaymentMethod)
                ?? throw OrderOperationException.Validation(
                    "Payment method must be Prepaid (bank transfer) or Credit; COD is not supported.");
        if (data.Lines is null || data.Lines.Count is < 1 or > 100)
            throw OrderOperationException.Validation("Order must contain between 1 and 100 lines.");
        if (data.Lines.Any(item => item.ProductId == Guid.Empty || item.Quantity <= 0))
            throw OrderOperationException.Validation("Every order line requires a product and positive carton quantity.");
        var lines = data.Lines.GroupBy(item => item.ProductId)
            .Select(group => new CreateOrderLineData(group.Key, checked(group.Sum(item => item.Quantity))))
            .ToArray();
        var address = CleanOptional(data.DeliveryAddress, 1_000);
        var note = CleanOptional(data.Note, 2_000);
        return data with
        {
            PaymentMethod = paymentMethod,
            DeliveryAddress = address,
            Note = note,
            Lines = lines
        };
    }

    private static string? NormalizePaymentMethod(string? value)
    {
        var candidate = value?.Trim();
        if (string.Equals(candidate, OrderPaymentMethods.Prepaid, StringComparison.OrdinalIgnoreCase))
            return OrderPaymentMethods.Prepaid;
        if (string.Equals(candidate, OrderPaymentMethods.Credit, StringComparison.OrdinalIgnoreCase))
            return OrderPaymentMethods.Credit;
        return null;
    }

    private static void ValidatePayment(string? paymentMethod, int retailerCreditTermDays)
    {
        if (paymentMethod == OrderPaymentMethods.Credit && retailerCreditTermDays <= 0)
        {
            throw OrderOperationException.Conflict("Retailer is not eligible for an approved credit term.");
        }
    }

    private static void EnsureOrderVersion(SalesOrder order, int expectedVersion)
    {
        if (order.Version != expectedVersion)
            throw OrderOperationException.Conflict(
                $"Order version is {order.Version}; refresh and retry with the current version.");
    }

    private static void ApplyTransition(
        SalesOrder order,
        string targetStatus,
        Guid actorUserId,
        string? reason,
        DateTimeOffset now)
    {
        // Only the Withdraw transition flows through here now; it records the reason on the order.
        order.Status = targetStatus;
        order.RejectionReason = targetStatus == OrderStatuses.Withdrawn ? reason : order.RejectionReason;
        order.Version++;
        order.UpdatedAt = now;
    }

    private static OrderStatusHistory NewHistory(
        Guid orderId,
        string? fromStatus,
        string toStatus,
        Guid actorUserId,
        string? reason,
        DateTimeOffset now) => new()
        {
            Id = Guid.NewGuid(),
            SalesOrderId = orderId,
            ChangedByUserId = actorUserId,
            FromStatus = fromStatus,
            ToStatus = toStatus,
            Reason = reason,
            ChangedAt = now
        };

    private static OrderSummaryResult ToSummary(OrderView view) => new(
        view.Order.Id,
        view.Order.OrderCode,
        view.Order.RetailerId,
        view.Order.RetailerCodeSnapshot,
        view.Order.RetailerNameSnapshot,
        view.Order.SalesGroupId,
        view.Order.CreatedByUserId,
        view.Order.Status,
        view.Order.PaymentMethod,
        view.DeliveryAmount ?? view.Order.FinalAmount,
        view.DeliveryAmount.HasValue ? false : FinalPricePendingAllocation(view),
        AllocationState(view),
        view.AllocationContext?.RunId,
        view.AllocationContext?.OrderResult,
        view.AllocationContext?.WarehouseProgress.Count(item => item.ShipmentId.HasValue) ?? view.Shipments.Count,
        (int)view.Lines.Sum(item => item.Line.OrderedQuantity),
        view.Lines.Count,
        view.Order.Source,
        view.Order.Version,
        view.Order.CreatedAt)
    { IsDemandOrder = view.Order.IsDemandOrder, ParentSalesOrderId = view.Order.ParentSalesOrderId,
        FulfillmentStatus = view.FulfillmentStatus, PaymentStatus = view.PaymentStatus };

    /// <summary>
    /// Review 2: MLOR, allocation scores, distances and review internals are staff-only. A Retailer
    /// sees the quoted batches, quantities and locked prices, never how a batch was ranked or the
    /// freshness threshold configured for them.
    /// </summary>
    private static OrderDetailResult MaskForRole(OrderDetailResult detail, string actorRole)
    {
        if (actorRole != SystemRoles.Retailer) return detail;
        if (detail.AwaitingStaffReview)
            throw OrderOperationException.Forbidden("Đợt giao đang chờ Admin/Operator duyệt báo giá.");
        var maskedMlor = new OrderMlorSnapshotResult(string.Empty, null, 0, null, 0m, null, default);
        return detail with
        {
            AllocationRunId = null,
            AllocationAudit = null,
            Lines = detail.Lines.Select(line => line with
            {
                Mlor = maskedMlor,
                Allocations = detail.Status == OrderStatuses.AwaitingAllocationApproval ? [] : line.Allocations.Select(allocation => allocation with
                {
                    DistanceMeters = 0,
                    ShelfLifeScore = 0,
                    DistanceScore = 0,
                    CoverageScore = 0,
                    WeightedScore = 0
                }).ToArray()
            }).ToArray()
        };
    }

    private static OrderDetailResult ToDetail(OrderView view) => new(
        view.Order.Id,
        view.Order.OrderCode,
        view.Order.RetailerId,
        view.Order.RetailerCodeSnapshot,
        view.Order.RetailerNameSnapshot,
        view.Order.SalesGroupId,
        view.Order.CreatedByUserId,
        view.Order.Source,
        view.Order.Status,
        view.Order.PaymentMethod,
        view.Order.CreditTermDays,
        view.Order.DeliveryAddress,
        view.Order.RequestedDeliveryDate,
        view.Order.Note,
        view.Order.SubtotalAmount,
        view.Order.DiscountAmount,
        view.Order.FinalAmount,
        FinalPricePendingAllocation(view),
        AllocationState(view),
        view.AllocationContext?.RunId,
        view.AllocationContext?.OrderResult,
        view.Order.RejectionReason ?? view.AllocationContext?.ShortageReason,
        view.Order.OfflineEstimatedAmount,
        view.Order.HasOfflineDifference,
        view.Order.Version,
        view.Order.ServerReceivedAt,
        view.Order.CreatedAt,
        view.Order.UpdatedAt,
        view.Lines.OrderBy(item => item.Line.LineNumber).Select(item => ToLine(view, item)).ToArray(),
        ToHistory(view.History),
        ToShipments(view.Shipments))
    {
        IsDemandOrder = view.Order.IsDemandOrder,
        ParentSalesOrderId = view.Order.ParentSalesOrderId,
        DeliveryWaveId = view.Order.DeliveryWaveId,
        AwaitingStaffReview = !DeliveryWaveRules.IsQuoteVisible(view.Order),
        AllocationRunCode = view.AllocationContext?.RunCode,
        OfficialPricedAt = view.AllocationContext?.PricedAt,
        Payment = ToPaymentSummary(view.Payment),
        AllocationRecoveryPriceReduction = view.AllocationRecoveryPriceReduction,
        CancelledByAllocationRecovery = view.CancelledByAllocationRecovery,
        AllocationAudit = view.AllocationContext?.Audit,
        // Locked price breakdown (F60): sum of the per-batch snapshot, never recomputed.
        QuantityPromotionTotal = decimal.Round(view.AllocationContext?.Fragments
            .Sum(fragment => (fragment.ListUnitPrice - fragment.BaseUnitPrice) * fragment.Quantity) ?? 0m, 2),
        ShelfLifeDiscountTotal = decimal.Round(view.AllocationContext?.Fragments
            .Sum(fragment => fragment.ShelfLifeDiscountPerUnit * fragment.Quantity) ?? 0m, 2),
        WarehouseProgress = view.AllocationContext?.WarehouseProgress.Select(item =>
            new OrderWarehouseProgressResult(
                item.WarehouseId, item.WarehouseCode, item.PickingListId, item.PickingCode,
                item.PickingStatus, item.ShipmentId, item.ShipmentCode, item.ShipmentStatus,
                item.PlannedQuantity, item.PickedQuantity, item.ReceivedQuantity)).ToArray() ?? []
    };

    private static OrderPaymentSummaryResult? ToPaymentSummary(Payment? payment)
    {
        if (payment is null) return null;
        var today = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(DateTimeOffset.UtcNow, VietnamTimeZone).DateTime);
        var outstanding = Math.Max(0, payment.AdjustedAmount - payment.ConfirmedAmount);
        var overdue = outstanding > 0 && payment.DueDate.HasValue && today > payment.DueDate.Value;
        return new(payment.Method, overdue ? PaymentStatuses.Overdue : payment.Status, payment.Amount,
            payment.AdjustedAmount, payment.ConfirmedAmount, outstanding, payment.DueDate, overdue);
    }

    private static OrderLineResult ToLine(OrderView view, OrderLineView item) => new(
            item.Line.Id,
            item.Line.LineNumber,
            item.Line.ProductId,
            item.Line.SkuSnapshot,
            item.Line.ProductNameSnapshot,
            item.Line.OrderedQuantity,
            item.Line.UnitPrice,
            item.Line.GrossAmount,
            item.Line.DiscountPercent,
            item.Line.DiscountAmount,
            item.Line.NetAmount,
            item.Line.DiscountSourceType,
            item.Line.DiscountSourceCode,
            item.Line.ProductPriceId,
            item.Line.ProductPriceEffectiveFrom,
            item.Line.ProductPriceEffectiveTo,
            item.Line.PricedAt,
            new OrderMlorSnapshotResult(
                item.Line.MlorSourceScope,
                item.Line.MlorSourceRuleId,
                item.Line.MlorSourceVersion,
                item.Line.MlorProductCategoryId,
                item.Line.MlorMinimumLifeRatio,
                item.Line.MlorMinimumLifeHours,
                item.Line.MlorResolvedAt),
            item.OrdinaryPromotion is null ? null : new OrderOrdinaryPromotionSnapshotResult(
                item.OrdinaryPromotion.PromotionId,
                item.OrdinaryPromotion.PromotionCodeSnapshot,
                item.OrdinaryPromotion.PromotionNameSnapshot,
                item.OrdinaryPromotion.PromotionTypeSnapshot,
                item.OrdinaryPromotion.MinimumQuantitySnapshot,
                item.OrdinaryPromotion.DiscountPercent,
                item.OrdinaryPromotion.DiscountAmount,
                item.OrdinaryPromotion.EffectiveFromSnapshot,
                item.OrdinaryPromotion.EffectiveToSnapshot,
                item.OrdinaryPromotion.AppliedAt),
            item.Line.EstimatedArrivalAt,
            item.Line.FinalPricePendingAllocation,
            item.Allocations.OrderBy(allocation => allocation.AllocationSequence).Select(allocation =>
                new OrderAllocationResult(
                    allocation.Id,
                    allocation.BatchId,
                    view.BatchCodes[allocation.BatchId],
                    allocation.WarehouseId,
                    view.WarehouseCodes[allocation.WarehouseId],
                    allocation.AllocatedQuantity,
                    allocation.AllocationSequence,
                    allocation.DistanceMeters,
                    allocation.EstimatedArrivalAt,
                    allocation.RemainingLifeHoursAtArrival,
                    allocation.ShelfLifeScore,
                    allocation.DistanceScore,
                    allocation.CoverageScore,
                    allocation.WeightedScore,
                    allocation.UnitPrice,
                    allocation.GrossAmount,
                    allocation.DiscountPercent,
                    allocation.DiscountAmount,
                    allocation.NetAmount,
                    allocation.DiscountSourceType,
                    allocation.DiscountSourceCode,
                    allocation.Status)).ToArray())
    {
        AllocationFragments = view.AllocationContext?.Fragments
                .Where(fragment => fragment.SalesOrderLineId == item.Line.Id)
                .OrderBy(fragment => fragment.Sequence)
                .Select(fragment => new OrderAllocationFragmentResult(
                    fragment.AllocationId, fragment.PlanPriceId, fragment.BatchId, fragment.BatchCode,
                    fragment.BatchExpirationDate, fragment.WarehouseId, fragment.WarehouseCode,
                    fragment.Quantity, fragment.Sequence, fragment.WeightedScore,
                    fragment.DistanceMeters, fragment.EstimatedArrivalAt,
                    fragment.RemainingLifeHoursAtArrival, fragment.ListUnitPrice,
                    fragment.ListUnitPrice - fragment.BaseUnitPrice, fragment.BaseUnitPrice,
                    fragment.RemainingShelfLifePercent, fragment.DiscountRuleId,
                    fragment.DiscountRuleScope, fragment.DiscountRuleCode, fragment.DiscountRuleVersion,
                    fragment.DiscountType, fragment.DiscountValue, fragment.ShelfLifeDiscountPerUnit,
                    fragment.FinalUnitPrice, fragment.NetAmount, fragment.DiscountReason)).ToArray() ?? []
    };

    private static IReadOnlyCollection<OrderStatusHistoryResult> ToHistory(
        IReadOnlyCollection<OrderStatusHistory> history) =>
        history.OrderBy(item => item.ChangedAt).ThenBy(item => item.Id).Select(item =>
            new OrderStatusHistoryResult(item.FromStatus, item.ToStatus, item.Reason,
                item.ChangedByUserId, item.ChangedAt)).ToArray();

    private static IReadOnlyCollection<OrderShipmentLinkResult> ToShipments(
        IReadOnlyCollection<OrderShipmentView> shipments) =>
        shipments.OrderBy(item => item.Id).Select(item =>
            new OrderShipmentLinkResult(item.Id, item.Status, item.DispatchedAt, item.ReceivedAt)).ToArray();

    // Review 2: derived from the canonical order status. Allocation is real-time, so there is no
    // proposed/approved plan: an order is being allocated, allocated (Quoted onwards) or failed.
    private static string AllocationState(OrderView view) => view.Order.Status switch
    {
        OrderStatuses.Withdrawn or OrderStatuses.QuoteRejected or OrderStatuses.QuoteExpired => "NotApplicable",
        OrderStatuses.Allocating => "Allocating",
        OrderStatuses.AwaitingAllocationApproval => "AwaitingApproval",
        OrderStatuses.OutOfStock or OrderStatuses.AllocationFailed or OrderStatuses.AllocationConflict => "Failed",
        _ => "Allocated"
    };

    private static bool FinalPricePendingAllocation(OrderView view) => view.Order.FinalPricePendingAllocation;

    private static string ComputeRequestHash(CreateAssistedOrderData data, Guid salesUserId)
    {
        var lines = data.Lines.OrderBy(item => item.ProductId)
            .Select(item => $"{item.ProductId:N}:{item.Quantity}");
        var canonical = string.Join('|', salesUserId.ToString("N"), data.RetailerId.ToString("N"),
            data.PaymentMethod, data.RequestedDeliveryDate?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
            data.DeliveryAddress, data.Note, string.Join(';', lines));
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(canonical)));
    }

    private static string ComputeOfflineRequestHash(
        CreateAssistedOrderData normalized,
        SubmitOfflineOrderData offline,
        Guid salesUserId)
    {
        var conditions = (offline.ExpectedConditions ?? []).OrderBy(item => item.ProductId)
            .Select(item => string.Join(':', item.ProductId.ToString("N"),
                item.ExpectedBaseUnitPrice.ToString(CultureInfo.InvariantCulture),
                item.ExpectedMlorVersion.ToString(CultureInfo.InvariantCulture),
                item.ExpectedMlorRatio.ToString(CultureInfo.InvariantCulture)));
        var canonical = string.Join('|', ComputeRequestHash(normalized, salesUserId),
            offline.OfflineEstimatedAmount.ToString(CultureInfo.InvariantCulture),
            offline.SnapshotVersion?.Trim(), string.Join(';', conditions));
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(canonical)));
    }

    private static DateOnly GetVietnamDate(DateTimeOffset now) =>
        DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(now, VietnamTimeZone).DateTime);

    private static string? CleanOptional(string? value, int maximumLength)
    {
        value = string.IsNullOrWhiteSpace(value) ? null : value.Trim();
        if (value?.Length > maximumLength)
            throw OrderOperationException.Validation($"Text cannot exceed {maximumLength} characters.");
        return value;
    }

    private static readonly HashSet<string> OrderStatusSet =
    [
        OrderStatuses.Allocating,
        OrderStatuses.AwaitingAllocationApproval,
        OrderStatuses.Quoted,
        OrderStatuses.AllocationFailed,
        OrderStatuses.OutOfStock,
        OrderStatuses.AllocationConflict,
        OrderStatuses.Withdrawn,
        OrderStatuses.QuoteRejected,
        OrderStatuses.QuoteExpired,
        OrderStatuses.PaymentPending,
        OrderStatuses.ConvertedToPo,
        OrderStatuses.Picking,
        OrderStatuses.Issued,
        OrderStatuses.DeliveryRejected
    ];

    private sealed record CapturePlan(
        SalesOrder Order,
        IReadOnlyCollection<SalesOrderLine> Lines,
        IReadOnlyCollection<OrderPromotion> Promotions,
        OrderStatusHistory History,
        AuditLog Audit);
}



