using FSCM.Application.Features.Refunds;
using FSCM.Domain.Entities;
using static FSCM.UnitTests.Refunds.RefundFixture;
using static FSCM.UnitTests.Payments.PaymentCoreFixture;

namespace FSCM.UnitTests.Refunds;

[Trait("ProductionMethod", "RefundService.CreateAsync(CreateRefundData data, string operationKey, Guid actorUserId, string actorRole, CancellationToken cancellationToken)")]
public sealed class RefundCreateTests
{
    [Fact, Trait("CaseId", "REFUND-CREATE-01"), Trait("Classification", "N")]
    public async Task Unlinked_refund_reserves_the_remaining_obligation_and_updates_ledger_version()
    {
        using var f = new RefundFixture(); var result = await f.Create(); f.Created(result);
        Assert.Equal((OrderId, true), Assert.IsType<(Guid, bool)>(f.Payments.Calls.Single(c => c.Method == "FindByOrderAsync").Argument));
        Assert.Equal(PaymentId, f.Store.Calls.Single(c => c.Method == "TotalsAsync").Argument); Assert.DoesNotContain(f.Payments.Calls, c => c.Method == "CanViewAsync");
    }

    [Fact, Trait("CaseId", "REFUND-CREATE-02"), Trait("Classification", "N")]
    public async Task Matching_create_request_replays_without_rechecking_actor_or_locking_the_ledger()
    {
        using var f = new RefundFixture(); var refund = f.Seed(); refund.CreateOperationKey = "refund-create";
        var result = await f.Create(actor: Admin, role: "Admin"); f.Result(result, refund, 150m, 25m, 175m); f.NoWrites();
        Assert.Equal(Actor, result.CreatedByUserId); Assert.Empty(f.Payments.Calls); Assert.Equal(3, f.Payments.Ledger!.Payment.Version);
    }

    [Fact, Trait("CaseId", "REFUND-CREATE-03"), Trait("Classification", "N")]
    public async Task Approved_financial_claim_can_create_a_refund_inside_its_remaining_adjustment()
    {
        using var f = new RefundFixture(); f.Store.Claim = new(ClaimId, OrderId, true, "FinancialAdjustment", 150m, 50m);
        var result = await f.Create(Input(80m) with { ReceiptDiscrepancyId = ClaimId });
        f.Created(result, 80m, "add2e5120cd04c3a176ec95f6a7269ef9b2eb575a9f48f2d02f0c63ca7288837", ClaimId);
        Assert.Equal(ClaimId, f.Store.Calls.Single(c => c.Method == "FindClaimSourceAsync").Argument);
    }

    [Fact, Trait("CaseId", "REFUND-CREATE-04"), Trait("Classification", "A")]
    public async Task Claim_from_another_order_cannot_fund_this_refund()
    {
        using var f = new RefundFixture(); f.Store.Claim = new(ClaimId, Guid.NewGuid(), true, "FinancialAdjustment", 150m, 50m);
        await f.Error(() => f.Create(Input() with { ReceiptDiscrepancyId = ClaimId }), "validation_error", "The claim does not belong to this order."); Assert.Equal(3, f.Payments.Ledger!.Payment.Version);
    }

    [Fact, Trait("CaseId", "REFUND-CREATE-05"), Trait("Classification", "A")]
    public async Task A_nonfinancial_claim_resolution_cannot_authorize_a_refund()
    {
        using var f = new RefundFixture(); f.Store.Claim = new(ClaimId, OrderId, true, "Replacement", 150m, 50m);
        await f.Error(() => f.Create(Input() with { ReceiptDiscrepancyId = ClaimId }), "conflict", "Only an approved financial adjustment can be refunded."); Assert.Equal(3, f.Payments.Ledger!.Payment.Version);
    }

    [Fact, Trait("CaseId", "REFUND-CREATE-06"), Trait("Classification", "B")]
    public async Task One_cent_refund_is_accepted_without_rounding_it_away()
    {
        using var f = new RefundFixture(); var result = await f.Create(Input(0.01m));
        f.Created(result, 0.01m, "f5eafad271ef8b873aee02341c7f51ba833010052e96905f15ac5bb7c8f6fd4d");
    }

    [Fact, Trait("CaseId", "REFUND-CREATE-07"), Trait("Classification", "B")]
    public async Task Zero_amount_is_rejected_before_operation_key_lookup()
    {
        using var f = new RefundFixture(); await f.Error(() => f.Create(Input(0m)), "validation_error", "Refund amount must be positive with at most two decimal places."); Assert.Empty(f.Store.Calls); Assert.Empty(f.Payments.Calls);
    }

    [Fact, Trait("CaseId", "REFUND-CREATE-08"), Trait("Classification", "B")]
    public async Task One_cent_above_the_unreserved_refund_obligation_is_rejected()
    {
        using var f = new RefundFixture(); await f.Error(() => f.Create(Input(125.01m)), "conflict", "Refund exceeds available refund obligation of 125 VND."); Assert.Equal(3, f.Payments.Ledger!.Payment.Version);
    }

    [Fact, Trait("CaseId", "REFUND-CREATE-09"), Trait("Classification", "B")]
    public async Task One_cent_above_the_claim_remainder_is_rejected_even_when_global_budget_is_available()
    {
        using var f = new RefundFixture(); f.Store.Claim = new(ClaimId, OrderId, true, "FinancialAdjustment", 150m, 50m);
        await f.Error(() => f.Create(Input(100.01m) with { ReceiptDiscrepancyId = ClaimId }), "conflict", "Refund exceeds the claim adjustment; 100 VND remains."); Assert.Equal(3, f.Payments.Ledger!.Payment.Version);
    }

    [Fact, Trait("CaseId", "REFUND-CREATE-10"), Trait("Classification", "B")]
    public async Task Recipient_with_two_hundred_and_one_characters_is_rejected_before_store_access()
    {
        using var f = new RefundFixture(); await f.Error(() => f.Create(Input() with { Recipient = new string('a', 201) }), "validation_error", "Recipient is required and cannot exceed 200 characters."); Assert.Empty(f.Store.Calls); Assert.Empty(f.Payments.Calls);
    }

}

[Trait("ProductionMethod", "RefundService.SubmitEvidenceAsync(Guid id, SubmitRefundEvidenceData data, string operationKey, Guid actorUserId, string actorRole, CancellationToken cancellationToken)")]
public sealed class RefundEvidenceTests
{
    [Fact, Trait("CaseId", "REFUND-EVIDENCE-01"), Trait("Classification", "N")]
    public async Task Pending_refund_receives_trimmed_evidence_and_enters_AwaitingVerification()
    {
        using var f = new RefundFixture(); var refund = f.Seed(); var result = await f.Submit(); f.Submitted(result, refund);
        Assert.Equal(3, f.Payments.Ledger!.Payment.Version); Assert.DoesNotContain(f.Payments.Calls, c => c.Method == "CanViewAsync");
    }

    [Fact, Trait("CaseId", "REFUND-EVIDENCE-02"), Trait("Classification", "N")]
    public async Task Rejected_evidence_can_be_resubmitted_and_clears_the_old_verification_outcome()
    {
        using var f = new RefundFixture(); var refund = f.Seed("EvidenceRejected");
        var result = await f.Submit(Evidence(2)); f.Submitted(result, refund, 3, "d78c99fab7261e6956a9cc68924795730d122d8d12daf9dd7fe37d91ec40e9c3");
    }

    [Fact, Trait("CaseId", "REFUND-EVIDENCE-03"), Trait("Classification", "N")]
    public async Task Matching_evidence_key_replays_the_saved_state_without_version_or_audit_changes()
    {
        using var f = new RefundFixture(); var refund = f.Seed("AwaitingVerification"); refund.EvidenceOperationKey = "refund-evidence"; refund.EvidenceRequestHash = EvidenceHash;
        refund.TransferredAt = Now.AddHours(-1); refund.TransactionReference = "FT-001"; refund.EvidenceReference = "EV-001"; refund.SubmittedAt = Now.AddMinutes(-30);
        var result = await f.Submit(); f.Result(result, refund, 150m, 25m, 175m); Assert.Equal(1, result.Version); Assert.Equal(Now.AddMinutes(-30), result.SubmittedAt); f.NoWrites(); Assert.Empty(f.Payments.Calls);
    }

    [Fact, Trait("CaseId", "REFUND-EVIDENCE-04"), Trait("Classification", "A")]
    public async Task Completed_refund_cannot_receive_another_transfer_evidence_submission()
    {
        using var f = new RefundFixture(); var refund = f.Seed("Refunded");
        await f.Error(() => f.Submit(Evidence(2)), "conflict", "Only a pending or evidence-rejected refund can receive transfer evidence."); Assert.Equal("Refunded", refund.Status); Assert.Equal(2, refund.Version);
    }

    [Fact, Trait("CaseId", "REFUND-EVIDENCE-05"), Trait("Classification", "A")]
    public async Task Stale_evidence_version_is_rejected_before_mutating_the_refund()
    {
        using var f = new RefundFixture(); var refund = f.Seed(); await f.Error(() => f.Submit(Evidence(1)), "conflict", "Refund version is 0; refresh and retry."); Assert.Equal("PendingRefund", refund.Status); Assert.Null(refund.SubmittedAt);
    }

    [Fact, Trait("CaseId", "REFUND-EVIDENCE-06"), Trait("Classification", "B")]
    public async Task Transfer_at_the_current_instant_is_accepted()
    {
        using var f = new RefundFixture(); var refund = f.Seed(); var result = await f.Submit(Evidence() with { TransferredAt = Now });
        f.Submitted(result, refund, hash: "43716b201309f1340c514cf4945a8f4305cb5571abcde510ecf73d749b6401aa", transferred: Now);
    }

    [Fact, Trait("CaseId", "REFUND-EVIDENCE-07"), Trait("Classification", "B")]
    public async Task Transfer_one_tick_in_the_future_is_rejected_before_lookup()
    {
        using var f = new RefundFixture(); await f.Error(() => f.Submit(Evidence() with { TransferredAt = Now.AddTicks(1) }), "validation_error", "Transfer date cannot be in the future."); Assert.Empty(f.Store.Calls); Assert.Empty(f.Payments.Calls);
    }

    [Fact, Trait("CaseId", "REFUND-EVIDENCE-08"), Trait("Classification", "B")]
    public async Task Exactly_one_hundred_transaction_reference_characters_are_preserved()
    {
        using var f = new RefundFixture(); var refund = f.Seed(); var transaction = new string('T', 100);
        var result = await f.Submit(Evidence() with { TransactionReference = transaction });
        f.Submitted(result, refund, hash: "c4740311bf46228f341d2d6c4d5ceb9175a4d57b2c5bfbd61c6b2abb9f30af16", transaction: transaction);
    }

    [Fact, Trait("CaseId", "REFUND-EVIDENCE-09"), Trait("Classification", "B")]
    public async Task One_hundred_and_one_transaction_reference_characters_are_rejected()
    {
        using var f = new RefundFixture(); await f.Error(() => f.Submit(Evidence() with { TransactionReference = new string('T', 101) }), "validation_error", "Transaction reference is required and cannot exceed 100 characters."); Assert.Empty(f.Store.Calls);
    }

    [Fact, Trait("CaseId", "REFUND-EVIDENCE-10"), Trait("Classification", "B")]
    public async Task Five_hundred_and_one_evidence_reference_characters_are_rejected()
    {
        using var f = new RefundFixture(); await f.Error(() => f.Submit(Evidence() with { EvidenceReference = new string('e', 501) }), "validation_error", "Evidence reference is required and cannot exceed 500 characters."); Assert.Empty(f.Store.Calls);
    }

}

[Trait("ProductionMethod", "RefundService.VerifyAsync(Guid id, VerifyRefundData data, string operationKey, Guid actorUserId, string actorRole, CancellationToken cancellationToken)")]
public sealed class RefundVerifyTests
{
    [Fact, Trait("CaseId", "REFUND-VERIFY-01"), Trait("Classification", "N")]
    public async Task Independent_admin_approval_marks_Refunded_and_reconciles_parent_after_save()
    {
        using var f = new RefundFixture(); var refund = f.Seed("AwaitingVerification"); f.Payments.Ledger!.Order.ParentSalesOrderId = Parent;
        var result = await f.Verify(); f.Verified(result, refund, parent: true); Assert.Equal(Actor, refund.SubmittedByUserId);
    }

    [Fact, Trait("CaseId", "REFUND-VERIFY-02"), Trait("Classification", "N")]
    public async Task Rejection_preserves_evidence_and_keeps_the_refund_obligation_open()
    {
        using var f = new RefundFixture(); var refund = f.Seed("AwaitingVerification"); var result = await f.Verify(new(1, false, "  rejected  "));
        f.Verified(result, refund, false, note: "rejected", hash: RejectedHash); Assert.Null(result.VerifiedAt); Assert.Null(result.VerifiedByUserId);
    }

    [Fact, Trait("CaseId", "REFUND-VERIFY-03"), Trait("Classification", "N")]
    public async Task Admin_can_verify_evidence_that_the_same_admin_submitted()
    {
        using var f = new RefundFixture(); var refund = f.Seed("AwaitingVerification"); refund.SubmittedByUserId = Admin;
        var result = await f.Verify(); f.Verified(result, refund); Assert.Equal(Admin, result.SubmittedByUserId); Assert.Equal(Admin, result.VerifiedByUserId);
    }

    [Fact, Trait("CaseId", "REFUND-VERIFY-04"), Trait("Classification", "N")]
    public async Task Matching_verification_key_replays_without_refunding_or_reconciling_parent_again()
    {
        using var f = new RefundFixture(); var refund = f.Seed("Refunded"); refund.VerificationOperationKey = "refund-verify"; f.Payments.Ledger!.Order.ParentSalesOrderId = Parent;
        var result = await f.Verify(); f.Result(result, refund, 50m, 125m, 75m); Assert.Equal(2, result.Version); Assert.Equal(Now.AddMinutes(-1), result.VerifiedAt); f.NoWrites(); Assert.Empty(f.Payments.Calls);
    }

    [Fact, Trait("CaseId", "REFUND-VERIFY-05"), Trait("Classification", "A")]
    public async Task Operator_cannot_verify_the_same_evidence_they_submitted()
    {
        using var f = new RefundFixture(); var refund = f.Seed("AwaitingVerification");
        await f.Error(() => f.Verify(actor: Actor, role: "Operator"), "forbidden", "The evidence submitter cannot verify the same refund."); Assert.Equal("AwaitingVerification", refund.Status); Assert.Null(refund.VerifiedAt);
    }

    [Fact, Trait("CaseId", "REFUND-VERIFY-06"), Trait("Classification", "A")]
    public async Task Pending_refund_without_submitted_evidence_cannot_be_verified()
    {
        using var f = new RefundFixture(); var refund = f.Seed();
        await f.Error(() => f.Verify(new(0, true, "approved")), "conflict", "Only a refund awaiting verification can be verified."); Assert.Equal("PendingRefund", refund.Status);
    }

    [Fact, Trait("CaseId", "REFUND-VERIFY-07"), Trait("Classification", "A")]
    public async Task Rejection_requires_a_nonblank_note_before_any_store_query()
    {
        using var f = new RefundFixture(); await f.Error(() => f.Verify(new(1, false, "  ")), "validation_error", "A rejection note is required so the Operator can correct the evidence."); Assert.Empty(f.Store.Calls); Assert.Empty(f.Payments.Calls);
    }

    [Fact, Trait("CaseId", "REFUND-VERIFY-08"), Trait("Classification", "B")]
    public async Task One_version_behind_cannot_verify_the_refund()
    {
        using var f = new RefundFixture(); var refund = f.Seed("AwaitingVerification");
        await f.Error(() => f.Verify(new(0, true, "approved")), "conflict", "Refund version is 1; refresh and retry."); Assert.Equal("AwaitingVerification", refund.Status); Assert.Equal(1, refund.Version);
    }

    [Fact, Trait("CaseId", "REFUND-VERIFY-09"), Trait("Classification", "B")]
    public async Task Five_hundred_verification_note_characters_are_accepted_after_trimming()
    {
        using var f = new RefundFixture(); var refund = f.Seed("AwaitingVerification"); var note = new string('n', 500);
        var result = await f.Verify(new(1, true, "  " + note + "  ")); f.Verified(result, refund, note: note, hash: "b9103c43ab4ac375d30c2b36322318c83a4dcb0ad14a0bdd1b25cf2773c397c8");
    }

    [Fact, Trait("CaseId", "REFUND-VERIFY-10"), Trait("Classification", "B")]
    public async Task Five_hundred_and_one_verification_note_characters_are_rejected()
    {
        using var f = new RefundFixture(); await f.Error(() => f.Verify(new(1, true, new string('n', 501))), "validation_error", "Value cannot exceed 500 characters."); Assert.Empty(f.Store.Calls); Assert.Empty(f.Payments.Calls);
    }

}

[Trait("ProductionMethod", "RefundService.GetAsync(Guid id, Guid actorUserId, string actorRole, CancellationToken ct)")]
public sealed class RefundGetTests
{
    [Fact, Trait("CaseId", "REFUND-GET-01"), Trait("Classification", "N")]
    public async Task Pending_refund_projects_reserved_obligation_without_mutating_the_ledger()
    {
        using var f = new RefundFixture(); var refund = f.Seed();
        var result = await f.Get(); f.Result(result, refund, 150m, 25m, 175m); f.NoWrites();
        Assert.Equal((RefundId, false), f.Store.Calls.Single().Argument);
        Assert.Equal((PaymentId, Actor, "Operator"), f.Payments.Calls.Single().Argument);
    }

    [Fact, Trait("CaseId", "REFUND-GET-02"), Trait("Classification", "N")]
    public async Task Verified_claim_refund_preserves_claim_and_verification_history()
    {
        using var f = new RefundFixture(); var refund = f.Seed("Refunded"); refund.ReceiptDiscrepancyId = ClaimId;
        var result = await f.Get(); f.Result(result, refund, 50m, 125m, 75m); f.NoWrites();
        Assert.Equal(Admin, result.VerifiedByUserId); Assert.Equal(Now.AddMinutes(-1), result.VerifiedAt); Assert.Equal("KN-001", result.ComplaintCode);
    }

    [Fact, Trait("CaseId", "REFUND-GET-03"), Trait("Classification", "A")]
    public async Task Unknown_refund_returns_not_found_before_checking_payment_visibility()
    {
        using var f = new RefundFixture(); await f.Error(() => f.Get(), "not_found", "Refund was not found."); Assert.Empty(f.Payments.Calls);
    }

    [Fact, Trait("CaseId", "REFUND-GET-04"), Trait("Classification", "A")]
    public async Task Retailer_without_visibility_cannot_read_the_refund()
    {
        using var f = new RefundFixture(); f.Seed(); f.Payments.CanView = false;
        await f.Error(() => f.Get("Retailer"), "forbidden", "You cannot view this refund.");
        Assert.Equal((PaymentId, Actor, "Retailer"), f.Payments.Calls.Single().Argument);
    }

    [Fact, Trait("CaseId", "REFUND-GET-05"), Trait("Classification", "A")]
    public async Task Store_read_failure_propagates_without_a_visibility_query()
    {
        using var f = new RefundFixture(); var error = new IOException("refund read failed"); f.Store.ReadFailure = error;
        Assert.Same(error, await Assert.ThrowsAsync<IOException>(() => f.Get())); f.NoWrites(); Assert.Empty(f.Payments.Calls);
    }

    [Fact, Trait("CaseId", "REFUND-GET-06"), Trait("Classification", "A")]
    public async Task Manager_visibility_dependency_failure_propagates_without_writes()
    {
        using var f = new RefundFixture(); f.Seed(); var error = new IOException("scope query failed"); f.Payments.AccessFailure = error;
        Assert.Same(error, await Assert.ThrowsAsync<IOException>(() => f.Get("SalesManager"))); f.NoWrites();
        Assert.Equal((PaymentId, Actor, "SalesManager"), f.Payments.Calls.Single().Argument);
    }

    [Fact, Trait("CaseId", "REFUND-GET-07"), Trait("Classification", "B")]
    public async Task Zero_refunded_amount_keeps_the_entire_collected_excess_due()
    {
        using var f = new RefundFixture(); var refund = f.Seed(); f.Store.OtherPending = 0m; f.Store.OtherRefunded = 0m;
        var result = await f.Get(); f.Result(result, refund, 100m, 0m, 200m); f.NoWrites();
    }

    [Fact, Trait("CaseId", "REFUND-GET-08"), Trait("Classification", "B")]
    public async Task Refunds_exactly_equal_to_the_collected_excess_leave_zero_due()
    {
        using var f = new RefundFixture(); var refund = f.Seed("Refunded"); f.Store.OtherPending = 0m; f.Store.OtherRefunded = 100m;
        var result = await f.Get(); f.Result(result, refund, 0m, 200m, 0m); f.NoWrites();
    }

    [Fact, Trait("CaseId", "REFUND-GET-09"), Trait("Classification", "B")]
    public async Task Historical_refunds_above_the_current_excess_are_clamped_to_zero_due()
    {
        // A payment adjustment may subsequently restore part of the obligation; historical refunds remain.
        using var f = new RefundFixture(); var refund = f.Seed("Refunded"); f.Store.OtherPending = 0m; f.Store.OtherRefunded = 150m;
        var result = await f.Get(); f.Result(result, refund, 0m, 250m, 0m); f.NoWrites();
    }

    [Fact, Trait("CaseId", "REFUND-GET-10"), Trait("Classification", "B")]
    public async Task One_cent_of_unreturned_excess_remains_visible_without_rounding_to_zero()
    {
        using var f = new RefundFixture(); var refund = f.Seed("Refunded"); f.Store.OtherPending = 0m; f.Store.OtherRefunded = 99.99m;
        var result = await f.Get(); f.Result(result, refund, 0m, 199.99m, 0.01m); f.NoWrites();
    }

}

[Trait("ProductionMethod", "RefundService.ListAsync(Guid? orderId, string? status, Guid actorUserId, string actorRole, CancellationToken ct)")]
public sealed class RefundListTests
{
    [Fact, Trait("CaseId", "REFUND-LIST-01"), Trait("Classification", "N")]
    public async Task PendingRefund_filter_is_forwarded_and_projects_only_matching_refunds()
    {
        using var f = new RefundFixture(); SeedList(f);
        var result = await f.List("PendingRefund"); var row = Assert.Single(result);
        f.Result(row, f.Store.Rows.Single(r => r.Status == "PendingRefund"), 80m, 35m, 165m); f.NoWrites();
        Assert.Equal(((Guid?)OrderId, "PendingRefund", Actor, "Operator"), f.Store.Calls.Single().Argument); Assert.Empty(f.Payments.Calls);
    }

    [Fact, Trait("CaseId", "REFUND-LIST-02"), Trait("Classification", "N")]
    public async Task AwaitingVerification_filter_is_forwarded_and_projects_only_matching_refunds()
    {
        using var f = new RefundFixture(); SeedList(f);
        var result = await f.List("AwaitingVerification"); var row = Assert.Single(result);
        f.Result(row, f.Store.Rows.Single(r => r.Status == "AwaitingVerification"), 80m, 35m, 165m); f.NoWrites();
        Assert.Equal(((Guid?)OrderId, "AwaitingVerification", Actor, "Operator"), f.Store.Calls.Single().Argument); Assert.Empty(f.Payments.Calls);
    }

    [Fact, Trait("CaseId", "REFUND-LIST-03"), Trait("Classification", "N")]
    public async Task EvidenceRejected_filter_is_forwarded_and_projects_only_matching_refunds()
    {
        using var f = new RefundFixture(); SeedList(f);
        var result = await f.List("EvidenceRejected"); var row = Assert.Single(result);
        f.Result(row, f.Store.Rows.Single(r => r.Status == "EvidenceRejected"), 80m, 35m, 165m); f.NoWrites();
        Assert.Equal(((Guid?)OrderId, "EvidenceRejected", Actor, "Operator"), f.Store.Calls.Single().Argument); Assert.Empty(f.Payments.Calls);
    }

    [Fact, Trait("CaseId", "REFUND-LIST-04"), Trait("Classification", "N")]
    public async Task Refunded_filter_is_forwarded_and_projects_only_matching_refunds()
    {
        using var f = new RefundFixture(); SeedList(f);
        var result = await f.List("Refunded"); var row = Assert.Single(result);
        f.Result(row, f.Store.Rows.Single(r => r.Status == "Refunded"), 80m, 35m, 165m); f.NoWrites();
        Assert.Equal(((Guid?)OrderId, "Refunded", Actor, "Operator"), f.Store.Calls.Single().Argument); Assert.Empty(f.Payments.Calls);
    }

    [Fact, Trait("CaseId", "REFUND-LIST-05"), Trait("Classification", "N")]
    public async Task Null_status_keeps_all_four_states_and_their_individual_evidence_fields()
    {
        using var f = new RefundFixture(); SeedList(f); var result = (await f.List()).ToArray(); Assert.Equal(4, result.Length);
        for (var i = 0; i < result.Length; i++) f.Result(result[i], f.Store.Rows[i], 80m, 35m, 165m);
        Assert.Equal(((Guid?)OrderId, (string?)null, Actor, "Operator"), f.Store.Calls.Single().Argument); f.NoWrites(); Assert.Empty(f.Payments.Calls);
    }

    [Fact, Trait("CaseId", "REFUND-LIST-06"), Trait("Classification", "A")]
    public async Task Unknown_status_is_rejected_before_reading_the_store()
    {
        using var f = new RefundFixture(); await f.Error(() => f.List("Cancelled"), "validation_error", "Refund status filter is invalid."); Assert.Empty(f.Store.Calls); Assert.Empty(f.Payments.Calls);
    }

    [Fact, Trait("CaseId", "REFUND-LIST-07"), Trait("Classification", "A")]
    public async Task Whitespace_around_a_supported_status_is_not_trimmed_by_the_implementation()
    {
        using var f = new RefundFixture(); await f.Error(() => f.List(" Refunded "), "validation_error", "Refund status filter is invalid."); Assert.Empty(f.Store.Calls); Assert.Empty(f.Payments.Calls);
    }

    [Fact, Trait("CaseId", "REFUND-LIST-08"), Trait("Classification", "A")]
    public async Task List_dependency_failure_is_propagated_without_payment_queries()
    {
        using var f = new RefundFixture(); var error = new IOException("refund list failed"); f.Store.ListFailure = error;
        Assert.Same(error, await Assert.ThrowsAsync<IOException>(() => f.List())); f.NoWrites(); Assert.Empty(f.Payments.Calls);
    }

    [Fact, Trait("CaseId", "REFUND-LIST-09"), Trait("Classification", "B")]
    public async Task Empty_store_returns_an_empty_collection_without_creating_refunds()
    {
        using var f = new RefundFixture(); Assert.Empty(await f.List()); f.NoWrites(); Assert.Single(f.Store.Calls); Assert.Empty(f.Payments.Calls);
    }

    [Fact, Trait("CaseId", "REFUND-LIST-10"), Trait("Classification", "B")]
    public async Task Empty_status_is_invalid_rather_than_equivalent_to_an_absent_filter()
    {
        using var f = new RefundFixture(); await f.Error(() => f.List(""), "validation_error", "Refund status filter is invalid."); Assert.Empty(f.Store.Calls); Assert.Empty(f.Payments.Calls);
    }


    private static void SeedList(RefundFixture f)
    {
        var states = new[] { "PendingRefund", "AwaitingVerification", "EvidenceRejected", "Refunded" };
        for (var i = 0; i < states.Length; i++)
        {
            var refund = f.Seed(states[i]); refund.Id = new Guid(i + 1, 0, 0, new byte[8]);
            refund.Code = "HT-20270111-" + (i + 1).ToString("000"); refund.Amount = 10m;
            refund.CreateOperationKey = "create-" + i;
            if (refund.EvidenceOperationKey is not null) refund.EvidenceOperationKey = "evidence-" + i;
            if (refund.VerificationOperationKey is not null) refund.VerificationOperationKey = "verify-" + i;
        }
    }
}
