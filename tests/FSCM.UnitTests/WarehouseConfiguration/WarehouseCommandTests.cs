using FSCM.Application.Features.WarehouseConfiguration;
using static FSCM.UnitTests.WarehouseConfiguration.WarehouseFixture;
namespace FSCM.UnitTests.WarehouseConfiguration;
[Trait("ProductionMethod", "WarehouseConfigurationService.CreateWarehouseAsync(SaveWarehouseData data, CancellationToken cancellationToken)")]
public sealed class CreateWarehouseTests
{
    [Fact, Trait("CaseId", "WAREHOUSE-CREATEWAREHOUSE-01"), Trait("Classification", "N")]
    public async Task Creation_normalizes_fields_and_creates_a_manual_location()
    {
        using var f = new WarehouseFixture(); f.Created(await f.Create());
    }

    [Fact, Trait("CaseId", "WAREHOUSE-CREATEWAREHOUSE-02"), Trait("Classification", "A")]
    public async Task Malformed_warehouse_code_is_rejected_before_dependencies()
    {
        using var f = new WarehouseFixture(); await f.Error(() => f.Create(f.Data with { Code = "INVALID" }), "validation_error", "Warehouse code must start with WH- and contain uppercase letters, digits, or hyphens."); Assert.Empty(f.Store.Calls);
    }

    [Fact, Trait("CaseId", "WAREHOUSE-CREATEWAREHOUSE-03"), Trait("Classification", "A")]
    public async Task Duplicate_code_is_detected_after_uppercase_normalization()
    {
        using var f = new WarehouseFixture(); await f.Error(() => f.Create(f.Data with { Code = " wh-old " }), "conflict", "Warehouse code 'WH-OLD' already exists.");
    }

    [Fact, Trait("CaseId", "WAREHOUSE-CREATEWAREHOUSE-04"), Trait("Classification", "A")]
    public async Task Unknown_region_does_not_create_a_warehouse()
    {
        using var f = new WarehouseFixture(); f.Store.Region = null; await f.Error(() => f.Create(), "not_found", "Region was not found.");
    }

    [Fact, Trait("CaseId", "WAREHOUSE-CREATEWAREHOUSE-05"), Trait("Classification", "A")]
    public async Task Inactive_region_does_not_create_a_warehouse()
    {
        using var f = new WarehouseFixture(); f.Store.Region!.IsActive = false; await f.Error(() => f.Create(), "conflict", "A warehouse must belong to an active region.");
    }

    [Fact, Trait("CaseId", "WAREHOUSE-CREATEWAREHOUSE-06"), Trait("Classification", "B")]
    public async Task One_character_name_is_rejected()
    {
        using var f = new WarehouseFixture(); await f.Error(() => f.Create(f.Data with { Name = "A" }), "validation_error", "Warehouse name must contain 2 to 150 characters.");
    }

    [Fact, Trait("CaseId", "WAREHOUSE-CREATEWAREHOUSE-07"), Trait("Classification", "B")]
    public async Task Two_character_name_is_accepted()
    {
        using var f = new WarehouseFixture(); f.Created(await f.Create(f.Data with { Name = "AB" }), name: "AB");
    }

    [Fact, Trait("CaseId", "WAREHOUSE-CREATEWAREHOUSE-08"), Trait("Classification", "B")]
    public async Task One_hundred_fifty_character_name_is_preserved()
    {
        using var f = new WarehouseFixture(); var name = new string('n', 150); f.Created(await f.Create(f.Data with { Name = name }), name: name);
    }

    [Fact, Trait("CaseId", "WAREHOUSE-CREATEWAREHOUSE-09"), Trait("Classification", "B")]
    public async Task Latitude_minus_ninety_is_accepted()
    {
        using var f = new WarehouseFixture(); f.Created(await f.Create(f.Data with { Latitude = -90 }), latitude: -90);
    }

    [Fact, Trait("CaseId", "WAREHOUSE-CREATEWAREHOUSE-10"), Trait("Classification", "B")]
    public async Task Zero_stock_threshold_is_accepted()
    {
        using var f = new WarehouseFixture(); f.Created(await f.Create(f.Data with { MinimumStockThresholdCartons = 0 }), threshold: 0);
    }

}

[Trait("ProductionMethod", "WarehouseConfigurationService.UpdateWarehouseAsync(Guid warehouseId, SaveWarehouseData data, CancellationToken cancellationToken)")]
public sealed class UpdateWarehouseTests
{
    [Fact, Trait("CaseId", "WAREHOUSE-UPDATEWAREHOUSE-01"), Trait("Classification", "N")]
    public async Task Existing_location_is_replaced_by_manual_coordinates_and_versioned()
    {
        using var f = new WarehouseFixture(); f.Updated(await f.Update(f.Data with { Code = "ignored invalid code" }));
    }

    [Fact, Trait("CaseId", "WAREHOUSE-UPDATEWAREHOUSE-02"), Trait("Classification", "N")]
    public async Task Missing_location_is_created_without_changing_warehouse_code()
    {
        using var f = new WarehouseFixture(); f.Store.Locations.Clear(); f.Updated(await f.Update(), createdLocation: true);
    }

    [Fact, Trait("CaseId", "WAREHOUSE-UPDATEWAREHOUSE-03"), Trait("Classification", "A")]
    public async Task Unknown_warehouse_is_reported_before_region_lookup()
    {
        using var f = new WarehouseFixture(); f.Store.Warehouses.Clear(); await f.Error(() => f.Update(), "not_found", "Warehouse was not found."); Assert.DoesNotContain(f.Store.Calls, c => c.Method == "FindRegionAsync");
    }

    [Fact, Trait("CaseId", "WAREHOUSE-UPDATEWAREHOUSE-04"), Trait("Classification", "A")]
    public async Task Unknown_region_preserves_warehouse_and_location()
    {
        using var f = new WarehouseFixture(); f.Store.Region = null; await f.Error(() => f.Update(), "not_found", "Region was not found."); Assert.Equal("Old warehouse", f.Row.Name); Assert.Equal(3, f.Location.Version);
    }

    [Fact, Trait("CaseId", "WAREHOUSE-UPDATEWAREHOUSE-05"), Trait("Classification", "A")]
    public async Task Inactive_region_preserves_warehouse_and_location()
    {
        using var f = new WarehouseFixture(); f.Store.Region!.IsActive = false; await f.Error(() => f.Update(), "conflict", "A warehouse must belong to an active region."); Assert.Equal("Old warehouse", f.Row.Name); Assert.Equal("Google", f.Location.Provider);
    }

    [Fact, Trait("CaseId", "WAREHOUSE-UPDATEWAREHOUSE-06"), Trait("Classification", "B")]
    public async Task Name_one_character_above_limit_is_rejected_before_lookup()
    {
        using var f = new WarehouseFixture(); await f.Error(() => f.Update(f.Data with { Name = new string('n', 151) }), "validation_error", "Warehouse name must contain 2 to 150 characters."); Assert.Empty(f.Store.Calls);
    }

    [Fact, Trait("CaseId", "WAREHOUSE-UPDATEWAREHOUSE-07"), Trait("Classification", "B")]
    public async Task One_hundred_fifty_character_name_is_preserved()
    {
        using var f = new WarehouseFixture(); var name = new string('n', 150); f.Updated(await f.Update(f.Data with { Name = name }), name: name);
    }

    [Fact, Trait("CaseId", "WAREHOUSE-UPDATEWAREHOUSE-08"), Trait("Classification", "B")]
    public async Task Five_character_address_is_accepted()
    {
        using var f = new WarehouseFixture(); f.Updated(await f.Update(f.Data with { Address = "12345" }), address: "12345");
    }

    [Fact, Trait("CaseId", "WAREHOUSE-UPDATEWAREHOUSE-09"), Trait("Classification", "B")]
    public async Task Longitude_one_hundred_eighty_is_accepted()
    {
        using var f = new WarehouseFixture(); f.Updated(await f.Update(f.Data with { Longitude = 180 }), longitude: 180);
    }

    [Fact, Trait("CaseId", "WAREHOUSE-UPDATEWAREHOUSE-10"), Trait("Classification", "B")]
    public async Task Negative_stock_threshold_is_rejected_before_mutation()
    {
        using var f = new WarehouseFixture(); await f.Error(() => f.Update(f.Data with { MinimumStockThresholdCartons = -1 }), "validation_error", "Minimum stock threshold must be zero or a positive carton quantity."); Assert.Equal(10, f.Row.MinimumStockThresholdCartons); Assert.Empty(f.Store.Calls);
    }

}
