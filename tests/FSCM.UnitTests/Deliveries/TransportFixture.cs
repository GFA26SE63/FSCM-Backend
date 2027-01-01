using FSCM.Application.Features.Deliveries;
using FSCM.Domain.Authorization;
using FSCM.Domain.Entities;

namespace FSCM.UnitTests.Deliveries;

internal sealed class TransportFixture : IDisposable
{
    internal static readonly DateTimeOffset Now = new(2027, 1, 11, 3, 0, 0, TimeSpan.Zero);
    internal static readonly Guid WarehouseId = Guid.Parse("b5000000-0000-0000-0000-000000000001");
    internal static readonly Guid DriverId = Guid.Parse("b5000000-0000-0000-0000-000000000002");
    internal static readonly Guid VehicleId = Guid.Parse("b5000000-0000-0000-0000-000000000003");
    private readonly CancellationTokenSource cancellation = new();
    internal CancellationToken Token => cancellation.Token;
    internal TransportStore Store { get; } = new();
    internal DeliveryService Service => new(Store, new Clock());
    internal TransportFixture()
    {
        Store.Warehouses.Add(WarehouseId);
        Store.Drivers.Add(new() { Id = DriverId, WarehouseId = WarehouseId, Code = "DRV-10", FullName = "Old driver", Phone = "0901234567", LicenseNumber = "OLD-LIC", IsActive = true, CreatedAt = Now.AddDays(-2), UpdatedAt = Now.AddDays(-1) });
        Store.Vehicles.Add(new() { Id = VehicleId, WarehouseId = WarehouseId, PlateNumber = "51C-12345", VehicleType = "Old truck", Capacity = 10, IsActive = true, CreatedAt = Now.AddDays(-2), UpdatedAt = Now.AddDays(-1) });
    }
    internal Task<DriverResult> CreateDriver(CreateDriverData? input = null) => Service.CreateDriverAsync(input ?? new(WarehouseId, null, " New driver ", " 0902223333 ", " NEW-LIC "), SystemRoles.Operator, Token);
    internal Task<DriverResult> UpdateDriver(UpdateDriverData? input = null) => Service.UpdateDriverAsync(DriverId, input ?? new(" Updated driver ", " 0902223333 ", " NEW-LIC "), SystemRoles.Operator, Token);
    internal Task<VehicleResult> CreateVehicle(CreateVehicleData? input = null) => Service.CreateVehicleAsync(input ?? new(WarehouseId, " 51c-67890 ", " New truck ", 20), SystemRoles.Operator, Token);
    internal Task<VehicleResult> UpdateVehicle(UpdateVehicleData? input = null) => Service.UpdateVehicleAsync(VehicleId, input ?? new(" Updated truck ", 20), SystemRoles.Operator, Token);
    internal async Task Error(Func<Task> action, string code, string message)
    { var error = await Assert.ThrowsAsync<DeliveryOperationException>(action); Assert.Equal(code, error.Code); Assert.Equal(message, error.Message); Assert.Equal(0, Store.Saves); Tokens(); }
    internal void Tokens(CancellationToken? expectedToken = null) => Assert.All(Store.Calls, c => Assert.Equal(expectedToken ?? Token, c.Token));
    internal void CreatedDriver(DriverResult result, string code = "DRV-11", string name = "New driver", string phone = "0902223333", string license = "NEW-LIC")
    {
        var row = Assert.Single(Store.AddedDrivers); Assert.NotEqual(Guid.Empty, row.Id); Assert.Equal(row.Id, result.Id);
        Assert.Equal(new DriverResult(row.Id, WarehouseId, code, name, phone, license, true), result);
        Assert.Equal(WarehouseId, row.WarehouseId); Assert.Equal(code, row.Code); Assert.Equal(name, row.FullName); Assert.Equal(phone, row.Phone); Assert.Equal(license, row.LicenseNumber); Assert.True(row.IsActive);
        Assert.Equal(Now, row.CreatedAt); Assert.Equal(Now, row.UpdatedAt); Assert.Equal(1, Store.Saves); Tokens();
    }
    internal void UpdatedDriver(DriverResult result, string name = "Updated driver", string phone = "0902223333", string license = "NEW-LIC")
    {
        var row = Store.Drivers.Single(d => d.Id == DriverId); Assert.Equal(new DriverResult(DriverId, WarehouseId, "DRV-10", name, phone, license, true), result);
        Assert.Equal(name, row.FullName); Assert.Equal(phone, row.Phone); Assert.Equal(license, row.LicenseNumber); Assert.Equal("DRV-10", row.Code); Assert.Equal(WarehouseId, row.WarehouseId);
        Assert.Equal(Now.AddDays(-2), row.CreatedAt); Assert.Equal(Now, row.UpdatedAt); Assert.Empty(Store.AddedDrivers); Assert.Equal(1, Store.Saves); Tokens();
    }
    internal void CreatedVehicle(VehicleResult result, string plate = "51C-67890", string type = "New truck", decimal capacity = 20)
    {
        var row = Assert.Single(Store.AddedVehicles); Assert.NotEqual(Guid.Empty, row.Id); Assert.Equal(new VehicleResult(row.Id, WarehouseId, plate, type, capacity, true), result);
        Assert.Equal(plate, row.PlateNumber); Assert.Equal(type, row.VehicleType); Assert.Equal(capacity, row.Capacity); Assert.True(row.IsActive); Assert.Equal(Now, row.CreatedAt); Assert.Equal(Now, row.UpdatedAt); Assert.Equal(1, Store.Saves); Tokens();
    }
    internal void UpdatedVehicle(VehicleResult result, string type = "Updated truck", decimal capacity = 20)
    {
        var row = Store.Vehicles.Single(v => v.Id == VehicleId); Assert.Equal(new VehicleResult(VehicleId, WarehouseId, "51C-12345", type, capacity, true), result);
        Assert.Equal(type, row.VehicleType); Assert.Equal(capacity, row.Capacity); Assert.Equal("51C-12345", row.PlateNumber); Assert.Equal(WarehouseId, row.WarehouseId); Assert.Equal(Now.AddDays(-2), row.CreatedAt); Assert.Equal(Now, row.UpdatedAt); Assert.Empty(Store.AddedVehicles); Assert.Equal(1, Store.Saves); Tokens();
    }
    public void Dispose() => cancellation.Dispose();
    private sealed class Clock : TimeProvider { public override DateTimeOffset GetUtcNow() => Now; }
}

internal sealed partial class TransportStore
{
    internal HashSet<Guid> Warehouses { get; } = [];
    internal List<Driver> Drivers { get; } = [];
    internal List<Vehicle> Vehicles { get; } = [];
    internal List<Driver> AddedDrivers { get; } = [];
    internal List<Vehicle> AddedVehicles { get; } = [];
    internal List<(string Method, object? Argument, CancellationToken Token)> Calls { get; } = [];
    internal string? FailingMethod;
    internal Exception? Failure;
    internal int Saves;
    private void Call(string method, object? arg, CancellationToken ct)
    { Calls.Add((method, arg, ct)); if (method == FailingMethod) throw Failure ?? new IOException("transport store failed"); }
    public Task<bool> WarehouseExistsAsync(Guid id, CancellationToken ct)
    { Call(nameof(WarehouseExistsAsync), id, ct); return Task.FromResult(Warehouses.Contains(id)); }
    public Task<bool> DriverCodeExistsAsync(string code, Guid? excludeId, CancellationToken ct)
    { Call(nameof(DriverCodeExistsAsync), (code, excludeId), ct); return Task.FromResult(Drivers.Any(d => d.Code == code && d.Id != excludeId)); }
    public Task<bool> VehiclePlateExistsAsync(string plate, Guid? excludeId, CancellationToken ct)
    { Call(nameof(VehiclePlateExistsAsync), (plate, excludeId), ct); return Task.FromResult(Vehicles.Any(v => v.PlateNumber == plate && v.Id != excludeId)); }
    public Task<string> NextDriverCodeAsync(CancellationToken ct)
    { Call(nameof(NextDriverCodeAsync), null, ct); return Task.FromResult("DRV-11"); }
    public Task<Driver?> FindDriverForUpdateAsync(Guid id, CancellationToken ct)
    { Call(nameof(FindDriverForUpdateAsync), id, ct); return Task.FromResult(Drivers.SingleOrDefault(d => d.Id == id)); }
    public Task<Vehicle?> FindVehicleForUpdateAsync(Guid id, CancellationToken ct)
    { Call(nameof(FindVehicleForUpdateAsync), id, ct); return Task.FromResult(Vehicles.SingleOrDefault(v => v.Id == id)); }
    public void AddDriver(Driver driver) { Drivers.Add(driver); AddedDrivers.Add(driver); }
    public void AddVehicle(Vehicle vehicle) { Vehicles.Add(vehicle); AddedVehicles.Add(vehicle); }
    public Task SaveChangesAsync(CancellationToken ct) { Call(nameof(SaveChangesAsync), null, ct); Saves++; return Task.CompletedTask; }
}
