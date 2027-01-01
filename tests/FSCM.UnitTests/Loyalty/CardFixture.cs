using FSCM.Application.Features.Loyalty;
using FSCM.Application.Features.Orders;
using FSCM.Domain.Entities;

namespace FSCM.UnitTests.Loyalty;

internal sealed class CardFixture : IDisposable
{
    internal static readonly DateTimeOffset Now = new(2027, 1, 10, 12, 0, 0, TimeSpan.Zero);
    internal static readonly Guid Retailer = Guid.Parse("41000000-0000-0000-0000-000000000001");
    internal static readonly Guid Order = Guid.Parse("42000000-0000-0000-0000-000000000001");
    internal static readonly Guid OtherOrder = Guid.Parse("42000000-0000-0000-0000-000000000002");
    internal static readonly Guid Program = Guid.Parse("43000000-0000-0000-0000-000000000001");
    internal readonly Guid Actor = Guid.Parse("44000000-0000-0000-0000-000000000001");
    private readonly CancellationTokenSource cancellation = new();
    internal CancellationToken Token => cancellation.Token;
    internal CardReadStore Store { get; } = new();
    internal CompletionReadStore Completion { get; } = new();
    internal AccrualReadStore Accrual { get; } = new();
    internal LoyaltyCardService Service => new(Store, Completion, new Clock(), Accrual);
    internal Task<LoyaltyCardResult> Get() => Service.GetAsync(Actor, "Admin", Retailer, Token);
    internal Task<IReadOnlyCollection<LoyaltyCardResult>> List() => Service.ListAsync(Actor, "Admin", Token);
    internal CardFixture() { Store.Data = Data(); Store.Rows = [Store.Data]; }
    internal void Ledger(params LoyaltyLedgerEntry[] entries)
    {
        Store.Data = Store.Data with { Ledger = entries };
        Store.Rows = [Store.Data];
    }
    internal static LoyaltyCardData Data() => new(new Retailer { Id = Retailer, Code = "RET-001", Name = "Điểm bán" },
        new RetailerLoyalty { CurrentPoints = 12, HeldPoints = 3 },
        new LoyaltyProgram { Id = Program, Code = "LP-001", Name = "Thành viên" }, []);
    internal static LoyaltyLedgerEntry Entry(string type, int points, Guid? order = null, string? reason = null) =>
        new(Guid.NewGuid(), type, points, 12, "Lý do tại thời điểm ghi nhận", Now.AddHours(-1), order,
            order.HasValue ? "DH-001" : null, null, null) { CurrentReason = reason };
    internal static OrderCompletionView View(Guid order) => new(order, OrderStatuses.Delivered, true, false,
        Now.AddHours(-1), 3, true);
    internal static LoyaltyAccrualView Invoice(bool exists, bool paid) => new(Order, Retailer,
        OrderStatuses.Delivered, 780m, paid, true, new(Program, 100m), null, false, true)
        { UsesReceiptInvoice = true, HasReceiptInvoice = exists };
    internal void GetWasScoped()
    {
        Assert.Equal((Actor, "Admin", (Guid?)Retailer, Token), Assert.Single(Store.GetCalls));
        Assert.Empty(Store.ListCalls);
        Assert.Empty(Store.CodeCalls);
    }
    internal void ListWasScoped()
    {
        Assert.Equal((Actor, "Admin", Token), Assert.Single(Store.ListCalls));
        Assert.Empty(Store.GetCalls);
        Assert.Empty(Store.CodeCalls);
    }
    internal void NoOrderReads() { Assert.Empty(Completion.Reads); Assert.Empty(Accrual.Reads); }
    public void Dispose() => cancellation.Dispose();
    private sealed class Clock : TimeProvider { public override DateTimeOffset GetUtcNow() => Now; }
}

internal sealed class CardReadStore : ILoyaltyCardStore
{
    internal LoyaltyCardData Data { get; set; } = null!;
    internal IReadOnlyCollection<LoyaltyCardData> Rows { get; set; } = [];
    internal Exception? Failure { get; set; }
    internal List<(Guid, string, Guid?, CancellationToken)> GetCalls { get; } = [];
    internal List<(Guid, string, CancellationToken)> ListCalls { get; } = [];
    internal List<(string, CancellationToken)> CodeCalls { get; } = [];
    public Task<LoyaltyCardData> GetAsync(Guid actorUserId, string actorRole, Guid? requestedRetailerId, CancellationToken cancellationToken)
    {
        GetCalls.Add((actorUserId, actorRole, requestedRetailerId, cancellationToken));
        if (Failure is not null) throw Failure;
        return Task.FromResult(Data);
    }
    public Task<IReadOnlyCollection<LoyaltyCardData>> ListAsync(Guid actorUserId, string actorRole, CancellationToken cancellationToken)
    {
        ListCalls.Add((actorUserId, actorRole, cancellationToken));
        if (Failure is not null) throw Failure;
        return Task.FromResult(Rows);
    }
    public Task<Guid> FindRetailerIdByCodeAsync(string retailerCode, CancellationToken cancellationToken)
    {
        CodeCalls.Add((retailerCode, cancellationToken));
        throw new InvalidOperationException("Code lookup was not expected for this target.");
    }
}

internal sealed class CompletionReadStore : IOrderCompletionStore
{
    internal Dictionary<Guid, OrderCompletionView> Views { get; } = [];
    internal List<(Guid, CancellationToken)> Reads { get; } = [];
    internal Exception? Failure { get; set; }
    public Task<OrderCompletionView?> FindAsync(Guid salesOrderId, CancellationToken cancellationToken)
    {
        Reads.Add((salesOrderId, cancellationToken));
        if (Failure is not null) throw Failure;
        return Task.FromResult(Views.GetValueOrDefault(salesOrderId));
    }
    public Task CompleteAsync(Guid salesOrderId, Guid? actorUserId, DateTimeOffset now, CancellationToken cancellationToken) =>
        throw new InvalidOperationException("A card query must never complete an order.");
}

internal sealed class AccrualReadStore : ILoyaltyAccrualStore
{
    internal Dictionary<Guid, LoyaltyAccrualView> Views { get; } = [];
    internal List<(Guid, CancellationToken)> Reads { get; } = [];
    internal Exception? Failure { get; set; }
    public Task<LoyaltyAccrualView?> FindAsync(Guid salesOrderId, CancellationToken cancellationToken)
    {
        Reads.Add((salesOrderId, cancellationToken));
        if (Failure is not null) throw Failure;
        return Task.FromResult(Views.GetValueOrDefault(salesOrderId));
    }
    public Task<RetailerBalanceSnapshot> EnsureBalanceAsync(Guid retailerId, DateTimeOffset now, CancellationToken cancellationToken) =>
        throw new InvalidOperationException("A card query must not create a wallet.");
    public Task<int> AppendAsync(Guid retailerLoyaltyId, Guid loyaltyProgramId, Guid? salesOrderId, Guid? actorUserId,
        string transactionType, int points, bool movesBalance, string note, DateTimeOffset now,
        CancellationToken cancellationToken, decimal? spendAmountPerPointSnapshot = null) =>
        throw new InvalidOperationException("A card query must not write a ledger row.");
    public Task SaveChangesAsync(CancellationToken cancellationToken) =>
        throw new InvalidOperationException("A card query must not save changes.");
}
