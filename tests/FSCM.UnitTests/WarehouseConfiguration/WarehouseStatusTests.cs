using FSCM.Application.Features.WarehouseConfiguration;
using static FSCM.UnitTests.WarehouseConfiguration.WarehouseFixture;

namespace FSCM.UnitTests.WarehouseConfiguration;

[Trait("ProductionMethod", "WarehouseConfigurationService.SetWarehouseStatusAsync(Guid warehouseId, bool isActive, CancellationToken cancellationToken)")]
public sealed class WarehouseStatusTests
{
    private static Task Set(WarehouseFixture f, bool active) => f.Service.SetWarehouseStatusAsync(Id, active, f.Token);
    private static void Saved(WarehouseFixture f, bool active)
    {
        Assert.Equal(active, f.Row.IsActive); Assert.Equal("WH-OLD", f.Row.Code); Assert.Equal("Old warehouse", f.Row.Name); Assert.Equal(RegionId, f.Row.RegionId); Assert.Equal("Old address", f.Row.Address); Assert.Equal(10, f.Row.MinimumStockThresholdCartons); Assert.Equal(Now.AddDays(-3), f.Row.CreatedAt); Assert.Equal(Now, f.Row.UpdatedAt);
        Assert.Equal(3, f.Location.Version); Assert.Equal(11m, f.Location.Latitude); Assert.Equal(107m, f.Location.Longitude); Assert.Equal(1, f.Store.Saves); Assert.Empty(f.Store.AddedWarehouses); Assert.Empty(f.Store.AddedLocations); f.Tokens();
    }

    [Fact, Trait("CaseId", "WAREHOUSE-STATUS-01"), Trait("Classification", "N")]
    public async Task Inactive_warehouse_can_be_activated_in_an_active_region()
    { using var f = new WarehouseFixture(); f.Row.IsActive = false; await Set(f, true); Saved(f, true); Assert.Contains(f.Store.Calls, c => c.Method == "FindRegionAsync" && Equals(c.Argument, RegionId)); }

    [Fact, Trait("CaseId", "WAREHOUSE-STATUS-02"), Trait("Classification", "N")]
    public async Task Active_warehouse_can_be_deactivated_without_region_validation()
    { using var f = new WarehouseFixture(); await Set(f, false); Saved(f, false); Assert.DoesNotContain(f.Store.Calls, c => c.Method == "FindRegionAsync"); }

    [Fact, Trait("CaseId", "WAREHOUSE-STATUS-03"), Trait("Classification", "N")]
    public async Task Inactive_region_does_not_block_deactivation()
    { using var f = new WarehouseFixture(); f.Store.Region!.IsActive = false; await Set(f, false); Saved(f, false); Assert.DoesNotContain(f.Store.Calls, c => c.Method == "FindRegionAsync"); }

    [Fact, Trait("CaseId", "WAREHOUSE-STATUS-04"), Trait("Classification", "A")]
    public async Task Unknown_warehouse_is_not_found()
    { using var f = new WarehouseFixture(); f.Store.Warehouses.Clear(); await f.Error(() => Set(f, false), "not_found", "Warehouse was not found."); }

    [Fact, Trait("CaseId", "WAREHOUSE-STATUS-05"), Trait("Classification", "A")]
    public async Task Missing_region_blocks_activation_without_changing_status()
    { using var f = new WarehouseFixture(); f.Row.IsActive = false; f.Store.Region = null; await f.Error(() => Set(f, true), "not_found", "Region was not found."); Assert.False(f.Row.IsActive); Assert.Equal(Now.AddDays(-1), f.Row.UpdatedAt); }

    [Fact, Trait("CaseId", "WAREHOUSE-STATUS-06"), Trait("Classification", "A")]
    public async Task Inactive_region_blocks_activation()
    { using var f = new WarehouseFixture(); f.Row.IsActive = false; f.Store.Region!.IsActive = false; await f.Error(() => Set(f, true), "conflict", "A warehouse must belong to an active region."); Assert.False(f.Row.IsActive); }

    [Fact, Trait("CaseId", "WAREHOUSE-STATUS-07"), Trait("Classification", "A")]
    public async Task Lookup_failure_is_propagated_before_mutation()
    { using var f = new WarehouseFixture(); var error = new IOException("warehouse lookup unavailable"); f.Store.FailingMethod = "FindWarehouseAsync"; f.Store.Failure = error; Assert.Same(error, await Assert.ThrowsAsync<IOException>(() => Set(f, false))); Assert.True(f.Row.IsActive); Assert.Equal(Now.AddDays(-1), f.Row.UpdatedAt); f.NoWrites(); }

    [Fact, Trait("CaseId", "WAREHOUSE-STATUS-08"), Trait("Classification", "A")]
    public async Task Save_failure_is_propagated_after_status_is_staged()
    { using var f = new WarehouseFixture(); var error = new IOException("warehouse save unavailable"); f.Store.FailingMethod = "SaveChangesAsync"; f.Store.Failure = error; Assert.Same(error, await Assert.ThrowsAsync<IOException>(() => Set(f, false))); Assert.False(f.Row.IsActive); Assert.Equal(Now, f.Row.UpdatedAt); f.NoWrites(); }

    [Fact, Trait("CaseId", "WAREHOUSE-STATUS-09"), Trait("Classification", "B")]
    public async Task Already_active_warehouse_is_still_timestamped_and_saved()
    { using var f = new WarehouseFixture(); await Set(f, true); Saved(f, true); Assert.Contains(f.Store.Calls, c => c.Method == "FindRegionAsync"); }

    [Fact, Trait("CaseId", "WAREHOUSE-STATUS-10"), Trait("Classification", "B")]
    public async Task Already_inactive_warehouse_is_still_timestamped_and_saved()
    { using var f = new WarehouseFixture(); f.Row.IsActive = false; await Set(f, false); Saved(f, false); Assert.DoesNotContain(f.Store.Calls, c => c.Method == "FindRegionAsync"); }
}
