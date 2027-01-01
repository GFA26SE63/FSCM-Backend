using System.Text.Json;
using FSCM.Application.Features.ShelfLifeDiscounts;
using FSCM.Domain.Entities;

namespace FSCM.UnitTests.ShelfLifeDiscounts;

internal sealed class DiscountFixture : IDisposable
{
    internal static readonly DateTimeOffset Now = new(2027, 1, 10, 3, 0, 0, TimeSpan.Zero);
    internal static readonly DateTimeOffset Tomorrow = new(2027, 1, 10, 17, 0, 0, TimeSpan.Zero);
    internal static readonly Guid Product = Guid.Parse("71000000-0000-0000-0000-000000000001");
    internal static readonly Guid Category = Guid.Parse("72000000-0000-0000-0000-000000000001");
    internal static readonly Guid Actor = Guid.Parse("73000000-0000-0000-0000-000000000001");
    internal static readonly Guid TableId = Guid.Parse("74000000-0000-0000-0000-000000000001");
    private readonly CancellationTokenSource cancellation = new();
    internal CancellationToken Token => cancellation.Token;
    internal DiscountStore Store { get; } = new();
    internal ShelfLifeDiscountService Service => new(Store, new Clock());
    internal static ShelfLifeDiscountTable Table() => new() { Id = TableId, Version = 7,
        EffectiveFrom = Now.AddDays(-10), IsActive = true, Note = "Version seven",
        CreatedByUserId = Actor, CreatedAt = Now.AddDays(-11), UpdatedAt = Now.AddDays(-10) };
    internal static ShelfLifeDiscountTier Tier(string scope = "Sku", decimal min = 0m, decimal max = 50m,
        string type = "Percent", decimal value = 25m) => new() { Id = Guid.NewGuid(), ShelfLifeDiscountTableId = TableId,
            Scope = scope, ProductId = scope == "Sku" ? Product : null, ProductCategoryId = scope == "Category" ? Category : null,
            MinRemainingPercent = min, MaxRemainingPercent = max, DiscountType = type, DiscountValue = value };
    internal static ShelfLifeDiscountTierData Data(string scope = "Sku", decimal min = 0m, decimal max = 50m,
        string type = "Percent", decimal value = 25m) => new(scope, scope == "Sku" ? Product : null,
            scope == "Category" ? Category : null, min, max, type, value);
    internal void MatchTiers(params ShelfLifeDiscountTier[] tiers) => Store.Effective = new(Table(), tiers);
    internal Task<ShelfLifeDiscountMatch> Match(decimal percent = 30m, decimal price = 100m, DateTimeOffset? at = null) =>
        Service.MatchAsync(Product, Category, percent, price, at, Token);
    internal PublishShelfLifeDiscountTableData PublishData(params ShelfLifeDiscountTierData[] tiers) =>
        new(Tomorrow.AddDays(1), "  Giá HSD  ", tiers.Length == 0 ? [Data()] : tiers);
    internal Task<ShelfLifeDiscountTableResult> Publish(PublishShelfLifeDiscountTableData? data = null) =>
        Service.PublishAsync(data ?? PublishData(), Actor, Token);
    internal async Task Error(Func<Task> action, string code, string message)
    {
        var error = await Assert.ThrowsAsync<ShelfLifeDiscountOperationException>(action);
        Assert.Equal(code, error.Code); Assert.Equal(message, error.Message); NoWrites();
    }
    internal void NoWrites()
    {
        Assert.Empty(Store.AddedTables); Assert.Empty(Store.AddedTiers); Assert.Empty(Store.Audits); Assert.Equal(0, Store.Saves);
    }
    internal void ReadAt(DateTimeOffset at) => Assert.Equal((at, Token), Assert.Single(Store.EffectiveQueries));
    internal void Tokens() => Assert.All(Store.Tokens, token => Assert.Equal(Token, token));
    internal void Published(ShelfLifeDiscountTableResult result, DateTimeOffset effective, int version = 1)
    {
        var table = Assert.Single(Store.AddedTables); Assert.NotEqual(Guid.Empty, result.Id); Assert.Equal(table.Id, result.Id);
        Assert.Equal(version, result.Version); Assert.Equal(effective, result.EffectiveFrom); Assert.Equal(TimeSpan.Zero, result.EffectiveFrom.Offset);
        Assert.True(result.IsActive); Assert.Null(result.EffectiveTo); Assert.Equal("Giá HSD", result.Note);
        Assert.Equal(Actor, result.CreatedByUserId); Assert.Equal(Now, result.CreatedAt); Assert.Equal(Now, result.UpdatedAt);
        Assert.Equal(1, Store.Saves); Assert.Equal(version, Assert.Single(Store.VersionQueries));
        Assert.All(Store.AddedTiers, tier => { Assert.NotEqual(Guid.Empty, tier.Id); Assert.Equal(result.Id, tier.ShelfLifeDiscountTableId); Assert.Equal(Now, tier.CreatedAt); });
        var audit = Assert.Single(Store.Audits); Assert.NotEqual(Guid.Empty, audit.Id);
        Assert.Equal(Actor, audit.UserAccountId); Assert.Equal(result.Id, audit.EntityId);
        Assert.Equal("ShelfLifeDiscountTable", audit.EntityName); Assert.Equal("Published", audit.Action);
        Assert.Equal("Giá HSD", audit.Reason); Assert.Equal(Now, audit.CreatedAt);
        using var json = JsonDocument.Parse(audit.NewValues!);
        Assert.Equal(version, json.RootElement.GetProperty("Version").GetInt32());
        Assert.Equal(effective, json.RootElement.GetProperty("EffectiveFrom").GetDateTimeOffset());
        Assert.Equal(Store.AddedTiers.Count, json.RootElement.GetProperty("TierCount").GetInt32());
        Assert.Empty(Store.EffectiveQueries); Tokens();
    }
    internal static void Matched(ShelfLifeDiscountMatch result, ShelfLifeDiscountTier tier, decimal percent, decimal amount)
    {
        Assert.Equal(TableId, result.TableId); Assert.Equal(7, result.Version); Assert.Equal(percent, result.RemainingPercent);
        Assert.Equal(amount, result.DiscountAmountPerUnit);
        Assert.Equal(new ShelfLifeDiscountTierResult(tier.Id, tier.Scope, tier.ProductId, tier.ProductCategoryId,
            tier.MinRemainingPercent, tier.MaxRemainingPercent, tier.DiscountType, tier.DiscountValue), result.Tier);
    }
    public void Dispose() => cancellation.Dispose();
    private sealed class Clock : TimeProvider { public override DateTimeOffset GetUtcNow() => Now; }
}

internal sealed class DiscountStore : IShelfLifeDiscountStore
{
    internal ShelfLifeDiscountTableView? Effective { get; set; }
    internal ShelfLifeDiscountTableView? Current { get; set; }
    internal ShelfLifeDiscountTable? Updating { get; set; }
    internal Dictionary<int, ShelfLifeDiscountTableView> Versions { get; } = [];
    internal IReadOnlyCollection<ShelfLifeDiscountTableView> History { get; set; } = [];
    internal bool ScopeUsable { get; set; } = true;
    internal int MaxVersion { get; set; }
    internal Exception? EffectiveFailure { get; set; }
    internal Exception? CurrentFailure { get; set; }
    internal Exception? VersionFailure { get; set; }
    internal Exception? HistoryFailure { get; set; }
    internal List<(DateTimeOffset, CancellationToken)> EffectiveQueries { get; } = [];
    internal List<(string, Guid)> ScopeQueries { get; } = [];
    internal List<int> VersionQueries { get; } = [];
    internal List<CancellationToken> Tokens { get; } = [];
    internal List<ShelfLifeDiscountTable> AddedTables { get; } = [];
    internal List<ShelfLifeDiscountTier> AddedTiers { get; } = [];
    internal List<AuditLog> Audits { get; } = [];
    internal int Saves { get; private set; }
    internal int UpdateReads { get; private set; }
    internal int CurrentReads { get; private set; }
    public Task<bool> ScopeIsUsableAsync(string scope, Guid id, CancellationToken cancellationToken)
    { Tokens.Add(cancellationToken); ScopeQueries.Add((scope, id)); return Task.FromResult(ScopeUsable); }
    public Task<ShelfLifeDiscountTableView?> FindCurrentAsync(CancellationToken cancellationToken)
    { Tokens.Add(cancellationToken); CurrentReads++; if (CurrentFailure is not null) throw CurrentFailure; return Task.FromResult(Current); }
    public Task<ShelfLifeDiscountTableView?> FindByVersionAsync(int version, CancellationToken cancellationToken)
    {
        Tokens.Add(cancellationToken); VersionQueries.Add(version); if (VersionFailure is not null) throw VersionFailure;
        var table = AddedTables.SingleOrDefault(t => t.Version == version);
        return Task.FromResult(table is null ? Versions.GetValueOrDefault(version) : new(table, AddedTiers.Where(t => t.ShelfLifeDiscountTableId == table.Id).ToArray()));
    }
    public Task<ShelfLifeDiscountTableView?> FindEffectiveAtAsync(DateTimeOffset at, CancellationToken cancellationToken)
    { Tokens.Add(cancellationToken); EffectiveQueries.Add((at, cancellationToken)); if (EffectiveFailure is not null) throw EffectiveFailure; return Task.FromResult(Effective); }
    public Task<IReadOnlyCollection<ShelfLifeDiscountTableView>> ListAsync(CancellationToken cancellationToken)
    { Tokens.Add(cancellationToken); if (HistoryFailure is not null) throw HistoryFailure; return Task.FromResult(History); }
    public Task<ShelfLifeDiscountTable?> FindCurrentForUpdateAsync(CancellationToken cancellationToken)
    { Tokens.Add(cancellationToken); UpdateReads++; return Task.FromResult(Updating); }
    public Task<int> MaxVersionAsync(CancellationToken cancellationToken) { Tokens.Add(cancellationToken); return Task.FromResult(MaxVersion); }
    public void AddTable(ShelfLifeDiscountTable table) => AddedTables.Add(table);
    public void AddTiers(IEnumerable<ShelfLifeDiscountTier> tiers) => AddedTiers.AddRange(tiers);
    public void AddAuditLog(AuditLog auditLog) => Audits.Add(auditLog);
    public Task SaveChangesAsync(CancellationToken cancellationToken) { Tokens.Add(cancellationToken); Saves++; return Task.CompletedTask; }
}
