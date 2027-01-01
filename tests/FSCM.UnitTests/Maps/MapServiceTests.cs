using System.Text.Json;
using FSCM.Application.Features.Maps;
using FSCM.Domain.Entities;

namespace FSCM.UnitTests.Maps;

[Trait("ProductionMethod", "MapService.GeocodeAsync(GeocodeTarget target, CancellationToken cancellationToken)")]
public sealed class MapGeocodeTests
{
    [Fact, Trait("CaseId", "MAP-GEOCODE-01"), Trait("Classification", "N")]
    public async Task A_new_warehouse_location_uses_normalized_input_and_provider_coordinates()
    {
        using var f = new MapFixture();
        f.Store.Locations.Clear();
        var result = await f.Service.GeocodeAsync(new(" Warehouse ", MapFixture.Warehouse, "  123 Street  "), f.Token);
        AssertLocation(f, result, "warehouse", MapFixture.Warehouse, 1, "123 Street");
        var entity = Assert.Single(f.Store.Locations);
        Assert.Equal(MapFixture.Now, entity.CreatedAt);
        Assert.Null(entity.RetailerId);
        Assert.Equal(1, f.Store.AddedLocations);
    }

    [Fact, Trait("CaseId", "MAP-GEOCODE-02"), Trait("Classification", "N")]
    public async Task An_existing_retailer_location_keeps_its_identity_and_creation_time_and_increments_version()
    {
        using var f = new MapFixture();
        var existing = f.Store.Locations.Single(l => l.RetailerId.HasValue);
        var id = existing.Id;
        var created = existing.CreatedAt;
        var result = await f.Service.GeocodeAsync(new("retailer", MapFixture.Retailer, "123 Street"), f.Token);
        AssertLocation(f, result, "retailer", MapFixture.Retailer, 4, "123 Street");
        Assert.Equal(id, result.Id);
        Assert.Equal(created, existing.CreatedAt);
        Assert.Equal(2, f.Store.Locations.Count);
        Assert.Equal(0, f.Store.AddedLocations);
    }

    [Fact, Trait("CaseId", "MAP-GEOCODE-03"), Trait("Classification", "A")]
    public async Task Unsupported_entity_type_is_rejected_before_provider_or_persistence()
    {
        using var f = new MapFixture();
        await Reject(f, new("customer", MapFixture.Retailer, "123 Street"), "validation_error", 0);
    }

    [Fact, Trait("CaseId", "MAP-GEOCODE-04"), Trait("Classification", "A")]
    public async Task A_missing_entity_is_rejected_before_geocoding()
    {
        using var f = new MapFixture();
        await Reject(f, new("retailer", Guid.Parse("99999999-9999-9999-9999-999999999999"), "123 Street"), "not_found", 0);
    }

    [Fact, Trait("CaseId", "MAP-GEOCODE-05"), Trait("Classification", "A")]
    public async Task HTTP_geocoding_failure_is_mapped_without_writing_a_location()
    {
        using var f = new MapFixture();
        f.Provider.Failure = new HttpRequestException("offline");
        await Reject(f, new("warehouse", MapFixture.Warehouse, "123 Street"), "map_provider_error", 1);
    }

    [Fact, Trait("CaseId", "MAP-GEOCODE-06"), Trait("Classification", "A")]
    public async Task A_provider_domain_error_is_preserved_without_writing_a_location()
    {
        using var f = new MapFixture();
        f.Provider.Failure = MapOperationException.Provider("provider rejection");
        var error = await Reject(f, new("warehouse", MapFixture.Warehouse, "123 Street"), "map_provider_error", 1);
        Assert.Same(f.Provider.Failure, error);
    }

    [Fact, Trait("CaseId", "MAP-GEOCODE-07"), Trait("Classification", "A")]
    public async Task A_whitespace_address_is_rejected_before_geocoding()
    {
        using var f = new MapFixture();
        await Reject(f, new("warehouse", MapFixture.Warehouse, " \t "), "validation_error", 0);
    }

    [Fact, Trait("CaseId", "MAP-GEOCODE-08"), Trait("Classification", "B")]
    public async Task A_five_hundred_character_address_and_coordinates_at_the_supported_upper_limits_are_accepted()
    {
        using var f = new MapFixture();
        var address = new string('x', 500);
        f.Provider.Geocode = new(90m, 180m, "Provider formatted address", "place-1", "OK");
        var result = await f.Service.GeocodeAsync(new("warehouse", MapFixture.Warehouse, address), f.Token);
        AssertLocation(f, result, "warehouse", MapFixture.Warehouse, 3, address);
    }

    [Fact, Trait("CaseId", "MAP-GEOCODE-09"), Trait("Classification", "B")]
    public async Task One_character_above_the_address_limit_is_rejected_before_geocoding()
    {
        using var f = new MapFixture();
        await Reject(f, new("warehouse", MapFixture.Warehouse, new string('x', 501)), "validation_error", 0);
    }

    [Fact, Trait("CaseId", "MAP-GEOCODE-10"), Trait("Classification", "B")]
    public async Task A_latitude_above_ninety_is_rejected_before_updating_the_previous_location()
    {
        using var f = new MapFixture();
        f.Provider.Geocode = new(90.0001m, 106m, "Invalid", "place-1", "OK");
        await Reject(f, new("warehouse", MapFixture.Warehouse, "123 Street"), "map_provider_error", 1);
    }

    private static void AssertLocation(MapFixture f, MapLocationResult result, string type, Guid id, int version, string address)
    {
        Assert.NotEqual(Guid.Empty, result.Id);
        Assert.Equal(type, result.EntityType);
        Assert.Equal(id, result.EntityId);
        Assert.Equal(f.Provider.Geocode.Latitude, result.Latitude);
        Assert.Equal(f.Provider.Geocode.Longitude, result.Longitude);
        Assert.Equal("Provider formatted address", result.FormattedAddress);
        Assert.Equal("place-1", result.ProviderPlaceId);
        Assert.Equal("VietMap", result.Provider);
        Assert.Equal(version, result.Version);
        Assert.Equal(MapFixture.Now, result.NormalizedAt);
        Assert.Equal(MapFixture.Now, result.UpdatedAt);
        Assert.Equal(address, f.Provider.Address);
        Assert.Equal(f.Token, f.Provider.Token);
        Assert.True(f.Store.LocationTracking);
        Assert.Equal(f.Token, f.Store.Token);
        Assert.Equal(1, f.Provider.GeocodeCalls);
        Assert.Equal(1, f.Store.Saves);
        Assert.Empty(f.Store.Distances);
    }

    private static async Task<MapOperationException> Reject(MapFixture f, GeocodeTarget target, string code, int providerCalls)
    {
        var before = f.Store.Snapshot();
        var error = await Assert.ThrowsAsync<MapOperationException>(() => f.Service.GeocodeAsync(target, f.Token));
        Assert.Equal(code, error.Code);
        Assert.Equal(providerCalls, f.Provider.GeocodeCalls);
        Assert.Equal(0, f.Store.Saves);
        Assert.Equal(0, f.Store.AddedLocations);
        Assert.Equal(before, f.Store.Snapshot());
        return error;
    }
}

[Trait("ProductionMethod", "MapService.RefreshDistanceAsync(Guid warehouseId, Guid retailerId, CancellationToken cancellationToken)")]
public sealed class MapServiceTests
{
    [Fact, Trait("CaseId", "MAP-DISTANCE-01"), Trait("Classification", "N")]
    public async Task A_new_route_records_location_versions_and_expires_after_twenty_four_hours()
    {
        using var f = new MapFixture();
        var result = await f.Service.RefreshDistanceAsync(MapFixture.Warehouse, MapFixture.Retailer, f.Token);
        AssertDistance(f, result, 1);
        Assert.Single(f.Store.Distances);
    }

    [Fact, Trait("CaseId", "MAP-DISTANCE-02"), Trait("Classification", "N")]
    public async Task Refreshing_an_existing_route_creates_a_new_version_and_deactivates_only_the_previous_row()
    {
        using var f = new MapFixture();
        var previous = new MapDistanceCache { Id = Guid.Parse("88888888-8888-8888-8888-888888888888"),
            WarehouseId = MapFixture.Warehouse, RetailerId = MapFixture.Retailer, Version = 7, IsActive = true,
            DistanceMeters = 4000, DurationSeconds = 500 };
        f.Store.Distances.Add(previous);
        var result = await f.Service.RefreshDistanceAsync(MapFixture.Warehouse, MapFixture.Retailer, f.Token);
        AssertDistance(f, result, 8);
        Assert.False(previous.IsActive);
        Assert.Equal(4000, previous.DistanceMeters);
        Assert.Equal(7, previous.Version);
        Assert.Equal(2, f.Store.Distances.Count);
        Assert.NotEqual(previous.Id, result.Id);
    }

    [Fact, Trait("CaseId", "MAP-DISTANCE-03"), Trait("Classification", "A")]
    public async Task A_missing_origin_entity_prevents_a_route_request()
    {
        using var f = new MapFixture();
        await Reject(f, Guid.Empty, MapFixture.Retailer, "not_found", 0);
    }

    [Fact, Trait("CaseId", "MAP-DISTANCE-04"), Trait("Classification", "A")]
    public async Task A_missing_destination_entity_prevents_a_route_request()
    {
        using var f = new MapFixture();
        await Reject(f, MapFixture.Warehouse, Guid.Empty, "not_found", 0);
    }

    [Fact, Trait("CaseId", "MAP-DISTANCE-05"), Trait("Classification", "A")]
    public async Task An_entity_without_a_resolved_location_prevents_a_route_request()
    {
        using var f = new MapFixture();
        f.Store.Locations.RemoveAll(l => l.RetailerId.HasValue);
        await Reject(f, MapFixture.Warehouse, MapFixture.Retailer, "conflict", 0);
    }

    [Fact, Trait("CaseId", "MAP-DISTANCE-06"), Trait("Classification", "A")]
    public async Task HTTP_route_failure_does_not_create_a_fallback_distance()
    {
        using var f = new MapFixture();
        f.Provider.Failure = new HttpRequestException("offline");
        await Reject(f, MapFixture.Warehouse, MapFixture.Retailer, "map_provider_error", 1);
    }

    [Fact, Trait("CaseId", "MAP-DISTANCE-07"), Trait("Classification", "A")]
    public async Task A_provider_domain_error_is_preserved_without_creating_a_distance()
    {
        using var f = new MapFixture();
        f.Provider.Failure = MapOperationException.Provider("No usable route");
        var error = await Reject(f, MapFixture.Warehouse, MapFixture.Retailer, "map_provider_error", 1);
        Assert.Same(f.Provider.Failure, error);
    }

    [Theory, Trait("Classification", "B")]
    [InlineData("MAP-DISTANCE-08", 0, 300)]
    [InlineData("MAP-DISTANCE-09", 1000, 0)]
    public async Task Zero_route_distance_or_duration_is_rejected_independently(string caseId, int meters, int seconds)
    {
        Assert.StartsWith("MAP-DISTANCE-", caseId);
        using var f = new MapFixture();
        f.Provider.Distance = new(meters, seconds, "NO_ROUTE");
        await Reject(f, MapFixture.Warehouse, MapFixture.Retailer, "map_provider_error", 1);
    }

    [Fact, Trait("CaseId", "MAP-DISTANCE-10"), Trait("Classification", "B")]
    public async Task The_smallest_positive_integer_route_values_are_accepted()
    {
        using var f = new MapFixture();
        f.Provider.Distance = new(1, 1, "ROUTE_EXISTS");
        var result = await f.Service.RefreshDistanceAsync(MapFixture.Warehouse, MapFixture.Retailer, f.Token);
        AssertDistance(f, result, 1);
    }

    private static void AssertDistance(MapFixture f, MapDistanceResult result, int version)
    {
        Assert.NotEqual(Guid.Empty, result.Id);
        Assert.Equal(MapFixture.Warehouse, result.WarehouseId);
        Assert.Equal(MapFixture.Retailer, result.RetailerId);
        Assert.Equal(f.Provider.Distance.DistanceMeters, result.DistanceMeters);
        Assert.Equal(f.Provider.Distance.DurationSeconds, result.DurationSeconds);
        Assert.Equal("VietMap", result.Provider);
        Assert.Equal("ROUTE_EXISTS", result.ProviderStatus);
        Assert.Equal(version, result.Version);
        Assert.Equal(2, result.OriginLocationVersion);
        Assert.Equal(3, result.DestinationLocationVersion);
        Assert.Equal(MapFixture.Now, result.CalculatedAt);
        Assert.Equal(MapFixture.Now.AddHours(24), result.ExpiresAt);
        Assert.False(result.IsExpired);
        Assert.Equal((10.7m, 106.6m, 10.8m, 106.7m), f.Provider.Coordinates);
        Assert.Equal(f.Token, f.Provider.Token);
        Assert.Equal(1, f.Provider.RouteCalls);
        Assert.Equal(1, f.Store.Saves);
        Assert.True(f.Store.DistanceTracking);
        var entity = Assert.Single(f.Store.Distances, d => d.IsActive);
        Assert.Equal(result.Id, entity.Id);
        Assert.Equal(f.Store.Locations[0].Id, entity.OriginLocationId);
        Assert.Equal(f.Store.Locations[1].Id, entity.DestinationLocationId);
    }

    private static async Task<MapOperationException> Reject(MapFixture f, Guid warehouse, Guid retailer, string code, int providerCalls)
    {
        var before = f.Store.Snapshot();
        var error = await Assert.ThrowsAsync<MapOperationException>(() => f.Service.RefreshDistanceAsync(warehouse, retailer, f.Token));
        Assert.Equal(code, error.Code);
        Assert.Equal(providerCalls, f.Provider.RouteCalls);
        Assert.Equal(0, f.Store.Saves);
        Assert.Equal(0, f.Store.AddedDistances);
        Assert.Equal(before, f.Store.Snapshot());
        return error;
    }
}

internal sealed class MapFixture : IDisposable
{
    internal static readonly Guid Warehouse = Guid.Parse("11111111-1111-1111-1111-111111111111");
    internal static readonly Guid Retailer = Guid.Parse("22222222-2222-2222-2222-222222222222");
    internal static readonly DateTimeOffset Now = new(2026, 10, 20, 8, 0, 0, TimeSpan.Zero);
    private readonly CancellationTokenSource cancellation = new();
    internal CancellationToken Token => cancellation.Token;
    internal MapTestStore Store { get; } = new();
    internal MapTestProvider Provider { get; } = new();
    internal MapService Service { get; }
    internal MapFixture() => Service = new(Store, Provider, new Clock());
    public void Dispose() => cancellation.Dispose();

    private sealed class Clock : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => Now;
    }
}

internal sealed class MapTestProvider : IMapProvider
{
    public string Name => "VietMap";
    internal GeocodeProviderResult Geocode { get; set; } = new(10.77m, 106.70m, "Provider formatted address", "place-1", "OK");
    internal RouteDistanceProviderResult Distance { get; set; } = new(12500, 1800, "ROUTE_EXISTS");
    internal Exception? Failure { get; set; }
    internal string? Address { get; private set; }
    internal CancellationToken Token { get; private set; }
    internal int GeocodeCalls { get; private set; }
    internal int RouteCalls { get; private set; }
    internal (decimal, decimal, decimal, decimal) Coordinates { get; private set; }
    public Task<GeocodeProviderResult> GeocodeAsync(string address, CancellationToken ct)
    {
        GeocodeCalls++; Address = address; Token = ct;
        return Failure is null ? Task.FromResult(Geocode) : Task.FromException<GeocodeProviderResult>(Failure);
    }
    public Task<RouteDistanceProviderResult> ComputeDistanceAsync(decimal a, decimal b, decimal c, decimal d, CancellationToken ct)
    {
        RouteCalls++; Coordinates = (a, b, c, d); Token = ct;
        return Failure is null ? Task.FromResult(Distance) : Task.FromException<RouteDistanceProviderResult>(Failure);
    }
}

internal sealed class MapTestStore : IMapStore
{
    internal List<MapLocation> Locations { get; } =
    [
        new() { Id = Guid.Parse("33333333-3333-3333-3333-333333333333"), WarehouseId = MapFixture.Warehouse,
            Latitude = 10.7m, Longitude = 106.6m, Version = 2, CreatedAt = MapFixture.Now.AddDays(-2) },
        new() { Id = Guid.Parse("44444444-4444-4444-4444-444444444444"), RetailerId = MapFixture.Retailer,
            Latitude = 10.8m, Longitude = 106.7m, Version = 3, CreatedAt = MapFixture.Now.AddDays(-2) }
    ];
    internal List<MapDistanceCache> Distances { get; } = [];
    internal int Saves { get; private set; }
    internal int AddedLocations { get; private set; }
    internal int AddedDistances { get; private set; }
    internal bool LocationTracking { get; private set; }
    internal bool DistanceTracking { get; private set; }
    internal CancellationToken Token { get; private set; }
    internal Exception? LocationFailure { get; set; }
    internal Exception? ListFailure { get; set; }
    internal Guid? FilterWarehouse { get; private set; }
    internal Guid? FilterRetailer { get; private set; }
    internal int ListCalls { get; private set; }
    internal string Snapshot() => JsonSerializer.Serialize(new { Locations, Distances });
    public Task<bool> WarehouseExistsAsync(Guid id, CancellationToken ct) => Task.FromResult(id == MapFixture.Warehouse);
    public Task<bool> RetailerExistsAsync(Guid id, CancellationToken ct) => Task.FromResult(id == MapFixture.Retailer);
    public Task<MapLocation?> FindLocationAsync(string type, Guid id, bool tracking, CancellationToken ct)
    {
        Token = ct; LocationTracking = tracking;
        if (LocationFailure is not null) return Task.FromException<MapLocation?>(LocationFailure);
        return Task.FromResult(Locations.SingleOrDefault(l => type == "warehouse" ? l.WarehouseId == id : l.RetailerId == id));
    }
    public Task<MapDistanceCache?> FindActiveDistanceAsync(Guid warehouse, Guid retailer, bool tracking, CancellationToken ct)
    {
        Token = ct; DistanceTracking = tracking;
        return Task.FromResult(Distances.SingleOrDefault(d => d.WarehouseId == warehouse && d.RetailerId == retailer && d.IsActive));
    }
    public Task<IReadOnlyCollection<MapDistanceCache>> ListDistancesAsync(Guid? warehouse, Guid? retailer, CancellationToken ct)
    {
        Token = ct; FilterWarehouse = warehouse; FilterRetailer = retailer; ListCalls++;
        ct.ThrowIfCancellationRequested();
        return ListFailure is null ? Task.FromResult<IReadOnlyCollection<MapDistanceCache>>(Distances.ToArray())
            : Task.FromException<IReadOnlyCollection<MapDistanceCache>>(ListFailure);
    }
    public void AddLocation(MapLocation location) { AddedLocations++; Locations.Add(location); }
    public void AddDistance(MapDistanceCache distance) { AddedDistances++; Distances.Add(distance); }
    public Task SaveChangesAsync(CancellationToken ct) { Token = ct; Saves++; return Task.CompletedTask; }
}
