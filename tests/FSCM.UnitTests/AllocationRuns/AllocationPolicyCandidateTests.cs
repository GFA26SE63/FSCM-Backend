using FSCM.Application.Features.AllocationRuns;
using FSCM.Domain.Entities;
using FSCM.UnitTests.DeliveryEta;
using FSCM.UnitTests.TransitTables;
namespace FSCM.UnitTests.AllocationRuns;
[Trait("ProductionMethod", "AllocationPolicyService.CandidatesAsync(Guid retailerId, IReadOnlyCollection<RealTimeInventoryCandidate> positions, DateTimeOffset at, CancellationToken ct)")]
public sealed class AllocationPolicyCandidateTests
{
    private sealed class Fixture : IDisposable
    {
        internal readonly EtaCaseFixture Eta = new(); internal readonly TransitFixture Transit = new();
        internal readonly AllocationPolicyReadStore Store = new();
        internal readonly RealTimeInventoryCandidate Position;
        internal AllocationPolicyService Service { get; }
        internal Fixture()
        {
            Transit.Seed(); Eta.Transit = Transit.Store; Service = new(Store, Eta.Service);
            var batch = new Batch { Id = Guid.NewGuid(), BatchCode = "B-01", WarehouseId = EtaCaseFixture.Warehouse,
                ProductId = Guid.NewGuid(), ExpirationDate = new(2027, 2, 10), ProductionDate = new(2027, 1, 1), StockStatus = "Available", ExpiryStatus = "Fresh" };
            Position = new(batch, new InventoryBalance { BatchId = batch.Id, PhysicalQuantity = 20, ReservedQuantity = 5, AvailableQuantity = 15 },
                new Warehouse { Id = EtaCaseFixture.Warehouse, Code = "WH01", Name = "Warehouse", IsActive = true },
                new Product { Id = batch.ProductId, Sku = "SKU-A", ShelfLifeHours = 2400, Status = "Published" }, 10.8m, 106.6m, 2);
        }
        internal Task<FSCM.Domain.Allocation.BatchCandidate[]> Read(RealTimeInventoryCandidate? position = null, DateTimeOffset? at = null) =>
            Service.CandidatesAsync(EtaCaseFixture.Retailer, [position ?? Position], at ?? EtaCaseFixture.Now, Eta.Token);
        internal void NoStockMutation()
        {
            Assert.Equal(20m, Position.Balance.PhysicalQuantity); Assert.Equal(5m, Position.Balance.ReservedQuantity); Assert.Equal(15m, Position.Balance.AvailableQuantity);
            Assert.Empty(Store.Calls); Eta.Tokens(); Assert.All(Transit.Store.Calls, call => Assert.Equal(Eta.Token, call.Token)); Assert.Equal(0, Transit.Store.Saves);
        }
        public void Dispose() { Eta.Dispose(); Transit.Dispose(); }
    }
    [Fact, Trait("CaseId", "POLICY-CANDIDATES-02"), Trait("Classification", "N")]
    public async Task Position_maps_identity_expiry_net_lock_quantity_distance_and_arrival()
    {
        using var f = new Fixture(); var row = Assert.Single(await f.Read());
        Assert.Equal(f.Position.Batch.Id, row.BatchId); Assert.Equal("B-01", row.BatchCode); Assert.Equal(EtaCaseFixture.Warehouse, row.WarehouseId); Assert.Equal("WH01", row.WarehouseCode);
        Assert.Equal(new DateTimeOffset(2027, 2, 10, 17, 0, 0, TimeSpan.Zero), row.ExpiresAt); Assert.Equal(13m, row.AvailableQuantity); Assert.Equal(1000m, row.DistanceMeters);
        Assert.Equal(new DateTimeOffset(2027, 2, 1, 0, 40, 0, TimeSpan.Zero), row.EstimatedArrivalAt); Assert.Equal(new DateOnly(2027, 2, 1), row.EstimatedArrivalDate); f.NoStockMutation();
    }
    [Fact, Trait("CaseId", "POLICY-CANDIDATES-03"), Trait("Classification", "N")]
    public async Task Two_positions_in_one_warehouse_share_one_route_lookup()
    {
        using var f = new Fixture(); var batch = new Batch { Id = Guid.NewGuid(), BatchCode = "B-02", WarehouseId = EtaCaseFixture.Warehouse, ProductId = Guid.NewGuid(), ProductionDate = new(2027, 1, 1), ExpirationDate = new(2027, 2, 10), StockStatus = "Available", ExpiryStatus = "Fresh" };
        var second = f.Position with { Batch = batch, Product = new Product { Id = batch.ProductId, Sku = "SKU-B", ShelfLifeHours = 2400, Status = "Published" }, Balance = new InventoryBalance { BatchId = batch.Id, PhysicalQuantity = 8, AvailableQuantity = 8 }, ActiveLockedQuantity = 0 };
        var rows = await f.Service.CandidatesAsync(EtaCaseFixture.Retailer, [f.Position, second], EtaCaseFixture.Now, f.Eta.Token);
        Assert.Equal(["B-01", "B-02"], rows.Select(x => x.BatchCode)); Assert.Equal([13m, 8m], rows.Select(x => x.AvailableQuantity));
        Assert.Single(f.Transit.Store.Calls); Assert.Equal(1, f.Eta.Store.Calls.Count(x => x == "Distance")); f.NoStockMutation();
    }
    [Fact, Trait("CaseId", "POLICY-CANDIDATES-04"), Trait("Classification", "N")]
    public async Task Bounded_cache_reuses_the_completed_route_across_candidate_reads()
    {
        using var f = new Fixture(); using (f.Service.CacheRoutes())
        { Assert.Equal(13m, Assert.Single(await f.Read()).AvailableQuantity); Assert.Equal(13m, Assert.Single(await f.Read()).AvailableQuantity); }
        Assert.Single(f.Transit.Store.Calls); Assert.Equal(1, f.Eta.Store.Calls.Count(x => x == "Distance")); f.NoStockMutation();
    }
    [Fact, Trait("CaseId", "POLICY-CANDIDATES-05"), Trait("Classification", "A")]
    public async Task Missing_transit_table_keeps_stock_but_does_not_invent_a_route()
    {
        using var f = new Fixture(); f.Transit.Store.Tables.Clear(); var row = Assert.Single(await f.Read());
        Assert.Equal(13m, row.AvailableQuantity); Assert.Equal(0m, row.DistanceMeters); Assert.Null(row.EstimatedArrivalAt); Assert.Null(row.EstimatedArrivalDate);
        Assert.Single(f.Transit.Store.Calls); f.NoStockMutation();
    }
    [Fact, Trait("CaseId", "POLICY-CANDIDATES-06"), Trait("Classification", "A")]
    public async Task Missing_distance_retries_without_maps_then_returns_an_unroutable_candidate()
    {
        using var f = new Fixture(); f.Eta.Store.Distance = null; var row = Assert.Single(await f.Read());
        Assert.Equal(13m, row.AvailableQuantity); Assert.Equal(0m, row.DistanceMeters); Assert.Null(row.EstimatedArrivalAt);
        Assert.Equal(["Schedule", "Distance", "Schedule", "Distance"], f.Eta.Store.Calls); Assert.Empty(f.Transit.Store.Calls); f.NoStockMutation();
    }
    [Fact, Trait("CaseId", "POLICY-CANDIDATES-07"), Trait("Classification", "A")]
    public async Task Cancellation_before_route_resolution_propagates_without_ETA_reads()
    {
        using var f = new Fixture(); using var cancellation = new CancellationTokenSource(); cancellation.Cancel();
        var error = await Assert.ThrowsAnyAsync<OperationCanceledException>(() => f.Service.CandidatesAsync(EtaCaseFixture.Retailer, [f.Position], EtaCaseFixture.Now, cancellation.Token));
        Assert.Equal(cancellation.Token, error.CancellationToken); Assert.Empty(f.Eta.Store.Calls); Assert.Empty(f.Transit.Store.Calls); f.NoStockMutation();
    }
    [Fact, Trait("CaseId", "POLICY-CANDIDATES-08"), Trait("Classification", "B")]
    public async Task Exact_expiration_cutoff_maps_the_position_to_zero_issuable_quantity()
    {
        using var f = new Fixture(); f.Position.Batch.ExpirationDate = new(2027, 1, 31);
        var row = Assert.Single(await f.Read(at: new(2027, 1, 31, 17, 0, 0, TimeSpan.Zero)));
        Assert.Equal(0m, row.AvailableQuantity); Assert.Equal(new DateTimeOffset(2027, 1, 31, 17, 0, 0, TimeSpan.Zero), row.ExpiresAt); f.NoStockMutation();
    }
    [Fact, Trait("CaseId", "POLICY-CANDIDATES-09"), Trait("Classification", "B")]
    public async Task One_tick_before_expiration_retains_net_issuable_quantity()
    {
        using var f = new Fixture(); f.Position.Batch.ExpirationDate = new(2027, 1, 31);
        var row = Assert.Single(await f.Read(at: new DateTimeOffset(2027, 1, 31, 17, 0, 0, TimeSpan.Zero).AddTicks(-1)));
        Assert.Equal(13m, row.AvailableQuantity); f.NoStockMutation();
    }
    [Fact, Trait("CaseId", "POLICY-CANDIDATES-10"), Trait("Classification", "B")]
    public async Task Zero_quantity_limit_is_preserved_even_when_physical_stock_and_route_are_available()
    {
        using var f = new Fixture(); var row = Assert.Single(await f.Read(f.Position with { QuantityLimit = 0 }));
        Assert.Equal(0m, row.AvailableQuantity); Assert.Equal(1000m, row.DistanceMeters); Assert.NotNull(row.EstimatedArrivalAt); f.NoStockMutation();
    }
}
