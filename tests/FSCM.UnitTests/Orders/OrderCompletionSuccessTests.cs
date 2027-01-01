using FSCM.Application.Features.Orders;
namespace FSCM.UnitTests.Orders;
[Trait("ProductionMethod", "OrderCompletionService.EvaluateAsync(Guid salesOrderId, Guid? actorUserId, CancellationToken cancellationToken)")]
public sealed class OrderCompletionSuccessTests
{
    private static async Task Completed(CompletionFixture f)
    {
        var result = await f.Service.EvaluateAsync(f.Order, f.Actor, f.Token);
        Assert.Equal(new OrderCompletionResult(f.Order, true, OrderCompletionBlock.None, "Đơn đã hoàn tất."), result);
        Assert.Equal(f.Order, Assert.Single(f.Store.Completed)); Assert.Equal(OrderStatuses.Completed, f.Store.View!.Status);
        Assert.Equal(["order:read", "order:complete", "accrual:Completed"], f.Trace); f.CompletionCall();
        var entry = Assert.Single(f.Points.Store.Entries); f.Points.Entry(entry, "Earned", 10, true, rate: 100);
        Assert.Equal(20, f.Points.Store.Balances[f.Points.Wallet]); Assert.Single(f.Points.Store.Saves); f.Points.Tokens();
    }
    private static async Task Held(CompletionFixture f, OrderCompletionBlock block, string explanation, string pendingReason)
    {
        var result = await f.Service.EvaluateAsync(f.Order, f.Actor, f.Token);
        Assert.Equal(new OrderCompletionResult(f.Order, false, block, explanation), result);
        Assert.Empty(f.Store.Attempts); Assert.Empty(f.Store.Completed); Assert.Equal(OrderStatuses.Delivered, f.Store.View!.Status);
        Assert.Equal(["order:read", "accrual:Delivered"], f.Trace);
        var entry = Assert.Single(f.Points.Store.Entries); f.Points.Entry(entry, "PendingEarn", 10, false);
        Assert.Equal(pendingReason, entry.Note); Assert.Equal(10, f.Points.Store.Balances[f.Points.Wallet]); f.Points.Tokens();
    }
    [Fact, Trait("CaseId", "COMPLETE-EVALUATE-01"), Trait("Classification", "N")]
    public async Task Settled_delivered_order_completes_before_its_points_are_earned()
    { using var f = new CompletionFixture(); await Completed(f); }
    [Fact, Trait("CaseId", "COMPLETE-EVALUATE-02"), Trait("Classification", "N")]
    public async Task Unpaid_order_stays_delivered_and_records_pending_points()
    {
        using var f = new CompletionFixture(); f.Store.View = f.Store.View! with { PaymentSettled = false };
        f.Points.Set(f.Points.View() with { OrderStatus = OrderStatuses.Delivered, PaymentSettled = false });
        await Held(f, OrderCompletionBlock.NotFullyPaid, "Chờ thanh toán đủ giá trị đơn.", "Đơn chưa thanh toán đủ giá trị thực.");
    }
    [Fact, Trait("CaseId", "COMPLETE-EVALUATE-03"), Trait("Classification", "N")]
    public async Task Open_complaint_keeps_completion_and_points_pending()
    {
        using var f = new CompletionFixture(); f.Store.View = f.Store.View! with { HasOpenComplaint = true };
        f.Points.Set(f.Points.View() with { OrderStatus = OrderStatuses.Delivered, HasOpenComplaint = true });
        await Held(f, OrderCompletionBlock.ComplaintOpen, "Chờ xử lý yêu cầu hoặc khiếu nại chưa đóng.", "Đơn còn khiếu nại đang xử lý.");
    }
    [Fact, Trait("CaseId", "COMPLETE-EVALUATE-04"), Trait("Classification", "A")]
    public async Task Order_read_failure_stops_before_completion_and_accrual()
    {
        using var f = new CompletionFixture(); var error = new IOException("order unavailable"); f.Store.ReadFailure = error;
        Assert.Same(error, await Assert.ThrowsAsync<IOException>(() => f.Service.EvaluateAsync(f.Order, f.Actor, f.Token)));
        Assert.Empty(f.Store.Attempts); Assert.Empty(f.Points.Store.Reads); f.Points.NoWrites(); Assert.Equal(["order:read"], f.Trace);
    }
    [Fact, Trait("CaseId", "COMPLETE-EVALUATE-05"), Trait("Classification", "A")]
    public async Task Accrual_failure_propagates_after_completion_has_been_written()
    {
        using var f = new CompletionFixture(); var error = new IOException("ledger unavailable"); f.Points.Store.ReadFailure = error;
        Assert.Same(error, await Assert.ThrowsAsync<IOException>(() => f.Service.EvaluateAsync(f.Order, f.Actor, f.Token)));
        Assert.Equal(f.Order, Assert.Single(f.Store.Completed)); Assert.Equal(OrderStatuses.Completed, f.Store.View!.Status);
        Assert.Single(f.Points.Store.Reads); f.Points.NoWrites(); f.CompletionCall();
    }
    [Fact, Trait("CaseId", "COMPLETE-EVALUATE-07"), Trait("Classification", "B")]
    public async Task Exact_end_of_the_complaint_grace_period_allows_completion()
    {
        using var f = new CompletionFixture(); f.Store.View = f.Store.View! with { DeliveredAt = CompletionFixture.Now.AddDays(-3) };
        await Completed(f);
    }
    [Fact, Trait("CaseId", "COMPLETE-EVALUATE-10"), Trait("Classification", "B")]
    public async Task One_tick_before_the_grace_period_ends_keeps_the_order_pending()
    {
        using var f = new CompletionFixture(); f.Store.View = f.Store.View! with { DeliveredAt = CompletionFixture.Now.AddDays(-3).AddTicks(1) };
        await Held(f, OrderCompletionBlock.ComplaintGracePending,
            "Đang chờ hết thời gian tiếp nhận khiếu nại 3 ngày tính từ lúc nhận đủ hàng.", "Đơn chưa được chốt hoàn tất.");
    }
}
