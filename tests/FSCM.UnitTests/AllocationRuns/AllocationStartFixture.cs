using System.Text.Json;
using FSCM.Application.Features.AllocationRuns;
using FSCM.Application.Features.ShelfLifeDiscounts;
using FSCM.Domain.Allocation;
using FSCM.Domain.Entities;
using FSCM.UnitTests.DeliveryEta;
namespace FSCM.UnitTests.AllocationRuns;

internal sealed class AllocationStartFixture : IDisposable
{
    internal static readonly DateTimeOffset Cutoff = new(2027, 1, 11, 3, 0, 0, TimeSpan.Zero);
    internal static readonly DateTimeOffset Now = Cutoff.AddHours(1);
    internal static readonly Guid Retailer = Guid.Parse("db200000-0000-0000-0000-000000000001");
    internal static readonly Guid Product = AllocationLookupFixture.ProductId;
    internal readonly AllocationPlanStore Store = new();
    internal readonly CancellationTokenSource Cancellation = new();
    private readonly EtaCaseFixture eta = new();
    internal CancellationToken Token => Cancellation.Token;
    internal readonly EligibleOrderView First;
    internal AllocationRunService Service => new(Store, new AllocationPlanner(new AllocationEngine(new AllocationWeights(.5m, .3m, .2m, 20000))),
        new AllocationPricingService(new ShelfLifeDiscountService(new AllocationPricingGuardTests.UnusedPricingDiscountStore(), new Clock())), eta.WithClock(new Clock()), new Clock());
    internal AllocationStartFixture()
    {
        First = Eligible("DH-01", Cutoff.AddMinutes(-5)); Store.Eligible.Add(First);
        Store.ResolvedMlor[(Retailer, Product)] = (.25m, "CategoryDefault");
        Store.Available.Add(new(new Batch { Id = AllocationLookupFixture.BatchId, WarehouseId = AllocationLookupFixture.WarehouseId,
            ProductId = Product, BatchCode = "B-01", ProductionDate = new(2027, 1, 10), ExpirationDate = new(2027, 1, 20), Quantity = 10, ExpiryStatus = "Valid", StockStatus = "InStock" }, AllocationLookupFixture.WarehouseId, 7, 5));
    }
    internal static EligibleOrderView Eligible(string code, DateTimeOffset received)
    {
        var order = new SalesOrder { Id = Guid.NewGuid(), OrderCode = code, RetailerId = Retailer, Status = "Allocating",
            ServerReceivedAt = received, ReviewedAt = received, RequestedDeliveryDate = new(2027, 1, 12) };
        return new(order, [new(new SalesOrderLine { Id = Guid.NewGuid(), SalesOrderId = order.Id, ProductId = Product,
            SkuSnapshot = "SKU-1", LineNumber = 1, OrderedQuantity = 2, UnitPrice = 100, GrossAmount = 200,
            DiscountAmount = 20, DiscountPercent = 10, NetAmount = 180, MlorMinimumLifeRatio = .4m, MlorSourceScope = "RetailerProduct" },
            new Product { Id = Product, Sku = "SKU-1", ShelfLifeHours = 240, Status = "Published" })]);
    }
    internal Task<AllocationRunResult> Start(DateTimeOffset? cutoff = null) => Service.StartAsync(cutoff ?? Cutoff, Token);
    internal AllocationRunView Existing()
    {
        var run = new AllocationRun { Id = AllocationRunReadFixture.Id, RunCode = "ALT-EXISTING", BusinessDate = new(2027, 1, 11), CutoffAt = Cutoff,
            Status = "Succeeded", AlgorithmSettings = JsonSerializer.Serialize(Store.SnapshotSettings), OrderCount = 0, Version = 4, CreatedAt = Now.AddHours(-1), UpdatedAt = Now };
        return new(run, [], [], []);
    }
    internal void Tokens() => Assert.All(Store.Tokens, ct => Assert.Equal(Token, ct));
    internal void NoSnapshotWrites()
    { Assert.Null(Store.SnapshotRun); Assert.Empty(Store.SnapshotOrders); Assert.Empty(Store.SnapshotLines); Assert.Empty(Store.SnapshotPool); Assert.Equal(0, Store.Saves); Tokens(); }
    internal void SnapshotHeader(AllocationRunResult result)
    {
        var run = Assert.IsType<AllocationRun>(Store.SnapshotRun); Assert.NotEqual(Guid.Empty, run.Id); Assert.Equal(run.Id, result.Id);
        Assert.Equal("ALT-SNAPSHOT", result.RunCode); Assert.Equal("Processing", result.Status); Assert.Equal(0, result.Version);
        Assert.Equal(new DateOnly(2027, 1, 11), result.BusinessDate); Assert.Equal(Now, result.StartedAt); Assert.Equal(Now, result.SnapshotCompletedAt);
        Assert.Equal(Store.SnapshotSettings, result.Settings); Assert.Equal(0, result.TransitTableVersion); Assert.Equal(0, result.EtaScheduleVersion);
        Assert.Equal(Now, run.CreatedAt); Assert.Equal(Now, run.UpdatedAt); Assert.Null(result.CompletedAt); Assert.Null(result.FailureReason);
        Assert.Equal(1, Store.Saves); Assert.Equal(1, Store.Clears); Tokens();
    }
    public void Dispose() { Cancellation.Dispose(); eta.Dispose(); }
    internal sealed class Clock : TimeProvider { public override DateTimeOffset GetUtcNow() => Now; }
}

internal sealed partial class AllocationPlanStore
{
    internal AllocationRunView? SnapshotExisting;
    internal AllocationRun? SnapshotRun;
    internal readonly List<AllocationRunOrder> SnapshotOrders = [];
    internal readonly List<AllocationRunLine> SnapshotLines = [];
    internal readonly List<AllocationRunStock> SnapshotPool = [];
    internal readonly List<EligibleOrderView> Eligible = [];
    internal readonly List<AvailableBatchView> Available = [];
    internal AllocationSettings SnapshotSettings = new(.5m, .3m, .2m, 20000);
    internal readonly Dictionary<(Guid RetailerId, Guid ProductId), (decimal Ratio, string Source)> ResolvedMlor = [];
    internal readonly List<DateOnly> SnapshotDateQueries = [];
    internal DateTimeOffset? EligibleCutoff;
    internal IReadOnlyCollection<(Guid RetailerId, Guid ProductId)>? MlorPairs;
    internal IReadOnlyCollection<Guid>? StockProductIds;
    internal DateOnly? StockBusinessDate;
    public Task<AllocationRun?> FindByBusinessDateAsync(DateOnly date, CancellationToken ct)
    { SnapshotDateQueries.Add(date); Read(nameof(FindByBusinessDateAsync), ct); return Task.FromResult(SnapshotExisting?.Run ?? SnapshotRun); }
    public Task<AllocationRunView?> FindViewByBusinessDateAsync(DateOnly date, CancellationToken ct)
    { SnapshotDateQueries.Add(date); Read(nameof(FindViewByBusinessDateAsync), ct); return Task.FromResult(SnapshotExisting ?? (SnapshotRun is null ? null : new AllocationRunView(SnapshotRun, SnapshotOrders.ToArray(), SnapshotLines.ToArray(), SnapshotPool.ToArray()))); }
    public Task<AllocationSettings> GetSettingsAsync(CancellationToken ct)
    { Read(nameof(GetSettingsAsync), ct); return Task.FromResult(SnapshotSettings); }
    public Task<IReadOnlyCollection<EligibleOrderView>> ListEligibleOrdersAsync(DateTimeOffset cutoff, CancellationToken ct)
    { EligibleCutoff = cutoff; Read(nameof(ListEligibleOrdersAsync), ct); return Task.FromResult<IReadOnlyCollection<EligibleOrderView>>(Eligible.ToArray()); }
    public Task<IReadOnlyDictionary<(Guid RetailerId, Guid ProductId), (decimal Ratio, string Source)>> ResolveMlorAsync(IReadOnlyCollection<(Guid RetailerId, Guid ProductId)> pairs, CancellationToken ct)
    { MlorPairs = pairs; Read(nameof(ResolveMlorAsync), ct); return Task.FromResult<IReadOnlyDictionary<(Guid RetailerId, Guid ProductId), (decimal Ratio, string Source)>>(ResolvedMlor); }
    public Task<IReadOnlyCollection<AvailableBatchView>> ListAvailableStockAsync(IReadOnlyCollection<Guid> ids, DateOnly date, CancellationToken ct)
    { StockProductIds = ids; StockBusinessDate = date; Read(nameof(ListAvailableStockAsync), ct); return Task.FromResult<IReadOnlyCollection<AvailableBatchView>>(Available.ToArray()); }
    public Task<string> NextRunCodeAsync(DateOnly date, CancellationToken ct)
    { SnapshotDateQueries.Add(date); Read(nameof(NextRunCodeAsync), ct); return Task.FromResult("ALT-SNAPSHOT"); }
    public void AddRun(AllocationRun run) { Calls.Add(nameof(AddRun)); SnapshotRun = run; }
    public void AddOrders(IEnumerable<AllocationRunOrder> orders) { Calls.Add(nameof(AddOrders)); SnapshotOrders.AddRange(orders); }
    public void AddLines(IEnumerable<AllocationRunLine> lines) { Calls.Add(nameof(AddLines)); SnapshotLines.AddRange(lines); }
    public void AddPool(IEnumerable<AllocationRunStock> pool) { Calls.Add(nameof(AddPool)); SnapshotPool.AddRange(pool); }
}
