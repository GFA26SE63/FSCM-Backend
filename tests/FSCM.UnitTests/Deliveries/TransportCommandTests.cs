using FSCM.Application.Features.Deliveries;
using FSCM.Domain.Authorization;
using static FSCM.UnitTests.Deliveries.TransportFixture;
namespace FSCM.UnitTests.Deliveries;
[Trait("ProductionMethod", "DeliveryService.CreateDriverAsync(CreateDriverData data, string actorRole, CancellationToken cancellationToken)")]
public sealed class TransportCreateDriverTests
{
    [Fact, Trait("CaseId", "TRANSPORT-CREATEDRIVER-01"), Trait("Classification", "N")]
    public async Task Missing_code_uses_the_driver_sequence()
    {
        using var f = new TransportFixture(); f.CreatedDriver(await f.CreateDriver()); Assert.Contains(f.Store.Calls, c => c.Method == "NextDriverCodeAsync");
    }

    [Fact, Trait("CaseId", "TRANSPORT-CREATEDRIVER-02"), Trait("Classification", "N")]
    public async Task Explicit_code_is_trimmed_and_uppercased()
    {
        using var f = new TransportFixture(); f.CreatedDriver(await f.CreateDriver(new(WarehouseId, " dr-custom ", "New driver", "0902223333", "NEW-LIC")), "DR-CUSTOM"); Assert.DoesNotContain(f.Store.Calls, c => c.Method == "NextDriverCodeAsync");
    }

    [Fact, Trait("CaseId", "TRANSPORT-CREATEDRIVER-03"), Trait("Classification", "A")]
    public async Task Unknown_warehouse_does_not_create_a_driver()
    {
        using var f = new TransportFixture(); f.Store.Warehouses.Clear(); await f.Error(() => f.CreateDriver(), "validation_error", "A valid warehouse is required."); Assert.Empty(f.Store.AddedDrivers);
    }

    [Fact, Trait("CaseId", "TRANSPORT-CREATEDRIVER-04"), Trait("Classification", "A")]
    public async Task Blank_name_is_rejected_before_sequence_allocation()
    {
        using var f = new TransportFixture(); await f.Error(() => f.CreateDriver(new(WarehouseId, null, " ", "0902223333", "NEW-LIC")), "validation_error", "Driver name is required."); Assert.Empty(f.Store.AddedDrivers); Assert.DoesNotContain(f.Store.Calls, c => c.Method == "NextDriverCodeAsync");
    }

    [Fact, Trait("CaseId", "TRANSPORT-CREATEDRIVER-05"), Trait("Classification", "A")]
    public async Task Duplicate_code_is_checked_after_normalization()
    {
        using var f = new TransportFixture(); await f.Error(() => f.CreateDriver(new(WarehouseId, " drv-10 ", "New driver", "0902223333", "NEW-LIC")), "conflict", "Driver code 'DRV-10' already exists."); Assert.Empty(f.Store.AddedDrivers);
    }

    [Fact, Trait("CaseId", "TRANSPORT-CREATEDRIVER-06"), Trait("Classification", "B")]
    public async Task Twenty_character_driver_code_is_accepted()
    {
        using var f = new TransportFixture(); var code = new string('d', 20); f.CreatedDriver(await f.CreateDriver(new(WarehouseId, code, "New driver", "0902223333", "NEW-LIC")), code.ToUpperInvariant());
    }

    [Fact, Trait("CaseId", "TRANSPORT-CREATEDRIVER-07"), Trait("Classification", "B")]
    public async Task Twenty_one_character_driver_code_is_rejected()
    {
        using var f = new TransportFixture(); await f.Error(() => f.CreateDriver(new(WarehouseId, new string('d', 21), "New driver", "0902223333", "NEW-LIC")), "validation_error", "Driver code cannot exceed 20 characters."); Assert.Empty(f.Store.AddedDrivers);
    }

    [Fact, Trait("CaseId", "TRANSPORT-CREATEDRIVER-08"), Trait("Classification", "B")]
    public async Task One_hundred_fifty_character_driver_name_is_accepted()
    {
        using var f = new TransportFixture(); var name = new string('n', 150); f.CreatedDriver(await f.CreateDriver(new(WarehouseId, null, name, "0902223333", "NEW-LIC")), name: name);
    }

    [Fact, Trait("CaseId", "TRANSPORT-CREATEDRIVER-09"), Trait("Classification", "B")]
    public async Task One_hundred_fifty_one_character_driver_name_is_rejected()
    {
        using var f = new TransportFixture(); await f.Error(() => f.CreateDriver(new(WarehouseId, null, new string('n', 151), "0902223333", "NEW-LIC")), "validation_error", "Driver name cannot exceed 150 characters."); Assert.Empty(f.Store.AddedDrivers);
    }

    [Fact, Trait("CaseId", "TRANSPORT-CREATEDRIVER-10"), Trait("Classification", "B")]
    public async Task Empty_warehouse_id_is_rejected_without_querying_existence()
    {
        using var f = new TransportFixture(); await f.Error(() => f.CreateDriver(new(Guid.Empty, null, "New driver", "0902223333", "NEW-LIC")), "validation_error", "A valid warehouse is required."); Assert.Empty(f.Store.Calls); Assert.Empty(f.Store.AddedDrivers);
    }

}

[Trait("ProductionMethod", "DeliveryService.UpdateDriverAsync(Guid id, UpdateDriverData data, string actorRole, CancellationToken cancellationToken)")]
public sealed class TransportUpdateDriverTests
{
    [Fact, Trait("CaseId", "TRANSPORT-UPDATEDRIVER-01"), Trait("Classification", "N")]
    public async Task Driver_profile_is_trimmed_without_changing_code_or_warehouse()
    {
        using var f = new TransportFixture(); f.UpdatedDriver(await f.UpdateDriver());
    }

    [Fact, Trait("CaseId", "TRANSPORT-UPDATEDRIVER-02"), Trait("Classification", "A")]
    public async Task Unknown_driver_is_not_found()
    {
        using var f = new TransportFixture(); f.Store.Drivers.Clear(); await f.Error(() => f.UpdateDriver(), "not_found", "Driver was not found.");
    }

    [Fact, Trait("CaseId", "TRANSPORT-UPDATEDRIVER-03"), Trait("Classification", "A")]
    public async Task Blank_name_does_not_replace_existing_profile()
    {
        using var f = new TransportFixture(); await f.Error(() => f.UpdateDriver(new(" ", "0902223333", "NEW-LIC")), "validation_error", "Driver name is required."); Assert.Equal("Old driver", f.Store.Drivers.Single().FullName);
    }

    [Fact, Trait("CaseId", "TRANSPORT-UPDATEDRIVER-04"), Trait("Classification", "A")]
    public async Task Blank_phone_leaves_the_name_staged_without_save()
    {
        using var f = new TransportFixture(); await f.Error(() => f.UpdateDriver(new("Updated driver", " ", "NEW-LIC")), "validation_error", "Driver phone is required."); Assert.Equal("Updated driver", f.Store.Drivers.Single().FullName); Assert.Equal("0901234567", f.Store.Drivers.Single().Phone); Assert.Equal(Now.AddDays(-1), f.Store.Drivers.Single().UpdatedAt);
    }

    [Fact, Trait("CaseId", "TRANSPORT-UPDATEDRIVER-05"), Trait("Classification", "A")]
    public async Task Blank_license_leaves_name_and_phone_staged_without_save()
    {
        using var f = new TransportFixture(); await f.Error(() => f.UpdateDriver(new("Updated driver", "0902223333", " ")), "validation_error", "Driver license number is required."); var row = f.Store.Drivers.Single(); Assert.Equal("Updated driver", row.FullName); Assert.Equal("0902223333", row.Phone); Assert.Equal("OLD-LIC", row.LicenseNumber);
    }

    [Fact, Trait("CaseId", "TRANSPORT-UPDATEDRIVER-06"), Trait("Classification", "B")]
    public async Task One_hundred_fifty_character_name_is_preserved()
    {
        using var f = new TransportFixture(); var name = new string('n', 150); f.UpdatedDriver(await f.UpdateDriver(new(name, "0902223333", "NEW-LIC")), name: name);
    }

    [Fact, Trait("CaseId", "TRANSPORT-UPDATEDRIVER-07"), Trait("Classification", "B")]
    public async Task Name_one_character_above_limit_is_rejected()
    {
        using var f = new TransportFixture(); await f.Error(() => f.UpdateDriver(new(new string('n', 151), "0902223333", "NEW-LIC")), "validation_error", "Driver name cannot exceed 150 characters."); Assert.Equal("Old driver", f.Store.Drivers.Single().FullName);
    }

    [Fact, Trait("CaseId", "TRANSPORT-UPDATEDRIVER-08"), Trait("Classification", "B")]
    public async Task Thirty_character_phone_is_preserved_without_inventing_format_validation()
    {
        using var f = new TransportFixture(); var phone = new string('1', 30); f.UpdatedDriver(await f.UpdateDriver(new("Updated driver", phone, "NEW-LIC")), phone: phone);
    }

    [Fact, Trait("CaseId", "TRANSPORT-UPDATEDRIVER-09"), Trait("Classification", "B")]
    public async Task Thirty_one_character_phone_is_rejected()
    {
        using var f = new TransportFixture(); await f.Error(() => f.UpdateDriver(new("Updated driver", new string('1', 31), "NEW-LIC")), "validation_error", "Driver phone cannot exceed 30 characters."); Assert.Equal("0901234567", f.Store.Drivers.Single().Phone);
    }

    [Fact, Trait("CaseId", "TRANSPORT-UPDATEDRIVER-10"), Trait("Classification", "B")]
    public async Task Eighty_character_license_is_preserved()
    {
        using var f = new TransportFixture(); var license = new string('L', 80); f.UpdatedDriver(await f.UpdateDriver(new("Updated driver", "0902223333", license)), license: license);
    }

}

[Trait("ProductionMethod", "DeliveryService.CreateVehicleAsync(CreateVehicleData data, string actorRole, CancellationToken cancellationToken)")]
public sealed class TransportCreateVehicleTests
{
    [Fact, Trait("CaseId", "TRANSPORT-CREATEVEHICLE-01"), Trait("Classification", "N")]
    public async Task Vehicle_creation_normalizes_plate_and_trims_type()
    {
        using var f = new TransportFixture(); f.CreatedVehicle(await f.CreateVehicle());
    }

    [Fact, Trait("CaseId", "TRANSPORT-CREATEVEHICLE-02"), Trait("Classification", "A")]
    public async Task Unknown_warehouse_cannot_receive_a_vehicle()
    {
        using var f = new TransportFixture(); f.Store.Warehouses.Clear(); await f.Error(() => f.CreateVehicle(), "validation_error", "A valid warehouse is required."); Assert.Empty(f.Store.AddedVehicles);
    }

    [Fact, Trait("CaseId", "TRANSPORT-CREATEVEHICLE-03"), Trait("Classification", "A")]
    public async Task Duplicate_plate_is_detected_after_uppercase_normalization()
    {
        using var f = new TransportFixture(); await f.Error(() => f.CreateVehicle(new(WarehouseId, " 51c-12345 ", "New truck", 20)), "conflict", "Plate number '51C-12345' already exists."); Assert.Empty(f.Store.AddedVehicles);
    }

    [Fact, Trait("CaseId", "TRANSPORT-CREATEVEHICLE-04"), Trait("Classification", "A")]
    public async Task Blank_plate_is_rejected()
    {
        using var f = new TransportFixture(); await f.Error(() => f.CreateVehicle(new(WarehouseId, " ", "New truck", 20)), "validation_error", "Plate number is required."); Assert.Empty(f.Store.AddedVehicles);
    }

    [Fact, Trait("CaseId", "TRANSPORT-CREATEVEHICLE-05"), Trait("Classification", "A")]
    public async Task Blank_vehicle_type_is_rejected()
    {
        using var f = new TransportFixture(); await f.Error(() => f.CreateVehicle(new(WarehouseId, "51C-67890", " ", 20)), "validation_error", "Vehicle type is required."); Assert.Empty(f.Store.AddedVehicles);
    }

    [Fact, Trait("CaseId", "TRANSPORT-CREATEVEHICLE-06"), Trait("Classification", "B")]
    public async Task Zero_capacity_is_rejected()
    {
        using var f = new TransportFixture(); await f.Error(() => f.CreateVehicle(new(WarehouseId, "51C-67890", "New truck", 0)), "validation_error", "Vehicle capacity must be greater than zero."); Assert.Empty(f.Store.AddedVehicles);
    }

    [Fact, Trait("CaseId", "TRANSPORT-CREATEVEHICLE-07"), Trait("Classification", "B")]
    public async Task Negative_capacity_is_rejected()
    {
        using var f = new TransportFixture(); await f.Error(() => f.CreateVehicle(new(WarehouseId, "51C-67890", "New truck", -0.001m)), "validation_error", "Vehicle capacity must be greater than zero."); Assert.Empty(f.Store.AddedVehicles);
    }

    [Fact, Trait("CaseId", "TRANSPORT-CREATEVEHICLE-08"), Trait("Classification", "B")]
    public async Task Positive_fractional_capacity_is_preserved()
    {
        using var f = new TransportFixture(); f.CreatedVehicle(await f.CreateVehicle(new(WarehouseId, "51C-67890", "New truck", .001m)), capacity: .001m);
    }

    [Fact, Trait("CaseId", "TRANSPORT-CREATEVEHICLE-09"), Trait("Classification", "B")]
    public async Task Thirty_character_plate_is_accepted()
    {
        using var f = new TransportFixture(); var plate = new string('a', 30); f.CreatedVehicle(await f.CreateVehicle(new(WarehouseId, plate, "New truck", 20)), plate: plate.ToUpperInvariant());
    }

    [Fact, Trait("CaseId", "TRANSPORT-CREATEVEHICLE-10"), Trait("Classification", "B")]
    public async Task Thirty_one_character_plate_is_rejected()
    {
        using var f = new TransportFixture(); await f.Error(() => f.CreateVehicle(new(WarehouseId, new string('a', 31), "New truck", 20)), "validation_error", "Plate number cannot exceed 30 characters."); Assert.Empty(f.Store.AddedVehicles);
    }

}

[Trait("ProductionMethod", "DeliveryService.UpdateVehicleAsync(Guid id, UpdateVehicleData data, string actorRole, CancellationToken cancellationToken)")]
public sealed class TransportUpdateVehicleTests
{
    [Fact, Trait("CaseId", "TRANSPORT-UPDATEVEHICLE-01"), Trait("Classification", "N")]
    public async Task Vehicle_type_and_capacity_change_without_reassigning_plate_or_warehouse()
    {
        using var f = new TransportFixture(); f.UpdatedVehicle(await f.UpdateVehicle());
    }

    [Fact, Trait("CaseId", "TRANSPORT-UPDATEVEHICLE-02"), Trait("Classification", "A")]
    public async Task Unknown_vehicle_is_not_found()
    {
        using var f = new TransportFixture(); f.Store.Vehicles.Clear(); await f.Error(() => f.UpdateVehicle(), "not_found", "Vehicle was not found.");
    }

    [Fact, Trait("CaseId", "TRANSPORT-UPDATEVEHICLE-03"), Trait("Classification", "A")]
    public async Task Blank_type_preserves_the_existing_vehicle()
    {
        using var f = new TransportFixture(); await f.Error(() => f.UpdateVehicle(new(" ", 20)), "validation_error", "Vehicle type is required."); Assert.Equal("Old truck", f.Store.Vehicles.Single().VehicleType);
    }

    [Fact, Trait("CaseId", "TRANSPORT-UPDATEVEHICLE-04"), Trait("Classification", "A")]
    public async Task Lookup_failure_is_propagated_without_save()
    {
        using var f = new TransportFixture(); var error = new IOException("vehicle lookup unavailable"); f.Store.FailingMethod = "FindVehicleForUpdateAsync"; f.Store.Failure = error; Assert.Same(error, await Assert.ThrowsAsync<IOException>(() => f.UpdateVehicle())); Assert.Equal(0, f.Store.Saves); Assert.Equal("Old truck", f.Store.Vehicles.Single().VehicleType); f.Tokens();
    }

    [Fact, Trait("CaseId", "TRANSPORT-UPDATEVEHICLE-05"), Trait("Classification", "A")]
    public async Task Save_failure_is_propagated_with_staged_changes()
    {
        using var f = new TransportFixture(); var error = new IOException("vehicle save unavailable"); f.Store.FailingMethod = "SaveChangesAsync"; f.Store.Failure = error; Assert.Same(error, await Assert.ThrowsAsync<IOException>(() => f.UpdateVehicle())); var row = f.Store.Vehicles.Single(); Assert.Equal("Updated truck", row.VehicleType); Assert.Equal(20m, row.Capacity); Assert.Equal(Now, row.UpdatedAt); Assert.Equal(0, f.Store.Saves); f.Tokens();
    }

    [Fact, Trait("CaseId", "TRANSPORT-UPDATEVEHICLE-06"), Trait("Classification", "B")]
    public async Task Zero_capacity_leaves_type_staged_but_capacity_unchanged()
    {
        using var f = new TransportFixture(); await f.Error(() => f.UpdateVehicle(new("Updated truck", 0)), "validation_error", "Vehicle capacity must be greater than zero."); var row = f.Store.Vehicles.Single(); Assert.Equal("Updated truck", row.VehicleType); Assert.Equal(10m, row.Capacity); Assert.Equal(Now.AddDays(-1), row.UpdatedAt);
    }

    [Fact, Trait("CaseId", "TRANSPORT-UPDATEVEHICLE-07"), Trait("Classification", "B")]
    public async Task Negative_capacity_is_rejected()
    {
        using var f = new TransportFixture(); await f.Error(() => f.UpdateVehicle(new("Updated truck", -.001m)), "validation_error", "Vehicle capacity must be greater than zero."); Assert.Equal(10m, f.Store.Vehicles.Single().Capacity);
    }

    [Fact, Trait("CaseId", "TRANSPORT-UPDATEVEHICLE-08"), Trait("Classification", "B")]
    public async Task Positive_fractional_capacity_is_preserved()
    {
        using var f = new TransportFixture(); f.UpdatedVehicle(await f.UpdateVehicle(new("Updated truck", .001m)), capacity: .001m);
    }

    [Fact, Trait("CaseId", "TRANSPORT-UPDATEVEHICLE-09"), Trait("Classification", "B")]
    public async Task Fifty_character_type_is_accepted()
    {
        using var f = new TransportFixture(); var type = new string('t', 50); f.UpdatedVehicle(await f.UpdateVehicle(new(type, 20)), type: type);
    }

    [Fact, Trait("CaseId", "TRANSPORT-UPDATEVEHICLE-10"), Trait("Classification", "B")]
    public async Task Fifty_one_character_type_is_rejected()
    {
        using var f = new TransportFixture(); await f.Error(() => f.UpdateVehicle(new(new string('t', 51), 20)), "validation_error", "Vehicle type cannot exceed 50 characters."); Assert.Equal("Old truck", f.Store.Vehicles.Single().VehicleType);
    }

}
