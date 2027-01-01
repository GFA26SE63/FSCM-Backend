using FSCM.Application.Features.Territory;
using static FSCM.UnitTests.Territory.TerritoryAssignmentFixture;
namespace FSCM.UnitTests.Territory;

// Three lookup outcomes per method; there is no separate boundary contract for arbitrary GUIDs.
[Trait("ProductionMethod", "TerritoryService.GetRegionAsync(Guid regionId, CancellationToken cancellationToken)")]
public sealed class RegionSingleReadTests
{
    [Fact, Trait("CaseId", "REGION-GET-01"), Trait("Classification", "N")]
    public async Task Existing_region_maps_full_metadata_without_writes()
    { using var f = new TerritoryMasterFixture(); var result = await f.Service.GetRegionAsync(RegionId, f.Token); Assert.Equal(RegionId, result.Id); Assert.Equal("HCM", result.Code); Assert.Equal("Ho Chi Minh", result.Name); Assert.Equal("South", result.Description); Assert.True(result.IsActive); Assert.Equal(Now.AddDays(-3), result.CreatedAt); Assert.Equal(Now.AddDays(-1), result.UpdatedAt); Assert.Equal("FindRegionAsync", Assert.Single(f.Store.Calls).Method); Assert.Equal(0, f.Store.Saves); Assert.Equal(f.Token, Assert.Single(f.Store.Calls).Token); }
    [Fact, Trait("CaseId", "REGION-GET-02"), Trait("Classification", "A")]
    public async Task Unknown_region_is_reported_before_any_mutation()
    { using var f = new TerritoryMasterFixture(); f.Store.Regions.Clear(); await f.Error(() => f.Service.GetRegionAsync(RegionId, f.Token), "not_found", "Region was not found."); Assert.Equal("FindRegionAsync", Assert.Single(f.Store.Calls).Method); }
    [Fact, Trait("CaseId", "REGION-GET-03"), Trait("Classification", "A")]
    public async Task Region_provider_failure_is_propagated()
    { using var f = new TerritoryMasterFixture(); var error = new IOException("region unavailable"); f.Store.RegionReadFailure = error; Assert.Same(error, await Assert.ThrowsAsync<IOException>(() => f.Service.GetRegionAsync(RegionId, f.Token))); Assert.Equal("FindRegionAsync", Assert.Single(f.Store.Calls).Method); Assert.Equal(0, f.Store.Saves); Assert.Equal(f.Token, Assert.Single(f.Store.Calls).Token); }
}
[Trait("ProductionMethod", "TerritoryService.GetSalesGroupAsync(Guid salesGroupId, CancellationToken cancellationToken)")]
public sealed class SalesGroupSingleReadTests
{
    [Fact, Trait("CaseId", "GROUP-GET-01"), Trait("Classification", "N")]
    public async Task Existing_group_maps_region_labels_and_group_state_without_writes()
    { using var f = new TerritoryMasterFixture(); var result = await f.Service.GetSalesGroupAsync(SourceId, f.Token); Assert.Equal(SourceId, result.Id); Assert.Equal(RegionId, result.RegionId); Assert.Equal("HCM", result.RegionCode); Assert.Equal("Ho Chi Minh", result.RegionName); Assert.Equal("HCM-A", result.Code); Assert.Equal("Source", result.Name); Assert.True(result.IsActive); Assert.Equal(Now.AddDays(-3), result.CreatedAt); Assert.Equal(Now.AddDays(-1), result.UpdatedAt); Assert.Equal("FindSalesGroupViewAsync", Assert.Single(f.Store.Calls).Method); Assert.Equal(0, f.Store.Saves); Assert.Equal(f.Token, Assert.Single(f.Store.Calls).Token); }
    [Fact, Trait("CaseId", "GROUP-GET-02"), Trait("Classification", "A")]
    public async Task Unknown_group_is_reported_before_mutation()
    { using var f = new TerritoryMasterFixture(); f.Store.Groups.Clear(); await f.Error(() => f.Service.GetSalesGroupAsync(SourceId, f.Token), "not_found", "Sales group was not found."); Assert.Equal("FindSalesGroupViewAsync", Assert.Single(f.Store.Calls).Method); }
    [Fact, Trait("CaseId", "GROUP-GET-03"), Trait("Classification", "A")]
    public async Task Group_view_provider_failure_is_propagated()
    { using var f = new TerritoryMasterFixture(); var error = new IOException("group view unavailable"); f.Store.GroupReadFailure = error; Assert.Same(error, await Assert.ThrowsAsync<IOException>(() => f.Service.GetSalesGroupAsync(SourceId, f.Token))); Assert.Equal("FindSalesGroupViewAsync", Assert.Single(f.Store.Calls).Method); Assert.Equal(0, f.Store.Saves); Assert.Equal(f.Token, Assert.Single(f.Store.Calls).Token); }
}
