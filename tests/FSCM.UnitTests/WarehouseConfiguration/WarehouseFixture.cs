using FSCM.Application.Features.WarehouseConfiguration;
using FSCM.Domain.Entities;

namespace FSCM.UnitTests.WarehouseConfiguration;

internal sealed class WarehouseFixture : IDisposable
{
    internal static readonly DateTimeOffset Now = new(2027, 1, 11, 3, 0, 0, TimeSpan.Zero);
    internal static readonly Guid Id = Guid.Parse("b9000000-0000-0000-0000-000000000001");
    internal static readonly Guid RegionId = Guid.Parse("b9000000-0000-0000-0000-000000000002");
    internal static readonly Guid Actor = Guid.Parse("b9000000-0000-0000-0000-000000000003");
    private readonly CancellationTokenSource cancellation = new();
    internal CancellationToken Token => cancellation.Token;
    internal WarehouseCaseStore Store { get; } = new();
    internal WarehouseConfigurationService Service => new(Store, new Clock());
    internal SaveWarehouseData Data => new(" wh-new ", " New warehouse ", RegionId, " 10 Main Street ", 10, 106, " place-new ", 35);
    internal Warehouse Row => Store.Warehouses.Single(w => w.Id == Id);
    internal MapLocation Location => Store.Locations.Single(l => l.WarehouseId == Id);
    internal WarehouseFixture()
    {
        Store.Region = new() { Id = RegionId, Code = "REG01", Name = "South", IsActive = true };
        Store.Warehouses.Add(new() { Id = Id, Code = "WH-OLD", Name = "Old warehouse", RegionId = RegionId, Address = "Old address", MinimumStockThresholdCartons = 10, IsActive = true, CreatedAt = Now.AddDays(-3), UpdatedAt = Now.AddDays(-1) });
        Store.Locations.Add(new() { Id = Guid.Parse("b9000000-0000-0000-0000-000000000004"), WarehouseId = Id, Latitude = 11, Longitude = 107, FormattedAddress = "Old address", ProviderPlaceId = "old-place", Provider = "Google", Version = 3, NormalizedAt = Now.AddDays(-1), CreatedAt = Now.AddDays(-3), UpdatedAt = Now.AddDays(-1) });
    }
    internal Task<WarehouseResult> Create(SaveWarehouseData? input = null) => Service.CreateWarehouseAsync(input ?? Data, Token);
    internal Task<WarehouseResult> Update(SaveWarehouseData? input = null) => Service.UpdateWarehouseAsync(Id, input ?? Data, Token);
    internal async Task Error(Func<Task> action, string code, string message)
    { var error = await Assert.ThrowsAsync<WarehouseConfigurationOperationException>(action); Assert.Equal(code, error.Code); Assert.Equal(message, error.Message); NoWrites(); }
    internal void NoWrites(CancellationToken? expectedToken = null) { Assert.Equal(0, Store.Saves); Assert.Empty(Store.AddedWarehouses); Assert.Empty(Store.AddedLocations); Tokens(expectedToken); }
    internal void Tokens(CancellationToken? expectedToken = null) => Assert.All(Store.Calls, c => Assert.Equal(expectedToken ?? Token, c.Token));
    internal void Created(WarehouseResult result, string name = "New warehouse", decimal latitude = 10, int threshold = 35)
    {
        var row = Assert.Single(Store.AddedWarehouses); var location = Assert.Single(Store.AddedLocations); Assert.NotEqual(Guid.Empty, row.Id); Assert.Equal(row.Id, result.Id); Assert.Equal("WH-NEW", result.Code); Assert.Equal(name, result.Name); Assert.Equal(RegionId, result.RegionId); Assert.Null(result.RegionName); Assert.Equal("10 Main Street", result.Address); Assert.Equal(latitude, result.Latitude); Assert.Equal(106m, result.Longitude); Assert.Equal("place-new", result.ProviderPlaceId); Assert.Equal(threshold, result.MinimumStockThresholdCartons); Assert.Empty(result.Keepers); Assert.True(result.IsActive); Assert.Equal(Now, result.CreatedAt); Assert.Equal(Now, result.UpdatedAt);
        Assert.Equal("WH-NEW", row.Code); Assert.Equal(name, row.Name); Assert.Equal(RegionId, row.RegionId); Assert.Equal(threshold, row.MinimumStockThresholdCartons); Assert.True(row.IsActive); Assert.Equal(Now, row.CreatedAt); Assert.Equal(Now, row.UpdatedAt);
        Assert.Equal(row.Id, location.WarehouseId); Assert.Equal(latitude, location.Latitude); Assert.Equal(106m, location.Longitude); Assert.Equal("10 Main Street", location.FormattedAddress); Assert.Equal("place-new", location.ProviderPlaceId); Assert.Equal("Manual", location.Provider); Assert.Equal(1, location.Version); Assert.Null(location.NormalizedAt); Assert.Equal(Now, location.CreatedAt); Assert.Equal(Now, location.UpdatedAt); Assert.Equal(1, Store.Saves); Tokens();
    }
    internal void Updated(WarehouseResult result, bool createdLocation = false, string name = "New warehouse", string address = "10 Main Street", decimal longitude = 106)
    {
        Assert.Equal(Id, result.Id); Assert.Equal("WH-OLD", result.Code); Assert.Equal(name, result.Name); Assert.Equal(RegionId, result.RegionId); Assert.Null(result.RegionName); Assert.Equal(address, result.Address); Assert.Equal(10m, result.Latitude); Assert.Equal(longitude, result.Longitude); Assert.Equal("place-new", result.ProviderPlaceId); Assert.Equal(35, result.MinimumStockThresholdCartons); Assert.True(result.IsActive); Assert.Equal(Now.AddDays(-3), result.CreatedAt); Assert.Equal(Now, result.UpdatedAt);
        Assert.Equal("WH-OLD", Row.Code); Assert.Equal(name, Row.Name); Assert.Equal(RegionId, Row.RegionId); Assert.Equal(address, Row.Address); Assert.Equal(35, Row.MinimumStockThresholdCartons); Assert.Equal(Now, Row.UpdatedAt);
        Assert.Equal("Manual", Location.Provider); Assert.Equal(createdLocation ? 1 : 4, Location.Version); Assert.Null(Location.NormalizedAt); Assert.Equal(address, Location.FormattedAddress); Assert.Equal(10m, Location.Latitude); Assert.Equal(longitude, Location.Longitude); Assert.Equal("place-new", Location.ProviderPlaceId); Assert.Equal(createdLocation ? Now : Now.AddDays(-3), Location.CreatedAt); Assert.Equal(Now, Location.UpdatedAt); Assert.Empty(Store.AddedWarehouses); Assert.Equal(createdLocation ? 1 : 0, Store.AddedLocations.Count); Assert.Equal(1, Store.Saves); Tokens();
    }
    public void Dispose() => cancellation.Dispose();
    private sealed class Clock : TimeProvider { public override DateTimeOffset GetUtcNow() => Now; }
}

internal sealed partial class WarehouseCaseStore : IWarehouseConfigurationStore
{
    internal Region? Region;
    internal List<Warehouse> Warehouses { get; } = [];
    internal List<MapLocation> Locations { get; } = [];
    internal List<Warehouse> AddedWarehouses { get; } = [];
    internal List<MapLocation> AddedLocations { get; } = [];
    internal List<WarehouseKeeperView> Keepers { get; } = [];
    internal List<(string Method, object? Argument, CancellationToken Token)> Calls { get; } = [];
    internal string? FailingMethod;
    internal Exception? Failure;
    internal int Saves;
    private void Call(string method, object? argument, CancellationToken ct)
    { Calls.Add((method, argument, ct)); if (method == FailingMethod) throw Failure ?? new IOException("warehouse store failed"); }
    public Task<Region?> FindRegionAsync(Guid id, CancellationToken ct)
    { Call(nameof(FindRegionAsync), id, ct); return Task.FromResult(Region?.Id == id ? Region : null); }
    public Task<Warehouse?> FindWarehouseAsync(Guid id, CancellationToken ct)
    { Call(nameof(FindWarehouseAsync), id, ct); return Task.FromResult(Warehouses.SingleOrDefault(w => w.Id == id)); }
    public Task<WarehouseView?> FindWarehouseViewAsync(Guid id, CancellationToken ct)
    { Call(nameof(FindWarehouseViewAsync), id, ct); var row = Warehouses.SingleOrDefault(w => w.Id == id); return Task.FromResult(row is null ? null : new WarehouseView(row, Locations.SingleOrDefault(l => l.WarehouseId == id), Region?.Id == row.RegionId ? Region.Name : null)); }
    public Task<IReadOnlyCollection<WarehouseView>> ListWarehousesAsync(bool includeInactive, CancellationToken ct)
    { Call(nameof(ListWarehousesAsync), includeInactive, ct); ct.ThrowIfCancellationRequested(); return Task.FromResult<IReadOnlyCollection<WarehouseView>>(Warehouses.Where(w => includeInactive || w.IsActive).OrderBy(w => w.Code).Select(w => new WarehouseView(w, Locations.SingleOrDefault(l => l.WarehouseId == w.Id), Region?.Id == w.RegionId ? Region.Name : null)).ToArray()); }
    public Task<Warehouse?> FindWarehouseByCodeAsync(string code, CancellationToken ct)
    { Call(nameof(FindWarehouseByCodeAsync), code, ct); return Task.FromResult(Warehouses.SingleOrDefault(w => w.Code == code)); }
    public Task<MapLocation?> FindWarehouseLocationAsync(Guid id, CancellationToken ct)
    { Call(nameof(FindWarehouseLocationAsync), id, ct); return Task.FromResult(Locations.SingleOrDefault(l => l.WarehouseId == id)); }
    public Task<IReadOnlyCollection<WarehouseKeeperView>> ListActiveWarehouseKeepersAsync(IReadOnlyCollection<Guid> warehouseIds, CancellationToken ct)
    { Call(nameof(ListActiveWarehouseKeepersAsync), warehouseIds, ct); return Task.FromResult<IReadOnlyCollection<WarehouseKeeperView>>(Keepers.Where(k => warehouseIds.Contains(k.WarehouseId)).OrderBy(k => k.FullName).ThenBy(k => k.UserId).ToArray()); }
    public void AddWarehouse(Warehouse warehouse) { Warehouses.Add(warehouse); AddedWarehouses.Add(warehouse); }
    public void AddLocation(MapLocation location) { Locations.Add(location); AddedLocations.Add(location); }
    public Task SaveChangesAsync(CancellationToken ct) { Call(nameof(SaveChangesAsync), null, ct); Saves++; return Task.CompletedTask; }
}
