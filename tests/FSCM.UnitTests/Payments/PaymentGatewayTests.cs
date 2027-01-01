using FSCM.Application.Features.Payments;
using FSCM.Domain.Entities;
using static FSCM.UnitTests.Payments.PaymentCoreFixture;

namespace FSCM.UnitTests.Payments;

[Trait("ProductionMethod", "PaymentService.CreatePayOsCheckoutAsync(Guid orderId, CreatePayOsCheckoutData data, Guid actorUserId, string actorRole, CancellationToken cancellationToken)")]
public sealed class PaymentGatewayCheckoutTests
{
    [Fact, Trait("CaseId", "PAYMENT-GATEWAY-CHECKOUT-01"), Trait("Classification", "N")]
    public async Task Initial_checkout_persists_provider_identifiers_and_audited_version()
    {
        using var f = new PaymentCoreFixture(); f.Prepaid(); var result = await f.Checkout(); f.CheckoutCreated(result);
        Assert.Equal(0m, f.View.Payment.ConfirmedAmount); Assert.Equal("PaymentPending", f.View.Order.Status);
    }

    [Fact, Trait("CaseId", "PAYMENT-GATEWAY-CHECKOUT-02"), Trait("Classification", "N")]
    public async Task Existing_pending_checkout_is_reused_before_the_expected_version_guard()
    {
        using var f = new PaymentCoreFixture(); f.Prepaid(); f.Link();
        var result = await f.Checkout(version: 2);
        Assert.Equal(new PayOsCheckoutResult(PaymentId, OrderId, 123456, 1000m, "link-current", "https://checkout.test/current", "qr-current", "PENDING", null, 3), result);
        Assert.Empty(f.Gateway.Creates); Assert.Equal(0, f.Store.Transactions); f.NoWrites();
    }

    [Fact, Trait("CaseId", "PAYMENT-GATEWAY-CHECKOUT-03"), Trait("Classification", "N")]
    public async Task Expired_checkout_is_replaced_with_a_fresh_code_and_preserved_history()
    {
        using var f = new PaymentCoreFixture(); f.Prepaid(); f.Link(); f.View.Payment.PayOsLinkStatus = "EXPIRED";
        f.Store.ExistingCheckouts.Add(new PrepaidPayOsCheckout { PaymentId = PaymentId, OrderCode = 123456, PaymentLinkId = "link-current" });
        var result = await f.Checkout(); f.CheckoutCreated(result, replaced: "link-current");
        Assert.Equal(123456L, Assert.Single(f.Store.ExistingCheckouts).OrderCode); Assert.Equal("link-current", f.Store.ExistingCheckouts[0].PaymentLinkId);
    }

    [Fact, Trait("CaseId", "PAYMENT-GATEWAY-CHECKOUT-04"), Trait("Classification", "A")]
    public async Task Credit_payment_cannot_create_a_prepaid_checkout()
    {
        using var f = new PaymentCoreFixture(); await f.Error(() => f.Checkout(), "conflict", "Only a prepaid order can use payOS checkout."); Assert.Empty(f.Gateway.Creates);
    }

    [Fact, Trait("CaseId", "PAYMENT-GATEWAY-CHECKOUT-05"), Trait("Classification", "A")]
    public async Task Sales_outside_the_order_scope_cannot_create_a_checkout()
    {
        using var f = new PaymentCoreFixture(); f.Prepaid(); f.Store.CanView = false;
        await f.Error(() => f.Checkout(role: "Sales"), "forbidden", "You cannot create a checkout for this payment."); Assert.Empty(f.Gateway.Creates);
    }

    [Fact, Trait("CaseId", "PAYMENT-GATEWAY-CHECKOUT-06"), Trait("Classification", "A")]
    public async Task Already_paid_prepaid_order_cannot_create_another_checkout()
    {
        using var f = new PaymentCoreFixture(); f.Prepaid(); f.View.Payment.Status = "Paid"; f.View.Payment.ConfirmedAmount = 1000m;
        f.View.Payment.PaidDate = Today.AddDays(-1); f.View.Payment.CollectionMethod = "BankTransfer";
        await f.Error(() => f.Checkout(), "conflict", "Payment was already collected in full."); Assert.Empty(f.Gateway.Creates);
    }

    [Fact, Trait("CaseId", "PAYMENT-GATEWAY-CHECKOUT-07"), Trait("Classification", "B")]
    public async Task One_version_behind_is_rejected_before_link_creation()
    {
        using var f = new PaymentCoreFixture(); f.Prepaid(); await f.Error(() => f.Checkout(version: 2), "conflict", "Payment version is 3; refresh and retry."); Assert.Empty(f.Gateway.Creates);
    }

    [Fact, Trait("CaseId", "PAYMENT-GATEWAY-CHECKOUT-08"), Trait("Classification", "B")]
    public async Task One_whole_VND_can_create_a_checkout_without_rounding()
    {
        using var f = new PaymentCoreFixture(); f.Prepaid(); f.View.Payment.Amount = 1m; f.View.Payment.AdjustedAmount = 1m; f.View.Order.FinalAmount = 1m;
        var result = await f.Checkout(); f.CheckoutCreated(result, 1);
    }

    [Fact, Trait("CaseId", "PAYMENT-GATEWAY-CHECKOUT-09"), Trait("Classification", "B")]
    public async Task One_cent_fraction_is_rejected_instead_of_rounding_the_provider_amount()
    {
        using var f = new PaymentCoreFixture(); f.Prepaid(); f.View.Payment.Amount = 1000.01m; f.View.Payment.AdjustedAmount = 1000.01m; f.View.Order.FinalAmount = 1000.01m;
        await f.Error(() => f.Checkout(), "validation_error", "payOS requires a positive whole-number VND amount."); Assert.Empty(f.Gateway.Creates);
    }

    [Fact, Trait("CaseId", "PAYMENT-GATEWAY-CHECKOUT-10"), Trait("Classification", "B")]
    public async Task Provider_amount_one_VND_above_requested_amount_is_rejected_before_any_write()
    {
        using var f = new PaymentCoreFixture(); f.Prepaid(); f.Gateway.InconsistentAmount = true;
        await f.Error(() => f.Checkout(), "payment_gateway_error", "payOS returned an inconsistent payment link.");
        Assert.Equal(1000L, Assert.Single(f.Gateway.Creates).Amount); Assert.Equal(0, f.Store.Transactions);
    }

}

[Trait("ProductionMethod", "PaymentService.HandlePayOsWebhookAsync(PayOsWebhookEnvelope webhook, CancellationToken cancellationToken)")]
public sealed class PaymentGatewayWebhookTests
{
    [Fact, Trait("CaseId", "PAYMENT-GATEWAY-WEBHOOK-01"), Trait("Classification", "N")]
    public async Task Verified_full_transfer_is_recorded_and_updates_prepaid_payment_without_issuing_a_manual_receipt()
    {
        using var f = new PaymentCoreFixture(); f.Prepaid(); f.Link(); var input = WebhookInput();
        var result = await f.Webhook(input); f.Transferred(result); Assert.Equal("Payment was confirmed by payOS.", result.Message);
        Assert.Equal(input, Assert.Single(f.Gateway.Verifications)); var p = f.View.Payment;
        Assert.Equal("Paid", p.Status); Assert.Equal(1000m, p.ConfirmedAmount); Assert.Equal(Today.AddDays(-1), p.PaidDate);
        Assert.Equal("BankTransfer", p.CollectionMethod); Assert.Equal("payos:REF-001", p.OperationKey); Assert.Equal("PAID", p.PayOsLinkStatus);
        Assert.Equal("REF-001", p.PayOsReference); Assert.Equal("cc87106358fd4d7e0def66becd125095dfb2d65b30191341f56570eb66a1fa7e", p.PayOsWebhookHash);
        Assert.Equal(p.PayOsWebhookHash, p.RequestHash); Assert.Null(p.ConfirmedByUserId); Assert.Equal(Now.AddMinutes(-1), p.ConfirmedAt);
        Assert.Equal("payOS xác nhận đã nhận đủ tiền", p.Note); Assert.Equal(4, p.Version); Assert.Equal(Now, p.UpdatedAt);
        var audit = Assert.Single(f.Store.Audits); Assert.Equal("PayOsPaymentConfirmed", audit.Action); Assert.Null(audit.UserAccountId);
        Assert.Equal(PaymentId, audit.EntityId); Assert.Equal("Payment", audit.EntityName); Assert.Equal(Now, audit.CreatedAt); Assert.Equal(p.Note, audit.Reason);
        using var old = System.Text.Json.JsonDocument.Parse(audit.OldValues!); using var current = System.Text.Json.JsonDocument.Parse(audit.NewValues!);
        Assert.Equal("Unpaid", old.RootElement.GetProperty("Status").GetString()); Assert.Equal(0m, old.RootElement.GetProperty("ConfirmedAmount").GetDecimal());
        Assert.Equal("Paid", current.RootElement.GetProperty("Status").GetString()); Assert.Equal(1000m, current.RootElement.GetProperty("ConfirmedAmount").GetDecimal()); Assert.Equal(4, current.RootElement.GetProperty("Version").GetInt32());
    }

    [Fact, Trait("CaseId", "PAYMENT-GATEWAY-WEBHOOK-02"), Trait("Classification", "N")]
    public async Task Persisted_matching_transfer_replay_does_not_allocate_or_increment_the_payment_again()
    {
        using var f = new PaymentCoreFixture(); f.Prepaid(); f.Link(); f.SeedTransfer(reason: null);
        f.View.Payment.Status = "Paid"; f.View.Payment.ConfirmedAmount = 1000m; f.View.Payment.Version = 4;
        f.View.Payment.PaidDate = Today.AddDays(-1); f.View.Payment.CollectionMethod = "BankTransfer"; f.View.Payment.PayOsLinkStatus = "PAID";
        f.View.Payment.PayOsReference = "REF-001"; f.View.Payment.PayOsWebhookHash = "cc87106358fd4d7e0def66becd125095dfb2d65b30191341f56570eb66a1fa7e";
        var result = await f.Webhook(); Assert.True(result.Processed); Assert.Equal(PaymentId, result.PaymentId); Assert.Equal("Payment webhook was already processed.", result.Message);
        Assert.Equal(1000m, f.View.Payment.ConfirmedAmount); Assert.Equal(4, f.View.Payment.Version); Assert.Equal(1, f.Store.Transactions); f.NoWrites();
    }

    [Fact, Trait("CaseId", "PAYMENT-GATEWAY-WEBHOOK-03"), Trait("Classification", "N")]
    public async Task Verified_transfer_without_any_current_or_historical_checkout_is_not_processed()
    {
        using var f = new PaymentCoreFixture(); f.Prepaid(); f.Link(); var input = WebhookInput();
        var result = await f.Webhook(input with { Data = input.Data with { OrderCode = 987654, PaymentLinkId = "unknown-link" } });
        Assert.False(result.Processed); Assert.Null(result.PaymentId); Assert.Equal("Webhook was verified but does not match an FSCM payment.", result.Message);
        Assert.Equal(1, f.Store.Transactions); Assert.Contains(f.Store.Calls, c => c.Method == "FindByPayOsLinkIdAsync"); f.NoWrites();
    }

    [Fact, Trait("CaseId", "PAYMENT-GATEWAY-WEBHOOK-04"), Trait("Classification", "N")]
    public async Task Transfer_for_a_replaced_link_is_recorded_for_Finance_without_paying_the_current_link()
    {
        using var f = new PaymentCoreFixture(); f.Prepaid(); f.Link(); f.View.Payment.PayOsOrderCode = 654321; f.View.Payment.PayOsPaymentLinkId = "link-newer";
        f.Store.ExistingCheckouts.Add(new PrepaidPayOsCheckout { PaymentId = PaymentId, OrderCode = 123456, PaymentLinkId = "link-current" });
        var result = await f.Webhook(); f.Transferred(result, exception: "CheckoutMismatch");
        Assert.Equal("Payment transfer was recorded for Finance reconciliation.", result.Message); Assert.Equal(0m, f.View.Payment.ConfirmedAmount);
        Assert.Equal("Unpaid", f.View.Payment.Status); Assert.Equal(3, f.View.Payment.Version); Assert.Equal("link-newer", f.View.Payment.PayOsPaymentLinkId); Assert.Empty(f.Store.Audits);
    }

    [Fact, Trait("CaseId", "PAYMENT-GATEWAY-WEBHOOK-05"), Trait("Classification", "N")]
    public async Task Transfer_to_a_cancelled_order_is_kept_for_Finance_without_reopening_the_obligation()
    {
        using var f = new PaymentCoreFixture(); f.Prepaid(); f.Link(); f.View.Payment.Status = "Cancelled"; f.View.Order.Status = "Cancelled";
        var result = await f.Webhook(); f.Transferred(result, exception: "OrderCancelled");
        Assert.Equal("Cancelled", f.View.Payment.Status); Assert.Equal(0m, f.View.Payment.ConfirmedAmount); Assert.Equal(3, f.View.Payment.Version); Assert.Empty(f.Store.Audits);
    }

    [Fact, Trait("CaseId", "PAYMENT-GATEWAY-WEBHOOK-06"), Trait("Classification", "A")]
    public async Task Gateway_verification_failure_propagates_before_any_store_access()
    {
        using var f = new PaymentCoreFixture(); var failure = PaymentOperationException.Validation("Invalid webhook signature"); f.Gateway.VerifyFailure = failure;
        Assert.Same(failure, await Assert.ThrowsAsync<PaymentOperationException>(() => f.Webhook())); Assert.Single(f.Gateway.Verifications); Assert.Empty(f.Store.Calls); f.NoWrites();
    }

    [Fact, Trait("CaseId", "PAYMENT-GATEWAY-WEBHOOK-07"), Trait("Classification", "A")]
    public async Task Reused_transfer_reference_with_different_amount_is_rejected_before_changes()
    {
        using var f = new PaymentCoreFixture(); f.Prepaid(); f.Link(); var prior = f.SeedTransfer("AmountOrCurrencyMismatch"); prior.Amount = 999;
        await f.Error(() => f.Webhook(), "validation_error", "payOS transaction reference has inconsistent details.");
        Assert.Equal(999L, prior.Amount); Assert.Equal(0m, f.View.Payment.ConfirmedAmount); Assert.Equal(1, f.Store.Transactions);
    }

    [Fact, Trait("CaseId", "PAYMENT-GATEWAY-WEBHOOK-08"), Trait("Classification", "B")]
    public async Task Seventy_four_character_reference_is_preserved_in_the_transfer_and_payment()
    {
        using var f = new PaymentCoreFixture(); f.Prepaid(); f.Link(); var input = WebhookInput(); var reference = new string('r', 74);
        var result = await f.Webhook(input with { Data = input.Data with { Reference = reference } }); f.Transferred(result, reference);
        Assert.Equal(reference, f.View.Payment.PayOsReference); Assert.Equal(1000m, f.View.Payment.ConfirmedAmount); Assert.Equal("Paid", f.View.Payment.Status);
    }

    [Fact, Trait("CaseId", "PAYMENT-GATEWAY-WEBHOOK-09"), Trait("Classification", "B")]
    public async Task Seventy_five_character_reference_is_rejected_before_transaction()
    {
        using var f = new PaymentCoreFixture(); var input = WebhookInput();
        await f.Error(() => f.Webhook(input with { Data = input.Data with { Reference = new string('r', 75) } }), "validation_error", "payOS transaction reference is invalid.");
        Assert.Empty(f.Store.Calls); Assert.Single(f.Gateway.Verifications);
    }

    [Fact, Trait("CaseId", "PAYMENT-GATEWAY-WEBHOOK-10"), Trait("Classification", "B")]
    public async Task Zero_transfer_amount_is_rejected_after_verification_but_before_store_access()
    {
        using var f = new PaymentCoreFixture(); var input = WebhookInput();
        await f.Error(() => f.Webhook(input with { Data = input.Data with { Amount = 0 } }), "validation_error", "payOS transaction details are invalid."); Assert.Empty(f.Store.Calls);
    }

}

[Trait("ProductionMethod", "PaymentService.ResolvePayOsReconciliationAsync(string reference, string note, string evidenceReference, Guid actorUserId, CancellationToken cancellationToken)")]
public sealed class PaymentGatewayResolveTests
{
    [Fact, Trait("CaseId", "PAYMENT-GATEWAY-RESOLVE-01"), Trait("Classification", "N")]
    public async Task Finance_resolution_trims_note_and_evidence_and_records_actor_timestamp_and_audit()
    {
        using var f = new PaymentCoreFixture(); var transfer = f.SeedTransfer();
        await f.Resolve(); f.Resolved(transfer); Assert.Equal(("REF-001", true), Assert.IsType<(string, bool)>(f.Store.Calls.Single(c => c.Method == "FindPrepaidPayOsTransferAsync").Argument));
        Assert.Equal(200m, f.View.Payment.ConfirmedAmount); Assert.Equal(3, f.View.Payment.Version);
    }

    [Fact, Trait("CaseId", "PAYMENT-GATEWAY-RESOLVE-02"), Trait("Classification", "N")]
    public async Task Identical_resolution_replays_without_overwriting_original_resolution_time()
    {
        using var f = new PaymentCoreFixture(); var transfer = f.SeedTransfer(); transfer.ResolvedAt = Now.AddMinutes(-1);
        transfer.ResolvedByUserId = Actor; transfer.ResolutionNote = "done"; transfer.EvidenceReference = "EV-001";
        await f.Resolve(); Assert.Equal(Now.AddMinutes(-1), transfer.ResolvedAt); Assert.Equal(Actor, transfer.ResolvedByUserId);
        Assert.Equal(1, f.Store.Transactions); f.NoWrites();
    }

    [Fact, Trait("CaseId", "PAYMENT-GATEWAY-RESOLVE-03"), Trait("Classification", "A")]
    public async Task Unknown_transfer_returns_not_found_without_writes()
    {
        using var f = new PaymentCoreFixture(); await f.Error(() => f.Resolve(), "not_found", "Không tìm thấy giao dịch cần đối soát."); Assert.Equal(1, f.Store.Transactions);
    }

    [Fact, Trait("CaseId", "PAYMENT-GATEWAY-RESOLVE-04"), Trait("Classification", "A")]
    public async Task Different_resolution_cannot_overwrite_an_already_resolved_transfer()
    {
        using var f = new PaymentCoreFixture(); var transfer = f.SeedTransfer(); transfer.ResolvedAt = Now.AddMinutes(-1);
        transfer.ResolvedByUserId = Actor; transfer.ResolutionNote = "previous result"; transfer.EvidenceReference = "EV-OLD";
        await f.Error(() => f.Resolve(), "conflict", "Giao dịch này đã được đối soát."); Assert.Equal("previous result", transfer.ResolutionNote); Assert.Equal("EV-OLD", transfer.EvidenceReference);
    }

    [Fact, Trait("CaseId", "PAYMENT-GATEWAY-RESOLVE-05"), Trait("Classification", "B")]
    public async Task Seventy_four_character_reference_is_accepted_without_shortening()
    {
        using var f = new PaymentCoreFixture(); var reference = new string('r', 74); var transfer = f.SeedTransfer(reference: reference);
        await f.Resolve(reference); f.Resolved(transfer); Assert.Equal(reference, transfer.Reference);
    }

    [Fact, Trait("CaseId", "PAYMENT-GATEWAY-RESOLVE-06"), Trait("Classification", "B")]
    public async Task Seventy_five_character_reference_is_rejected_before_lookup()
    {
        using var f = new PaymentCoreFixture(); await f.Error(() => f.Resolve(new string('r', 75)), "validation_error", "Mã giao dịch payOS không hợp lệ."); Assert.Empty(f.Store.Calls);
    }

    [Fact, Trait("CaseId", "PAYMENT-GATEWAY-RESOLVE-07"), Trait("Classification", "B")]
    public async Task Five_hundred_note_characters_are_kept_after_trimming()
    {
        using var f = new PaymentCoreFixture(); var transfer = f.SeedTransfer(); var note = new string('n', 500);
        await f.Resolve(note: "  " + note + "  "); f.Resolved(transfer, note);
    }

    [Fact, Trait("CaseId", "PAYMENT-GATEWAY-RESOLVE-08"), Trait("Classification", "B")]
    public async Task Five_hundred_and_one_note_characters_are_rejected_before_lookup()
    {
        using var f = new PaymentCoreFixture(); await f.Error(() => f.Resolve(note: new string('n', 501)), "validation_error", "Kết quả và chứng từ tối đa 500 ký tự mỗi mục."); Assert.Empty(f.Store.Calls);
    }

    [Fact, Trait("CaseId", "PAYMENT-GATEWAY-RESOLVE-09"), Trait("Classification", "B")]
    public async Task Five_hundred_evidence_characters_are_kept_after_trimming()
    {
        using var f = new PaymentCoreFixture(); var transfer = f.SeedTransfer(); var evidence = new string('e', 500);
        await f.Resolve(evidence: "  " + evidence + "  "); f.Resolved(transfer, evidence: evidence);
    }

    [Fact, Trait("CaseId", "PAYMENT-GATEWAY-RESOLVE-10"), Trait("Classification", "B")]
    public async Task Five_hundred_and_one_evidence_characters_are_rejected_before_lookup()
    {
        using var f = new PaymentCoreFixture(); await f.Error(() => f.Resolve(evidence: new string('e', 501)), "validation_error", "Kết quả và chứng từ tối đa 500 ký tự mỗi mục."); Assert.Empty(f.Store.Calls);
    }

}
