using System.Text.Json;
using FSCM.Application.Features.TransitTables;
using FSCM.Domain.Entities;

namespace FSCM.UnitTests.TransitTables;

internal sealed class TransitFixture : IDisposable
{
    internal static readonly Guid TableId = Guid.Parse("ea000000-0000-0000-0000-000000000001");
    internal static readonly Guid OldTableId = Guid.Parse("eb000000-0000-0000-0000-000000000001");
    internal static readonly Guid FutureTableId = Guid.Parse("ec000000-0000-0000-0000-000000000001");
    internal static readonly Guid Actor = Guid.Parse("ed000000-0000-0000-0000-000000000001");
    internal static readonly DateTimeOffset Now = new(2027, 1, 10, 17, 1, 0, TimeSpan.Zero);
    internal static readonly DateTimeOffset Tomorrow = new(2027, 1, 11, 17, 0, 0, TimeSpan.Zero);
    internal static readonly DateTimeOffset Scheduled = new(2027, 1, 12, 0, 0, 0, TimeSpan.Zero);
    private readonly CancellationTokenSource cancellation = new();
    internal CancellationToken Token => cancellation.Token;
    internal TransitStoreSpy Store { get; } = new();
    internal TransitTableService Service => new(Store, new Clock());
    internal static PublishTransitTableData Input() => new(2000, Scheduled, "  revised transit  ", [new(1000, 2000, 15, 40, 200m), new(0, 1000, 10, 20, 100m)]);
    internal Task<TransitTableResult> Publish(PublishTransitTableData? data = null) => Service.PublishAsync(data ?? Input(), Actor, Token);
    internal Task<TransitLookupResult> Lookup(int distance, DateTimeOffset? at = null) => Service.LookupAsync(distance, at, Token);
    internal TransitTableView Seed(Guid? id = null, int version = 3, DateTimeOffset? from = null, DateTimeOffset? to = null, bool active = true, int firstTransit = 20)
    {
        var table = new TransitTable { Id = id ?? TableId, Version = version, MaxServingDistanceMeters = 2000, EffectiveFrom = from ?? Now.AddDays(-3), EffectiveTo = to,
            IsActive = active, CreatedByUserId = Actor, Note = "original", CreatedAt = Now.AddDays(-5), UpdatedAt = Now.AddDays(-4) };
        var rows = new[] {
            new TransitTableBand { Id = Guid.NewGuid(), TransitTableId = table.Id, MinDistanceMeters = 0, MaxDistanceMeters = 1000, HandlingMinutes = 10, TransitMinutes = firstTransit, EstimatedCostAmount = 100m, CreatedAt = table.CreatedAt },
            new TransitTableBand { Id = Guid.NewGuid(), TransitTableId = table.Id, MinDistanceMeters = 1000, MaxDistanceMeters = 2000, HandlingMinutes = 15, TransitMinutes = 40, EstimatedCostAmount = 200m, CreatedAt = table.CreatedAt }
        };
        Store.Tables.Add(table); Store.Bands.AddRange(rows); return new(table, rows);
    }
    internal void Published(TransitTableResult result, int version = 1, DateTimeOffset? effective = null, TransitTable? previous = null)
    {
        var table = Assert.Single(Store.Added); Assert.NotEqual(Guid.Empty, table.Id); Assert.Equal(version, table.Version); Assert.Equal(2000, table.MaxServingDistanceMeters);
        Assert.Equal(effective ?? Scheduled, table.EffectiveFrom); Assert.Equal(TimeSpan.Zero, table.EffectiveFrom.Offset); Assert.Null(table.EffectiveTo); Assert.True(table.IsActive);
        Assert.Equal("revised transit", table.Note); Assert.Equal(Actor, table.CreatedByUserId); Assert.Equal(Now, table.CreatedAt); Assert.Equal(Now, table.UpdatedAt);
        Assert.Equal(table.Id, result.Id); Assert.Equal(version, result.Version); Assert.Equal(2000, result.MaxServingDistanceMeters); Assert.Equal(effective ?? Scheduled, result.EffectiveFrom);
        Assert.Null(result.EffectiveTo); Assert.True(result.IsActive); Assert.Equal("revised transit", result.Note); Assert.Equal(Actor, result.CreatedByUserId); Assert.Equal(Now, result.CreatedAt); Assert.Equal(Now, result.UpdatedAt);
        var bands = result.Bands.ToArray(); Assert.Equal(2, bands.Length); Assert.Equal(2, Store.AddedBands.Count);
        Assert.Equal((0, 1000, 10, 20, 100m), (bands[0].MinDistanceMeters, bands[0].MaxDistanceMeters, bands[0].HandlingMinutes, bands[0].TransitMinutes, bands[0].EstimatedCostAmount));
        Assert.Equal((1000, 2000, 15, 40, 200m), (bands[1].MinDistanceMeters, bands[1].MaxDistanceMeters, bands[1].HandlingMinutes, bands[1].TransitMinutes, bands[1].EstimatedCostAmount));
        Assert.All(Store.AddedBands, b => { Assert.NotEqual(Guid.Empty, b.Id); Assert.Equal(table.Id, b.TransitTableId); Assert.Equal(Now, b.CreatedAt); Assert.Contains(bands, r => r.Id == b.Id); });
        var audit = Assert.Single(Store.Audits); Assert.NotEqual(Guid.Empty, audit.Id); Assert.Equal(Actor, audit.UserAccountId); Assert.Equal("TransitTable", audit.EntityName);
        Assert.Equal(table.Id, audit.EntityId); Assert.Equal("Published", audit.Action); Assert.Equal("revised transit", audit.Reason); Assert.Equal(Now, audit.CreatedAt);
        using var json = JsonDocument.Parse(audit.NewValues!); Assert.Equal(version, json.RootElement.GetProperty("Version").GetInt32());
        Assert.Equal(effective ?? Scheduled, json.RootElement.GetProperty("EffectiveFrom").GetDateTimeOffset()); Assert.Equal(2, json.RootElement.GetProperty("BandCount").GetInt32());
        if (previous is null) Assert.Null(audit.OldValues);
        else { using var old = JsonDocument.Parse(audit.OldValues!); Assert.Equal(3, old.RootElement.GetProperty("Version").GetInt32()); Assert.Equal(Now.AddDays(-3), old.RootElement.GetProperty("EffectiveFrom").GetDateTimeOffset()); }
        Assert.Equal(1, Store.Saves); Tokens();
    }
    internal void LookedUp(TransitLookupResult result, int distance, int min = 0, int max = 1000, int handling = 10, int transit = 20, int total = 30, decimal cost = 100m,
        bool within = true, Guid? table = null, int version = 3)
    {
        Assert.Equal(table ?? TableId, result.TransitTableId); Assert.Equal(version, result.Version); Assert.Equal(distance, result.DistanceMeters);
        Assert.Equal(min, result.MinDistanceMeters); Assert.Equal(max, result.MaxDistanceMeters); Assert.Equal(handling, result.HandlingMinutes); Assert.Equal(transit, result.TransitMinutes);
        Assert.Equal(total, result.TotalMinutes); Assert.Equal(cost, result.EstimatedCostAmount); Assert.Equal(2000, result.MaxServingDistanceMeters); Assert.Equal(within, result.IsWithinServingDistance); NoWrites();
    }
    internal async Task Error(Func<Task> act, string code, string message)
    { var error = await Assert.ThrowsAsync<TransitTableOperationException>(act); Assert.Equal(code, error.Code); Assert.Equal(message, error.Message); NoWrites(); }
    internal void NoWrites() { Assert.Empty(Store.Added); Assert.Empty(Store.AddedBands); Assert.Empty(Store.Audits); Assert.Equal(0, Store.Saves); Tokens(); }
    internal void Tokens() => Assert.All(Store.Calls, c => Assert.Equal(Token, c.Token));
    public void Dispose() => cancellation.Dispose();
    private sealed class Clock : TimeProvider { public override DateTimeOffset GetUtcNow() => Now; }
}

internal sealed class TransitStoreSpy : ITransitTableStore
{
    internal List<TransitTable> Tables { get; } = [];
    internal List<TransitTableBand> Bands { get; } = [];
    internal List<TransitTable> Added { get; } = [];
    internal List<TransitTableBand> AddedBands { get; } = [];
    internal List<AuditLog> Audits { get; } = [];
    internal List<(string Method, object? Argument, CancellationToken Token)> Calls { get; } = [];
    internal int Saves { get; private set; }
    internal Exception? CurrentReadFailure;
    internal Exception? VersionReadFailure;
    private TransitTableView? View(TransitTable? table) => table is null ? null : new(table, Bands.Where(b => b.TransitTableId == table.Id).ToArray());
    public Task<TransitTableView?> FindCurrentAsync(CancellationToken ct)
    { Calls.Add((nameof(FindCurrentAsync), null, ct)); if (CurrentReadFailure is not null) throw CurrentReadFailure; return Task.FromResult(View(Tables.SingleOrDefault(t => t.IsActive))); }
    public Task<TransitTableView?> FindByVersionAsync(int version, CancellationToken ct)
    { Calls.Add((nameof(FindByVersionAsync), version, ct)); if (VersionReadFailure is not null) throw VersionReadFailure; return Task.FromResult(View(Tables.SingleOrDefault(t => t.Version == version))); }
    public Task<TransitTableView?> FindEffectiveAtAsync(DateTimeOffset at, CancellationToken ct)
    { Calls.Add((nameof(FindEffectiveAtAsync), at, ct)); return Task.FromResult(View(Tables.SingleOrDefault(t => t.EffectiveFrom <= at && (!t.EffectiveTo.HasValue || at < t.EffectiveTo.Value)))); }
    public Task<IReadOnlyCollection<TransitTableView>> ListAsync(CancellationToken ct) => throw new InvalidOperationException("Publish and Lookup must not call ListAsync.");
    public Task<TransitTable?> FindCurrentForUpdateAsync(CancellationToken ct)
    { Calls.Add((nameof(FindCurrentForUpdateAsync), null, ct)); return Task.FromResult(Tables.SingleOrDefault(t => t.IsActive)); }
    public Task<int> MaxVersionAsync(CancellationToken ct)
    { Calls.Add((nameof(MaxVersionAsync), null, ct)); return Task.FromResult(Tables.Count == 0 ? 0 : Tables.Max(t => t.Version)); }
    public void AddTable(TransitTable table) { Tables.Add(table); Added.Add(table); }
    public void AddBands(IEnumerable<TransitTableBand> bands) { var rows = bands.ToArray(); Bands.AddRange(rows); AddedBands.AddRange(rows); }
    public void AddAuditLog(AuditLog log) => Audits.Add(log);
    public Task SaveChangesAsync(CancellationToken ct) { Calls.Add((nameof(SaveChangesAsync), null, ct)); Saves++; return Task.CompletedTask; }
}
