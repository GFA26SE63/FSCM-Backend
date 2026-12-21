using FSCM.Application.Features.Loyalty;
using FSCM.Application.Features.Orders;
using FSCM.UnitTests.Orders;

namespace FSCM.UnitTests.Loyalty;

public sealed class ReceiptInvoiceAccrualTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 21, 8, 0, 0, TimeSpan.Zero);

    [Theory]
    [InlineData(false, true, LoyaltyAccrualBlock.NotFullyReceived, 0)]
    [InlineData(true, false, LoyaltyAccrualBlock.NotFullyPaid, 0)]
    [InlineData(true, true, LoyaltyAccrualBlock.None, 7)]
    public async Task Invoice_and_payment_gate_points_independently_of_open_claim_and_completed_status(
        bool invoice, bool paid, LoyaltyAccrualBlock block, int earned)
    {
        var id = Guid.NewGuid();
        var points = new FakeLoyaltyAccrualStore();
        points.Views[id] = View(id) with { HasReceiptInvoice = invoice, PaymentSettled = paid };
        var service = new LoyaltyAccrualService(points, new Clock());
        var result = await service.EvaluateAsync(id, null, default);
        Assert.Equal(block, result.Block);
        Assert.Equal(earned > 0, result.Earned);
        Assert.Equal(earned, points.Rows.Where(r => r.Type == LoyaltyTransactionTypes.Earned).Sum(r => r.Points));
        await service.EvaluateAsync(id, null, default);
        Assert.Equal(earned > 0 ? 1 : 0, points.Rows.Count(r => r.Type == LoyaltyTransactionTypes.Earned));
    }

    [Fact]
    public async Task Prepaid_invoice_awards_on_receipt_evaluation_without_another_payment_event()
    {
        var id = Guid.NewGuid();
        var points = new FakeLoyaltyAccrualStore();
        points.Views[id] = View(id);
        var orders = new FakeOrderCompletionStore();
        orders.Views[id] = new(id, OrderStatuses.Delivered, true, true, Now, 3, false);
        var clock = new Clock();
        var completion = new OrderCompletionService(orders, new LoyaltyAccrualService(points, clock), clock);
        var result = await completion.EvaluateAsync(id, null, default);
        Assert.False(result.Completed);
        Assert.Equal(OrderCompletionBlock.ComplaintOpen, result.Block);
        Assert.Equal(7, Assert.Single(points.Rows, r => r.Type == LoyaltyTransactionTypes.Earned).Points);
        Assert.Empty(orders.Completed);
    }

    [Fact]
    public async Task Credit_collection_converts_pending_and_financial_correction_does_not_award_twice()
    {
        var id = Guid.NewGuid(); var balance = Guid.NewGuid();
        var points = new FakeLoyaltyAccrualStore();
        points.Views[id] = View(id) with { PaymentSettled = false, Balance = new(balance, 0, 0) };
        var service = new LoyaltyAccrualService(points, new Clock());
        Assert.False((await service.EvaluateAsync(id, null, default)).Earned);
        points.Views[id] = points.Views[id] with { PaymentSettled = true, HasLivePending = true, PendingPointsForOrder = 7 };
        Assert.True((await service.EvaluateAsync(id, null, default)).Earned);
        Assert.Equal(-7, Assert.Single(points.Rows, r => r.Type == LoyaltyTransactionTypes.PendingEarnCancelled).Points);
        Assert.Equal(-2, (await service.AdjustAsync(id, 580, "Giảm nghĩa vụ sau khiếu nại", null, default)).Points);
        Assert.Equal(0, (await service.AdjustAsync(id, 580, "Hoàn tiền đã duyệt", null, default)).Points);
        Assert.Equal(5, points.Balances[balance]);
    }

    private static LoyaltyAccrualView View(Guid id) => new(id, Guid.NewGuid(), OrderStatuses.Delivered,
        780, true, true, new(Guid.NewGuid(), 100), null, false, false)
        { UsesReceiptInvoice = true, HasReceiptInvoice = true };

    private sealed class Clock : TimeProvider { public override DateTimeOffset GetUtcNow() => Now; }
}
