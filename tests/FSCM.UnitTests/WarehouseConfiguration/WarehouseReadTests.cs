using FSCM.Application.Features.WarehouseConfiguration;
using FSCM.Domain.Entities;
using static FSCM.UnitTests.WarehouseConfiguration.WarehouseFixture;
namespace FSCM.UnitTests.WarehouseConfiguration;

internal static class WarehouseReadAssertions
{
    internal static void Keeper(WarehouseFixture f) => f.Store.Keepers.Add(new(Id, Actor, "Keeper One", "keeper@example.test"));
    internal static void Detail(WarehouseFixture f, WarehouseResult result, bool active = true, bool location = true, bool keeper = true)
    {
        Assert.Equal(Id, result.Id); Assert.Equal("WH-OLD", result.Code); Assert.Equal("Old warehouse", result.Name); Assert.Equal(RegionId, result.RegionId); Assert.Equal("South", result.RegionName); Assert.Equal("Old address", result.Address); Assert.Equal(10, result.MinimumStockThresholdCartons); Assert.Equal(active, result.IsActive); Assert.Equal(Now.AddDays(-3), result.CreatedAt); Assert.Equal(Now.AddDays(-1), result.UpdatedAt);
        Assert.Equal(location ? 11m : 0m, result.Latitude); Assert.Equal(location ? 107m : 0m, result.Longitude); Assert.Equal(location ? "old-place" : null, result.ProviderPlaceId);
        if (keeper) Assert.Equal(new WarehouseKeeperResult(Actor, "Keeper One", "keeper@example.test"), Assert.Single(result.Keepers)); else Assert.Empty(result.Keepers); f.NoWrites();
    }
}

// Partial: seven lookup, keeper enrichment and optional-location cases without input filler.
[Trait("ProductionMethod", "WarehouseConfigurationService.GetWarehouseAsync(Guid warehouseId, CancellationToken cancellationToken)")]
public sealed class GetWarehouseTests
{
    private static Task<WarehouseResult> Read(WarehouseFixture f) => f.Service.GetWarehouseAsync(Id, f.Token);
    [Fact, Trait("CaseId", "WAREHOUSE-GET-01"), Trait("Classification", "N")]
    public async Task Warehouse_detail_includes_region_location_and_active_keeper()
    {
        using var f = new WarehouseFixture(); WarehouseReadAssertions.Keeper(f); WarehouseReadAssertions.Detail(f, await Read(f));
    }

    [Fact, Trait("CaseId", "WAREHOUSE-GET-02"), Trait("Classification", "N")]
    public async Task Inactive_warehouse_can_still_be_read()
    {
        using var f = new WarehouseFixture(); WarehouseReadAssertions.Keeper(f); f.Row.IsActive = false; WarehouseReadAssertions.Detail(f, await Read(f), active: false);
    }

    [Fact, Trait("CaseId", "WAREHOUSE-GET-03"), Trait("Classification", "A")]
    public async Task Unknown_warehouse_is_not_found_before_keeper_query()
    {
        using var f = new WarehouseFixture(); WarehouseReadAssertions.Keeper(f); f.Store.Warehouses.Clear(); await f.Error(() => Read(f), "not_found", "Warehouse was not found."); Assert.DoesNotContain(f.Store.Calls, c => c.Method == "ListActiveWarehouseKeepersAsync");
    }

    [Fact, Trait("CaseId", "WAREHOUSE-GET-04"), Trait("Classification", "A")]
    public async Task Warehouse_view_failure_is_propagated()
    {
        using var f = new WarehouseFixture(); WarehouseReadAssertions.Keeper(f); var error = new IOException("warehouse view unavailable"); f.Store.FailingMethod = "FindWarehouseViewAsync"; f.Store.Failure = error; Assert.Same(error, await Assert.ThrowsAsync<IOException>(() => Read(f))); f.NoWrites();
    }

    [Fact, Trait("CaseId", "WAREHOUSE-GET-05"), Trait("Classification", "A")]
    public async Task Keeper_lookup_failure_is_propagated()
    {
        using var f = new WarehouseFixture(); WarehouseReadAssertions.Keeper(f); var error = new IOException("warehouse keepers unavailable"); f.Store.FailingMethod = "ListActiveWarehouseKeepersAsync"; f.Store.Failure = error; Assert.Same(error, await Assert.ThrowsAsync<IOException>(() => Read(f))); f.NoWrites();
    }

    [Fact, Trait("CaseId", "WAREHOUSE-GET-06"), Trait("Classification", "B")]
    public async Task Missing_location_projects_zero_coordinates_and_null_place()
    {
        using var f = new WarehouseFixture(); WarehouseReadAssertions.Keeper(f); f.Store.Locations.Clear(); WarehouseReadAssertions.Detail(f, await Read(f), location: false);
    }

    [Fact, Trait("CaseId", "WAREHOUSE-GET-07"), Trait("Classification", "B")]
    public async Task Warehouse_without_active_keepers_has_an_empty_collection()
    {
        using var f = new WarehouseFixture(); WarehouseReadAssertions.Keeper(f); f.Store.Keepers.Clear(); WarehouseReadAssertions.Detail(f, await Read(f), keeper: false);
    }

}

[Trait("ProductionMethod", "WarehouseConfigurationService.ListWarehousesAsync(bool includeInactive, CancellationToken cancellationToken)")]
public sealed class ListWarehousesTests
{
    private static Task<IReadOnlyCollection<WarehouseResult>> Read(WarehouseFixture f, bool inactive = false) => f.Service.ListWarehousesAsync(inactive, f.Token);
    private static Guid Other(WarehouseFixture f, bool active)
    {
        var id = Guid.Parse("b9000000-0000-0000-0000-000000000050"); f.Store.Warehouses.Add(new() { Id = id, Code = "WH-AAA", Name = "Other warehouse", RegionId = RegionId, Address = "Other address", IsActive = active, CreatedAt = Now.AddDays(-2), UpdatedAt = Now.AddDays(-1) }); return id;
    }
    [Fact, Trait("CaseId", "WAREHOUSE-LIST-01"), Trait("Classification", "N")]
    public async Task Default_list_omits_inactive_warehouses_and_enriches_keepers()
    {
        using var f = new WarehouseFixture(); WarehouseReadAssertions.Keeper(f); Other(f, false); WarehouseReadAssertions.Detail(f, Assert.Single(await Read(f)));
    }

    [Fact, Trait("CaseId", "WAREHOUSE-LIST-02"), Trait("Classification", "N")]
    public async Task Include_inactive_is_forwarded_and_preserves_both_statuses()
    {
        using var f = new WarehouseFixture(); WarehouseReadAssertions.Keeper(f); var other = Other(f, false); var results = (await Read(f, true)).ToArray(); Assert.Equal(new[] { other, Id }, results.Select(w => w.Id)); Assert.False(results[0].IsActive); WarehouseReadAssertions.Detail(f, results[1]);
    }

    [Fact, Trait("CaseId", "WAREHOUSE-LIST-03"), Trait("Classification", "N")]
    public async Task One_keeper_query_is_grouped_back_to_the_correct_warehouses()
    {
        using var f = new WarehouseFixture(); WarehouseReadAssertions.Keeper(f); var other = Other(f, true); var user = Guid.Parse("b9000000-0000-0000-0000-000000000051"); f.Store.Keepers.Add(new(other, user, "Keeper Two", "second@example.test")); var results = (await Read(f)).ToArray(); Assert.Equal(new WarehouseKeeperResult(user, "Keeper Two", "second@example.test"), Assert.Single(results[0].Keepers)); WarehouseReadAssertions.Detail(f, results[1]); Assert.Equal(1, f.Store.Calls.Count(c => c.Method == "ListActiveWarehouseKeepersAsync"));
    }

    [Fact, Trait("CaseId", "WAREHOUSE-LIST-04"), Trait("Classification", "A")]
    public async Task Warehouse_list_failure_stops_before_keeper_query()
    {
        using var f = new WarehouseFixture(); WarehouseReadAssertions.Keeper(f); var error = new IOException("warehouses unavailable"); f.Store.FailingMethod = "ListWarehousesAsync"; f.Store.Failure = error; Assert.Same(error, await Assert.ThrowsAsync<IOException>(() => Read(f))); Assert.DoesNotContain(f.Store.Calls, c => c.Method == "ListActiveWarehouseKeepersAsync"); f.NoWrites();
    }

    [Fact, Trait("CaseId", "WAREHOUSE-LIST-05"), Trait("Classification", "A")]
    public async Task Keeper_enrichment_failure_is_propagated()
    {
        using var f = new WarehouseFixture(); WarehouseReadAssertions.Keeper(f); var error = new IOException("keepers unavailable"); f.Store.FailingMethod = "ListActiveWarehouseKeepersAsync"; f.Store.Failure = error; Assert.Same(error, await Assert.ThrowsAsync<IOException>(() => Read(f))); f.NoWrites();
    }

    [Fact, Trait("CaseId", "WAREHOUSE-LIST-06"), Trait("Classification", "B")]
    public async Task Empty_warehouse_list_still_queries_an_empty_keeper_id_set()
    {
        using var f = new WarehouseFixture(); WarehouseReadAssertions.Keeper(f); f.Store.Warehouses.Clear(); Assert.Empty(await Read(f)); var call = Assert.Single(f.Store.Calls.Where(c => c.Method == "ListActiveWarehouseKeepersAsync")); Assert.Empty(Assert.IsType<Guid[]>(call.Argument)); f.NoWrites();
    }

    [Fact, Trait("CaseId", "WAREHOUSE-LIST-07"), Trait("Classification", "B")]
    public async Task Missing_warehouse_location_projects_zero_coordinates()
    {
        using var f = new WarehouseFixture(); WarehouseReadAssertions.Keeper(f); f.Store.Locations.Clear(); WarehouseReadAssertions.Detail(f, Assert.Single(await Read(f)), location: false);
    }

    [Fact, Trait("CaseId", "WAREHOUSE-LIST-08"), Trait("Classification", "B")]
    public async Task No_active_keepers_does_not_remove_the_warehouse()
    {
        using var f = new WarehouseFixture(); WarehouseReadAssertions.Keeper(f); f.Store.Keepers.Clear(); WarehouseReadAssertions.Detail(f, Assert.Single(await Read(f)), keeper: false);
    }

    [Fact, Trait("CaseId", "WAREHOUSE-LIST-09"), Trait("Classification", "N")]
    public async Task Multiple_keepers_of_one_warehouse_are_preserved_in_provider_order()
    {
        using var f = new WarehouseFixture();
        WarehouseReadAssertions.Keeper(f);
        var second = Guid.Parse("b9000000-0000-0000-0000-000000000052");
        f.Store.Keepers.Add(new(Id, second, "Keeper Two", "two@example.test"));
        var warehouse = Assert.Single(await Read(f));
        Assert.Equal(Id, warehouse.Id);
        Assert.Equal(new[] {
            new WarehouseKeeperResult(Actor, "Keeper One", "keeper@example.test"),
            new WarehouseKeeperResult(second, "Keeper Two", "two@example.test") }, warehouse.Keepers);
        Assert.Single(f.Store.Calls.Where(c => c.Method == "ListActiveWarehouseKeepersAsync"));
        f.NoWrites();
    }

    [Fact, Trait("CaseId", "WAREHOUSE-LIST-10"), Trait("Classification", "A")]
    public async Task Caller_cancellation_stops_before_keeper_enrichment()
    {
        using var f = new WarehouseFixture();
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        var error = await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            f.Service.ListWarehousesAsync(false, cancellation.Token));
        Assert.Equal(cancellation.Token, error.CancellationToken);
        var call = Assert.Single(f.Store.Calls);
        Assert.Equal("ListWarehousesAsync", call.Method);
        Assert.Equal(cancellation.Token, call.Token);
        f.NoWrites(cancellation.Token);
    }

}
