using FSCM.Application.Features.Payments;
using FSCM.Domain.Entities;
using static FSCM.UnitTests.Payments.PaymentCoreFixture;

namespace FSCM.UnitTests.Payments;

[Trait("ProductionMethod", "PaymentService.GetByOrderAsync(Guid orderId, Guid actorUserId, string actorRole, CancellationToken cancellationToken, bool reconcilePrepaid = true)")]
public sealed class PaymentReadGetTests
{
    [Fact, Trait("CaseId", "PAYMENT-READ-GET-01"), Trait("Classification", "N")]
    public async Task Credit_payment_projects_order_snapshots_without_querying_PayOS()
    {
        using var f = new PaymentCoreFixture(); f.View.Retailer.Name = "Renamed retailer"; var result = await f.Get();
        f.Result(result, 1000m, 200m, 800m, "PartiallyPaid"); Assert.Equal("Cửa hàng An", result.RetailerName);
        Assert.Equal((OrderId, false), Assert.IsType<(Guid, bool)>(f.Store.Calls[0].Argument)); Assert.Empty(f.Gateway.Polls); f.NoWrites();
    }

    [Fact, Trait("CaseId", "PAYMENT-READ-GET-02"), Trait("Classification", "N")]
    public async Task Paid_prepaid_invoice_retains_transfer_metadata_and_projects_partial_refund_history()
    {
        using var f = new PaymentCoreFixture(); var p = f.View.Payment; p.Method = "Prepaid"; p.Status = "Paid"; p.ConfirmedAmount = 1000m; p.AdjustedAmount = 900m;
        p.PaidDate = Today.AddDays(-1); p.DueDate = null; p.CollectionMethod = "BankTransfer"; p.ConfirmedByUserId = Actor; p.ConfirmedAt = Now.AddHours(-1);
        f.Link(); p.PayOsLinkStatus = "PAID"; p.PayOsCheckoutUrl = "https://checkout.test/old"; p.PayOsQrCode = "qr-old"; p.PayOsExpiredAt = Now.AddMinutes(-1).ToUnixTimeSeconds(); p.PayOsReference = "TX-001";
        f.View.Order.PaymentMethod = "Prepaid"; f.View.Order.CreditTermDays = 0; f.View = f.View with { PendingRefundAmount = 75m, RefundedAmount = 25m };
        var result = await f.Get(); f.Result(result, 900m, 1000m, 0m, "Paid", 75m); Assert.True(result.HasDeliveryInvoice);
        Assert.Empty(f.Gateway.Polls); f.NoWrites();
    }

    [Fact, Trait("CaseId", "PAYMENT-READ-GET-03"), Trait("Classification", "N")]
    public async Task Pending_prepaid_link_is_polled_and_reloaded_without_payment_or_receipt_mutation()
    {
        using var f = new PaymentCoreFixture(); f.Prepaid(); f.Link(); var result = await f.Get();
        f.Result(result, 1000m, 0m, 1000m, "Unpaid"); Assert.Equal(123456L, Assert.Single(f.Gateway.Polls));
        Assert.Equal(2, f.Store.Calls.Count(c => c.Method == "FindByOrderAsync")); Assert.Equal(1, f.Store.Clears); Assert.Equal(0, f.Store.Saves);
        Assert.Empty(f.Store.Receipts); Assert.Empty(f.Store.Audits); Assert.Empty(f.Gateway.Cancels); f.Tokens();
    }

    [Fact, Trait("CaseId", "PAYMENT-READ-GET-04"), Trait("Classification", "N")]
    public async Task Explicitly_disabling_prepaid_reconciliation_skips_provider_and_reload()
    {
        using var f = new PaymentCoreFixture(); f.Prepaid(); f.Link(); var result = await f.Get(reconcile: false);
        f.Result(result, 1000m, 0m, 1000m, "Unpaid"); Assert.Single(f.Store.Calls.Where(c => c.Method == "FindByOrderAsync"));
        Assert.Empty(f.Gateway.Polls); f.NoWrites();
    }

    [Fact, Trait("CaseId", "PAYMENT-READ-GET-05"), Trait("Classification", "A")]
    public async Task Unknown_payment_returns_not_found_before_scope_check()
    {
        using var f = new PaymentCoreFixture(); f.Store.Current = null;
        await f.Error(() => f.Get(), "not_found", "Payment was not found."); Assert.Single(f.Store.Calls); Assert.Empty(f.Gateway.Polls);
    }

    [Fact, Trait("CaseId", "PAYMENT-READ-GET-06"), Trait("Classification", "A")]
    public async Task Sales_user_cannot_read_a_payment_outside_their_order_scope()
    {
        using var f = new PaymentCoreFixture(); f.Store.CanView = false;
        await f.Error(() => f.Get(role: "Sales"), "forbidden", "You cannot view this payment."); Assert.Equal(2, f.Store.Calls.Count); Assert.Empty(f.Gateway.Polls);
    }

    [Fact, Trait("CaseId", "PAYMENT-READ-GET-07"), Trait("Classification", "A")]
    public async Task Read_dependency_failure_propagates_without_provider_calls()
    {
        using var f = new PaymentCoreFixture(); var failure = new IOException("payment read failed"); f.Store.ReadFailure = failure;
        Assert.Same(failure, await Assert.ThrowsAsync<IOException>(() => f.Get())); Assert.Single(f.Store.Calls); Assert.Empty(f.Gateway.Polls); f.NoWrites();
    }

    [Fact, Trait("CaseId", "PAYMENT-READ-GET-08"), Trait("Classification", "B")]
    public async Task Due_today_is_not_overdue()
    {
        using var f = new PaymentCoreFixture(); f.View.Payment.DueDate = Today;
        var result = await f.Get(); f.Result(result, 1000m, 200m, 800m, "PartiallyPaid"); Assert.Equal(0, result.DaysOverdue); f.NoWrites();
    }

    [Fact, Trait("CaseId", "PAYMENT-READ-GET-09"), Trait("Classification", "B")]
    public async Task One_day_after_due_date_is_reported_as_Overdue_with_one_day()
    {
        using var f = new PaymentCoreFixture(); f.View.Payment.DeliveredDate = Today.AddDays(-15); f.View.Payment.DueDate = Today.AddDays(-1);
        var result = await f.Get(); f.Result(result, 1000m, 200m, 800m, "Overdue", daysOverdue: 1); f.NoWrites();
    }

    [Fact, Trait("CaseId", "PAYMENT-READ-GET-10"), Trait("Classification", "B")]
    public async Task Refund_due_is_zero_when_completed_refunds_exactly_cover_the_collected_surplus()
    {
        using var f = new PaymentCoreFixture(); f.View.Payment.Status = "Paid"; f.View.Payment.ConfirmedAmount = 1000m; f.View.Payment.AdjustedAmount = 900m;
        f.View.Payment.PaidDate = Today.AddDays(-1); f.View.Payment.CollectionMethod = "BankTransfer"; f.View = f.View with { RefundedAmount = 100m };
        var result = await f.Get(); f.Result(result, 900m, 1000m, 0m, "Paid"); Assert.Equal(100m, result.RefundedAmount); f.NoWrites();
    }

}

[Trait("ProductionMethod", "PaymentService.ListAsync(Guid actorUserId, string actorRole, string? status, CancellationToken cancellationToken)")]
public sealed class PaymentReadListTests
{
    [Fact, Trait("CaseId", "PAYMENT-READ-LIST-01"), Trait("Classification", "N")]
    public async Task Payments_sort_by_due_date_then_ordinal_order_code()
    {
        using var f = new PaymentCoreFixture(); var old = Row("OLD", Today.AddDays(-1)); var a = Row("a", Today.AddDays(13)); var b = Row("B", Today.AddDays(13));
        f.Store.Rows = [a, b, old]; var result = (await f.List()).ToArray();
        Assert.Equal(new[] { "OLD", "B", "a" }, result.Select(p => p.OrderCode)); Assert.Equal("Overdue", result[0].Status);
        Assert.Equal((Actor, "Operator"), Assert.IsType<(Guid, string)>(Assert.Single(f.Store.Calls).Argument)); f.NoWrites();
    }

    [Fact, Trait("CaseId", "PAYMENT-READ-LIST-02"), Trait("Classification", "N")]
    public async Task Trimmed_Paid_filter_keeps_paid_rows_even_when_their_due_date_has_passed()
    {
        using var f = new PaymentCoreFixture(); var paid = Row("PAID", Today.AddDays(-1), "Paid", 1000m);
        f.Store.Rows = [Row("UNPAID", Today.AddDays(13)), paid]; var result = Assert.Single(await f.List(" Paid "));
        Assert.Equal(paid.Payment.Id, result.Id); Assert.Equal("Paid", result.Status); Assert.Equal(0, result.DaysOverdue); Assert.Equal(0m, result.OutstandingAmount); f.NoWrites();
    }

    [Fact, Trait("CaseId", "PAYMENT-READ-LIST-03"), Trait("Classification", "N")]
    public async Task Overdue_filter_uses_the_computed_status_and_excludes_paid_and_cancelled_rows()
    {
        using var f = new PaymentCoreFixture(); var overdue = Row("LATE", Today.AddDays(-1));
        f.Store.Rows = [Row("PAID", Today.AddDays(-1), "Paid", 1000m), Row("CANCELLED", Today.AddDays(-1), "Cancelled", adjusted: 0m), overdue, Row("FUTURE", Today.AddDays(13))];
        var result = Assert.Single(await f.List("Overdue")); Assert.Equal(overdue.Payment.Id, result.Id); Assert.Equal("Overdue", result.Status);
        Assert.Equal(1, result.DaysOverdue); Assert.Equal(1000m, result.OutstandingAmount); f.NoWrites();
    }

    [Fact, Trait("CaseId", "PAYMENT-READ-LIST-04"), Trait("Classification", "N")]
    public async Task Cancelled_filter_keeps_cancelled_state_instead_of_turning_it_into_Overdue()
    {
        using var f = new PaymentCoreFixture(); var cancelled = Row("CANCELLED", Today.AddDays(-1), "Cancelled", adjusted: 0m);
        f.Store.Rows = [Row("LIVE", Today.AddDays(13)), cancelled]; var result = Assert.Single(await f.List("Cancelled"));
        Assert.Equal(cancelled.Payment.Id, result.Id); Assert.Equal("Cancelled", result.Status); Assert.Equal(0, result.DaysOverdue); Assert.Equal(0m, result.OutstandingAmount); f.NoWrites();
    }

    [Fact, Trait("CaseId", "PAYMENT-READ-LIST-05"), Trait("Classification", "A")]
    public async Task Open_is_not_a_supported_PaymentService_status_filter()
    {
        using var f = new PaymentCoreFixture(); await f.Error(() => f.List("Open"), "validation_error", "Payment status filter is invalid."); Assert.Empty(f.Store.Calls);
    }

    [Fact, Trait("CaseId", "PAYMENT-READ-LIST-06"), Trait("Classification", "A")]
    public async Task List_store_failure_propagates_without_writes()
    {
        using var f = new PaymentCoreFixture(); var failure = new IOException("payment list failed"); f.Store.ListFailure = failure;
        Assert.Same(failure, await Assert.ThrowsAsync<IOException>(() => f.List())); Assert.Single(f.Store.Calls); f.NoWrites();
    }

    [Fact, Trait("CaseId", "PAYMENT-READ-LIST-07"), Trait("Classification", "B")]
    public async Task No_payment_rows_returns_an_empty_collection()
    {
        using var f = new PaymentCoreFixture(); Assert.Empty(await f.List()); Assert.Single(f.Store.Calls); f.NoWrites();
    }

    [Fact, Trait("CaseId", "PAYMENT-READ-LIST-08"), Trait("Classification", "B")]
    public async Task Due_today_is_not_changed_to_Overdue_by_list_projection()
    {
        using var f = new PaymentCoreFixture(); var row = Row("TODAY", Today); f.Store.Rows = [row];
        var result = Assert.Single(await f.List()); Assert.Equal("Unpaid", result.Status); Assert.Equal(0, result.DaysOverdue); f.NoWrites();
    }

    [Fact, Trait("CaseId", "PAYMENT-READ-LIST-09"), Trait("Classification", "B")]
    public async Task Yesterday_due_date_is_changed_to_Overdue_by_list_projection()
    {
        using var f = new PaymentCoreFixture(); var row = Row("YESTERDAY", Today.AddDays(-1)); f.Store.Rows = [row];
        var result = Assert.Single(await f.List()); Assert.Equal("Overdue", result.Status); Assert.Equal(1, result.DaysOverdue); f.NoWrites();
    }

    [Fact, Trait("CaseId", "PAYMENT-READ-LIST-10"), Trait("Classification", "B")]
    public async Task Absent_due_date_sorts_first_and_has_no_overdue_days()
    {
        using var f = new PaymentCoreFixture(); var missing = Row("NO-DUE", null); f.Store.Rows = [Row("DATED", Today.AddDays(13)), missing];
        var result = (await f.List()).ToArray(); Assert.Equal(2, result.Length); Assert.Equal(missing.Payment.Id, result[0].Id);
        Assert.Null(result[0].DueDate); Assert.Equal("Unpaid", result[0].Status); Assert.Equal(0, result[0].DaysOverdue); f.NoWrites();
    }

}
