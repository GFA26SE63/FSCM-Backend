using FSCM.Application.Features.Loyalty;
using FSCM.Application.Features.Orders;
using FSCM.UnitTests.Loyalty;

namespace FSCM.UnitTests.Orders;

// Legacy disposition: LoyaltyCurrentReasonTests' five completion-gate rows and repeated
// expired-grace assertion -> COMPLETE-ASSESS-01/03/04/05/06/08.
// Completion uses the real accrual collaborator with controlled ledger storage.
// Loyalty-card Get/List assertions remain with those caller methods, not as more completion cases.

[Trait("ProductionMethod", "OrderCompletionService.EvaluateAsync(Guid salesOrderId, Guid? actorUserId, CancellationToken cancellationToken)")]
public sealed class OrderCompletionEvaluationTests
{
    [Fact, Trait("CaseId", "COMPLETE-EVALUATE-06"), Trait("Classification", "A")]
    public async Task A_completion_write_failure_does_not_start_accrual()
    {
        using var f = new CompletionFixture();
        var failure = new InvalidOperationException("completion write unavailable");
        f.Store.WriteFailure = failure;
        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => f.Service.EvaluateAsync(f.Order, f.Actor, f.Token));
        Assert.Same(failure, error);
        Assert.Empty(f.Store.Completed);
        Assert.Equal(OrderStatuses.Delivered, f.Store.View!.Status);
        Assert.Empty(f.Points.Store.Reads);
        f.Points.NoWrites();
        Assert.Equal(new[] { "order:read", "order:complete" }, f.Trace);
        f.CompletionCall();
    }

    [Fact, Trait("CaseId", "COMPLETE-EVALUATE-08"), Trait("Classification", "B")]
    public async Task An_unknown_order_does_not_call_completion_or_loyalty()
    {
        using var f = new CompletionFixture();
        f.Store.View = null;
        var result = await f.Service.EvaluateAsync(f.Order, f.Actor, f.Token);
        Assert.Equal(new OrderCompletionResult(f.Order, false, OrderCompletionBlock.NotFound, "Không tìm thấy đơn."), result);
        Assert.Empty(f.Store.Attempts);
        Assert.Empty(f.Store.Completed);
        Assert.Empty(f.Points.Store.Reads);
        f.Points.NoWrites();
        Assert.Equal(new[] { "order:read" }, f.Trace);
    }

    [Fact, Trait("CaseId", "COMPLETE-EVALUATE-09"), Trait("Classification", "B")]
    public async Task An_already_completed_order_does_not_repeat_completion_or_accrual()
    {
        using var f = new CompletionFixture();
        f.Store.View = f.Store.View! with { Status = OrderStatuses.Completed };
        f.Points.Set(f.Points.View(earned: true, earnedPoints: 10));
        var result = await f.Service.EvaluateAsync(f.Order, f.Actor, f.Token);
        Assert.Equal(new OrderCompletionResult(f.Order, false, OrderCompletionBlock.AlreadyCompleted, "Đơn đã hoàn tất từ trước."), result);
        Assert.Empty(f.Store.Attempts);
        Assert.Empty(f.Points.Store.Reads);
        f.Points.NoWrites();
    }

}

[Trait("ProductionMethod", "OrderCompletionService.Assess(OrderCompletionView view, DateTimeOffset now)")]
public sealed class OrderCompletionAssessmentTests
{
    [Fact, Trait("CaseId", "COMPLETE-ASSESS-01"), Trait("Classification", "N")]
    public void Collected_credit_payment_bypasses_the_complaint_grace_delay()
    {
        using var f = new CompletionFixture();
        var view = f.Store.View! with { DeliveredAt = CompletionFixture.Now.AddHours(-1), HasCollectedCreditPayment = true };
        Assert.Equal((OrderCompletionBlock.None, "Đã đủ điều kiện hoàn tất, đang chờ hệ thống xử lý."), OrderCompletionService.Assess(view, CompletionFixture.Now));
    }

    [Fact, Trait("CaseId", "COMPLETE-ASSESS-02"), Trait("Classification", "N")]
    public void A_zero_day_grace_setting_does_not_delay_an_otherwise_settled_order()
    {
        using var f = new CompletionFixture();
        var view = f.Store.View! with { DeliveredAt = CompletionFixture.Now, CompletionGraceDays = 0 };
        Assert.Equal((OrderCompletionBlock.None, "Đã đủ điều kiện hoàn tất, đang chờ hệ thống xử lý."), OrderCompletionService.Assess(view, CompletionFixture.Now));
    }

    [Fact, Trait("CaseId", "COMPLETE-ASSESS-03"), Trait("Classification", "N")]
    public void An_elapsed_grace_period_releases_a_non_credit_order()
    {
        using var f = new CompletionFixture();
        Assert.Equal((OrderCompletionBlock.None, "Đã đủ điều kiện hoàn tất, đang chờ hệ thống xử lý."), OrderCompletionService.Assess(f.Store.View!, CompletionFixture.Now));
    }

    [Fact, Trait("CaseId", "COMPLETE-ASSESS-04"), Trait("Classification", "A")]
    public void An_inflight_order_is_not_treated_as_received()
    {
        using var f = new CompletionFixture();
        var view = f.Store.View! with { Status = OrderStatuses.Delivering, HasCollectedCreditPayment = true };
        Assert.Equal((OrderCompletionBlock.NotDelivered, "Chờ nhận đủ mọi phần giao."), OrderCompletionService.Assess(view, CompletionFixture.Now));
    }

    [Fact, Trait("CaseId", "COMPLETE-ASSESS-05"), Trait("Classification", "A")]
    public void Collected_credit_does_not_override_an_unsettled_payment_state()
    {
        using var f = new CompletionFixture();
        var view = f.Store.View! with { PaymentSettled = false, HasCollectedCreditPayment = true };
        Assert.Equal((OrderCompletionBlock.NotFullyPaid, "Chờ thanh toán đủ giá trị đơn."), OrderCompletionService.Assess(view, CompletionFixture.Now));
    }

    [Fact, Trait("CaseId", "COMPLETE-ASSESS-06"), Trait("Classification", "A")]
    public void Collected_credit_does_not_override_an_open_claim()
    {
        using var f = new CompletionFixture();
        var view = f.Store.View! with { HasOpenComplaint = true, HasCollectedCreditPayment = true };
        Assert.Equal((OrderCompletionBlock.ComplaintOpen, "Chờ xử lý yêu cầu hoặc khiếu nại chưa đóng."), OrderCompletionService.Assess(view, CompletionFixture.Now));
    }

    [Fact, Trait("CaseId", "COMPLETE-ASSESS-07"), Trait("Classification", "B")]
    public void Completed_is_an_explicit_terminal_state()
    {
        using var f = new CompletionFixture();
        var view = f.Store.View! with { Status = OrderStatuses.Completed };
        Assert.Equal((OrderCompletionBlock.AlreadyCompleted, "Đơn đã hoàn tất."), OrderCompletionService.Assess(view, CompletionFixture.Now));
    }

    [Fact, Trait("CaseId", "COMPLETE-ASSESS-08"), Trait("Classification", "B")]
    public void A_non_credit_receipt_inside_the_grace_period_remains_pending()
    {
        using var f = new CompletionFixture();
        var view = f.Store.View! with { DeliveredAt = CompletionFixture.Now.AddHours(-1) };
        Assert.Equal((OrderCompletionBlock.ComplaintGracePending, "Đang chờ hết thời gian tiếp nhận khiếu nại 3 ngày tính từ lúc nhận đủ hàng."), OrderCompletionService.Assess(view, CompletionFixture.Now));
    }

    [Fact, Trait("CaseId", "COMPLETE-ASSESS-09"), Trait("Classification", "B")]
    public void One_tick_before_the_grace_deadline_is_still_pending()
    {
        using var f = new CompletionFixture();
        var view = f.Store.View! with { DeliveredAt = CompletionFixture.Now.AddDays(-3).AddTicks(1) };
        Assert.Equal((OrderCompletionBlock.ComplaintGracePending, "Đang chờ hết thời gian tiếp nhận khiếu nại 3 ngày tính từ lúc nhận đủ hàng."), OrderCompletionService.Assess(view, CompletionFixture.Now));
    }

    [Fact, Trait("CaseId", "COMPLETE-ASSESS-10"), Trait("Classification", "B")]
    public void Exactly_at_the_grace_deadline_the_order_is_ready()
    {
        using var f = new CompletionFixture();
        var view = f.Store.View! with { DeliveredAt = CompletionFixture.Now.AddDays(-3) };
        Assert.Equal((OrderCompletionBlock.None, "Đã đủ điều kiện hoàn tất, đang chờ hệ thống xử lý."), OrderCompletionService.Assess(view, CompletionFixture.Now));
    }

}
