using FSCM.Application.Features.Orders;
using FSCM.Application.Features.Payments;
using FSCM.Domain.Entities;

namespace FSCM.UnitTests.Payments;

// Replaces PaymentServiceTests final-approval/delivery workflows with independent
// targets. No creation call is used to arrange receipt recording. This fake asserts
// attempted ledger/audit operations, not PostgreSQL persistence or transaction rollback.

[Trait("ProductionMethod", "PaymentPlanService.CreateForFinalApprovedOrderAsync(SalesOrder order, Guid approvalActorUserId, DateTimeOffset approvedAt, string finalApprovalReference, CancellationToken cancellationToken)")]
public sealed class PaymentPlanCreateForFinalApprovedOrderTests
{
    [Fact, Trait("CaseId", "PLAN-APPROVE-01"), Trait("Classification", "N")]
    public async Task Prepaid_approval_creates_an_unpaid_snapshot_and_normalizes_the_reference()
    {
        using var f = new PaymentPlanFixture(false);
        f.Order.PaymentMethod = OrderPaymentMethods.Prepaid;
        await f.Create(" RUN-001 "); f.Created(OrderPaymentMethods.Prepaid);
    }

    [Fact, Trait("CaseId", "PLAN-APPROVE-02"), Trait("Classification", "N")]
    public async Task Credit_approval_does_not_start_the_credit_term_before_receipt()
    {
        using var f = new PaymentPlanFixture(false);
        await f.Create(); f.Created(OrderPaymentMethods.Credit);
        Assert.Null(Assert.Single(f.Store.Added).DueDate);
    }

    [Fact, Trait("CaseId", "PLAN-APPROVE-03"), Trait("Classification", "N")]
    public async Task A_matching_approval_replay_does_not_duplicate_ledger_or_audit()
    {
        using var f = new PaymentPlanFixture(false);
        f.Store.View = new(f.Payment, f.Order, new Retailer());
        await f.Create(); f.NoWrites(); f.ReadWasLocked(); Assert.Equal(2, f.Payment.Version);
    }

    [Fact, Trait("CaseId", "PLAN-APPROVE-04"), Trait("Classification", "A")]
    public async Task A_blank_final_approval_reference_is_rejected_before_lookup()
    {
        using var f = new PaymentPlanFixture(false);
        await f.Error(() => f.Create(" "), "validation_error", "Final approval reference is required.");
        Assert.Empty(f.Store.Reads);
    }

    [Fact, Trait("CaseId", "PLAN-APPROVE-05"), Trait("Classification", "A")]
    public async Task An_unselected_payment_method_cannot_create_a_ledger()
    {
        using var f = new PaymentPlanFixture(false);
        f.Order.PaymentMethod = null;
        await f.Error(() => f.Create(), "conflict", "Retailer must select Prepaid or Credit before a payment ledger is created.");
        Assert.Empty(f.Store.Reads);
    }

    [Fact, Trait("CaseId", "PLAN-APPROVE-06"), Trait("Classification", "A")]
    public async Task An_existing_ledger_with_a_different_approved_amount_cannot_be_reused()
    {
        using var f = new PaymentPlanFixture(false);
        f.Payment.Amount = 999m; f.Store.View = new(f.Payment, f.Order, new Retailer());
        await f.Error(() => f.Create(), "conflict", "Existing payment ledger does not match the final approved order snapshot.");
        f.ReadWasLocked(); Assert.Equal(999m, f.Payment.Amount);
    }

    [Fact, Trait("CaseId", "PLAN-APPROVE-07"), Trait("Classification", "A")]
    public async Task A_ledger_lookup_failure_prevents_creation()
    {
        using var f = new PaymentPlanFixture(false);
        var failure = new InvalidOperationException("ledger unavailable"); f.Store.ReadFailure = failure;
        Assert.Same(failure, await Assert.ThrowsAsync<InvalidOperationException>(() => f.Create())); f.NoWrites(); f.ReadWasLocked();
    }

    [Fact, Trait("CaseId", "PLAN-APPROVE-08"), Trait("Classification", "B")]
    public async Task Zero_final_amount_cannot_create_a_payment_ledger()
    {
        using var f = new PaymentPlanFixture(false);
        f.Order.FinalAmount = 0m;
        await f.Error(() => f.Create(), "conflict", "Final approved amount must be positive.");
        Assert.Empty(f.Store.Reads);
    }

    [Fact, Trait("CaseId", "PLAN-APPROVE-09"), Trait("Classification", "B")]
    public async Task A_reference_at_the_hundred_character_limit_is_preserved()
    {
        using var f = new PaymentPlanFixture(false);
        var reference = new string('R', 100);
        await f.Create(reference); f.Created(OrderPaymentMethods.Credit, reference);
    }

    [Fact, Trait("CaseId", "PLAN-APPROVE-10"), Trait("Classification", "B")]
    public async Task A_reference_one_character_over_the_limit_is_rejected()
    {
        using var f = new PaymentPlanFixture(false);
        await f.Error(() => f.Create(new string('R', 101)), "validation_error", "Final approval reference cannot exceed 100 characters.");
        Assert.Empty(f.Store.Reads);
    }

}

[Trait("ProductionMethod", "PaymentPlanService.CreateForDeliveredOrderAsync(SalesOrder order, Guid receiptActorUserId, DateTimeOffset deliveredAt, CancellationToken cancellationToken)")]
public sealed class PaymentPlanCreateForDeliveredOrderTests
{
    [Fact, Trait("CaseId", "PLAN-DELIVER-01"), Trait("Classification", "N")]
    public async Task Receipt_records_prepaid_delivery_without_marking_it_paid()
    {
        using var f = new PaymentPlanFixture(true);
        f.Order.PaymentMethod = OrderPaymentMethods.Prepaid; f.Payment.Method = OrderPaymentMethods.Prepaid;
        await f.Delivered(); f.DeliveryRecorded(new(2027, 1, 10), new(2027, 1, 10), credit: false);
    }

    [Fact, Trait("CaseId", "PLAN-DELIVER-02"), Trait("Classification", "N")]
    public async Task Seven_day_credit_runs_from_the_Vietnam_receipt_date()
    {
        using var f = new PaymentPlanFixture(true);
        f.Order.CreditTermDays = 7;
        await f.Delivered(); f.DeliveryRecorded(new(2027, 1, 10), new(2027, 1, 17));
    }

    [Fact, Trait("CaseId", "PLAN-DELIVER-03"), Trait("Classification", "N")]
    public async Task Thirty_day_credit_runs_across_month_end()
    {
        using var f = new PaymentPlanFixture(true);
        f.Order.CreditTermDays = 30;
        await f.Delivered(); f.DeliveryRecorded(new(2027, 1, 10), new(2027, 2, 9));
    }

    [Fact, Trait("CaseId", "PLAN-DELIVER-04"), Trait("Classification", "N")]
    public async Task A_replayed_receipt_on_the_same_business_day_has_no_new_writes()
    {
        using var f = new PaymentPlanFixture(true);
        f.Payment.DeliveredDate = new(2027, 1, 10); f.Payment.DueDate = new(2027, 1, 24);
        await f.Delivered(PaymentPlanFixture.Now.AddHours(1)); f.NoWrites(); f.ReadWasLocked();
        Assert.Equal(2, f.Payment.Version); Assert.Equal(PaymentPlanFixture.Now.AddHours(-1), f.Payment.UpdatedAt);
        Assert.Equal(new DateOnly(2027, 1, 24), f.Payment.DueDate);
    }

    [Fact, Trait("CaseId", "PLAN-DELIVER-05"), Trait("Classification", "A")]
    public async Task A_receipt_cannot_create_the_missing_approval_ledger()
    {
        using var f = new PaymentPlanFixture(true);
        f.Store.View = null;
        await f.Error(() => f.Delivered(), "conflict", "Payment ledger must be created by final allocation approval before delivery.");
        f.ReadWasLocked();
    }

    [Fact, Trait("CaseId", "PLAN-DELIVER-06"), Trait("Classification", "A")]
    public async Task A_receipt_with_a_different_method_cannot_change_the_existing_ledger()
    {
        using var f = new PaymentPlanFixture(true);
        f.Payment.Method = OrderPaymentMethods.Prepaid;
        await f.Error(() => f.Delivered(), "conflict", "Existing payment does not match the delivered order snapshot.");
        Assert.Null(f.Payment.DeliveredDate); f.ReadWasLocked();
    }

    [Fact, Trait("CaseId", "PLAN-DELIVER-07"), Trait("Classification", "A")]
    public async Task An_unsupported_credit_term_cannot_start_a_due_date()
    {
        using var f = new PaymentPlanFixture(true);
        f.Order.CreditTermDays = 15;
        await f.Error(() => f.Delivered(), "conflict", "Credit term must be 7, 14, or 30 days.");
        Assert.Null(f.Payment.DeliveredDate); Assert.Null(f.Payment.DueDate); f.ReadWasLocked();
    }

    [Fact, Trait("CaseId", "PLAN-DELIVER-08"), Trait("Classification", "A")]
    public async Task A_replay_with_a_different_business_day_is_rejected()
    {
        using var f = new PaymentPlanFixture(true);
        f.Payment.DeliveredDate = new(2027, 1, 9);
        await f.Error(() => f.Delivered(), "conflict", "Payment delivery date does not match the receipt event.");
        Assert.Equal(new DateOnly(2027, 1, 9), f.Payment.DeliveredDate); f.ReadWasLocked();
    }

    [Fact, Trait("CaseId", "PLAN-DELIVER-09"), Trait("Classification", "B")]
    public async Task One_tick_before_Vietnam_midnight_still_uses_the_previous_day()
    {
        using var f = new PaymentPlanFixture(true);
        var at = new DateTimeOffset(2027, 1, 10, 17, 0, 0, TimeSpan.Zero).AddTicks(-1);
        await f.Delivered(at); f.DeliveryRecorded(new(2027, 1, 10), new(2027, 1, 24), at);
    }

    [Fact, Trait("CaseId", "PLAN-DELIVER-10"), Trait("Classification", "B")]
    public async Task Exactly_Vietnam_midnight_starts_the_next_business_day()
    {
        using var f = new PaymentPlanFixture(true);
        var at = new DateTimeOffset(2027, 1, 10, 17, 0, 0, TimeSpan.Zero);
        await f.Delivered(at); f.DeliveryRecorded(new(2027, 1, 11), new(2027, 1, 25), at);
    }

}

[Trait("ProductionMethod", "PaymentPlanService.CancelUnpaidAsync(Guid orderId, string reason, DateTimeOffset cancelledAt, CancellationToken cancellationToken)")]
public sealed class PaymentPlanCancelUnpaidTests
{
    [Fact, Trait("CaseId", "PLAN-CANCEL-01"), Trait("Classification", "N")]
    public async Task An_unpaid_ledger_is_cancelled_with_original_amount_preserved()
    {
        using var f = new PaymentPlanFixture(true);
        await f.Cancel(); f.Cancelled();
        f.ReadWasLocked(); Assert.All(f.Store.SaveTokens, token => Assert.Equal(f.Token, token));
    }

    [Fact, Trait("CaseId", "PLAN-CANCEL-02"), Trait("Classification", "N")]
    public async Task An_overdue_but_uncollected_ledger_can_be_cancelled()
    {
        using var f = new PaymentPlanFixture(true);
        f.Payment.Status = PaymentStatuses.Overdue;
        await f.Cancel(); f.Cancelled();
        f.ReadWasLocked(); Assert.All(f.Store.SaveTokens, token => Assert.Equal(f.Token, token));
    }

    [Fact, Trait("CaseId", "PLAN-CANCEL-03"), Trait("Classification", "N")]
    public async Task A_cancelled_ledger_replay_preserves_version_and_does_not_save()
    {
        using var f = new PaymentPlanFixture(true);
        f.Payment.Status = PaymentStatuses.Cancelled; f.Payment.AdjustedAmount = 0m;
        await f.Cancel(); f.NoWrites(); Assert.Equal(2, f.Payment.Version); Assert.Equal(0m, f.Payment.AdjustedAmount);
        Assert.Equal(PaymentPlanFixture.Now.AddHours(-1), f.Payment.UpdatedAt);
        f.ReadWasLocked(); Assert.All(f.Store.SaveTokens, token => Assert.Equal(f.Token, token));
    }

    [Fact, Trait("CaseId", "PLAN-CANCEL-04"), Trait("Classification", "A")]
    public async Task Any_confirmed_money_prevents_order_screen_cancellation()
    {
        using var f = new PaymentPlanFixture(true);
        f.Payment.ConfirmedAmount = 0.01m;
        await f.Error(() => f.Cancel(), "conflict", "An order with confirmed payment cannot be cancelled through the order screen.");
        Assert.Equal(PaymentStatuses.Unpaid, f.Payment.Status); Assert.Equal(1000m, f.Payment.AdjustedAmount);
        f.ReadWasLocked(); Assert.All(f.Store.SaveTokens, token => Assert.Equal(f.Token, token));
    }

    [Fact, Trait("CaseId", "PLAN-CANCEL-05"), Trait("Classification", "A")]
    public async Task Paid_status_prevents_cancellation_even_if_its_amount_snapshot_is_zero()
    {
        using var f = new PaymentPlanFixture(true);
        f.Payment.Status = PaymentStatuses.Paid;
        await f.Error(() => f.Cancel(), "conflict", "An order with confirmed payment cannot be cancelled through the order screen.");
        Assert.Equal(PaymentStatuses.Paid, f.Payment.Status);
        f.ReadWasLocked(); Assert.All(f.Store.SaveTokens, token => Assert.Equal(f.Token, token));
    }

    [Fact, Trait("CaseId", "PLAN-CANCEL-06"), Trait("Classification", "A")]
    public async Task A_lookup_failure_does_not_cancel_or_save()
    {
        using var f = new PaymentPlanFixture(true);
        var failure = new InvalidOperationException("ledger unavailable"); f.Store.ReadFailure = failure;
        Assert.Same(failure, await Assert.ThrowsAsync<InvalidOperationException>(() => f.Cancel())); f.NoWrites();
        Assert.Equal(PaymentStatuses.Unpaid, f.Payment.Status);
        f.ReadWasLocked(); Assert.All(f.Store.SaveTokens, token => Assert.Equal(f.Token, token));
    }

    [Fact, Trait("CaseId", "PLAN-CANCEL-07"), Trait("Classification", "A")]
    public async Task A_cancellation_save_failure_is_propagated()
    {
        using var f = new PaymentPlanFixture(true);
        var failure = new InvalidOperationException("save unavailable"); f.Store.SaveFailure = failure;
        Assert.Same(failure, await Assert.ThrowsAsync<InvalidOperationException>(() => f.Cancel()));
        Assert.Equal(1, f.Store.Saves); Assert.Empty(f.Store.Added); Assert.Empty(f.Store.Audits);
        // Attempted entity mutations in this fake do not prove relational rollback.
        f.ReadWasLocked(); Assert.All(f.Store.SaveTokens, token => Assert.Equal(f.Token, token));
    }

    [Fact, Trait("CaseId", "PLAN-CANCEL-08"), Trait("Classification", "B")]
    public async Task No_ledger_means_there_is_nothing_to_cancel()
    {
        using var f = new PaymentPlanFixture(true);
        f.Store.View = null;
        await f.Cancel(); f.NoWrites(); Assert.Equal(PaymentStatuses.Unpaid, f.Payment.Status);
        f.ReadWasLocked(); Assert.All(f.Store.SaveTokens, token => Assert.Equal(f.Token, token));
    }

    [Fact, Trait("CaseId", "PLAN-CANCEL-09"), Trait("Classification", "A")]
    public async Task Caller_cancellation_during_lookup_prevents_ledger_mutation_and_save()
    {
        using var f = new PaymentPlanFixture(true); f.CancelCaller();
        var error = await Assert.ThrowsAnyAsync<OperationCanceledException>(() => f.Cancel());
        Assert.Equal(f.Token, error.CancellationToken);
        Assert.Equal(PaymentStatuses.Unpaid, f.Payment.Status); Assert.Equal(1000m, f.Payment.AdjustedAmount);
        Assert.Equal(2, f.Payment.Version); Assert.Equal(PaymentPlanFixture.Now.AddHours(-1), f.Payment.UpdatedAt);
        f.ReadWasLocked(); f.NoWrites(); Assert.Empty(f.Store.SaveTokens);
    }

    [Fact, Trait("CaseId", "PLAN-CANCEL-10"), Trait("Classification", "A")]
    public async Task Cancellation_at_save_is_propagated_after_tracked_ledger_changes()
    {
        using var f = new PaymentPlanFixture(true); f.Store.BeforeSave = f.CancelCaller;
        var error = await Assert.ThrowsAnyAsync<OperationCanceledException>(() => f.Cancel());
        Assert.Equal(f.Token, error.CancellationToken);
        Assert.Equal(PaymentStatuses.Cancelled, f.Payment.Status); Assert.Equal(0m, f.Payment.AdjustedAmount);
        Assert.Equal(1000m, f.Payment.Amount); Assert.Equal(0m, f.Payment.ConfirmedAmount);
        Assert.Equal(3, f.Payment.Version); Assert.Equal(PaymentPlanFixture.Now, f.Payment.UpdatedAt);
        Assert.Equal("Retailer cancelled before fulfilment", f.Payment.Note);
        f.ReadWasLocked(); Assert.Equal(f.Token, Assert.Single(f.Store.SaveTokens));
        Assert.Equal(1, f.Store.Saves); Assert.Empty(f.Store.Added); Assert.Empty(f.Store.Audits);
        // The fake exposes tracked changes and an attempted save, not database commit or rollback.
    }

}
