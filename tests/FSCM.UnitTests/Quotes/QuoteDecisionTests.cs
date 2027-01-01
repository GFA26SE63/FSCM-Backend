using FSCM.Application.Features.Quotes;
using FSCM.Application.Features.Orders;
using FSCM.Domain.Authorization;
using static FSCM.UnitTests.Quotes.QuoteFixture;
namespace FSCM.UnitTests.Quotes;

[Trait("ProductionMethod", "QuoteService.AcceptAsync(Guid id, int expectedVersion, string paymentMethod, Guid actor, string role, CancellationToken ct)")]
public sealed class QuoteAcceptanceTests
{
    [Fact, Trait("CaseId", "QUOTE-ACCEPT-01"), Trait("Classification", "N")]
    public async Task Prepaid_acceptance_updates_quote_order_and_payment_plan_once()
    {
        using var f = new QuoteFixture(); f.Accepted(await f.Accept());
    }

    [Fact, Trait("CaseId", "QUOTE-ACCEPT-02"), Trait("Classification", "N")]
    public async Task Reviewed_delivery_execution_is_accepted_inside_the_decision_transaction()
    {
        using var f = new QuoteFixture(); f.Order.ParentSalesOrderId = Guid.Parse("bb000000-0000-0000-0000-000000000010"); f.Order.ReviewedAt = Now.AddMinutes(-30); f.Accepted(await f.Accept(), 1);
    }

    [Fact, Trait("CaseId", "QUOTE-ACCEPT-03"), Trait("Classification", "A")]
    public async Task Unknown_quote_is_not_found_for_admin_without_fabricated_retailer_access()
    {
        using var f = new QuoteFixture(); f.Store.View = null; await f.Error(() => f.Service.AcceptAsync(Id, 2, "Prepaid", Actor, SystemRoles.Admin, f.Token), "not_found", "Quote was not found.");
    }

    [Fact, Trait("CaseId", "QUOTE-ACCEPT-04"), Trait("Classification", "A")]
    public async Task Another_retailer_cannot_accept_the_quote()
    {
        using var f = new QuoteFixture(); f.Store.View!.Retailer.UserAccountId = Guid.Parse("bb000000-0000-0000-0000-000000000011"); await f.Error(() => f.Accept(), "forbidden", "Retailer cannot access this quote.");
    }

    [Fact, Trait("CaseId", "QUOTE-ACCEPT-05"), Trait("Classification", "A")]
    public async Task Unreviewed_delivery_execution_is_not_ready_for_acceptance()
    {
        using var f = new QuoteFixture(); f.Order.ParentSalesOrderId = Guid.Parse("bb000000-0000-0000-0000-000000000010"); f.Order.ReviewedAt = null; await f.Error(() => f.Accept(), "conflict", "Đợt giao chưa được Admin/Operator duyệt lô và giá.", 1);
    }

    [Fact, Trait("CaseId", "QUOTE-ACCEPT-06"), Trait("Classification", "A")]
    public async Task Stale_quote_version_prevents_acceptance()
    {
        using var f = new QuoteFixture(); await f.Error(() => f.Accept(1), "conflict", "Quote changed; reload before deciding."); Assert.Equal("Issued", f.Row.Status); Assert.Equal(OrderStatuses.Quoted, f.Order.Status);
    }

    [Fact, Trait("CaseId", "QUOTE-ACCEPT-07"), Trait("Classification", "A")]
    public async Task COD_is_rejected_before_financial_planning()
    {
        using var f = new QuoteFixture(); await f.Error(() => f.Accept(method: "COD"), "validation_error", "Payment method must be Prepaid (bank transfer) or Credit; COD is not supported.");
    }

    [Fact, Trait("CaseId", "QUOTE-ACCEPT-08"), Trait("Classification", "A")]
    public async Task Changed_request_stock_expires_the_quote_and_returns_order_to_allocation()
    {
        using var f = new QuoteFixture(); f.Request(); f.Store.ReservationSucceeds = false;
        var error = await Assert.ThrowsAsync<QuoteOperationException>(() => f.Accept()); Assert.Equal("conflict", error.Code); Assert.Equal("Tồn kho đã thay đổi. Yêu cầu sẽ được phân bổ lại trong đợt kế tiếp.", error.Message);
        Assert.Equal("Expired", f.Row.Status); Assert.Equal(3, f.Row.Version); Assert.Equal(Now, f.Row.UpdatedAt); Assert.Equal(OrderStatuses.Allocating, f.Order.Status); Assert.Equal(4, f.Order.Version); Assert.True(f.Order.FinalPricePendingAllocation); Assert.Equal("YC-0000000001", f.Order.OrderCode);
        Assert.Equal(new[] { OrderId }, f.Store.ClearedPlans); Assert.Equal(1, f.Store.Transactions); Assert.Equal(1, f.Store.Saves); Assert.Empty(f.Store.AddedPurchaseOrders); Assert.Empty(f.Plans.Calls);
        var history = Assert.Single(f.Store.History); Assert.Equal(OrderStatuses.Quoted, history.FromStatus); Assert.Equal(OrderStatuses.Allocating, history.ToStatus); Assert.Equal(error.Message, history.Reason); Assert.Equal(Actor, history.ChangedByUserId); Assert.Equal(Now, history.ChangedAt); f.Tokens();
    }

    [Fact, Trait("CaseId", "QUOTE-ACCEPT-09"), Trait("Classification", "B")]
    public async Task Acceptance_exactly_at_the_expiry_instant_is_allowed()
    {
        using var f = new QuoteFixture(); f.Row.ExpiresAt = Now; f.Accepted(await f.Accept(), expiry: Now);
    }

    [Fact, Trait("CaseId", "QUOTE-ACCEPT-10"), Trait("Classification", "N")]
    public async Task Pending_order_request_reserves_stock_and_issues_its_purchase_order()
    {
        using var f = new QuoteFixture(); f.Request(); var result = await f.Accept();
        Assert.Equal("SO-0000000001", result.OrderCode); Assert.Equal("Accepted", result.Status); Assert.Equal(3, result.Version); Assert.Equal(Now, result.AcceptedAt); Assert.Equal(1000m, result.TotalAmount);
        var po = Assert.Single(f.Store.AddedPurchaseOrders); Assert.NotEqual(Guid.Empty, po.Id); Assert.Equal(po.Id, result.PurchaseOrderId); Assert.Equal("PO-0000000001", result.PurchaseOrderCode); Assert.Equal(OrderId, po.SalesOrderId); Assert.Equal(Id, po.SalesOrderQuoteId); Assert.Equal("Issued", po.Status); Assert.Equal("Prepaid", po.PaymentMethod); Assert.Equal(1, po.Version); Assert.Equal(Now, po.IssuedAt); Assert.Equal(Actor, po.IssuedByUserId); Assert.Equal(Now, po.CreatedAt); Assert.Equal(Now, po.UpdatedAt);
        Assert.Equal(po.Id, f.Row.PurchaseOrderId); Assert.Equal(Actor, f.Row.AcceptedByUserId); Assert.Equal(Now, f.Row.AcceptedAt); Assert.Equal("SO-0000000001", f.Order.OrderCode); Assert.Equal(Now, f.Order.AcceptedAt); Assert.Equal(OrderStatuses.PaymentPending, f.Order.Status); Assert.Equal("Prepaid", f.Order.PaymentMethod); Assert.Equal(4, f.Order.Version);
        var plan = Assert.Single(f.Plans.Calls); Assert.Equal(OrderId, plan.OrderId); Assert.Equal(1000m, plan.Amount); Assert.Equal("Prepaid", plan.Method); Assert.Equal(Id.ToString("N"), plan.Reference); Assert.Equal(Now, plan.At);
        Assert.Contains(f.Store.Calls, c => c.Method == "ReservePurchaseOrderAsync" && Equals(c.Argument, (OrderId, Actor, "PO-0000000001", Now))); Assert.Equal(1, f.Store.Transactions); Assert.Equal(1, f.Store.Saves); Assert.Empty(f.Store.ClearedPlans);
        var history = Assert.Single(f.Store.History); Assert.Equal(OrderStatuses.Quoted, history.FromStatus); Assert.Equal(OrderStatuses.PaymentPending, history.ToStatus); Assert.Equal("Điểm bán phát hành PO-0000000001 khi chấp nhận báo giá. Đã xác nhận SO-0000000001 và giữ tồn.", history.Reason); f.Tokens();
    }

}

// Partial: every successful rejection calls the sealed OrderReleaseService.
// Only early guard behavior can be isolated without running a second business service.
[Trait("ProductionMethod", "QuoteService.RejectAsync(Guid id, int expectedVersion, string reason, Guid actor, string role, CancellationToken ct)")]
public sealed class QuoteRejectionGuardTests
{
    [Fact, Trait("CaseId", "QUOTE-REJECT-GUARD-01"), Trait("Classification", "A")]
    public async Task Unknown_quote_is_not_found_for_admin()
    {
        using var f = new QuoteFixture(); f.Store.View = null; await f.Error(() => f.Service.RejectAsync(Id, 2, "Not needed", Actor, SystemRoles.Admin, f.Token), "not_found", "Quote was not found.");
    }

    [Fact, Trait("CaseId", "QUOTE-REJECT-GUARD-02"), Trait("Classification", "A")]
    public async Task Another_retailer_cannot_reject_the_quote()
    {
        using var f = new QuoteFixture(); f.Store.View!.Retailer.UserAccountId = Guid.Parse("bb000000-0000-0000-0000-000000000011"); await f.Error(() => f.Reject(), "forbidden", "Retailer cannot access this quote.");
    }

    [Fact, Trait("CaseId", "QUOTE-REJECT-GUARD-03"), Trait("Classification", "A")]
    public async Task Unreviewed_delivery_execution_cannot_be_rejected_by_retailer()
    {
        using var f = new QuoteFixture(); f.Order.ParentSalesOrderId = Guid.Parse("bb000000-0000-0000-0000-000000000010"); await f.Error(() => f.Reject(), "conflict", "Đợt giao chưa được Admin/Operator duyệt báo giá.", 1);
    }

    [Fact, Trait("CaseId", "QUOTE-REJECT-GUARD-04"), Trait("Classification", "A")]
    public async Task Stale_version_does_not_stage_a_rejection()
    {
        using var f = new QuoteFixture(); await f.Error(() => f.Reject(1), "conflict", "Quote changed; reload before deciding."); Assert.Equal("Issued", f.Row.Status); Assert.Null(f.Row.RejectionReason);
    }

    [Fact, Trait("CaseId", "QUOTE-REJECT-GUARD-05"), Trait("Classification", "A")]
    public async Task A_nonpending_quote_cannot_be_rejected_again()
    {
        using var f = new QuoteFixture(); f.Row.Status = "Rejected"; f.Row.Version = 3; f.Row.RejectionReason = "Earlier reason"; f.Row.AcceptedAt = Now.AddMinutes(-30); f.Order.Status = OrderStatuses.QuoteRejected; f.Order.Version = 4; await f.Error(() => f.Reject(3), "conflict", "Only a pending quote can be decided."); Assert.Equal("Earlier reason", f.Row.RejectionReason);
    }

    [Fact, Trait("CaseId", "QUOTE-REJECT-GUARD-06"), Trait("Classification", "A")]
    public async Task Order_no_longer_awaiting_a_quote_decision_cannot_be_rejected()
    {
        using var f = new QuoteFixture(); f.Order.Status = OrderStatuses.Withdrawn; await f.Error(() => f.Reject(), "conflict", "Order is no longer awaiting a quote decision."); Assert.Equal("Issued", f.Row.Status);
    }

    [Fact, Trait("CaseId", "QUOTE-REJECT-GUARD-07"), Trait("Classification", "B")]
    public async Task Whitespace_only_reason_is_rejected_before_release_is_called()
    {
        using var f = new QuoteFixture(); await f.Error(() => f.Reject(reason: " "), "validation_error", "Rejection reason is required."); Assert.Null(f.Row.RejectionReason);
    }

}
