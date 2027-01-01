using FSCM.Application.Features.Notifications;
using FSCM.Application.Features.Orders;
using FSCM.Domain.Entities;
namespace FSCM.UnitTests.Orders;

[Trait("ProductionMethod", "OrderDeadlineService.SweepAsync(int prepaidPaymentWindowDays, CancellationToken cancellationToken)")]
public sealed class OrderDeadlineTests
{
    // Expiration/reminder success invokes sealed services; these cases isolate sweep selection and guards.
    private static readonly DateTimeOffset At = new(2027, 1, 11, 3, 0, 0, TimeSpan.Zero);
    private static readonly Guid Id = Guid.Parse("c2000000-0000-0000-0000-000000000001");
    private sealed class Clock : TimeProvider { public override DateTimeOffset GetUtcNow() => At; }
    private sealed class Fixture : IDisposable
    {
        private readonly CancellationTokenSource cancellation = new();
        internal CancellationToken Token => cancellation.Token;
        internal DeadlineStore Store { get; } = new();
        internal ReleaseCaseStore ReleaseStore { get; } = new();
        internal OrderDeadlineService Service => new(Store, new OrderReleaseService(ReleaseStore, new Clock()), new OrderNotificationService(new UnusedNotifications(), new Clock()), new Clock());
        internal async Task Empty(int days, DateTimeOffset cutoff, DateTimeOffset reminderStart, DateTimeOffset reminderEnd)
        {
            Assert.Equal(new OrderDeadlineSweepResult(0, 0, 0), await Service.SweepAsync(days, Token));
            Assert.Equal(new[] { "Quotes", "Payments", "Reminders" }, Store.Calls); Assert.Equal(At, Store.QuoteAt); Assert.Equal(cutoff, Store.Cutoff);
            Assert.Equal((reminderStart, reminderEnd), Store.ReminderRange); Clean();
        }
        internal void Clean() { Assert.Empty(ReleaseStore.Calls); Assert.Empty(Store.History); Assert.Equal(0, Store.Saves); Assert.All(Store.Tokens, token => Assert.Equal(Token, token)); }
        public void Dispose() => cancellation.Dispose();
    }
    private sealed class DeadlineStore : IOrderDeadlineStore
    {
        internal List<Guid> Quotes = [], Payments = [], Reminders = [];
        internal OrderDeadlineView? View;
        internal List<string> Calls = [];
        internal List<CancellationToken> Tokens = [];
        internal List<OrderStatusHistory> History = [];
        internal string? Fail;
        internal IOException Failure = new("deadline read unavailable");
        internal DateTimeOffset QuoteAt, Cutoff;
        internal (DateTimeOffset, DateTimeOffset) ReminderRange;
        internal int Saves;
        private void Call(string method, CancellationToken ct) { Calls.Add(method); Tokens.Add(ct); if (Fail == method) throw Failure; }
        public Task<IReadOnlyCollection<Guid>> ListExpiredQuoteOrderIdsAsync(DateTimeOffset now, CancellationToken ct)
        { QuoteAt = now; Call("Quotes", ct); return Task.FromResult<IReadOnlyCollection<Guid>>(Quotes); }
        public Task<IReadOnlyCollection<Guid>> ListExpiredPrepaidOrderIdsAsync(DateTimeOffset before, CancellationToken ct)
        { Cutoff = before; Call("Payments", ct); return Task.FromResult<IReadOnlyCollection<Guid>>(Payments); }
        public Task<IReadOnlyCollection<Guid>> ListPrepaidReminderOrderIdsAsync(DateTimeOffset after, DateTimeOffset before, CancellationToken ct)
        { ReminderRange = (after, before); Call("Reminders", ct); return Task.FromResult<IReadOnlyCollection<Guid>>(Reminders); }
        public Task<OrderDeadlineView?> LoadForUpdateAsync(Guid id, CancellationToken ct)
        { Assert.Equal(Id, id); Call("Load", ct); return Task.FromResult(View); }
        public void AddHistory(OrderStatusHistory history) => History.Add(history);
        public Task SaveChangesAsync(CancellationToken ct) { Call("Save", ct); Saves++; return Task.CompletedTask; }
        public async Task ExecuteInTransactionAsync(Func<CancellationToken, Task> operation, CancellationToken ct)
        { Call("Transaction", ct); await operation(ct); }
        public void ClearTracking() => Calls.Add("Clear");
    }
    private sealed class UnusedNotifications : IOrderNotificationStore
    {
        public Task<Guid?> FindRetailerUserIdAsync(Guid id, CancellationToken ct) => throw new InvalidOperationException("Guard must not notify");
        public Task<bool> ExistsAsync(Guid user, string type, Guid order, Guid? related, CancellationToken ct) => throw new InvalidOperationException("Guard must not notify");
        public void Add(Notification row) => throw new InvalidOperationException("Guard must not notify");
        public Task SaveChangesAsync(CancellationToken ct) => throw new InvalidOperationException("Guard must not notify");
    }
    [Fact, Trait("CaseId", "DEADLINE-SWEEP-01"), Trait("Classification", "N")]
    public async Task Empty_worklists_return_zero_counts_and_use_the_configured_cutoffs()
    { using var f = new Fixture(); await f.Empty(14, new(2026, 12, 28, 3, 0, 0, TimeSpan.Zero), new(2026, 12, 29, 3, 0, 0, TimeSpan.Zero), new(2026, 12, 30, 3, 0, 0, TimeSpan.Zero)); }
    [Fact, Trait("CaseId", "DEADLINE-SWEEP-02"), Trait("Classification", "B")]
    public async Task Minimum_one_day_window_preserves_the_current_forward_reminder_range()
    { using var f = new Fixture(); await f.Empty(1, new(2027, 1, 10, 3, 0, 0, TimeSpan.Zero), At, new(2027, 1, 12, 3, 0, 0, TimeSpan.Zero)); }
    [Fact, Trait("CaseId", "DEADLINE-SWEEP-03"), Trait("Classification", "B")]
    public async Task Maximum_30_day_window_is_accepted()
    { using var f = new Fixture(); await f.Empty(30, new(2026, 12, 12, 3, 0, 0, TimeSpan.Zero), new(2026, 12, 13, 3, 0, 0, TimeSpan.Zero), new(2026, 12, 14, 3, 0, 0, TimeSpan.Zero)); }
    [Theory, InlineData("DEADLINE-SWEEP-04", 0), InlineData("DEADLINE-SWEEP-05", 31), Trait("Classification", "B")]
    public async Task Window_outside_the_supported_range_is_rejected_before_reads(string caseId, int days)
    { using var f = new Fixture(); var error = await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => f.Service.SweepAsync(days, f.Token)); Assert.Equal("prepaidPaymentWindowDays", error.ParamName); Assert.Empty(f.Store.Calls); f.Clean(); }
    [Theory, InlineData("DEADLINE-SWEEP-06", "Quotes", 1), InlineData("DEADLINE-SWEEP-07", "Payments", 2), InlineData("DEADLINE-SWEEP-08", "Reminders", 3), Trait("Classification", "A")]
    public async Task Worklist_read_failure_stops_before_any_mutation(string caseId, string failing, int calls)
    { using var f = new Fixture(); f.Store.Fail = failing; Assert.Same(f.Store.Failure, await Assert.ThrowsAsync<IOException>(() => f.Service.SweepAsync(14, f.Token))); Assert.Equal(new[] { "Quotes", "Payments", "Reminders" }.Take(calls), f.Store.Calls); f.Clean(); }
    [Fact, Trait("CaseId", "DEADLINE-SWEEP-09"), Trait("Classification", "N")]
    public async Task Quote_expired_by_another_worker_since_selection_is_not_expired_again()
    {
        using var f = new Fixture(); f.Store.Quotes.Add(Id);
        var order = new SalesOrder { Id = Id, Status = "QuoteExpired", Version = 3 }; var quote = new SalesOrderQuote { SalesOrderId = Id, Status = "Expired", Version = 2, ExpiresAt = At.AddMinutes(-1) };
        f.Store.View = new(order, quote, null); Assert.Equal(new OrderDeadlineSweepResult(0, 0, 0), await f.Service.SweepAsync(14, f.Token));
        Assert.Equal("Expired", quote.Status); Assert.Equal(2, quote.Version); Assert.Equal("QuoteExpired", order.Status); Assert.Equal(3, order.Version);
        Assert.Equal(new[] { "Quotes", "Payments", "Reminders", "Transaction", "Load", "Clear" }, f.Store.Calls); f.Clean();
    }
    [Fact, Trait("CaseId", "DEADLINE-SWEEP-10"), Trait("Classification", "N")]
    public async Task Payment_settled_since_selection_is_not_cancelled_or_reminded()
    {
        using var f = new Fixture(); f.Store.Payments.Add(Id); f.Store.Reminders.Add(Id);
        var order = new SalesOrder { Id = Id, Status = "PaymentPending", PaymentMethod = "Prepaid", Version = 3 };
        var payment = new Payment { SalesOrderId = Id, Status = "Paid", Version = 2, Method = "Prepaid", Amount = 100, AdjustedAmount = 100, ConfirmedAmount = 100 };
        f.Store.View = new(order, new SalesOrderQuote { SalesOrderId = Id, Status = "Accepted" }, payment);
        Assert.Equal(new OrderDeadlineSweepResult(0, 0, 0), await f.Service.SweepAsync(14, f.Token));
        Assert.Equal("Paid", payment.Status); Assert.Equal(2, payment.Version); Assert.Equal(100m, payment.ConfirmedAmount); Assert.Equal("PaymentPending", order.Status); Assert.Equal(3, order.Version);
        Assert.Equal(new[] { "Quotes", "Payments", "Reminders", "Transaction", "Load", "Clear" }, f.Store.Calls); f.Clean();
    }
}
