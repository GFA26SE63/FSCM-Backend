using FSCM.Application.Features.Loyalty;
using FSCM.Application.Features.Orders;
using FSCM.Domain.Entities;
using FSCM.UnitTests.Orders;

namespace FSCM.UnitTests.Loyalty;

public sealed class LoyaltyCurrentReasonTests
{
    private static readonly DateTimeOffset Now = new(2026, 11, 30, 12, 0, 0, TimeSpan.Zero);

    [Theory]
    [InlineData(true, true, false, OrderStatuses.Delivered, OrderCompletionBlock.None)]
    [InlineData(false, true, false, OrderStatuses.Delivered, OrderCompletionBlock.ComplaintGracePending)]
    [InlineData(true, false, false, OrderStatuses.Delivered, OrderCompletionBlock.NotFullyPaid)]
    [InlineData(true, true, true, OrderStatuses.Delivered, OrderCompletionBlock.ComplaintOpen)]
    [InlineData(true, true, false, OrderStatuses.Delivering, OrderCompletionBlock.NotDelivered)]
    public void Current_reason_uses_the_same_gates_as_completion(
        bool collectedCredit, bool paid, bool complaint, string status, OrderCompletionBlock expected)
    {
        var view = new OrderCompletionView(Guid.NewGuid(), status, paid, complaint,
            Now.AddHours(-1), 3, collectedCredit);
        Assert.Equal(expected, OrderCompletionService.Assess(view, Now).Block);
        Assert.Equal(OrderCompletionBlock.None, OrderCompletionService.Assess(
            view with { Status = OrderStatuses.Delivered, PaymentSettled = true,
                HasOpenComplaint = false, DeliveredAt = Now.AddDays(-4) }, Now).Block);
    }

    [Fact]
    public async Task Full_credit_payment_completes_and_awards_once_without_waiting_three_days()
    {
        var id = Guid.NewGuid(); var balance = Guid.NewGuid();
        var orders = new FakeOrderCompletionStore();
        orders.Views[id] = new(id, OrderStatuses.Delivered, true, false, Now.AddHours(-1), 3, true);
        var points = new FakeLoyaltyAccrualStore();
        points.Views[id] = new(id, Guid.NewGuid(), OrderStatuses.Delivered, 259_000, true, false,
            new(Guid.NewGuid(), 100_000), new(balance, 0, 0), false, true)
            { PendingPointsForOrder = 2 };
        orders.OnCompleted = orderId => points.Views[orderId] = points.Views[orderId] with { OrderStatus = OrderStatuses.Completed };
        var clock = new Clock();
        var service = new OrderCompletionService(orders, new LoyaltyAccrualService(points, clock), clock);
        Assert.True((await service.EvaluateAsync(id, null, default)).Completed);
        await service.EvaluateAsync(id, null, default);
        Assert.Single(orders.Completed);
        Assert.Equal(2, Assert.Single(points.Rows, r => r.Type == LoyaltyTransactionTypes.Earned).Points);
    }

    [Fact]
    public async Task Card_preserves_historical_note_but_reports_current_paid_credit_state_without_writing()
    {
        var id = Guid.NewGuid(); var note = "Đơn chưa thanh toán đủ giá trị thực.";
        var entry = new LoyaltyLedgerEntry(Guid.NewGuid(), "PendingEarn", 2, 0, note,
            Now.AddHours(-1), id, "DH-TEST", null, null);
        var store = new CardStore(new(new Retailer { Id = Guid.NewGuid(), Code = "RET-1", Name = "Điểm bán" },
            null, null, [entry]));
        var orders = new FakeOrderCompletionStore();
        orders.Views[id] = new(id, OrderStatuses.Delivered, true, false, Now.AddHours(-1), 3, true);
        var service = new LoyaltyCardService(store, orders, new Clock());
        var card = await service.GetAsync(Guid.NewGuid(), "Admin", store.Data.Retailer.Id, default);
        var row = Assert.Single(card.Ledger);
        Assert.Equal(note, row.Note);
        Assert.Contains("Đã đủ điều kiện", row.CurrentReason);
        Assert.Equal(2, card.PendingPoints);
        Assert.Empty(orders.Completed);

        orders.Views[id] = orders.Views[id] with { HasOpenComplaint = true };
        card = Assert.Single(await service.ListAsync(Guid.NewGuid(), "Admin", default));
        Assert.Contains("khiếu nại chưa đóng", Assert.Single(card.Ledger).CurrentReason);

        store.Data = store.Data with { Ledger = [entry, new(Guid.NewGuid(), "Earned", 2, 2, "Đã cộng",
            Now, id, "DH-TEST", null, null), new(Guid.NewGuid(), "PendingEarnCancelled", -2, 0, "Hủy chờ",
            Now, id, "DH-TEST", null, null)] };
        card = await service.GetAsync(Guid.NewGuid(), "Admin", store.Data.Retailer.Id, default);
        Assert.Equal("Đơn đã được cộng điểm.", card.Ledger.First().CurrentReason);
        Assert.Equal(0, card.PendingPoints);
        Assert.Equal(note, card.Ledger.First().Note);
    }

    [Theory]
    [InlineData(false, true, "lập hóa đơn")]
    [InlineData(true, false, "chưa được thanh toán đủ")]
    [InlineData(true, true, "đang chờ ghi nhận cộng điểm")]
    public async Task Receipt_invoice_card_reason_does_not_wait_for_completion_or_open_claim(
        bool invoice, bool paid, string expected)
    {
        var id = Guid.NewGuid();
        var entry = new LoyaltyLedgerEntry(Guid.NewGuid(), "PendingEarn", 7, 0, "Lý do cũ",
            Now, id, "DO-TEST", null, null);
        var cardStore = new CardStore(new(new Retailer { Id = Guid.NewGuid(), Code = "RET-1", Name = "Điểm bán" },
            null, null, [entry]));
        var points = new FakeLoyaltyAccrualStore();
        points.Views[id] = new(id, cardStore.Data.Retailer.Id, OrderStatuses.Delivered, 780, paid, true,
            new(Guid.NewGuid(), 100), null, false, true)
            { UsesReceiptInvoice = true, HasReceiptInvoice = invoice };
        var service = new LoyaltyCardService(cardStore, new FakeOrderCompletionStore(), new Clock(), points);
        var card = await service.GetAsync(Guid.NewGuid(), "Admin", cardStore.Data.Retailer.Id, default);
        Assert.Contains(expected, Assert.Single(card.Ledger).CurrentReason);
        Assert.Equal("Lý do cũ", Assert.Single(card.Ledger).Note);
        Assert.Empty(points.Rows);
    }

    private sealed class Clock : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => Now;
    }

    private sealed class CardStore(LoyaltyCardData data) : ILoyaltyCardStore
    {
        public LoyaltyCardData Data { get; set; } = data;
        public Task<LoyaltyCardData> GetAsync(Guid actor, string role, Guid? retailerId, CancellationToken ct) => Task.FromResult(Data);
        public Task<Guid> FindRetailerIdByCodeAsync(string code, CancellationToken ct) => Task.FromResult(Data.Retailer.Id);
        public Task<IReadOnlyCollection<LoyaltyCardData>> ListAsync(Guid actor, string role, CancellationToken ct) =>
            Task.FromResult<IReadOnlyCollection<LoyaltyCardData>>([Data]);
    }
}
