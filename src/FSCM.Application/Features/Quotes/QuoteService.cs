using FSCM.Domain.Authorization;
using FSCM.Domain.Entities;
using FSCM.Application.Features.Orders;
using FSCM.Application.Features.Payments;
using FSCM.Application.Features.Notifications;
using FSCM.Application.Features.AllocationRuns;
using FSCM.Application.Features.DeliveryWaves;

namespace FSCM.Application.Features.Quotes;

public sealed class QuoteService(
    IQuoteStore store,
    IPaymentPlanService paymentPlanService,
    PurchaseOrderGateService purchaseOrderGateService,
    OrderReleaseService releaseService,
    TimeProvider timeProvider,
    RetailerCreditPolicy creditPolicy,
    OrderNotificationService? notifications = null,
    AllocationDeliveryGuard? deliveryGuard = null)
{
    public async Task<IReadOnlyCollection<SalesOrderQuoteResult>> ListForOrderAsync(Guid orderId, Guid actor, string role, CancellationToken ct)
    {
        var rows = await store.ListForOrderAsync(orderId, ct);
        if (role == SystemRoles.Retailer) rows = rows.Where(x => DeliveryWaveRules.IsQuoteVisible(x.Order)).ToArray();
        if (role == SystemRoles.Retailer)
        {
            var visible = new List<QuoteView>();
            foreach (var row in rows)
                if (await store.CanRetailerAccessAsync(row.Quote.Id, actor, ct)) visible.Add(row);
            rows = visible;
        }
        return rows.Select(ToResult).ToArray();
    }

    public async Task<IReadOnlyCollection<SalesOrderQuoteResult>> ListForRunAsync(Guid runId, CancellationToken ct) =>
        (await store.ListForRunAsync(runId, ct)).Select(ToResult).ToArray();

    public async Task<SalesOrderQuoteResult> AcceptAsync(Guid id, int expectedVersion, string paymentMethod,
        Guid actor, string role, CancellationToken ct)
    {
        var document = await store.FindAsync(id, false, ct);
        if (document?.Order.ParentSalesOrderId is null)
            return await AcceptCoreAsync(id, expectedVersion, paymentMethod, actor, role, ct);
        return await store.ExecuteDecisionAsync(id,
            token => AcceptCoreAsync(id, expectedVersion, paymentMethod, actor, role, token), ct);
    }

    private async Task<SalesOrderQuoteResult> AcceptCoreAsync(
        Guid id,
        int expectedVersion,
        string paymentMethod,
        Guid actor,
        string role,
        CancellationToken ct)
    {
        if (role != SystemRoles.Admin && !await store.CanRetailerAccessAsync(id, actor, ct))
            throw QuoteOperationException.Forbidden("Retailer cannot access this quote.");
        var current = await store.FindAsync(id, false, ct);
        if (current is not null && (OrderRequestCodes.IsPending(current.Order.OrderCode) ||
            current.Order.OrderCode.StartsWith("SO-", StringComparison.Ordinal) && current.PurchaseOrder is not null))
        {
            if (role != SystemRoles.Retailer || !await store.CanRetailerAccessAsync(id, actor, ct))
                throw QuoteOperationException.Forbidden("Chỉ điểm bán sở hữu yêu cầu được chấp nhận báo giá.");
            return await AcceptOrderRequestAsync(id, expectedVersion, NormalizePaymentMethod(paymentMethod), actor, ct);
        }
        var view = await store.FindAsync(id, true, ct) ?? throw QuoteOperationException.NotFound("Quote was not found.");
        if (view.Order.IsDemandOrder || !DeliveryWaveRules.IsQuoteVisible(view.Order))
            throw QuoteOperationException.Conflict("Đợt giao chưa được Admin/Operator duyệt lô và giá.");
        RequirePending(view.Quote, expectedVersion);
        RequireOrderAwaitingDecision(view.Order);
        paymentMethod = NormalizePaymentMethod(paymentMethod);
        if (paymentMethod == OrderPaymentMethods.Credit)
        {
            try { await creditPolicy.EnsureEligibleAsync(view.Retailer, view.Order.FinalAmount, ct); }
            catch (PaymentOperationException exception) { throw QuoteOperationException.Conflict(exception.Message); }
        }
        var now = timeProvider.GetUtcNow();
        if (now > view.Quote.ExpiresAt)
        {
            view.Quote.Status = SalesOrderQuoteStatuses.Expired; view.Quote.Version++; view.Quote.UpdatedAt = now;
            await releaseService.ReleaseAsync(view.Order.Id, actor, view.Order.OrderCode, ct);
            var fromStatus = view.Order.Status;
            view.Order.Status = OrderStatuses.QuoteExpired;
            view.Order.Version++; view.Order.UpdatedAt = now;
            store.AddHistory(History(view.Order.Id, fromStatus, OrderStatuses.QuoteExpired, actor,
                "Quote acceptance deadline has passed.", now));
            await store.SaveChangesAsync(ct);
            throw new QuoteOperationException("conflict", "Quote acceptance deadline has passed.") { PersistExpiry = true };
        }
        if (deliveryGuard is not null) await deliveryGuard.ValidateAsync(view.Order.Id, ct);
        view.Quote.Status = SalesOrderQuoteStatuses.Accepted;
        view.Quote.AcceptedByUserId = actor; view.Quote.AcceptedAt = now; view.Quote.Version++; view.Quote.UpdatedAt = now;
        view.Order.PaymentMethod = paymentMethod;
        view.Order.CreditTermDays = paymentMethod == OrderPaymentMethods.Credit ? view.Retailer.CreditTermDays : 0;
        view.Order.Status = paymentMethod == OrderPaymentMethods.Credit
            ? OrderStatuses.Quoted
            : OrderStatuses.PaymentPending;
        view.Order.Version++; view.Order.UpdatedAt = now;
        await paymentPlanService.CreateForFinalApprovedOrderAsync(
            view.Order, actor, now, view.Quote.Id.ToString("N"), ct);
        await store.SaveChangesAsync(ct);
        if (paymentMethod == OrderPaymentMethods.Credit)
            await purchaseOrderGateService.TryCreateAsync(view.Order.Id, ct);
        if (notifications is not null)
        {
            var isCredit = paymentMethod == OrderPaymentMethods.Credit;
            await notifications.PublishRetailerAsync(view.Order.Id,
                isCredit ? "PurchaseOrderIssued" : "PrepaidPaymentRequired",
                view.Order.ParentSalesOrderId.HasValue
                    ? (isCredit ? "Đợt giao đã được duyệt công nợ" : "Đợt giao đang chờ thanh toán")
                    : isCredit ? "Đơn mua hàng đã được phát hành" : "Đơn đang chờ thanh toán",
                view.Order.ParentSalesOrderId.HasValue
                    ? (isCredit ? $"Đợt {view.Order.OrderCode} đã chuyển sang chuẩn bị hàng."
                        : $"Thanh toán đợt {view.Order.OrderCode} để kho chuẩn bị hàng.")
                    : isCredit
                    ? $"Báo giá đơn {view.Order.OrderCode} đã được chấp nhận theo công nợ và chuyển thành PO."
                    : $"Hãy thanh toán đơn {view.Order.OrderCode} trong thời hạn quy định để hệ thống phát hành PO.",
                view.Quote.Id, $"/retailer/orders/{view.Order.Id}", ct);
        }
        return ToResult(await store.FindAsync(id, false, ct) ?? throw QuoteOperationException.Conflict("Accepted quote could not be reloaded."));
    }

    private async Task<SalesOrderQuoteResult> AcceptOrderRequestAsync(Guid id, int version, string method, Guid actor, CancellationToken ct)
    {
        var result = await store.TransactAsync(async token =>
        {
            var view = await store.FindAsync(id, true, token) ?? throw QuoteOperationException.NotFound("Không tìm thấy báo giá.");
            if (view.Quote.Status == SalesOrderQuoteStatuses.Accepted && view.Quote.AcceptedByUserId == actor &&
                view.Order.PaymentMethod == method) return (Error: (string?)null, Result: (SalesOrderQuoteResult?)ToResult(view));
            RequirePending(view.Quote, version);
            RequireOrderAwaitingDecision(view.Order);
            if (!OrderRequestCodes.IsPending(view.Order.OrderCode))
                throw QuoteOperationException.Conflict("Yêu cầu đặt hàng không còn chờ xác nhận.");
            var now = timeProvider.GetUtcNow();
            var poCode = view.PurchaseOrder?.PurchaseOrderCode ?? "PO-" + view.Order.OrderCode[3..];
            string? error = null;
            var expired = now > view.Quote.ExpiresAt;
            if (expired) error = "Báo giá đã hết hạn.";
            else
            {
                if (method == OrderPaymentMethods.Credit)
                {
                    try { await creditPolicy.EnsureEligibleAsync(view.Retailer, view.Quote.TotalAmount, token); }
                    catch (PaymentOperationException exception) { throw QuoteOperationException.Conflict(exception.Message); }
                }
                if (deliveryGuard is not null)
                {
                    try { await deliveryGuard.ValidateAsync(view.Order.Id, token); }
                    catch (OrderOperationException exception) { error = exception.Message; }
                }
                if (error is null && !await store.ReservePurchaseOrderAsync(view.Order.Id, actor, poCode, now, token))
                    error = "Tồn kho đã thay đổi. Yêu cầu sẽ được phân bổ lại trong đợt kế tiếp.";
            }
            if (error is not null)
            {
                await store.ClearPurchaseOrderPlanAsync(view.Order.Id, token);
                view.Quote.Status = SalesOrderQuoteStatuses.Expired;
                view.Quote.Version++;
                view.Quote.UpdatedAt = now;
                view.Order.Status = expired ? OrderStatuses.QuoteExpired : OrderStatuses.Allocating;
                view.Order.FinalPricePendingAllocation = !expired;
                view.Order.UpdatedAt = now;
                view.Order.Version++;
                store.AddHistory(History(view.Order.Id, OrderStatuses.Quoted, view.Order.Status, actor, error, now));
                await store.SaveChangesAsync(token);
                return (Error: (string?)error, Result: (SalesOrderQuoteResult?)null);
            }

            var po = view.PurchaseOrder ?? new PurchaseOrder
            {
                Id = Guid.NewGuid(), SalesOrderId = view.Order.Id, PurchaseOrderCode = poCode, CreatedAt = now
            };
            po.SalesOrderQuoteId = id;
            po.Status = PurchaseOrderStatuses.Issued;
            po.PaymentMethod = method;
            po.IssuedAt = now;
            po.IssuedByUserId = actor;
            po.UpdatedAt = now;
            po.Version++;
            if (view.PurchaseOrder is null) store.AddPurchaseOrder(po);
            view.Quote.PurchaseOrderId = po.Id;
            view.Quote.Status = SalesOrderQuoteStatuses.Accepted;
            view.Quote.AcceptedByUserId = actor;
            view.Quote.AcceptedAt = now;
            view.Quote.Version++;
            view.Quote.UpdatedAt = now;
            view.Order.OrderCode = "SO-" + view.Order.OrderCode[3..];
            view.Order.AcceptedAt = now;
            view.Order.PaymentMethod = method;
            view.Order.CreditTermDays = method == OrderPaymentMethods.Credit ? view.Retailer.CreditTermDays : 0;
            view.Order.Status = method == OrderPaymentMethods.Credit ? OrderStatuses.Quoted : OrderStatuses.PaymentPending;
            view.Order.UpdatedAt = now;
            view.Order.Version++;
            store.AddHistory(History(view.Order.Id, OrderStatuses.Quoted, view.Order.Status, actor,
                $"Điểm bán phát hành {poCode} khi chấp nhận báo giá. Đã xác nhận {view.Order.OrderCode} và giữ tồn.", now));
            await paymentPlanService.CreateForFinalApprovedOrderAsync(view.Order, actor, now, id.ToString("N"), token);
            await store.SaveChangesAsync(token);
            if (method == OrderPaymentMethods.Credit) await purchaseOrderGateService.TryCreateAsync(view.Order.Id, token);
            return (Error: (string?)null, Result: (SalesOrderQuoteResult?)ToResult(
                await store.FindAsync(id, false, token) ?? throw QuoteOperationException.NotFound("Không tìm thấy báo giá đã chấp nhận.")));
        }, ct);
        if (result.Error is not null) throw QuoteOperationException.Conflict(result.Error);
        if (notifications is not null && result.Result is not null)
            await notifications.PublishRetailerAsync(result.Result.SalesOrderId, "SalesOrderConfirmed", "Đã xác nhận đơn bán hàng",
                $"Đã giữ hàng cho {result.Result.OrderCode}.", id, null, ct);
        return result.Result!;
    }

    public async Task<SalesOrderQuoteResult> RejectAsync(Guid id, int expectedVersion, string reason, Guid actor, string role, CancellationToken ct)
    {
        var document = await store.FindAsync(id, false, ct);
        if (document?.Order.ParentSalesOrderId is null)
            return await RejectCoreAsync(id, expectedVersion, reason, actor, role, ct);
        return await store.ExecuteDecisionAsync(id, token => RejectCoreAsync(id, expectedVersion, reason, actor, role, token), ct);
    }

    private async Task<SalesOrderQuoteResult> RejectCoreAsync(Guid id, int expectedVersion, string reason, Guid actor, string role, CancellationToken ct)
    {
        if (role != SystemRoles.Admin && !await store.CanRetailerAccessAsync(id, actor, ct))
            throw QuoteOperationException.Forbidden("Retailer cannot access this quote.");
        var view = await store.FindAsync(id, true, ct) ?? throw QuoteOperationException.NotFound("Quote was not found.");
        if (role == SystemRoles.Retailer && !DeliveryWaveRules.IsQuoteVisible(view.Order))
            throw QuoteOperationException.Conflict("Đợt giao chưa được Admin/Operator duyệt báo giá.");
        RequirePending(view.Quote, expectedVersion);
        RequireOrderAwaitingDecision(view.Order);
        if (string.IsNullOrWhiteSpace(reason)) throw QuoteOperationException.Validation("Rejection reason is required.");
        var now = timeProvider.GetUtcNow(); view.Quote.Status = SalesOrderQuoteStatuses.Rejected; view.Quote.RejectionReason = reason.Trim(); view.Quote.AcceptedByUserId = actor; view.Quote.AcceptedAt = now; view.Quote.Version++; view.Quote.UpdatedAt = now;
        await releaseService.ReleaseAsync(view.Order.Id, actor, view.Order.OrderCode, ct);
        var fromStatus = view.Order.Status;
        view.Order.Status = OrderStatuses.QuoteRejected;
        view.Order.Version++; view.Order.UpdatedAt = now;
        store.AddHistory(History(view.Order.Id, fromStatus, OrderStatuses.QuoteRejected, actor,
            view.Quote.RejectionReason, now));
        await store.SaveChangesAsync(ct);
        return ToResult(await store.FindAsync(id, false, ct) ?? throw QuoteOperationException.Conflict("Rejected quote could not be reloaded."));
    }

    private static void RequirePending(SalesOrderQuote q, int expected) { if (q.Version != expected) throw QuoteOperationException.Conflict("Quote changed; reload before deciding."); if (q.Status != SalesOrderQuoteStatuses.PendingRetailerAcceptance) throw QuoteOperationException.Conflict("Only a pending quote can be decided."); }
    private static void RequireOrderAwaitingDecision(SalesOrder order)
    {
        if (order.Status != OrderStatuses.Quoted)
            throw QuoteOperationException.Conflict("Order is no longer awaiting a quote decision.");
    }
    private static string NormalizePaymentMethod(string value) => value?.Trim() switch
    {
        OrderPaymentMethods.Prepaid => OrderPaymentMethods.Prepaid,
        OrderPaymentMethods.Credit => OrderPaymentMethods.Credit,
        _ => throw QuoteOperationException.Validation(
            "Payment method must be Prepaid (bank transfer) or Credit; COD is not supported.")
    };
    private static OrderStatusHistory History(Guid orderId, string fromStatus, string toStatus,
        Guid actor, string? reason, DateTimeOffset now) => new()
    {
        Id = Guid.NewGuid(), SalesOrderId = orderId, FromStatus = fromStatus, ToStatus = toStatus,
        ChangedByUserId = actor, Reason = reason, ChangedAt = now
    };
    private static SalesOrderQuoteResult ToResult(QuoteView v)
    {
        var showPurchaseOrder = v.Quote.Status == SalesOrderQuoteStatuses.Accepted;
        return new(v.Quote.Id, v.Order.Id, v.Order.OrderCode, v.Quote.AllocationRunId,
            v.Quote.RevisionNumber, v.Quote.Status, v.Quote.TotalAmount, v.Quote.IssuedAt,
            v.Quote.ExpiresAt, v.Quote.AcceptedAt, v.Quote.RejectionReason,
            showPurchaseOrder ? v.Quote.PurchaseOrderId : null,
            showPurchaseOrder ? v.PurchaseOrder?.PurchaseOrderCode : null, v.Quote.Version);
    }
}
