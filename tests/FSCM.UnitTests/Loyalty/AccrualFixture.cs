using FSCM.Application.Features.Loyalty;
using FSCM.Application.Features.Orders;

namespace FSCM.UnitTests.Loyalty;

internal sealed class AccrualFixture : IDisposable
{
    internal static readonly DateTimeOffset Now = new(2027, 1, 10, 0, 0, 0, TimeSpan.Zero);
    private readonly CancellationTokenSource cancellation = new();
    internal Guid Order { get; } = Guid.NewGuid();
    internal Guid Retailer { get; } = Guid.NewGuid();
    internal Guid Wallet { get; } = Guid.NewGuid();
    internal Guid Program { get; } = Guid.NewGuid();
    internal Guid Actor { get; } = Guid.NewGuid();
    internal AccrualRecordingStore Store { get; } = new();
    internal LoyaltyAccrualService Service { get; }
    internal CancellationToken Token => cancellation.Token;

    internal AccrualFixture()
    {
        Store.EnsuredWallet = Wallet;
        Service = new(Store, new Clock());
        Set(View());
    }

    internal LoyaltyAccrualView View(decimal amount = 1000, decimal rate = 100, int balance = 10,
        bool earned = false, int earnedPoints = 0) => new(Order, Retailer, OrderStatuses.Completed,
        amount, true, false, new(Program, rate), new(Wallet, balance, Math.Max(balance, earnedPoints)), earned, false, earnedPoints);

    internal void Set(LoyaltyAccrualView view)
    {
        Store.Views[Order] = view;
        Store.Balances.Clear();
        if (view.Balance is { } balance) Store.Balances[balance.Id] = balance.CurrentPoints;
    }

    internal void Entry(AccrualRecordingStore.Entry entry, string type, int points, bool moves, Guid? program = null, decimal? rate = null)
    {
        Assert.Equal(Wallet, entry.Wallet);
        Assert.Equal(program ?? Program, entry.Program);
        Assert.Equal((Guid?)Order, entry.Order);
        Assert.Equal((Guid?)Actor, entry.Actor);
        Assert.Equal(type, entry.Type);
        Assert.Equal(points, entry.Points);
        Assert.Equal(moves, entry.Moves);
        Assert.Equal(rate, entry.Rate);
        Assert.Equal(Now, entry.At);
        Assert.Equal(Token, entry.Token);
    }

    internal void NoWrites()
    {
        Assert.Empty(Store.Entries);
        Assert.Empty(Store.Ensures);
        Assert.Empty(Store.Saves);
    }

    internal void Tokens()
    {
        Assert.All(Store.Reads, read => { Assert.Equal(Order, read.Order); Assert.Equal(Token, read.Token); });
        Assert.All(Store.Ensures, call => { Assert.Equal(Retailer, call.Retailer); Assert.Equal(Now, call.At); Assert.Equal(Token, call.Token); });
        Assert.All(Store.Saves, token => Assert.Equal(Token, token));
    }

    public void Dispose() => cancellation.Dispose();
    private sealed class Clock : TimeProvider { public override DateTimeOffset GetUtcNow() => Now; }
}

// Independent dependency double for the accrual unit. Find returns the ledger's updated state,
// including pending flags, so replay assertions cannot pass merely because a fixture stayed stale.
internal sealed class AccrualRecordingStore : ILoyaltyAccrualStore
{
    internal sealed record Entry(Guid Wallet, Guid Program, Guid? Order, Guid? Actor, string Type,
        int Points, bool Moves, string Note, DateTimeOffset At, CancellationToken Token, decimal? Rate);
    internal Dictionary<Guid, LoyaltyAccrualView> Views { get; } = [];
    internal Dictionary<Guid, int> Balances { get; } = [];
    internal List<Entry> Entries { get; } = [];
    internal List<(Guid Order, CancellationToken Token)> Reads { get; } = [];
    internal List<(Guid Retailer, DateTimeOffset At, CancellationToken Token)> Ensures { get; } = [];
    internal List<CancellationToken> Saves { get; } = [];
    internal Guid EnsuredWallet { get; set; }
    internal Exception? ReadFailure { get; set; }
    internal Action? BeforeRead { get; set; }

    public Task<LoyaltyAccrualView?> FindAsync(Guid salesOrderId, CancellationToken cancellationToken)
    {
        Reads.Add((salesOrderId, cancellationToken));
        cancellationToken.ThrowIfCancellationRequested();
        BeforeRead?.Invoke();
        if (ReadFailure is not null) throw ReadFailure;
        return Task.FromResult(Views.GetValueOrDefault(salesOrderId));
    }

    public Task<RetailerBalanceSnapshot> EnsureBalanceAsync(Guid retailerId, DateTimeOffset now, CancellationToken cancellationToken)
    {
        Ensures.Add((retailerId, now, cancellationToken));
        cancellationToken.ThrowIfCancellationRequested();
        Balances.TryAdd(EnsuredWallet, 0);
        var balance = new RetailerBalanceSnapshot(EnsuredWallet, Balances[EnsuredWallet], 0);
        foreach (var pair in Views.Where(p => p.Value.RetailerId == retailerId).ToArray())
            Views[pair.Key] = pair.Value with { Balance = balance };
        return Task.FromResult(balance);
    }

    public Task<int> AppendAsync(Guid retailerLoyaltyId, Guid loyaltyProgramId, Guid? salesOrderId, Guid? actorUserId,
        string transactionType, int points, bool movesBalance, string note, DateTimeOffset now,
        CancellationToken cancellationToken, decimal? spendAmountPerPointSnapshot = null)
    {
        cancellationToken.ThrowIfCancellationRequested();
        Entries.Add(new(retailerLoyaltyId, loyaltyProgramId, salesOrderId, actorUserId, transactionType, points,
            movesBalance, note, now, cancellationToken, spendAmountPerPointSnapshot));
        Balances.TryAdd(retailerLoyaltyId, 0);
        if (movesBalance) Balances[retailerLoyaltyId] += points;
        if (salesOrderId is { } id && Views.TryGetValue(id, out var view))
        {
            var balance = view.Balance is null ? null : view.Balance with
            {
                CurrentPoints = Balances[retailerLoyaltyId],
                LifetimeEarnedPoints = view.Balance.LifetimeEarnedPoints + (transactionType == LoyaltyTransactionTypes.Earned ? points : 0)
            };
            view = view with { Balance = balance };
            if (transactionType is LoyaltyTransactionTypes.Earned or LoyaltyTransactionTypes.EarnedAdjusted)
                view = view with { AlreadyEarned = true, EarnedPointsForOrder = view.EarnedPointsForOrder + points };
            if (transactionType == LoyaltyTransactionTypes.PendingEarn)
                view = view with { HasLivePending = true, PendingPointsForOrder = points, PendingProgramId = loyaltyProgramId };
            if (transactionType == LoyaltyTransactionTypes.PendingEarnCancelled)
                view = view with { HasLivePending = false, PendingPointsForOrder = 0, PendingProgramId = null };
            Views[id] = view;
        }
        return Task.FromResult(Balances[retailerLoyaltyId]);
    }

    public Task SaveChangesAsync(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        Saves.Add(cancellationToken);
        return Task.CompletedTask;
    }
}
