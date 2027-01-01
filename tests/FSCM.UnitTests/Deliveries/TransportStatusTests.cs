using FSCM.Application.Features.Deliveries;
using FSCM.Domain.Authorization;
using static FSCM.UnitTests.Deliveries.TransportFixture;
namespace FSCM.UnitTests.Deliveries;
// Partial: two transitions, two idempotent states, lookup/save failures and not-found exhaust the independent branches.
[Trait("ProductionMethod", "DeliveryService.SetDriverActiveAsync(Guid id, bool isActive, string actorRole, CancellationToken cancellationToken)")]
public sealed class TransportDriverStatusTests
{
    private static Task<DriverResult> Set(TransportFixture f, bool active) => f.Service.SetDriverActiveAsync(DriverId, active, SystemRoles.Operator, f.Token);
    private static void State(TransportFixture f, DriverResult result, bool active, bool changed)
    {
        var row = Assert.Single(f.Store.Drivers); Assert.Equal(DriverId, result.Id); Assert.Equal(WarehouseId, result.WarehouseId); Assert.Equal(active, result.IsActive); Assert.Equal(active, row.IsActive);
        Assert.Equal(Now.AddDays(-2), row.CreatedAt); Assert.Equal(changed ? Now : Now.AddDays(-1), row.UpdatedAt); Assert.Equal(changed ? 1 : 0, f.Store.Saves);
        Assert.Equal("DRV-10", result.Code); Assert.Equal("Old driver", result.FullName); Assert.Equal("0901234567", result.Phone); Assert.Equal("OLD-LIC", result.LicenseNumber);
        Assert.Equal("DRV-10", row.Code); Assert.Equal("Old driver", row.FullName); Assert.Empty(f.Store.AddedDrivers);
        f.Tokens();
    }
    [Fact, Trait("CaseId", "TRANSPORT-DRIVER-STATUS-01"), Trait("Classification", "N")]
    public async Task Active_resource_can_be_deactivated()
    {
        using var f = new TransportFixture(); State(f, await Set(f, false), false, true);
    }

    [Fact, Trait("CaseId", "TRANSPORT-DRIVER-STATUS-02"), Trait("Classification", "N")]
    public async Task Inactive_resource_can_be_reactivated()
    {
        using var f = new TransportFixture(); f.Store.Drivers[0].IsActive = false; State(f, await Set(f, true), true, true);
    }

    [Fact, Trait("CaseId", "TRANSPORT-DRIVER-STATUS-03"), Trait("Classification", "A")]
    public async Task Unknown_resource_is_reported()
    {
        using var f = new TransportFixture(); f.Store.Drivers.Clear(); await f.Error(() => Set(f, false), "not_found", "Driver was not found.");
    }

    [Fact, Trait("CaseId", "TRANSPORT-DRIVER-STATUS-04"), Trait("Classification", "A")]
    public async Task Lookup_failure_does_not_mutate_status()
    {
        using var f = new TransportFixture(); var error = new IOException("lookup unavailable"); f.Store.FailingMethod = "FindDriverForUpdateAsync"; f.Store.Failure = error; Assert.Same(error, await Assert.ThrowsAsync<IOException>(() => Set(f, false))); Assert.True(f.Store.Drivers[0].IsActive); Assert.Equal(Now.AddDays(-1), f.Store.Drivers[0].UpdatedAt); Assert.Equal(0, f.Store.Saves); f.Tokens();
    }

    [Fact, Trait("CaseId", "TRANSPORT-DRIVER-STATUS-05"), Trait("Classification", "A")]
    public async Task Save_failure_leaves_staged_status_and_propagates()
    {
        using var f = new TransportFixture(); var error = new IOException("save unavailable"); f.Store.FailingMethod = "SaveChangesAsync"; f.Store.Failure = error; Assert.Same(error, await Assert.ThrowsAsync<IOException>(() => Set(f, false))); Assert.False(f.Store.Drivers[0].IsActive); Assert.Equal(Now, f.Store.Drivers[0].UpdatedAt); Assert.Equal(0, f.Store.Saves); f.Tokens();
    }

    [Fact, Trait("CaseId", "TRANSPORT-DRIVER-STATUS-06"), Trait("Classification", "B")]
    public async Task Already_active_resource_is_returned_without_save()
    {
        using var f = new TransportFixture(); State(f, await Set(f, true), true, false); Assert.DoesNotContain(f.Store.Calls, c => c.Method == "SaveChangesAsync");
    }

    [Fact, Trait("CaseId", "TRANSPORT-DRIVER-STATUS-07"), Trait("Classification", "B")]
    public async Task Already_inactive_resource_is_returned_without_save()
    {
        using var f = new TransportFixture(); f.Store.Drivers[0].IsActive = false; State(f, await Set(f, false), false, false); Assert.DoesNotContain(f.Store.Calls, c => c.Method == "SaveChangesAsync");
    }

}

// Partial: two transitions, two idempotent states, lookup/save failures and not-found exhaust the independent branches.
[Trait("ProductionMethod", "DeliveryService.SetVehicleActiveAsync(Guid id, bool isActive, string actorRole, CancellationToken cancellationToken)")]
public sealed class TransportVehicleStatusTests
{
    private static Task<VehicleResult> Set(TransportFixture f, bool active) => f.Service.SetVehicleActiveAsync(VehicleId, active, SystemRoles.Operator, f.Token);
    private static void State(TransportFixture f, VehicleResult result, bool active, bool changed)
    {
        var row = Assert.Single(f.Store.Vehicles); Assert.Equal(VehicleId, result.Id); Assert.Equal(WarehouseId, result.WarehouseId); Assert.Equal(active, result.IsActive); Assert.Equal(active, row.IsActive);
        Assert.Equal(Now.AddDays(-2), row.CreatedAt); Assert.Equal(changed ? Now : Now.AddDays(-1), row.UpdatedAt); Assert.Equal(changed ? 1 : 0, f.Store.Saves);
        Assert.Equal("51C-12345", result.PlateNumber); Assert.Equal("Old truck", result.VehicleType); Assert.Equal(10m, result.Capacity);
        Assert.Equal("51C-12345", row.PlateNumber); Assert.Equal("Old truck", row.VehicleType); Assert.Equal(10m, row.Capacity); Assert.Empty(f.Store.AddedVehicles);
        f.Tokens();
    }
    [Fact, Trait("CaseId", "TRANSPORT-VEHICLE-STATUS-01"), Trait("Classification", "N")]
    public async Task Active_resource_can_be_deactivated()
    {
        using var f = new TransportFixture(); State(f, await Set(f, false), false, true);
    }

    [Fact, Trait("CaseId", "TRANSPORT-VEHICLE-STATUS-02"), Trait("Classification", "N")]
    public async Task Inactive_resource_can_be_reactivated()
    {
        using var f = new TransportFixture(); f.Store.Vehicles[0].IsActive = false; State(f, await Set(f, true), true, true);
    }

    [Fact, Trait("CaseId", "TRANSPORT-VEHICLE-STATUS-03"), Trait("Classification", "A")]
    public async Task Unknown_resource_is_reported()
    {
        using var f = new TransportFixture(); f.Store.Vehicles.Clear(); await f.Error(() => Set(f, false), "not_found", "Vehicle was not found.");
    }

    [Fact, Trait("CaseId", "TRANSPORT-VEHICLE-STATUS-04"), Trait("Classification", "A")]
    public async Task Lookup_failure_does_not_mutate_status()
    {
        using var f = new TransportFixture(); var error = new IOException("lookup unavailable"); f.Store.FailingMethod = "FindVehicleForUpdateAsync"; f.Store.Failure = error; Assert.Same(error, await Assert.ThrowsAsync<IOException>(() => Set(f, false))); Assert.True(f.Store.Vehicles[0].IsActive); Assert.Equal(Now.AddDays(-1), f.Store.Vehicles[0].UpdatedAt); Assert.Equal(0, f.Store.Saves); f.Tokens();
    }

    [Fact, Trait("CaseId", "TRANSPORT-VEHICLE-STATUS-05"), Trait("Classification", "A")]
    public async Task Save_failure_leaves_staged_status_and_propagates()
    {
        using var f = new TransportFixture(); var error = new IOException("save unavailable"); f.Store.FailingMethod = "SaveChangesAsync"; f.Store.Failure = error; Assert.Same(error, await Assert.ThrowsAsync<IOException>(() => Set(f, false))); Assert.False(f.Store.Vehicles[0].IsActive); Assert.Equal(Now, f.Store.Vehicles[0].UpdatedAt); Assert.Equal(0, f.Store.Saves); f.Tokens();
    }

    [Fact, Trait("CaseId", "TRANSPORT-VEHICLE-STATUS-06"), Trait("Classification", "B")]
    public async Task Already_active_resource_is_returned_without_save()
    {
        using var f = new TransportFixture(); State(f, await Set(f, true), true, false); Assert.DoesNotContain(f.Store.Calls, c => c.Method == "SaveChangesAsync");
    }

    [Fact, Trait("CaseId", "TRANSPORT-VEHICLE-STATUS-07"), Trait("Classification", "B")]
    public async Task Already_inactive_resource_is_returned_without_save()
    {
        using var f = new TransportFixture(); f.Store.Vehicles[0].IsActive = false; State(f, await Set(f, false), false, false); Assert.DoesNotContain(f.Store.Calls, c => c.Method == "SaveChangesAsync");
    }

}
