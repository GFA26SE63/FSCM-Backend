using FSCM.Application.Features.Payments;
using FSCM.Domain.Authorization;
using FSCM.Domain.Entities;
using static FSCM.UnitTests.Payments.DebtCheckoutFixture;

namespace FSCM.UnitTests.Payments;

[Trait("ProductionMethod", "RetailerDebtPayOsService.CreateAsync(CreateRetailerDebtPayOsCheckoutData data, string operationKey, Guid retailerUserId, string actorRole, CancellationToken cancellationToken)")]
public sealed class DebtCheckoutCreateTests
{
    [Fact, Trait("CaseId", "DEBT-CREATE-01"), Trait("Classification", "N")]
    public async Task Selected_checkout_uses_server_balance_and_persists_link_snapshot()
    {
        using var f = new DebtCheckoutFixture(); f.Store.Collectible = [Payment()];
        var result = await f.Create();
        var sent = Assert.Single(f.Gateway.Creates);
        Assert.True(sent.OrderCode > 0); Assert.Equal(800L, sent.Amount);
        Assert.Equal("CN DH-001", sent.Description); Assert.Equal("Cửa hàng An", sent.BuyerName); Assert.Null(sent.ExpiredAt);
        var saved = Assert.Single(f.Store.Added); Assert.NotEqual(Guid.Empty, saved.Id);
        Assert.Equal(RetailerId, saved.RetailerId); Assert.Equal(800m, saved.Amount);
        Assert.Equal("Pending", saved.Status); Assert.Equal(1, saved.Version);
        Assert.Equal("new-key", saved.OperationKey); Assert.Equal(Now, saved.CreatedAt); Assert.Equal(Now, saved.UpdatedAt);
        Assert.Equal("link-new", saved.PaymentLinkId); Assert.Equal("https://checkout.test/new", saved.CheckoutUrl);
        Assert.Equal("qr-new", saved.QrCode); Assert.Equal(sent.OrderCode, saved.PayOsOrderCode);
        var allocation = Assert.Single(f.Store.Allocations); Assert.NotEqual(Guid.Empty, allocation.Id);
        Assert.Equal(saved.Id, allocation.CheckoutId); Assert.Equal(PaymentId, allocation.PaymentId); Assert.Equal(800m, allocation.Amount);
        Assert.Equal(1, f.Store.Transactions); Assert.Equal(1, f.Store.Saves); Assert.Equal(1, f.Store.Clears);
        var audit = Assert.Single(f.Store.Audits); Assert.Equal("Created", audit.Action); Assert.Equal(User, audit.UserAccountId);
        Assert.Equal(saved.Id, audit.EntityId); Assert.Equal("RetailerDebtPayOsCheckout", audit.EntityName); Assert.Equal(Now, audit.CreatedAt);
        using var json = System.Text.Json.JsonDocument.Parse(audit.NewValues!);
        Assert.Equal(800m, json.RootElement.GetProperty("Amount").GetDecimal()); Assert.Equal(1, json.RootElement.GetProperty("Count").GetInt32());
        Projected(result, Assert.Single(f.Store.Views)); Assert.Empty(f.Store.Receipts); f.Tokens();
    }

    [Fact, Trait("CaseId", "DEBT-CREATE-02"), Trait("Classification", "N")]
    public async Task All_mode_omits_disputed_debt_and_does_not_send_a_selected_id_filter()
    {
        using var f = new DebtCheckoutFixture();
        var disputed = Payment("DH-002") with { HasOpenDispute = true };
        disputed.Payment.Id = Guid.Parse("93000000-0000-0000-0000-000000000002");
        disputed.Order.Id = Guid.Parse("94000000-0000-0000-0000-000000000002"); disputed.Payment.SalesOrderId = disputed.Order.Id;
        f.Store.Collectible = [disputed, Payment()];
        var result = await f.Create(new("All", []));
        Assert.Equal(800m, result.Amount); Assert.Equal(PaymentId, Assert.Single(result.Allocations).PaymentId);
        var calls = f.Store.Calls.Where(c => c.Method == "ListCollectibleForUpdateAsync").ToArray();
        Assert.Equal(2, calls.Length);
        var first = Assert.IsType<(Guid, Guid[]?)>(calls[0].Argument); Assert.Equal(RetailerId, first.Item1); Assert.Null(first.Item2);
        Assert.Equal(800L, Assert.Single(f.Gateway.Creates).Amount); Assert.Equal(1, f.Store.Saves); f.Tokens();
    }

    [Fact, Trait("CaseId", "DEBT-CREATE-03"), Trait("Classification", "N")]
    public async Task Matching_open_selection_reopens_existing_link_without_creating_another()
    {
        using var f = new DebtCheckoutFixture(); var view = f.Seed(); f.Store.Pending = [view.Checkout];
        var result = await f.Create();
        Projected(result, view); Assert.Equal(123456L, Assert.Single(f.Gateway.Polls));
        Assert.DoesNotContain(f.Store.Calls, c => c.Method == "ListCollectibleForUpdateAsync"); f.ReadOnly();
    }

    [Fact, Trait("CaseId", "DEBT-CREATE-04"), Trait("Classification", "A")]
    public async Task Replay_from_another_retailer_is_rejected_before_link_access()
    {
        using var f = new DebtCheckoutFixture(); var view = f.Seed();
        view.Checkout.RetailerId = Guid.Parse("92000000-0000-0000-0000-000000000002");
        f.Store.Views[0] = view with { Retailer = new Retailer { Id = view.Checkout.RetailerId, Name = "Other retailer" } };
        await f.Error(() => f.Create(key: "existing-key"), "forbidden", "Debt checkout belongs to another retailer.");
        Assert.Empty(f.Gateway.Polls); f.ReadOnly();
    }

    [Fact, Trait("CaseId", "DEBT-CREATE-05"), Trait("Classification", "A")]
    public async Task Selected_debt_with_an_open_dispute_never_calls_the_gateway()
    {
        using var f = new DebtCheckoutFixture(); f.Store.Collectible = [Payment() with { HasOpenDispute = true }];
        await f.Error(() => f.Create(), "conflict", "Đơn công nợ đang có khiếu nại chưa giải quyết. Vui lòng thanh toán sau khi khiếu nại có kết quả.");
        Assert.Empty(f.Gateway.Polls); f.ReadOnly();
    }

    [Fact, Trait("CaseId", "DEBT-CREATE-06"), Trait("Classification", "A")]
    public async Task Gateway_amount_mismatch_is_rejected_before_any_checkout_write()
    {
        using var f = new DebtCheckoutFixture(); f.Store.Collectible = [Payment()]; f.Gateway.InconsistentLink = true;
        await f.Error(() => f.Create(), "payment_gateway_error", "payOS returned an inconsistent debt payment link.");
        Assert.Single(f.Gateway.Creates); Assert.Empty(f.Store.Added); Assert.Empty(f.Store.Allocations);
        Assert.Empty(f.Store.Audits); Assert.Equal(0, f.Store.Transactions); Assert.Equal(0, f.Store.Saves); f.Tokens();
    }

    [Fact, Trait("CaseId", "DEBT-CREATE-07"), Trait("Classification", "B")]
    public async Task Selected_mode_rejects_an_empty_payment_selection_before_store_access()
    {
        using var f = new DebtCheckoutFixture();
        await f.Error(() => f.Create(new("Selected", [])), "validation_error", "Selected checkout requires unique payment identifiers.");
        Assert.Empty(f.Store.Calls); f.ReadOnly();
    }

    [Fact, Trait("CaseId", "DEBT-CREATE-08"), Trait("Classification", "B")]
    public async Task An_eighty_character_key_after_trimming_is_persisted_without_outer_spaces()
    {
        using var f = new DebtCheckoutFixture(); f.Store.Collectible = [Payment()]; var key = new string('k', 80);
        var result = await f.Create(key: "  " + key + "  ");
        Assert.Equal(key, Assert.Single(f.Store.Added).OperationKey); Assert.Equal(800m, result.Amount);
        Assert.All(f.Store.Calls.Where(c => c.Method == "FindByOperationKeyAsync"), c => Assert.Equal(key, Assert.IsType<(string, bool)>(c.Argument).Item1));
        Assert.Single(f.Gateway.Creates); Assert.Equal(1, f.Store.Saves); f.Tokens();
    }

    [Fact, Trait("CaseId", "DEBT-CREATE-09"), Trait("Classification", "B")]
    public async Task An_eighty_one_character_key_is_rejected_before_store_access()
    {
        using var f = new DebtCheckoutFixture();
        await f.Error(() => f.Create(key: new string('k', 81)), "validation_error", "Idempotency-Key is required and must not exceed 80 characters.");
        Assert.Empty(f.Store.Calls); f.ReadOnly();
    }

    [Fact, Trait("CaseId", "DEBT-CREATE-10"), Trait("Classification", "B")]
    public async Task A_fractional_VND_balance_cannot_be_rounded_into_a_payment_link()
    {
        using var f = new DebtCheckoutFixture(); f.Store.Collectible = [Payment(adjusted: 1000.01m)];
        await f.Error(() => f.Create(), "validation_error", "payOS requires a positive whole-number VND amount.");
        f.ReadOnly();
    }

}

[Trait("ProductionMethod", "RetailerDebtPayOsService.GetAsync(Guid checkoutId, Guid retailerUserId, string actorRole, CancellationToken cancellationToken)")]
public sealed class DebtCheckoutGetTests
{
    [Fact, Trait("CaseId", "DEBT-GET-01"), Trait("Classification", "N")]
    public async Task Retailer_reads_own_paid_checkout_and_complete_allocation_projection()
    {
        using var f = new DebtCheckoutFixture(); var view = f.Seed("Paid");
        view.Checkout.PayOsReference = "REF-OLD"; view.Checkout.PaymentReceiptId = ReceiptId;
        view.Checkout.PayOsExpiredAt = Now.AddHours(-1).ToUnixTimeSeconds();
        var result = await f.Get(); Projected(result, view);
        Assert.Contains(f.Store.Calls, c => c.Method == "FindByIdForRetailerAsync" && Equals(c.Argument, (CheckoutId, RetailerId)));
        Assert.DoesNotContain(f.Store.Calls, c => c.Method == "FindByIdAsync"); Assert.Empty(f.Gateway.Polls); f.ReadOnly();
    }

    [Fact, Trait("CaseId", "DEBT-GET-02"), Trait("Classification", "N")]
    public async Task Admin_reads_checkout_without_a_retailer_account_lookup()
    {
        using var f = new DebtCheckoutFixture(); var view = f.Seed("Paid");
        view.Checkout.RetailerId = Guid.Parse("92000000-0000-0000-0000-000000000002");
        f.Store.Views[0] = view with { Retailer = new Retailer { Id = view.Checkout.RetailerId, Name = "Other retailer" } }; f.Store.Retailer = null;
        var result = await f.Get(SystemRoles.Admin); Projected(result, view);
        Assert.Equal("FindByIdAsync", Assert.Single(f.Store.Calls).Method); f.ReadOnly();
    }

    [Fact, Trait("CaseId", "DEBT-GET-03"), Trait("Classification", "N")]
    public async Task Pending_link_cancelled_by_PayOS_is_reconciled_and_reloaded()
    {
        using var f = new DebtCheckoutFixture(); var view = f.Seed(); f.Gateway.Status = "cancelled";
        var result = await f.Get(); Assert.Equal("Cancelled", result.Status); Projected(result, view);
        f.Transition(view, "Cancelled", "PayOS payment-link reconciliation");
        Assert.Equal(123456L, Assert.Single(f.Gateway.Polls)); Assert.Empty(f.Gateway.Cancels); Assert.Empty(f.Store.Receipts);
    }

    [Fact, Trait("CaseId", "DEBT-GET-04"), Trait("Classification", "N")]
    public async Task Temporary_payment_gateway_error_keeps_existing_checkout_readable()
    {
        using var f = new DebtCheckoutFixture(); var view = f.Seed(); f.Gateway.PollFailure = PaymentOperationException.Gateway("offline");
        var result = await f.Get(); Projected(result, view); Assert.Equal(123456L, Assert.Single(f.Gateway.Polls)); f.ReadOnly();
    }

    [Fact, Trait("CaseId", "DEBT-GET-05"), Trait("Classification", "A")]
    public async Task Unknown_checkout_returns_not_found_without_provider_access()
    {
        using var f = new DebtCheckoutFixture();
        await f.Error(() => f.Get(), "not_found", "Debt checkout was not found.");
        Assert.Contains(f.Store.Calls, c => c.Method == "FindByIdForRetailerAsync"); Assert.Empty(f.Gateway.Polls); f.ReadOnly();
    }

    [Fact, Trait("CaseId", "DEBT-GET-06"), Trait("Classification", "A")]
    public async Task A_user_without_a_linked_retailer_cannot_read_checkout()
    {
        using var f = new DebtCheckoutFixture(); f.Seed(); f.Store.Retailer = null;
        await f.Error(() => f.Get(), "not_found", "Debt checkout was not found.");
        Assert.Equal("FindRetailerByUserAsync", Assert.Single(f.Store.Calls).Method); Assert.Empty(f.Gateway.Polls); f.ReadOnly();
    }

    [Fact, Trait("CaseId", "DEBT-GET-07"), Trait("Classification", "A")]
    public async Task Pending_checkout_with_an_open_dispute_is_not_reopened_or_polled()
    {
        using var f = new DebtCheckoutFixture(); var view = f.Seed();
        f.Store.Views[0] = view with { Payments = [Payment() with { HasOpenDispute = true }] };
        await f.Error(() => f.Get(), "conflict", "Đơn công nợ đang có khiếu nại chưa giải quyết. Vui lòng thanh toán sau khi khiếu nại có kết quả.");
        Assert.Empty(f.Gateway.Polls); Assert.Equal("Pending", view.Checkout.Status); f.ReadOnly();
    }

    [Fact, Trait("CaseId", "DEBT-GET-08"), Trait("Classification", "A")]
    public async Task Unexpected_provider_IO_failure_propagates_without_changing_the_ledger()
    {
        using var f = new DebtCheckoutFixture(); var view = f.Seed(); var failure = new IOException("connection reset"); f.Gateway.PollFailure = failure;
        var thrown = await Assert.ThrowsAsync<IOException>(() => f.Get()); Assert.Same(failure, thrown);
        Assert.Equal("Pending", view.Checkout.Status); Assert.Single(f.Gateway.Polls); f.ReadOnly();
    }

    [Fact, Trait("CaseId", "DEBT-GET-09"), Trait("Classification", "B")]
    public async Task Checkout_expires_at_the_exact_unix_second_even_if_provider_is_pending()
    {
        using var f = new DebtCheckoutFixture(); var view = f.Seed(); view.Checkout.PayOsExpiredAt = Now.ToUnixTimeSeconds();
        var result = await f.Get(); Assert.Equal("Expired", result.Status); Projected(result, view);
        f.Transition(view, "Expired", "PayOS payment-link reconciliation"); Assert.Empty(f.Gateway.Cancels);
    }

    [Fact, Trait("CaseId", "DEBT-GET-10"), Trait("Classification", "B")]
    public async Task One_second_before_expiry_the_pending_link_remains_open()
    {
        using var f = new DebtCheckoutFixture(); var view = f.Seed(); view.Checkout.PayOsExpiredAt = Now.ToUnixTimeSeconds() + 1;
        var result = await f.Get(); Assert.Equal("Pending", result.Status); Projected(result, view);
        Assert.Single(f.Gateway.Polls); f.ReadOnly();
    }

}

[Trait("ProductionMethod", "RetailerDebtPayOsService.ListPendingAsync(Guid retailerUserId, CancellationToken cancellationToken)")]
public sealed class DebtCheckoutListTests
{
    [Fact, Trait("CaseId", "DEBT-LIST-01"), Trait("Classification", "N")]
    public async Task Open_pending_checkout_is_projected_after_reconciliation()
    {
        using var f = new DebtCheckoutFixture(); var view = f.Seed(); f.Store.Pending = [view.Checkout];
        var result = await f.List(); Projected(Assert.Single(result), view); Assert.Equal(123456L, Assert.Single(f.Gateway.Polls));
        var query = Assert.Single(f.Store.Calls.Where(c => c.Method == "ListPendingForPaymentsAsync"));
        var args = Assert.IsType<(Guid, Guid[]?)>(query.Argument); Assert.Equal(RetailerId, args.Item1); Assert.Null(args.Item2); f.ReadOnly();
    }

    [Fact, Trait("CaseId", "DEBT-LIST-02"), Trait("Classification", "N")]
    public async Task Open_complaint_hides_a_pending_checkout_from_reopen_list()
    {
        using var f = new DebtCheckoutFixture(); var view = f.Seed(); f.Store.Pending = [view.Checkout];
        f.Store.Views[0] = view with { Payments = [Payment() with { HasOpenDispute = true }] };
        Assert.Empty(await f.List()); Assert.Equal("Pending", view.Checkout.Status); Assert.Single(f.Gateway.Polls); f.ReadOnly();
    }

    [Fact, Trait("CaseId", "DEBT-LIST-03"), Trait("Classification", "N")]
    public async Task Provider_cancelled_link_is_persisted_but_omitted_from_open_results()
    {
        using var f = new DebtCheckoutFixture(); var view = f.Seed(); f.Store.Pending = [view.Checkout]; f.Gateway.Status = "CANCELLED";
        Assert.Empty(await f.List()); f.Transition(view, "Cancelled", "PayOS payment-link reconciliation"); Assert.Empty(f.Store.Receipts);
    }

    [Fact, Trait("CaseId", "DEBT-LIST-04"), Trait("Classification", "N")]
    public async Task Paid_provider_link_is_recovered_into_a_receipt_and_omitted_from_open_results()
    {
        using var f = new DebtCheckoutFixture(); var view = f.Seed(); f.Store.Pending = [view.Checkout]; f.Gateway.Status = "PAID";
        Assert.Empty(await f.List()); f.Paid(view, "PAYOS-STATUS-123456", Now);
        Assert.Single(f.Gateway.Polls); Assert.Empty(f.Gateway.Cancels);
    }

    [Fact, Trait("CaseId", "DEBT-LIST-05"), Trait("Classification", "A")]
    public async Task Unlinked_user_is_forbidden_before_pending_lookup()
    {
        using var f = new DebtCheckoutFixture(); f.Store.Retailer = null;
        await f.Error(() => f.List(), "forbidden", "Retailer account was not found for the signed-in user.");
        Assert.Equal("FindRetailerByUserAsync", Assert.Single(f.Store.Calls).Method); Assert.Empty(f.Gateway.Polls); f.ReadOnly();
    }

    [Fact, Trait("CaseId", "DEBT-LIST-06"), Trait("Classification", "A")]
    public async Task Unexpected_provider_failure_propagates_without_recording_a_transition()
    {
        using var f = new DebtCheckoutFixture(); var view = f.Seed(); f.Store.Pending = [view.Checkout];
        var failure = new IOException("provider disconnected"); f.Gateway.PollFailure = failure;
        Assert.Same(failure, await Assert.ThrowsAsync<IOException>(() => f.List()));
        Assert.Equal("Pending", view.Checkout.Status); f.ReadOnly();
    }

    [Fact, Trait("CaseId", "DEBT-LIST-07"), Trait("Classification", "A")]
    public async Task Pending_store_failure_propagates_without_provider_calls()
    {
        using var f = new DebtCheckoutFixture(); var failure = new IOException("pending store failed"); f.Store.ListFailure = failure;
        Assert.Same(failure, await Assert.ThrowsAsync<IOException>(() => f.List())); Assert.Empty(f.Gateway.Polls); f.ReadOnly();
    }

    [Fact, Trait("CaseId", "DEBT-LIST-08"), Trait("Classification", "B")]
    public async Task No_pending_checkouts_returns_an_empty_collection_without_polling()
    {
        using var f = new DebtCheckoutFixture(); Assert.Empty(await f.List());
        Assert.Equal(2, f.Store.Calls.Count); Assert.Empty(f.Gateway.Polls); f.ReadOnly();
    }

    [Fact, Trait("CaseId", "DEBT-LIST-09"), Trait("Classification", "B")]
    public async Task The_exact_expiry_second_excludes_and_expires_the_link()
    {
        using var f = new DebtCheckoutFixture(); var view = f.Seed(); f.Store.Pending = [view.Checkout]; view.Checkout.PayOsExpiredAt = Now.ToUnixTimeSeconds();
        Assert.Empty(await f.List()); f.Transition(view, "Expired", "PayOS payment-link reconciliation");
    }

    [Fact, Trait("CaseId", "DEBT-LIST-10"), Trait("Classification", "B")]
    public async Task One_second_remaining_keeps_the_checkout_in_the_open_list()
    {
        using var f = new DebtCheckoutFixture(); var view = f.Seed(); f.Store.Pending = [view.Checkout]; view.Checkout.PayOsExpiredAt = Now.ToUnixTimeSeconds() + 1;
        Projected(Assert.Single(await f.List()), view); Assert.Single(f.Gateway.Polls); f.ReadOnly();
    }

}

[Trait("ProductionMethod", "RetailerDebtPayOsService.CancelAsync(Guid checkoutId, Guid retailerUserId, CancellationToken cancellationToken)")]
public sealed class DebtCheckoutCancelTests
{
    [Fact, Trait("CaseId", "DEBT-CANCEL-01"), Trait("Classification", "N")]
    public async Task Pending_cancellation_records_actor_audit_and_increments_version_once()
    {
        using var f = new DebtCheckoutFixture(); var view = f.Seed();
        var result = await f.Cancel(); Assert.Equal("Cancelled", result.Status); Projected(result, view);
        f.Transition(view, "Cancelled", "Retailer cancelled pending checkout", User);
        Assert.Equal((123456L, "Retailer replaced the debt payment selection"), Assert.Single(f.Gateway.Cancels));
        Assert.Empty(f.Store.Receipts); Assert.Equal(200m, Assert.Single(view.Payments).Payment.ConfirmedAmount);
    }

    [Fact, Trait("CaseId", "DEBT-CANCEL-02"), Trait("Classification", "N")]
    public async Task An_already_paid_checkout_returns_its_receipt_without_provider_cancellation()
    {
        using var f = new DebtCheckoutFixture(); var view = f.Seed("Paid"); view.Checkout.PaymentReceiptId = ReceiptId;
        var result = await f.Cancel(); Projected(result, view); Assert.Equal(ReceiptId, result.PaymentReceiptId);
        Assert.Empty(f.Gateway.Polls); f.ReadOnly();
    }

    [Fact, Trait("CaseId", "DEBT-CANCEL-03"), Trait("Classification", "N")]
    public async Task Payment_winning_the_cancel_race_is_reconciled_instead_of_overwritten()
    {
        using var f = new DebtCheckoutFixture(); var view = f.Seed(); f.Gateway.BeforeCancel = () => f.Gateway.Status = "PAID";
        f.Gateway.CancelFailure = PaymentOperationException.Gateway("already paid");
        var result = await f.Cancel(); Assert.Equal("Paid", result.Status); Projected(result, view);
        Assert.Equal(2, f.Gateway.Polls.Count); Assert.Single(f.Gateway.Cancels); f.Paid(view, "PAYOS-STATUS-123456", Now);
    }

    [Fact, Trait("CaseId", "DEBT-CANCEL-04"), Trait("Classification", "A")]
    public async Task Another_retailers_checkout_cannot_be_cancelled()
    {
        using var f = new DebtCheckoutFixture(); var view = f.Seed(); view.Checkout.RetailerId = Guid.Parse("92000000-0000-0000-0000-000000000002");
        f.Store.Views[0] = view with { Retailer = new Retailer { Id = view.Checkout.RetailerId, Name = "Other retailer" } };
        await f.Error(() => f.Cancel(), "not_found", "Debt checkout was not found."); Assert.Empty(f.Gateway.Polls); f.ReadOnly();
    }

    [Fact, Trait("CaseId", "DEBT-CANCEL-05"), Trait("Classification", "A")]
    public async Task Unlinked_user_is_rejected_without_a_checkout_lookup()
    {
        using var f = new DebtCheckoutFixture(); f.Seed(); f.Store.Retailer = null;
        await f.Error(() => f.Cancel(), "not_found", "Debt checkout was not found.");
        Assert.Equal("FindRetailerByUserAsync", Assert.Single(f.Store.Calls).Method); Assert.Empty(f.Gateway.Polls); f.ReadOnly();
    }

    [Fact, Trait("CaseId", "DEBT-CANCEL-06"), Trait("Classification", "A")]
    public async Task Provider_cancel_error_is_rethrown_if_reconciliation_still_reports_pending()
    {
        using var f = new DebtCheckoutFixture(); var view = f.Seed(); var failure = PaymentOperationException.Gateway("cannot cancel"); f.Gateway.CancelFailure = failure;
        Assert.Same(failure, await Assert.ThrowsAsync<PaymentOperationException>(() => f.Cancel()));
        Assert.Equal("Pending", view.Checkout.Status); Assert.Equal(2, f.Gateway.Polls.Count); Assert.Single(f.Gateway.Cancels);
        Assert.Equal(0, f.Store.Transactions); Assert.Equal(0, f.Store.Saves); Assert.Empty(f.Store.Audits); Assert.Empty(f.Store.Receipts); f.Tokens();
    }

    [Fact, Trait("CaseId", "DEBT-CANCEL-07"), Trait("Classification", "A")]
    public async Task Transaction_entry_failure_does_not_mutate_the_checkout_after_remote_cancel()
    {
        using var f = new DebtCheckoutFixture(); var view = f.Seed(); var failure = new IOException("transaction unavailable"); f.Store.TransactionFailure = failure;
        Assert.Same(failure, await Assert.ThrowsAsync<IOException>(() => f.Cancel()));
        Assert.Single(f.Gateway.Cancels); Assert.Equal("Pending", view.Checkout.Status); Assert.Equal(2, view.Checkout.Version);
        Assert.Equal(1, f.Store.Transactions); Assert.Equal(0, f.Store.Saves); Assert.Equal(0, f.Store.Clears); Assert.Empty(f.Store.Audits); f.Tokens();
    }

    [Fact, Trait("CaseId", "DEBT-CANCEL-08"), Trait("Classification", "A")]
    public async Task Concurrent_terminal_state_is_not_overwritten_inside_the_cancel_transaction()
    {
        using var f = new DebtCheckoutFixture(); var view = f.Seed(); f.Store.BeforeTransaction = () => { view.Checkout.Status = "Failed"; view.Checkout.Version = 3; view.Checkout.UpdatedAt = Now; };
        var result = await f.Cancel(); Assert.Equal("Failed", result.Status); Assert.Equal(3, view.Checkout.Version); Assert.Equal(Now, result.UpdatedAt);
        Assert.Single(f.Gateway.Cancels); Assert.Equal(1, f.Store.Transactions); Assert.Equal(0, f.Store.Saves);
        Assert.Equal(1, f.Store.Clears); Assert.Empty(f.Store.Audits); Assert.Empty(f.Store.Receipts); f.Tokens();
    }

    [Fact, Trait("CaseId", "DEBT-CANCEL-09"), Trait("Classification", "B")]
    public async Task Expiry_at_the_current_second_returns_expired_without_remote_cancellation()
    {
        using var f = new DebtCheckoutFixture(); var view = f.Seed(); view.Checkout.PayOsExpiredAt = Now.ToUnixTimeSeconds();
        var result = await f.Cancel(); Assert.Equal("Expired", result.Status); f.Transition(view, "Expired", "PayOS payment-link reconciliation");
        Assert.Empty(f.Gateway.Cancels); Assert.Empty(f.Store.Receipts);
    }

    [Fact, Trait("CaseId", "DEBT-CANCEL-10"), Trait("Classification", "B")]
    public async Task A_link_with_one_second_remaining_can_still_be_cancelled()
    {
        using var f = new DebtCheckoutFixture(); var view = f.Seed(); view.Checkout.PayOsExpiredAt = Now.ToUnixTimeSeconds() + 1;
        var result = await f.Cancel(); Assert.Equal("Cancelled", result.Status); Assert.Single(f.Gateway.Cancels);
        f.Transition(view, "Cancelled", "Retailer cancelled pending checkout", User); Assert.Empty(f.Store.Receipts);
    }

}

[Trait("ProductionMethod", "RetailerDebtPayOsService.HandleVerifiedWebhookAsync(PayOsVerifiedWebhook verified, CancellationToken cancellationToken)")]
public sealed class DebtCheckoutWebhookTests
{
    [Fact, Trait("CaseId", "DEBT-WEBHOOK-01"), Trait("Classification", "N")]
    public async Task Verified_success_creates_one_receipt_and_settles_the_snapshotted_balance()
    {
        using var f = new DebtCheckoutFixture(); var view = f.Seed();
        var result = await f.Webhook(Webhook());
        Assert.True(result.Processed); Assert.Equal("Debt checkout was confirmed by payOS.", result.Message);
        Assert.Equal(Assert.Single(f.Store.Receipts).Id, result.PaymentId); f.Paid(view);
        Assert.Contains(f.Store.Calls, c => c.Method == "LockComplaintStateAsync"); Assert.Empty(f.Gateway.Polls); Assert.Empty(f.Gateway.Creates);
    }

    [Fact, Trait("CaseId", "DEBT-WEBHOOK-02"), Trait("Classification", "N")]
    public async Task Persisted_duplicate_webhook_returns_existing_receipt_without_reallocating()
    {
        using var f = new DebtCheckoutFixture(); var view = f.Seed("Paid"); view.Checkout.PayOsReference = "REF-001";
        view.Checkout.WebhookHash = "273c9701adad19c87267f18419eec5f6fec16824bba8a481e82e39756cd1d09d"; view.Checkout.PaymentReceiptId = ReceiptId;
        var payment = Assert.Single(view.Payments).Payment; payment.ConfirmedAmount = 1000m; payment.Status = "Paid";
        var result = await f.Webhook(Webhook()); Assert.True(result.Processed); Assert.Equal(ReceiptId, result.PaymentId);
        Assert.Equal(1000m, payment.ConfirmedAmount); Assert.Equal(4, payment.Version); Assert.Equal(2, view.Checkout.Version);
        Assert.Empty(f.Store.Receipts); Assert.Empty(f.Store.ReceiptAllocations); Assert.Empty(f.Store.Audits);
        Assert.Equal(1, f.Store.Transactions); Assert.Equal(0, f.Store.Saves); Assert.Equal(1, f.Store.Clears); f.Tokens();
    }

    [Fact, Trait("CaseId", "DEBT-WEBHOOK-03"), Trait("Classification", "N")]
    public async Task Unsuccessful_cancel_callback_records_terminal_state_without_allocating()
    {
        using var f = new DebtCheckoutFixture(); var view = f.Seed(); var data = Webhook();
        var result = await f.Webhook(data with { Success = false, Data = data.Data with { Description2 = "CANCELLED by buyer" } });
        Assert.True(result.Processed); Assert.Null(result.PaymentId); Assert.Equal("Debt checkout failure status was recorded.", result.Message);
        Assert.Equal("Cancelled", view.Checkout.Status); Assert.Equal(3, view.Checkout.Version); Assert.Equal(Now, view.Checkout.UpdatedAt);
        Assert.Equal(1, f.Store.Saves); Assert.Empty(f.Store.Receipts); Assert.Empty(f.Store.Audits); Assert.Equal(200m, Assert.Single(view.Payments).Payment.ConfirmedAmount); f.Tokens();
    }

    [Fact, Trait("CaseId", "DEBT-WEBHOOK-04"), Trait("Classification", "A")]
    public async Task Amount_mismatch_is_rejected_before_receipt_or_balance_mutation()
    {
        using var f = new DebtCheckoutFixture(); var view = f.Seed(); var data = Webhook();
        await f.Error(() => f.Webhook(data with { Data = data.Data with { Amount = 799 } }), "conflict", "payOS debt payment amount does not match.");
        Assert.Equal("Pending", view.Checkout.Status); Assert.Equal(200m, Assert.Single(view.Payments).Payment.ConfirmedAmount);
        Assert.Empty(f.Store.Receipts); Assert.Empty(f.Store.Audits); Assert.Equal(0, f.Store.Saves); Assert.Equal(1, f.Store.Transactions); f.Tokens();
    }

    [Fact, Trait("CaseId", "DEBT-WEBHOOK-05"), Trait("Classification", "A")]
    public async Task Non_VND_currency_is_rejected_without_creating_a_receipt()
    {
        using var f = new DebtCheckoutFixture(); var view = f.Seed(); var data = Webhook();
        await f.Error(() => f.Webhook(data with { Data = data.Data with { Currency = "USD" } }), "conflict", "payOS payment currency must be VND.");
        Assert.Equal("Pending", view.Checkout.Status); Assert.Empty(f.Store.Receipts); Assert.Empty(f.Store.Audits); Assert.Equal(0, f.Store.Saves); f.Tokens();
    }

    [Fact, Trait("CaseId", "DEBT-WEBHOOK-06"), Trait("Classification", "A")]
    public async Task A_complaint_opened_after_checkout_blocks_webhook_allocation()
    {
        using var f = new DebtCheckoutFixture(); var view = f.Seed();
        f.Store.Views[0] = view with { Payments = [Payment() with { HasOpenDispute = true }] };
        await f.Error(() => f.Webhook(Webhook()), "conflict", "Đơn công nợ đang có khiếu nại chưa giải quyết. Vui lòng thanh toán sau khi khiếu nại có kết quả.");
        Assert.Empty(f.Store.Receipts); Assert.Empty(f.Store.ReceiptAllocations); Assert.Empty(f.Store.Audits); Assert.Equal(0, f.Store.Saves);
        Assert.Equal("Pending", view.Checkout.Status); f.Tokens();
    }

    [Fact, Trait("CaseId", "DEBT-WEBHOOK-07"), Trait("Classification", "A")]
    public async Task A_changed_collectible_balance_cannot_be_partially_settled_by_an_old_QR()
    {
        using var f = new DebtCheckoutFixture(); var view = f.Seed(); var payment = Assert.Single(view.Payments).Payment; payment.AdjustedAmount = 1100m;
        await f.Error(() => f.Webhook(Webhook()), "conflict", "Số tiền QR không còn khớp toàn bộ dư nợ của đơn. Cần đối soát giao dịch.");
        Assert.Equal(200m, payment.ConfirmedAmount); Assert.Equal(4, payment.Version); Assert.Equal("Pending", view.Checkout.Status);
        Assert.Empty(f.Store.Receipts); Assert.Empty(f.Store.Audits); Assert.Equal(0, f.Store.Saves); f.Tokens();
    }

    [Fact, Trait("CaseId", "DEBT-WEBHOOK-08"), Trait("Classification", "B")]
    public async Task A_seventy_four_character_reference_is_preserved_in_receipt_and_checkout()
    {
        using var f = new DebtCheckoutFixture(); var view = f.Seed(); var data = Webhook(); var reference = new string('r', 74);
        var result = await f.Webhook(data with { Data = data.Data with { Reference = reference } });
        Assert.True(result.Processed); f.Paid(view, reference);
    }

    [Fact, Trait("CaseId", "DEBT-WEBHOOK-09"), Trait("Classification", "B")]
    public async Task A_seventy_five_character_reference_is_rejected_before_ledger_mutation()
    {
        using var f = new DebtCheckoutFixture(); var view = f.Seed(); var data = Webhook();
        await f.Error(() => f.Webhook(data with { Data = data.Data with { Reference = new string('r', 75) } }), "validation_error", "payOS transaction reference is invalid.");
        Assert.Equal("Pending", view.Checkout.Status); Assert.Empty(f.Store.Receipts); Assert.Empty(f.Store.Audits); Assert.Equal(0, f.Store.Saves); f.Tokens();
    }

    [Fact, Trait("CaseId", "DEBT-WEBHOOK-10"), Trait("Classification", "B")]
    public async Task Unsuccessful_callback_at_exact_deadline_records_expired_instead_of_failed()
    {
        using var f = new DebtCheckoutFixture(); var view = f.Seed(); view.Checkout.PayOsExpiredAt = Now.ToUnixTimeSeconds();
        var data = Webhook(); var result = await f.Webhook(data with { Success = false, Data = data.Data with { Description2 = "failed" } });
        Assert.True(result.Processed); Assert.Equal("Expired", view.Checkout.Status); Assert.Equal(3, view.Checkout.Version);
        Assert.Equal(Now, view.Checkout.UpdatedAt); Assert.Null(result.PaymentId); Assert.Equal(1, f.Store.Saves);
        Assert.Empty(f.Store.Receipts); Assert.Empty(f.Store.ReceiptAllocations); Assert.Empty(f.Store.Audits); f.Tokens();
    }

}
