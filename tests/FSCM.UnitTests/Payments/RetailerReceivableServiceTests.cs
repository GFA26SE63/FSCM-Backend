using FSCM.Application.Features.Payments;
using FSCM.Application.Features.Storage;
using FSCM.Domain.Authorization;

namespace FSCM.UnitTests.Payments;

// Replaces all legacy receivable facts/theory rows. Store scope and IImageStorage
// signing are controlled inputs; no database/provider or payment workflow executes.
// The large-page case characterizes current Int32 wrapping; a possible pagination
// design improvement is separate from the expected implementation behavior.

[Trait("ProductionMethod", "RetailerReceivableService.GetByOrderAsync(Guid retailerUserId, Guid orderId, CancellationToken cancellationToken, string actorRole = FSCM.Domain.Authorization.SystemRoles.Retailer)")]
public sealed class RetailerReceivableGetByOrderTests
{
    [Fact, Trait("CaseId", "RECEIVABLE-GET-01"), Trait("Classification", "N")]
    public async Task Retailer_detail_projects_collectible_money_and_only_unresolved_disputes()
    {
        using var f = new ReceivableFixture();
        var result = await f.Get();
        f.FinancialProjection(result); f.ScopedGet(); Assert.Empty(f.Storage.Reads);
    }

    [Fact, Trait("CaseId", "RECEIVABLE-GET-02"), Trait("Classification", "N")]
    public async Task Admin_detail_uses_the_admin_store_boundary_instead_of_a_retailer_lookup()
    {
        using var f = new ReceivableFixture();
        var result = await f.Get(SystemRoles.Admin, ReceivableFixture.AdminUserId);
        f.FinancialProjection(result);
        Assert.Equal((ReceivableFixture.OrderId, f.Token), Assert.Single(f.Store.AnyFinds));
        Assert.Empty(f.Store.Finds); Assert.Empty(f.Store.Lists); Assert.Empty(f.Store.AllLists); Assert.Empty(f.Storage.Reads);
    }

    [Fact, Trait("CaseId", "RECEIVABLE-GET-03"), Trait("Classification", "N")]
    public async Task Refund_proof_is_replaced_with_the_controlled_read_URL_without_mutating_stored_evidence()
    {
        using var f = new ReceivableFixture();
        f.WithRefund("blob:claim/proof.jpg"); var stored = Assert.Single(f.View.Refunds);
        var result = await f.Get();
        Assert.Equal(stored with { EvidenceUrl = ReceivableFixture.SignedUrl }, Assert.Single(result.Refunds));
        Assert.Equal("blob:claim/proof.jpg", Assert.Single(f.View.Refunds).EvidenceUrl);
        Assert.Equal((ImageCategory.ClaimEvidence, "claim/proof.jpg"), Assert.Single(f.Storage.Reads));
        Assert.Equal((0m, 100m, 0m), (result.OutstandingAmount, result.CompletedRefundAmount, result.RefundDueAmount)); f.ScopedGet();
    }

    [Fact, Trait("CaseId", "RECEIVABLE-GET-04"), Trait("Classification", "A")]
    public async Task A_missing_or_foreign_scoped_order_is_not_found_before_evidence_reads()
    {
        using var f = new ReceivableFixture();
        f.Store.Detail = null;
        var error = await Assert.ThrowsAsync<PaymentOperationException>(() => f.Get());
        Assert.Equal("not_found", error.Code); Assert.Equal("Receivable was not found for this retailer.", error.Message);
        f.ScopedGet(); Assert.Empty(f.Storage.Reads);
    }

    [Fact, Trait("CaseId", "RECEIVABLE-GET-05"), Trait("Classification", "A")]
    public async Task A_scoped_detail_store_failure_is_propagated_without_signing_evidence()
    {
        using var f = new ReceivableFixture();
        var failure = new InvalidOperationException("receivable query unavailable"); f.Store.FindFailure = failure;
        Assert.Same(failure, await Assert.ThrowsAsync<InvalidOperationException>(() => f.Get()));
        f.ScopedGet(); Assert.Empty(f.Storage.Reads);
    }

    [Fact, Trait("CaseId", "RECEIVABLE-GET-06"), Trait("Classification", "A")]
    public async Task An_unsafe_refund_blob_path_is_not_sent_to_the_signer_or_returned_to_the_client()
    {
        using var f = new ReceivableFixture();
        f.WithRefund("blob:claim/../proof.jpg"); var stored = Assert.Single(f.View.Refunds);
        var result = await f.Get();
        Assert.Equal(stored with { EvidenceUrl = null }, Assert.Single(result.Refunds));
        Assert.Equal("blob:claim/../proof.jpg", Assert.Single(f.View.Refunds).EvidenceUrl);
        Assert.Empty(f.Storage.Reads); f.ScopedGet();
    }

    [Fact, Trait("CaseId", "RECEIVABLE-GET-07"), Trait("Classification", "B")]
    public async Task Exactly_settled_debt_has_no_overdue_or_collectible_balance()
    {
        using var f = new ReceivableFixture();
        f.View.Payment.Payment.ConfirmedAmount = 900m; f.View.Payment.Payment.Status = PaymentStatuses.Paid;
        f.View = f.View with { Collections = [f.View.Collections.Single() with { Amount = 900m }] };
        var result = await f.Get();
        Assert.Equal(PaymentStatuses.Paid, result.Status); Assert.Equal(0m, result.OutstandingAmount); Assert.Equal(0m, result.CollectibleAmount);
        Assert.False(result.IsOverdue); Assert.Equal(0, result.DaysOverdue); Assert.Equal(0m, result.RefundDueAmount);
        f.ScopedGet(); Assert.Empty(f.Storage.Reads);
    }

    [Fact, Trait("CaseId", "RECEIVABLE-GET-08"), Trait("Classification", "B")]
    public async Task Disputes_above_the_outstanding_balance_clamp_collectible_money_to_zero()
    {
        using var f = new ReceivableFixture();
        f.View = f.View with { Disputes = [new(Guid.NewGuid(), "Open", 250m, ReceivableFixture.Now, null, "Chưa xử lý")] };
        var result = await f.Get();
        Assert.Equal(200m, result.OutstandingAmount); Assert.Equal(250m, result.PendingDisputedAmount); Assert.Equal(0m, result.CollectibleAmount);
        Assert.True(result.IsOverdue); Assert.Equal(PaymentStatuses.Overdue, result.Status); f.ScopedGet(); Assert.Empty(f.Storage.Reads);
    }

    [Fact, Trait("CaseId", "RECEIVABLE-GET-09"), Trait("Classification", "B")]
    public async Task A_due_date_equal_to_Vietnam_today_is_not_overdue()
    {
        using var f = new ReceivableFixture();
        f.View.Payment.Payment.DueDate = new(2027, 1, 11);
        var result = await f.Get();
        Assert.Equal(PaymentStatuses.PartiallyPaid, result.Status); Assert.False(result.IsOverdue); Assert.Equal(0, result.DaysOverdue);
        Assert.Equal(200m, result.OutstandingAmount); Assert.Equal(150m, result.CollectibleAmount); f.ScopedGet(); Assert.Empty(f.Storage.Reads);
    }

    [Fact, Trait("CaseId", "RECEIVABLE-GET-10"), Trait("Classification", "B")]
    public async Task One_cent_unrefunded_after_prior_refunds_remains_due_to_the_retailer()
    {
        using var f = new ReceivableFixture();
        f.View.Payment.Payment.AdjustedAmount = 600m; f.View.Payment.Payment.ConfirmedAmount = 1000m; f.View.Payment.Payment.Status = PaymentStatuses.Paid;
        f.View = f.View with { Payment = f.View.Payment with { RefundedAmount = 399.99m, PendingRefundAmount = 0.01m },
            Collections = [f.View.Collections.Single() with { Amount = 1000m }], Disputes = [],
            Refunds = [ReceivableFixture.Refund(null) with { Amount = 399.99m }, new(Guid.NewGuid(), 0.01m, "PendingRefund", null, null, null, "Phần còn lại")] };
        var result = await f.Get();
        Assert.Equal((0.01m, 399.99m, 0.01m), (result.PendingRefundAmount, result.CompletedRefundAmount, result.RefundDueAmount));
        Assert.Equal(400m, result.ApprovedAdjustmentAmount); Assert.Equal(0m, result.OutstandingAmount); Assert.Equal(0m, result.CollectibleAmount);
        Assert.False(result.IsOverdue); Assert.Equal(2, result.Refunds.Count); f.ScopedGet(); Assert.Empty(f.Storage.Reads);
    }

}

[Trait("ProductionMethod", "RetailerReceivableService.ListAsync(Guid retailerUserId, RetailerReceivableFilter filter, CancellationToken cancellationToken, string actorRole = FSCM.Domain.Authorization.SystemRoles.Retailer)")]
[Trait("ReviewStatus", "Implementation observation: accepted large page wraps its Int32 offset; execution pending")]
public sealed class RetailerReceivableListTests
{
    [Fact, Trait("CaseId", "RECEIVABLE-LIST-01"), Trait("Classification", "N")]
    public async Task Open_filter_excludes_paid_and_cancelled_while_preserving_outstanding_order_values()
    {
        using var f = new ReceivableFixture();
        var paid = ReceivableFixture.Row("DO-002", new(2027, 1, 9), PaymentStatuses.Paid, 1000m);
        var cancelled = ReceivableFixture.Row("DO-003", new(2027, 1, 9), PaymentStatuses.Cancelled, adjusted: 0m);
        var future = ReceivableFixture.Row("DO-004", new(2027, 1, 13));
        f.Store.Rows = [cancelled, future, paid, f.View];
        var result = await f.List(ReceivableFixture.Filter() with { Status = " Open " });
        Assert.Equal(new[] { "DO-001", "DO-004" }, result.Items.Select(x => x.OrderCode));
        Assert.Equal(new[] { 200m, 1000m }, result.Items.Select(x => x.OutstandingAmount));
        Assert.Equal((1, 20, 2, 1), (result.Page, result.PageSize, result.TotalCount, result.TotalPages));
        f.ScopedList(); Assert.Empty(f.Storage.Reads);
    }

    [Fact, Trait("CaseId", "RECEIVABLE-LIST-02"), Trait("Classification", "N")]
    public async Task Admin_listing_uses_the_all_retailers_boundary()
    {
        using var f = new ReceivableFixture();
        var other = ReceivableFixture.Row("DO-OTHER", new(2027, 1, 12));
        other.Payment.Order.RetailerId = Guid.Parse("e4000000-0000-0000-0000-000000000002");
        other.Payment.Retailer.Id = other.Payment.Order.RetailerId; other.Payment.Retailer.UserAccountId = Guid.NewGuid();
        f.Store.AllRows = [other, f.View]; f.Store.Rows = [];
        var result = await f.List(role: SystemRoles.Admin, actor: ReceivableFixture.AdminUserId);
        Assert.Equal(new[] { ReceivableFixture.OrderId, other.Payment.Order.Id }, result.Items.Select(x => x.OrderId));
        Assert.Equal(2, result.TotalCount); Assert.Equal(1, result.TotalPages);
        Assert.Equal(f.Token, Assert.Single(f.Store.AllLists)); Assert.Empty(f.Store.Lists); Assert.Empty(f.Store.Finds); Assert.Empty(f.Store.AnyFinds); Assert.Empty(f.Storage.Reads);
    }

    [Fact, Trait("CaseId", "RECEIVABLE-LIST-03"), Trait("Classification", "N")]
    public async Task Paged_order_search_is_trimmed_case_insensitive_and_stably_ordered_by_due_date_then_code()
    {
        using var f = new ReceivableFixture();
        var first = ReceivableFixture.Row("DO-A", new(2027, 1, 12));
        var second = ReceivableFixture.Row("DO-B", new(2027, 1, 12));
        f.Store.Rows = [second, ReceivableFixture.Row("OTHER", new(2027, 1, 12)), first];
        var result = await f.List(ReceivableFixture.Filter() with { OrderCode = " do- ", Page = 2, PageSize = 1 });
        Assert.Equal(second.Payment.Order.Id, Assert.Single(result.Items).OrderId);
        Assert.Equal((2, 1, 2, 2), (result.Page, result.PageSize, result.TotalCount, result.TotalPages));
        f.ScopedList(); Assert.Empty(f.Storage.Reads);
    }

    [Fact, Trait("CaseId", "RECEIVABLE-LIST-04"), Trait("Classification", "A")]
    public async Task Unknown_status_is_rejected_before_querying_any_retailer()
    {
        using var f = new ReceivableFixture();
        await f.ListError(ReceivableFixture.Filter() with { Status = "Unknown" }, "Receivable status filter is invalid.");
    }

    [Fact, Trait("CaseId", "RECEIVABLE-LIST-05"), Trait("Classification", "A")]
    public async Task A_reversed_due_range_is_rejected_before_querying()
    {
        using var f = new ReceivableFixture();
        await f.ListError(ReceivableFixture.Filter() with { DueFrom = new(2027, 1, 12), DueTo = new(2027, 1, 11) }, "Due-from date cannot be after due-to date.");
    }

    [Fact, Trait("CaseId", "RECEIVABLE-LIST-06"), Trait("Classification", "A")]
    public async Task A_scoped_list_store_failure_is_propagated_without_evidence_signing()
    {
        using var f = new ReceivableFixture();
        var failure = new InvalidOperationException("receivable list unavailable"); f.Store.ListFailure = failure;
        Assert.Same(failure, await Assert.ThrowsAsync<InvalidOperationException>(() => f.List()));
        f.ScopedList(); Assert.Empty(f.Storage.Reads);
    }

    [Fact, Trait("CaseId", "RECEIVABLE-LIST-07"), Trait("Classification", "B")]
    public async Task Zero_page_is_rejected_before_querying()
    {
        using var f = new ReceivableFixture();
        await f.ListError(ReceivableFixture.Filter() with { Page = 0 }, "Page must be at least 1.");
    }

    [Fact, Trait("CaseId", "RECEIVABLE-LIST-08"), Trait("Classification", "B")]
    public async Task Page_size_one_over_the_maximum_is_rejected_before_querying()
    {
        using var f = new ReceivableFixture();
        await f.ListError(ReceivableFixture.Filter() with { PageSize = 101 }, "Page size must be between 1 and 100.");
    }

    [Fact, Trait("CaseId", "RECEIVABLE-LIST-09"), Trait("Classification", "B")]
    public async Task Maximum_page_uses_the_current_wrapped_Int32_offset_and_returns_the_first_item()
    {
        using var f = new ReceivableFixture();
        // The source uses Int32 multiplication; the project does not enable checked arithmetic.
        // (2147483647 - 1) * 2 wraps to -4, and Enumerable.Skip(-4) skips no items.
        var result = await f.List(ReceivableFixture.Filter() with { Page = int.MaxValue, PageSize = 2 });
        Assert.Equal((int.MaxValue, 2, 1, 1), (result.Page, result.PageSize, result.TotalCount, result.TotalPages));
        f.FinancialProjection(Assert.Single(result.Items)); f.ScopedList(); Assert.Empty(f.Storage.Reads);
    }

    [Fact, Trait("CaseId", "RECEIVABLE-LIST-10"), Trait("Classification", "B")]
    public async Task Due_date_range_endpoints_are_inclusive()
    {
        using var f = new ReceivableFixture();
        var first = ReceivableFixture.Row("DO-A", new(2027, 1, 10));
        var second = ReceivableFixture.Row("DO-B", new(2027, 1, 11));
        f.Store.Rows = [ReceivableFixture.Row("DO-C", new(2027, 1, 12)), second, first];
        var result = await f.List(ReceivableFixture.Filter() with { DueFrom = new(2027, 1, 10), DueTo = new(2027, 1, 11) });
        Assert.Equal(new[] { first.Payment.Order.Id, second.Payment.Order.Id }, result.Items.Select(x => x.OrderId));
        Assert.Equal((1, 20, 2, 1), (result.Page, result.PageSize, result.TotalCount, result.TotalPages));
        f.ScopedList(); Assert.Empty(f.Storage.Reads);
    }

}
