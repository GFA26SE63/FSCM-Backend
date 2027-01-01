using FSCM.Application.Features.Quotes;
using FSCM.Application.Features.Orders;
using FSCM.Application.Features.Payments;
using FSCM.Domain.Authorization;
using FSCM.Domain.Entities;

namespace FSCM.UnitTests.Quotes;

internal sealed class QuoteFixture : IDisposable
{
    internal static readonly DateTimeOffset Now = new(2027, 1, 11, 3, 0, 0, TimeSpan.Zero);
    internal static readonly Guid Id = Guid.Parse("bb000000-0000-0000-0000-000000000001");
    internal static readonly Guid OrderId = Guid.Parse("bb000000-0000-0000-0000-000000000002");
    internal static readonly Guid RetailerId = Guid.Parse("bb000000-0000-0000-0000-000000000003");
    internal static readonly Guid Actor = Guid.Parse("bb000000-0000-0000-0000-000000000004");
    internal static readonly Guid RunId = Guid.Parse("bb000000-0000-0000-0000-000000000005");
    private readonly CancellationTokenSource cancellation = new();
    internal CancellationToken Token => cancellation.Token;
    internal QuoteCaseStore Store { get; } = new();
    internal QuoteCasePlans Plans { get; } = new();
    internal QuoteService Service => new(Store, Plans, new PurchaseOrderGateService(new QuoteUnusedGate(), new Clock()), new OrderReleaseService(new QuoteUnusedRelease(), new Clock()), new Clock(), new RetailerCreditPolicy(new QuoteUnusedPayments(), new Clock()));
    internal QuoteService WithRelease(OrderReleaseService release) => new(Store, Plans,
        new PurchaseOrderGateService(new QuoteUnusedGate(), new Clock()), release, new Clock(), new RetailerCreditPolicy(new QuoteUnusedPayments(), new Clock()));
    internal SalesOrderQuote Row => Store.View!.Quote;
    internal SalesOrder Order => Store.View!.Order;
    internal QuoteFixture()
    {
        var order = new SalesOrder { Id = OrderId, OrderCode = "DH-0000000001", RetailerId = RetailerId, Status = OrderStatuses.Quoted, Version = 3, IsDemandOrder = false, SubtotalAmount = 1000, FinalAmount = 1000, FinalPricePendingAllocation = false, CreatedAt = Now.AddDays(-1), UpdatedAt = Now.AddHours(-1) };
        var quote = new SalesOrderQuote { Id = Id, SalesOrderId = OrderId, AllocationRunId = RunId, RevisionNumber = 2, Status = "Issued", TotalAmount = 1000, IssuedAt = Now.AddHours(-1), ExpiresAt = Now.AddHours(1), Version = 2, CreatedAt = Now.AddHours(-1), UpdatedAt = Now.AddHours(-1) };
        var retailer = new Retailer { Id = RetailerId, Code = "10005000", Name = "Corner shop", UserAccountId = Actor, Status = "Active", CreditTermDays = 7, CreditLimit = 10000 };
        Store.View = new(quote, order, retailer, null);
    }
    internal Task<SalesOrderQuoteResult> Accept(int version = 2, string method = "Prepaid") => Service.AcceptAsync(Id, version, method, Actor, SystemRoles.Retailer, Token);
    internal Task<SalesOrderQuoteResult> Reject(int version = 2, string reason = "Not needed") => Service.RejectAsync(Id, version, reason, Actor, SystemRoles.Retailer, Token);
    internal void Request() { Order.OrderCode = "YC-0000000001"; Order.IsDemandOrder = true; }
    internal Task<IReadOnlyCollection<SalesOrderQuoteResult>> List(string role = SystemRoles.Retailer) => Service.ListForOrderAsync(OrderId, Actor, role, Token);
    internal async Task Error(Func<Task> action, string code, string message, int decisions = 0)
    { var error = await Assert.ThrowsAsync<QuoteOperationException>(action); Assert.Equal(code, error.Code); Assert.Equal(message, error.Message); NoWrites(decisions); }
    internal void NoWrites(int decisions = 0)
    { Assert.Equal(0, Store.Saves); Assert.Equal(decisions, Store.Decisions); Assert.Equal(0, Store.Transactions); Assert.Empty(Store.History); Assert.Empty(Store.AddedPurchaseOrders); Assert.Empty(Store.ClearedPlans); Assert.Empty(Plans.Calls); Tokens(); }
    internal void Tokens() { Assert.All(Store.Calls, c => Assert.Equal(Token, c.Token)); Assert.All(Plans.Calls, c => Assert.Equal(Token, c.Token)); }
    internal void Detail(SalesOrderQuoteResult result, string status = "Issued", int version = 2, DateTimeOffset? expiry = null)
    {
        Assert.Equal(Id, result.Id); Assert.Equal(OrderId, result.SalesOrderId); Assert.Equal("DH-0000000001", result.OrderCode); Assert.Equal(RunId, result.AllocationRunId); Assert.Equal(2, result.RevisionNumber); Assert.Equal(status, result.Status); Assert.Equal(1000m, result.TotalAmount); Assert.Equal(Now.AddHours(-1), result.IssuedAt); Assert.Equal(expiry ?? Now.AddHours(1), result.ExpiresAt); Assert.Equal(version, result.Version); Assert.Null(result.RejectionReason); Tokens();
    }
    internal void Accepted(SalesOrderQuoteResult result, int decisions = 0, DateTimeOffset? expiry = null)
    {
        Detail(result, "Accepted", 3, expiry); Assert.Equal(Now, result.AcceptedAt); Assert.Null(result.PurchaseOrderId); Assert.Null(result.PurchaseOrderCode); Assert.Equal("Accepted", Row.Status); Assert.Equal(Actor, Row.AcceptedByUserId); Assert.Equal(Now, Row.AcceptedAt); Assert.Equal(3, Row.Version); Assert.Equal(Now, Row.UpdatedAt);
        Assert.Equal(OrderStatuses.PaymentPending, Order.Status); Assert.Equal("Prepaid", Order.PaymentMethod); Assert.Equal(0, Order.CreditTermDays); Assert.Equal(4, Order.Version); Assert.Equal(Now, Order.UpdatedAt);
        var call = Assert.Single(Plans.Calls); Assert.Equal(OrderId, call.OrderId); Assert.Equal(OrderStatuses.PaymentPending, call.Status); Assert.Equal(4, call.Version); Assert.Equal("Prepaid", call.Method); Assert.Equal(1000m, call.Amount); Assert.Equal(Actor, call.Actor); Assert.Equal(Now, call.At); Assert.Equal(Id.ToString("N"), call.Reference);
        Assert.Equal(1, Store.Saves); Assert.Equal(decisions, Store.Decisions); Assert.Empty(Store.History); Tokens();
    }
    public void Dispose() => cancellation.Dispose();
    private sealed class Clock : TimeProvider { public override DateTimeOffset GetUtcNow() => Now; }
}

internal sealed class QuoteCasePlans : IPaymentPlanService
{
    internal List<(Guid OrderId, string Status, int Version, string? Method, decimal Amount, Guid Actor, DateTimeOffset At, string Reference, CancellationToken Token)> Calls { get; } = [];
    public Task CreateForFinalApprovedOrderAsync(SalesOrder order, Guid actor, DateTimeOffset at, string reference, CancellationToken ct)
    { Calls.Add((order.Id, order.Status, order.Version, order.PaymentMethod, order.FinalAmount, actor, at, reference, ct)); return Task.CompletedTask; }
    public Task CreateForDeliveredOrderAsync(SalesOrder order, Guid actor, DateTimeOffset at, CancellationToken ct) => throw new InvalidOperationException("Quote acceptance must not call delivered-order planning.");
}

internal sealed class QuoteCaseStore : IQuoteStore
{
    internal QuoteView? View;
    internal List<QuoteView> OtherQuotes { get; } = [];
    internal List<OrderStatusHistory> History { get; } = [];
    internal List<PurchaseOrder> AddedPurchaseOrders { get; } = [];
    internal List<Guid> ClearedPlans { get; } = [];
    internal bool ReservationSucceeds = true;
    internal List<(string Method, object? Argument, CancellationToken Token)> Calls { get; } = [];
    internal int Saves, Decisions, Transactions;
    internal string? FailingMethod;
    internal Exception? Failure;
    private void Call(string method, object? arg, CancellationToken ct)
    { Calls.Add((method, arg, ct)); if (method == FailingMethod) throw Failure ?? new IOException("quote store failed"); }
    public Task<QuoteView?> FindAsync(Guid id, bool update, CancellationToken ct)
    { Call(nameof(FindAsync), (id, update), ct); return Task.FromResult(View?.Quote.Id == id ? View : OtherQuotes.SingleOrDefault(v => v.Quote.Id == id)); }
    public Task<IReadOnlyCollection<QuoteView>> ListForOrderAsync(Guid id, CancellationToken ct)
    { Call(nameof(ListForOrderAsync), id, ct); var rows = View is null ? OtherQuotes : OtherQuotes.Prepend(View); return Task.FromResult<IReadOnlyCollection<QuoteView>>(rows.Where(v => v.Order.Id == id).OrderByDescending(v => v.Quote.RevisionNumber).ToArray()); }
    public Task<IReadOnlyCollection<QuoteView>> ListForRunAsync(Guid id, CancellationToken ct)
    { Call(nameof(ListForRunAsync), id, ct); var rows = View is null ? OtherQuotes : OtherQuotes.Prepend(View); return Task.FromResult<IReadOnlyCollection<QuoteView>>(rows.Where(v => v.Quote.AllocationRunId == id).ToArray()); }
    public Task<bool> CanRetailerAccessAsync(Guid id, Guid actor, CancellationToken ct)
    { Call(nameof(CanRetailerAccessAsync), (id, actor), ct); var row = View?.Quote.Id == id ? View : OtherQuotes.SingleOrDefault(v => v.Quote.Id == id); return Task.FromResult(row?.Retailer.UserAccountId == actor); }
    public async Task<T> ExecuteDecisionAsync<T>(Guid id, Func<CancellationToken, Task<T>> operation, CancellationToken ct)
    { Call(nameof(ExecuteDecisionAsync), id, ct); Decisions++; return await operation(ct); }
    public async Task<T> TransactAsync<T>(Func<CancellationToken, Task<T>> operation, CancellationToken ct)
    { Call(nameof(TransactAsync), null, ct); Transactions++; return await operation(ct); }
    public Task<Payment?> FindPaymentByOrderAsync(Guid id, CancellationToken ct) => throw new InvalidOperationException("Unexpected payment lookup.");
    public Task<bool> ReservePurchaseOrderAsync(Guid id, Guid actor, string reference, DateTimeOffset at, CancellationToken ct)
    { Call(nameof(ReservePurchaseOrderAsync), (id, actor, reference, at), ct); return Task.FromResult(ReservationSucceeds); }
    public Task ClearPurchaseOrderPlanAsync(Guid id, CancellationToken ct)
    { Call(nameof(ClearPurchaseOrderPlanAsync), id, ct); ClearedPlans.Add(id); return Task.CompletedTask; }
    public void Add(SalesOrderQuote quote) => throw new InvalidOperationException("Unexpected quote creation.");
    public void AddPurchaseOrder(PurchaseOrder purchaseOrder) { AddedPurchaseOrders.Add(purchaseOrder); View = View! with { PurchaseOrder = purchaseOrder }; }
    public void AddPayment(Payment payment) => throw new InvalidOperationException("Unexpected payment creation.");
    public void AddHistory(OrderStatusHistory history) => History.Add(history);
    public Task SaveChangesAsync(CancellationToken ct) { Call(nameof(SaveChangesAsync), null, ct); Saves++; return Task.CompletedTask; }
}
