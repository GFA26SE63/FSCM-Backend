using FSCM.Application.Features.Maps;
using FSCM.Domain.Entities;

namespace FSCM.UnitTests.Maps;

[Trait("ProductionMethod", "MapService.GetLocationAsync(string entityType, Guid entityId, CancellationToken cancellationToken)")]
public sealed class MapLocationReadTests
{
    [Theory, Trait("Classification", "N")]
    [InlineData("MAP-LOCATION-01", "warehouse", true)]
    [InlineData("MAP-LOCATION-02", "retailer", false)]
    [InlineData("MAP-LOCATION-03", " Warehouse ", true)]
    public async Task Stored_coordinates_are_read_with_normalized_entity_type_without_tracking(string caseId, string type, bool warehouse)
    {
        Assert.StartsWith("MAP-LOCATION-", caseId);
        using var f = new MapFixture();
        await AssertLocation(f, type, warehouse);
    }

    [Fact, Trait("CaseId", "MAP-LOCATION-04"), Trait("Classification", "A")]
    public async Task Unsupported_entity_types_are_rejected()
    {
        using var f = new MapFixture();
        await Reject(f, "customer", MapFixture.Retailer, "validation_error");
    }

    [Fact, Trait("CaseId", "MAP-LOCATION-05"), Trait("Classification", "A")]
    public async Task An_unknown_entity_does_not_return_some_other_location()
    {
        using var f = new MapFixture();
        await Reject(f, "warehouse", Guid.Parse("99999999-9999-9999-9999-999999999999"), "not_found");
    }

    [Fact, Trait("CaseId", "MAP-LOCATION-06"), Trait("Classification", "A")]
    public async Task An_existing_entity_with_no_location_returns_not_found()
    {
        using var f = new MapFixture();
        f.Store.Locations.Clear();
        await Reject(f, "warehouse", MapFixture.Warehouse, "not_found");
    }

    [Fact, Trait("CaseId", "MAP-LOCATION-07"), Trait("Classification", "A")]
    public async Task A_location_store_failure_is_propagated_without_persistence()
    {
        using var f = new MapFixture();
        var failure = new InvalidOperationException("location-store-unavailable");
        f.Store.LocationFailure = failure;
        var before = f.Store.Snapshot();
        Assert.Same(failure, await Assert.ThrowsAsync<InvalidOperationException>(() => f.Service.GetLocationAsync("warehouse", MapFixture.Warehouse, f.Token)));
        Assert.Equal(before, f.Store.Snapshot());
        Assert.Equal(0, f.Store.Saves);
    }

    [Fact, Trait("CaseId", "MAP-LOCATION-08"), Trait("Classification", "B")]
    public async Task An_empty_entity_identifier_does_not_fall_back_to_a_default_location()
    {
        using var f = new MapFixture();
        await Reject(f, "retailer", Guid.Empty, "not_found");
    }

    [Fact, Trait("CaseId", "MAP-LOCATION-09"), Trait("Classification", "B")]
    public async Task Stored_coordinates_at_the_supported_lower_limits_are_returned_unchanged()
    {
        using var f = new MapFixture();
        f.Store.Locations[0].Latitude = -90m;
        f.Store.Locations[0].Longitude = -180m;
        await AssertLocation(f, "warehouse", true);
    }

    [Fact, Trait("CaseId", "MAP-LOCATION-10"), Trait("Classification", "B")]
    public async Task The_largest_stored_location_version_is_returned_without_incrementing()
    {
        using var f = new MapFixture();
        f.Store.Locations[1].Version = int.MaxValue;
        await AssertLocation(f, "retailer", false);
    }

    private static async Task AssertLocation(MapFixture f, string type, bool warehouse)
    {
        var entity = f.Store.Locations.Single(l => warehouse ? l.WarehouseId.HasValue : l.RetailerId.HasValue);
        var before = f.Store.Snapshot();
        var id = warehouse ? MapFixture.Warehouse : MapFixture.Retailer;
        var result = await f.Service.GetLocationAsync(type, id, f.Token);
        Assert.Equal(new MapLocationResult(entity.Id, warehouse ? "warehouse" : "retailer", id,
            entity.Latitude, entity.Longitude, entity.FormattedAddress, entity.ProviderPlaceId,
            entity.Provider, entity.Version, entity.NormalizedAt, entity.UpdatedAt), result);
        Assert.False(f.Store.LocationTracking);
        Assert.Equal(f.Token, f.Store.Token);
        Assert.Equal(before, f.Store.Snapshot());
        Assert.Equal(0, f.Store.Saves);
        Assert.Equal(0, f.Provider.GeocodeCalls);
        Assert.Equal(0, f.Provider.RouteCalls);
    }

    private static async Task Reject(MapFixture f, string type, Guid id, string code)
    {
        var before = f.Store.Snapshot();
        var error = await Assert.ThrowsAsync<MapOperationException>(() => f.Service.GetLocationAsync(type, id, f.Token));
        Assert.Equal(code, error.Code);
        Assert.Equal(before, f.Store.Snapshot());
        Assert.Equal(0, f.Store.Saves);
        Assert.Equal(0, f.Provider.GeocodeCalls);
    }
}

[Trait("ProductionMethod", "MapService.ListDistancesAsync(Guid? warehouseId, Guid? retailerId, CancellationToken cancellationToken)")]
public sealed class MapDistanceReadTests
{
    [Theory, Trait("Classification", "N")]
    [InlineData("MAP-LIST-01", true, true)]
    [InlineData("MAP-LIST-02", true, false)]
    [InlineData("MAP-LIST-03", false, true)]
    public async Task Nullable_route_filters_are_forwarded_without_fetching_external_routes(string caseId, bool warehouse, bool retailer)
    {
        Assert.StartsWith("MAP-LIST-", caseId);
        using var f = new MapFixture();
        f.Store.Distances.Add(Route(MapFixture.Now.AddHours(1)));
        await AssertList(f, warehouse ? MapFixture.Warehouse : null, retailer ? MapFixture.Retailer : null, false);
    }

    [Fact, Trait("CaseId", "MAP-LIST-04"), Trait("Classification", "A")]
    public async Task A_distance_list_failure_is_propagated_without_refreshing_routes()
    {
        using var f = new MapFixture();
        var failure = new InvalidOperationException("distance-store-unavailable");
        f.Store.ListFailure = failure;
        Assert.Same(failure, await Assert.ThrowsAsync<InvalidOperationException>(() => f.Service.ListDistancesAsync(null, null, f.Token)));
        Assert.Equal(0, f.Store.Saves);
        Assert.Equal(0, f.Provider.RouteCalls);
    }

    [Fact, Trait("CaseId", "MAP-LIST-05"), Trait("Classification", "A")]
    public async Task Cancellation_from_the_distance_list_dependency_is_propagated()
    {
        using var f = new MapFixture();
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => f.Service.ListDistancesAsync(null, null, cancellation.Token));
        Assert.Equal(cancellation.Token, f.Store.Token);
        Assert.Equal(0, f.Store.Saves);
    }

    [Fact, Trait("CaseId", "MAP-LIST-06"), Trait("Classification", "B")]
    public async Task An_empty_route_collection_is_returned_as_an_empty_result()
    {
        using var f = new MapFixture();
        Assert.Empty(await f.Service.ListDistancesAsync(null, null, f.Token));
        Assert.Equal(1, f.Store.ListCalls);
        Assert.Null(f.Store.FilterWarehouse);
        Assert.Null(f.Store.FilterRetailer);
    }

    [Fact, Trait("CaseId", "MAP-LIST-07"), Trait("Classification", "B")]
    public async Task A_single_valid_route_preserves_its_snapshot_fields()
    {
        using var f = new MapFixture();
        f.Store.Distances.Add(Route(MapFixture.Now.AddHours(24)));
        await AssertList(f, null, null, false);
    }

    [Theory, Trait("Classification", "B")]
    [InlineData("MAP-LIST-08", 0, true)]
    [InlineData("MAP-LIST-09", 1, false)]
    [InlineData("MAP-LIST-10", -1, true)]
    public async Task Cache_expiry_is_inclusive_at_the_clock_instant(string caseId, long ticks, bool expired)
    {
        Assert.StartsWith("MAP-LIST-", caseId);
        using var f = new MapFixture();
        f.Store.Distances.Add(Route(MapFixture.Now.AddTicks(ticks)));
        await AssertList(f, null, null, expired);
    }

    private static MapDistanceCache Route(DateTimeOffset expires) => new()
    {
        Id = Guid.Parse("88888888-8888-8888-8888-888888888888"), WarehouseId = MapFixture.Warehouse,
        RetailerId = MapFixture.Retailer, DistanceMeters = 12500, DurationSeconds = 1800, Provider = "VietMap",
        ProviderStatus = "ROUTE_EXISTS", Version = 7, OriginLocationVersion = 2, DestinationLocationVersion = 3,
        CalculatedAt = MapFixture.Now.AddHours(-1), ExpiresAt = expires, IsActive = true
    };

    private static async Task AssertList(MapFixture f, Guid? warehouse, Guid? retailer, bool expired)
    {
        var before = f.Store.Snapshot();
        var item = f.Store.Distances.Single();
        var actual = Assert.Single(await f.Service.ListDistancesAsync(warehouse, retailer, f.Token));
        Assert.Equal(new MapDistanceResult(item.Id, MapFixture.Warehouse, MapFixture.Retailer, 12500, 1800,
            "VietMap", "ROUTE_EXISTS", 7, 2, 3, MapFixture.Now.AddHours(-1), item.ExpiresAt, expired), actual);
        Assert.Equal(warehouse, f.Store.FilterWarehouse);
        Assert.Equal(retailer, f.Store.FilterRetailer);
        Assert.Equal(f.Token, f.Store.Token);
        Assert.Equal(1, f.Store.ListCalls);
        Assert.Equal(0, f.Store.Saves);
        Assert.Equal(0, f.Provider.RouteCalls);
        Assert.Equal(before, f.Store.Snapshot());
    }
}
