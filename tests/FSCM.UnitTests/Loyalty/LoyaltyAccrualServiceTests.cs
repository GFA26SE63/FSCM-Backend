using FSCM.Application.Features.Loyalty;
using FSCM.Application.Features.Orders;

namespace FSCM.UnitTests.Loyalty;

// Legacy disposition: old Adjust/replay and both obligation rows -> EARN-ADJUST-01/02/09.
// LoyaltyProgramSelectionTests' three accrual facts -> EARN-EVALUATE-03/06/07.
// ReceiptInvoiceAccrualTests' invoice rows -> EARN-EVALUATE-02/04/05; credit conversion -> 04 + EARN-ADJUST-01.
// The prepaid completion collaboration remains with OrderCompletionService as its primary target.

[Trait("ProductionMethod", "LoyaltyAccrualService.EvaluateAsync(Guid salesOrderId, Guid? actorUserId, CancellationToken cancellationToken)")]
public sealed class LoyaltyAccrualEvaluateTests
{
    [Fact, Trait("CaseId", "EARN-EVALUATE-01"), Trait("Classification", "N")]
    public async Task A_completed_legacy_order_earns_whole_points_at_its_frozen_rate()
    {
        using var f = new AccrualFixture();
        f.Set(f.View(259_000m, 100_000m));
        var result = await f.Service.EvaluateAsync(f.Order, f.Actor, f.Token);
        Assert.True(result.Earned);
        Assert.Equal((f.Order, 2, 12, LoyaltyAccrualBlock.None), (result.SalesOrderId, result.Points, result.BalanceAfter, result.Block));
        f.Entry(Assert.Single(f.Store.Entries), LoyaltyTransactionTypes.Earned, 2, true, rate: 100_000m);
        Assert.Equal(12, f.Store.Balances[f.Wallet]);
        Assert.Single(f.Store.Saves);
        Assert.Empty(f.Store.Ensures);
        f.Tokens();
    }

    [Fact, Trait("CaseId", "EARN-EVALUATE-02"), Trait("Classification", "N")]
    public async Task A_paid_receipt_invoice_earns_without_waiting_for_completion_or_an_open_claim()
    {
        using var f = new AccrualFixture();
        f.Set(f.View(780m, 100m) with { OrderStatus = OrderStatuses.Delivered, UsesReceiptInvoice = true,
            HasReceiptInvoice = true, HasOpenComplaint = true, Balance = null });
        var result = await f.Service.EvaluateAsync(f.Order, f.Actor, f.Token);
        Assert.True(result.Earned);
        Assert.Equal((7, 7, LoyaltyAccrualBlock.None), (result.Points, result.BalanceAfter, result.Block));
        f.Entry(Assert.Single(f.Store.Entries), LoyaltyTransactionTypes.Earned, 7, true, rate: 100m);
        Assert.Contains("thực nhận", f.Store.Entries[0].Note);
        Assert.Single(f.Store.Ensures);
        Assert.Single(f.Store.Saves);
        Assert.Equal(7, f.Store.Balances[f.Wallet]);
        f.Tokens();
    }

    [Fact, Trait("CaseId", "EARN-EVALUATE-03"), Trait("Classification", "N")]
    public async Task The_stored_pending_amount_is_cancelled_and_final_points_are_awarded_only_once()
    {
        using var f = new AccrualFixture();
        f.Set(f.View(1000m, 50m, balance: 0) with { HasLivePending = true, PendingPointsForOrder = 10, PendingProgramId = f.Program });
        var first = await f.Service.EvaluateAsync(f.Order, f.Actor, f.Token);
        var replay = await f.Service.EvaluateAsync(f.Order, f.Actor, f.Token);
        Assert.True(first.Earned);
        Assert.Equal((20, 20), (first.Points, first.BalanceAfter));
        Assert.False(replay.Earned);
        Assert.Equal((0, 20, LoyaltyAccrualBlock.None), (replay.Points, replay.BalanceAfter, replay.Block));
        Assert.Equal(2, f.Store.Entries.Count);
        f.Entry(f.Store.Entries[0], LoyaltyTransactionTypes.PendingEarnCancelled, -10, false);
        f.Entry(f.Store.Entries[1], LoyaltyTransactionTypes.Earned, 20, true, rate: 50m);
        Assert.Equal(20, f.Store.Balances[f.Wallet]);
        Assert.Single(f.Store.Saves);
        f.Tokens();
    }

    [Fact, Trait("CaseId", "EARN-EVALUATE-04"), Trait("Classification", "A")]
    public async Task An_unpaid_invoice_stays_pending_until_payment_then_converts_once()
    {
        using var f = new AccrualFixture();
        f.Set(f.View(780m, 100m, balance: 0) with { OrderStatus = OrderStatuses.Delivered, UsesReceiptInvoice = true,
            HasReceiptInvoice = true, HasOpenComplaint = true, PaymentSettled = false });
        var held = await f.Service.EvaluateAsync(f.Order, f.Actor, f.Token);
        var heldReplay = await f.Service.EvaluateAsync(f.Order, f.Actor, f.Token);
        Assert.False(held.Earned);
        Assert.Equal((7, 0, LoyaltyAccrualBlock.NotFullyPaid), (held.Points, held.BalanceAfter, held.Block));
        Assert.Equal(held, heldReplay);
        f.Entry(Assert.Single(f.Store.Entries), LoyaltyTransactionTypes.PendingEarn, 7, false);
        Assert.Equal(0, f.Store.Balances[f.Wallet]);
        f.Store.Views[f.Order] = f.Store.Views[f.Order] with { PaymentSettled = true };
        var earned = await f.Service.EvaluateAsync(f.Order, f.Actor, f.Token);
        Assert.True(earned.Earned);
        Assert.Equal((7, 7), (earned.Points, earned.BalanceAfter));
        Assert.Equal(3, f.Store.Entries.Count);
        f.Entry(f.Store.Entries[1], LoyaltyTransactionTypes.PendingEarnCancelled, -7, false);
        f.Entry(f.Store.Entries[2], LoyaltyTransactionTypes.Earned, 7, true, rate: 100m);
        Assert.Equal(2, f.Store.Saves.Count);
        f.Tokens();
    }

    [Fact, Trait("CaseId", "EARN-EVALUATE-05"), Trait("Classification", "A")]
    public async Task A_receipt_billed_order_without_an_invoice_cannot_award_points()
    {
        using var f = new AccrualFixture();
        f.Set(f.View(780m, 100m) with { UsesReceiptInvoice = true, HasReceiptInvoice = false, PaymentSettled = false });
        var result = await f.Service.EvaluateAsync(f.Order, f.Actor, f.Token);
        Assert.False(result.Earned);
        Assert.Equal((7, 10, LoyaltyAccrualBlock.NotFullyReceived), (result.Points, result.BalanceAfter, result.Block));
        f.Entry(Assert.Single(f.Store.Entries), LoyaltyTransactionTypes.PendingEarn, 7, false);
        Assert.Equal(10, f.Store.Balances[f.Wallet]);
        Assert.Single(f.Store.Saves);
        f.Tokens();
    }

    [Fact, Trait("CaseId", "EARN-EVALUATE-06"), Trait("Classification", "A")]
    public async Task No_eligible_program_creates_neither_a_wallet_nor_pending_points()
    {
        using var f = new AccrualFixture();
        f.Set(f.View() with { Program = null, Balance = null });
        var result = await f.Service.EvaluateAsync(f.Order, f.Actor, f.Token);
        Assert.False(result.Earned);
        Assert.Equal((0, 0, LoyaltyAccrualBlock.NoActiveProgram), (result.Points, result.BalanceAfter, result.Block));
        Assert.Empty(f.Store.Balances);
        f.NoWrites();
        f.Tokens();
    }

    [Fact, Trait("CaseId", "EARN-EVALUATE-07"), Trait("Classification", "A")]
    public async Task Loss_of_program_eligibility_cancels_old_pending_points_without_moving_the_wallet()
    {
        using var f = new AccrualFixture();
        var oldProgram = Guid.NewGuid();
        f.Set(f.View(balance: 500) with { Program = null, HasLivePending = true, PendingPointsForOrder = 10, PendingProgramId = oldProgram });
        var result = await f.Service.EvaluateAsync(f.Order, f.Actor, f.Token);
        Assert.False(result.Earned);
        Assert.Equal((0, 500, LoyaltyAccrualBlock.NoActiveProgram), (result.Points, result.BalanceAfter, result.Block));
        f.Entry(Assert.Single(f.Store.Entries), LoyaltyTransactionTypes.PendingEarnCancelled, -10, false, program: oldProgram);
        Assert.Equal(500, f.Store.Balances[f.Wallet]);
        Assert.Single(f.Store.Saves);
        f.Tokens();
    }

    [Fact, Trait("CaseId", "EARN-EVALUATE-08"), Trait("Classification", "B")]
    public async Task A_value_below_one_point_cancels_existing_pending_without_earning()
    {
        using var f = new AccrualFixture();
        f.Set(f.View(99.99m, 100m) with { HasLivePending = true, PendingPointsForOrder = 7, PendingProgramId = f.Program });
        var result = await f.Service.EvaluateAsync(f.Order, f.Actor, f.Token);
        Assert.False(result.Earned);
        Assert.Equal((0, 10, LoyaltyAccrualBlock.NothingToEarn), (result.Points, result.BalanceAfter, result.Block));
        f.Entry(Assert.Single(f.Store.Entries), LoyaltyTransactionTypes.PendingEarnCancelled, -7, false);
        Assert.Equal(10, f.Store.Balances[f.Wallet]);
        Assert.Single(f.Store.Saves);
        f.Tokens();
    }

    [Fact, Trait("CaseId", "EARN-EVALUATE-09"), Trait("Classification", "B")]
    public async Task An_unknown_order_is_a_read_only_no_op()
    {
        using var f = new AccrualFixture();
        f.Store.Views.Clear();
        var result = await f.Service.EvaluateAsync(f.Order, f.Actor, f.Token);
        Assert.False(result.Earned);
        Assert.Equal((f.Order, 0, 0, LoyaltyAccrualBlock.None), (result.SalesOrderId, result.Points, result.BalanceAfter, result.Block));
        f.NoWrites();
        Assert.Single(f.Store.Reads);
        f.Tokens();
    }

    [Fact, Trait("CaseId", "EARN-EVALUATE-10"), Trait("Classification", "B")]
    public async Task Exactly_one_point_of_approved_value_awards_one_whole_point()
    {
        using var f = new AccrualFixture();
        f.Set(f.View(100m, 100m, balance: 0));
        var result = await f.Service.EvaluateAsync(f.Order, f.Actor, f.Token);
        Assert.True(result.Earned);
        Assert.Equal((1, 1), (result.Points, result.BalanceAfter));
        f.Entry(Assert.Single(f.Store.Entries), LoyaltyTransactionTypes.Earned, 1, true, rate: 100m);
        Assert.Single(f.Store.Saves);
        f.Tokens();
    }

}

[Trait("ProductionMethod", "LoyaltyAccrualService.Assess(LoyaltyAccrualView view)")]
public sealed class LoyaltyAccrualAssessmentTests
{
    [Fact, Trait("CaseId", "EARN-ASSESS-01"), Trait("Classification", "N")]
    public void A_completed_legacy_order_has_no_remaining_accrual_gate()
    {
        using var f = new AccrualFixture();
        var view = f.View();
        Assert.Equal((LoyaltyAccrualBlock.None, "Đơn đã đủ điều kiện cộng điểm."), LoyaltyAccrualService.Assess(view));
    }

    [Fact, Trait("CaseId", "EARN-ASSESS-02"), Trait("Classification", "N")]
    public void A_paid_receipt_invoice_ignores_the_completion_grace_and_open_claim()
    {
        using var f = new AccrualFixture();
        var view = f.View() with { UsesReceiptInvoice = true, HasReceiptInvoice = true,
            HasOpenComplaint = true, OrderStatus = OrderStatuses.Delivered };
        Assert.Equal((LoyaltyAccrualBlock.None, "Hóa đơn đã thanh toán đủ, đang chờ ghi nhận cộng điểm."), LoyaltyAccrualService.Assess(view));
    }

    [Fact, Trait("CaseId", "EARN-ASSESS-03"), Trait("Classification", "N")]
    public void A_received_paid_legacy_order_still_waits_for_completion()
    {
        using var f = new AccrualFixture();
        var view = f.View() with { OrderStatus = OrderStatuses.Delivered };
        Assert.Equal((LoyaltyAccrualBlock.NotCompleted, "Đơn chưa được chốt hoàn tất."), LoyaltyAccrualService.Assess(view));
    }

    [Fact, Trait("CaseId", "EARN-ASSESS-04"), Trait("Classification", "A")]
    public void A_legacy_order_still_being_delivered_has_not_received_every_part()
    {
        using var f = new AccrualFixture();
        var view = f.View() with { OrderStatus = OrderStatuses.Delivering };
        Assert.Equal((LoyaltyAccrualBlock.NotFullyReceived, "Đơn chưa nhận đủ mọi phần giao."), LoyaltyAccrualService.Assess(view));
    }

    [Fact, Trait("CaseId", "EARN-ASSESS-05"), Trait("Classification", "A")]
    public void An_unpaid_received_legacy_order_waits_for_money()
    {
        using var f = new AccrualFixture();
        var view = f.View() with { OrderStatus = OrderStatuses.Delivered, PaymentSettled = false };
        Assert.Equal((LoyaltyAccrualBlock.NotFullyPaid, "Đơn chưa thanh toán đủ giá trị thực."), LoyaltyAccrualService.Assess(view));
    }

    [Fact, Trait("CaseId", "EARN-ASSESS-06"), Trait("Classification", "A")]
    public void An_open_legacy_claim_blocks_completion_based_earning()
    {
        using var f = new AccrualFixture();
        var view = f.View() with { OrderStatus = OrderStatuses.Delivered, HasOpenComplaint = true };
        Assert.Equal((LoyaltyAccrualBlock.ComplaintOpen, "Đơn còn khiếu nại đang xử lý."), LoyaltyAccrualService.Assess(view));
    }

    [Fact, Trait("CaseId", "EARN-ASSESS-07"), Trait("Classification", "A")]
    public void An_existing_but_unpaid_receipt_invoice_is_not_enough()
    {
        using var f = new AccrualFixture();
        var view = f.View() with { UsesReceiptInvoice = true, HasReceiptInvoice = true, PaymentSettled = false };
        Assert.Equal((LoyaltyAccrualBlock.NotFullyPaid, "Hóa đơn chưa được thanh toán đủ."), LoyaltyAccrualService.Assess(view));
    }

    [Fact, Trait("CaseId", "EARN-ASSESS-08"), Trait("Classification", "B")]
    public void A_missing_receipt_invoice_blocks_even_when_payment_is_marked_settled()
    {
        using var f = new AccrualFixture();
        var view = f.View() with { UsesReceiptInvoice = true, HasReceiptInvoice = false };
        Assert.Equal((LoyaltyAccrualBlock.NotFullyReceived, "Chờ chốt các phần giao và lập hóa đơn cho đợt giao."), LoyaltyAccrualService.Assess(view));
    }

    [Fact, Trait("CaseId", "EARN-ASSESS-09"), Trait("Classification", "B")]
    public void Unpaid_legacy_value_takes_precedence_over_a_simultaneous_open_claim()
    {
        using var f = new AccrualFixture();
        var view = f.View() with { OrderStatus = OrderStatuses.Delivered, PaymentSettled = false, HasOpenComplaint = true };
        Assert.Equal((LoyaltyAccrualBlock.NotFullyPaid, "Đơn chưa thanh toán đủ giá trị thực."), LoyaltyAccrualService.Assess(view));
    }

    [Fact, Trait("CaseId", "EARN-ASSESS-10"), Trait("Classification", "B")]
    public void Incomplete_delivery_takes_precedence_when_all_legacy_gates_are_still_open()
    {
        using var f = new AccrualFixture();
        var view = f.View() with { OrderStatus = OrderStatuses.Delivering, PaymentSettled = false, HasOpenComplaint = true };
        Assert.Equal((LoyaltyAccrualBlock.NotFullyReceived, "Đơn chưa nhận đủ mọi phần giao."), LoyaltyAccrualService.Assess(view));
    }

}

[Trait("ProductionMethod", "LoyaltyAccrualService.AdjustAsync(Guid salesOrderId, decimal newApprovedFinalAmount, string reason, Guid? actorUserId, CancellationToken cancellationToken)")]
public sealed class LoyaltyAccrualAdjustmentTests
{
    [Fact, Trait("CaseId", "EARN-ADJUST-01"), Trait("Classification", "N")]
    public async Task An_approved_obligation_reduction_is_recorded_once_and_replay_does_not_debit_again()
    {
        using var f = new AccrualFixture();
        f.Set(f.View(780m, 100m, balance: 7, earned: true, earnedPoints: 7));
        var first = await f.Service.AdjustAsync(f.Order, 580m, "  Giảm nghĩa vụ  ", f.Actor, f.Token);
        var replay = await f.Service.AdjustAsync(f.Order, 580m, "Hoàn tiền đã duyệt", f.Actor, f.Token);
        Assert.False(first.Earned);
        Assert.Equal((-2, 5, LoyaltyAccrualBlock.None), (first.Points, first.BalanceAfter, first.Block));
        Assert.Equal((0, 5), (replay.Points, replay.BalanceAfter));
        var entry = Assert.Single(f.Store.Entries);
        f.Entry(entry, LoyaltyTransactionTypes.EarnedAdjusted, -2, true, rate: 100m);
        Assert.Equal("Sửa điểm theo giá trị đơn sau điều chỉnh: Giảm nghĩa vụ", entry.Note);
        Assert.Single(f.Store.Saves);
        f.Tokens();
    }

    [Fact, Trait("CaseId", "EARN-ADJUST-02"), Trait("Classification", "N")]
    public async Task Already_spent_points_can_make_the_wallet_negative_after_an_obligation_reduction()
    {
        using var f = new AccrualFixture();
        f.Set(f.View(balance: 0, earned: true, earnedPoints: 10));
        var result = await f.Service.AdjustAsync(f.Order, 700m, "Giảm nghĩa vụ", f.Actor, f.Token);
        Assert.Equal((-3, -3), (result.Points, result.BalanceAfter));
        f.Entry(Assert.Single(f.Store.Entries), LoyaltyTransactionTypes.EarnedAdjusted, -3, true, rate: 100m);
        Assert.Equal(-3, f.Store.Balances[f.Wallet]);
        Assert.Single(f.Store.Saves);
        f.Tokens();
    }

    [Fact, Trait("CaseId", "EARN-ADJUST-03"), Trait("Classification", "N")]
    public async Task An_increased_approved_value_adds_only_the_difference_from_points_already_earned()
    {
        using var f = new AccrualFixture();
        f.Set(f.View(balance: 10, earned: true, earnedPoints: 10));
        var result = await f.Service.AdjustAsync(f.Order, 1200m, "Điều chỉnh tăng giá trị", f.Actor, f.Token);
        Assert.Equal((2, 12), (result.Points, result.BalanceAfter));
        f.Entry(Assert.Single(f.Store.Entries), LoyaltyTransactionTypes.EarnedAdjusted, 2, true, rate: 100m);
        Assert.Single(f.Store.Saves);
        f.Tokens();
    }

    [Fact, Trait("CaseId", "EARN-ADJUST-04"), Trait("Classification", "A")]
    public async Task A_blank_reason_is_rejected_before_reading_or_writing_the_store()
    {
        using var f = new AccrualFixture();
        var error = await Assert.ThrowsAsync<LoyaltyOperationException>(() => f.Service.AdjustAsync(f.Order, 800m, " 	 ", f.Actor, f.Token));
        Assert.Equal("validation_error", error.Code);
        Assert.Equal("Sửa điểm phải có lý do.", error.Message);
        Assert.Empty(f.Store.Reads);
        f.NoWrites();
    }

    [Fact, Trait("CaseId", "EARN-ADJUST-05"), Trait("Classification", "A")]
    public async Task Missing_original_earning_rate_requires_reconciliation_instead_of_todays_rate()
    {
        using var f = new AccrualFixture();
        f.Set(f.View(earned: true, earnedPoints: 10) with { Program = null });
        var error = await Assert.ThrowsAsync<LoyaltyOperationException>(() => f.Service.AdjustAsync(f.Order, 800m, "Giảm giá trị", f.Actor, f.Token));
        Assert.Equal("conflict", error.Code);
        Assert.Equal("Điểm cũ thiếu tỷ lệ tích điểm gốc; cần đối soát trước khi điều chỉnh tiền.", error.Message);
        f.NoWrites();
        f.Tokens();
    }

    [Fact, Trait("CaseId", "EARN-ADJUST-06"), Trait("Classification", "A")]
    public async Task A_store_lookup_failure_is_propagated_without_appending_a_correction()
    {
        using var f = new AccrualFixture();
        var failure = new InvalidOperationException("ledger lookup unavailable");
        f.Store.ReadFailure = failure;
        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => f.Service.AdjustAsync(f.Order, 800m, "Giảm giá trị", f.Actor, f.Token));
        Assert.Same(failure, error);
        f.NoWrites();
        f.Tokens();
    }

    [Fact, Trait("CaseId", "EARN-ADJUST-07"), Trait("Classification", "A")]
    public async Task An_unearned_order_cannot_mint_points_through_the_adjustment_entry_point()
    {
        using var f = new AccrualFixture();
        f.Set(f.View(balance: 0));
        var result = await f.Service.AdjustAsync(f.Order, 1200m, "Điều chỉnh trước khi cộng", f.Actor, f.Token);
        Assert.False(result.Earned);
        Assert.Equal((0, 0, LoyaltyAccrualBlock.None), (result.Points, result.BalanceAfter, result.Block));
        f.NoWrites();
        f.Tokens();
    }

    [Fact, Trait("CaseId", "EARN-ADJUST-08"), Trait("Classification", "B")]
    public async Task Zero_approved_obligation_removes_all_points_earned_for_that_order()
    {
        using var f = new AccrualFixture();
        f.Set(f.View(earned: true, earnedPoints: 10));
        var result = await f.Service.AdjustAsync(f.Order, 0m, "Đóng toàn bộ nghĩa vụ", f.Actor, f.Token);
        Assert.Equal((-10, 0), (result.Points, result.BalanceAfter));
        f.Entry(Assert.Single(f.Store.Entries), LoyaltyTransactionTypes.EarnedAdjusted, -10, true, rate: 100m);
        Assert.Single(f.Store.Saves);
        f.Tokens();
    }

    [Fact, Trait("CaseId", "EARN-ADJUST-09"), Trait("Classification", "B")]
    public async Task An_unchanged_obligation_does_not_reaward_points_that_were_spent()
    {
        using var f = new AccrualFixture();
        f.Set(f.View(balance: 0, earned: true, earnedPoints: 10));
        var result = await f.Service.AdjustAsync(f.Order, 1000m, "Đối soát số tiền chuyển", f.Actor, f.Token);
        Assert.Equal((0, 0), (result.Points, result.BalanceAfter));
        Assert.Equal(0, f.Store.Balances[f.Wallet]);
        f.NoWrites();
        f.Tokens();
    }

    [Fact, Trait("CaseId", "EARN-ADJUST-10"), Trait("Classification", "B")]
    public async Task One_cent_below_the_next_point_threshold_removes_exactly_one_point()
    {
        using var f = new AccrualFixture();
        f.Set(f.View(earned: true, earnedPoints: 10));
        var result = await f.Service.AdjustAsync(f.Order, 999.99m, "Giảm dưới ngưỡng", f.Actor, f.Token);
        Assert.Equal((-1, 9), (result.Points, result.BalanceAfter));
        f.Entry(Assert.Single(f.Store.Entries), LoyaltyTransactionTypes.EarnedAdjusted, -1, true, rate: 100m);
        Assert.Single(f.Store.Saves);
        f.Tokens();
    }

}
