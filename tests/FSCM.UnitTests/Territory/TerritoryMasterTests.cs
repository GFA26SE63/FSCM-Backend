using FSCM.Application.Features.Territory;
using static FSCM.UnitTests.Territory.TerritoryAssignmentFixture;

namespace FSCM.UnitTests.Territory;

[Trait("ProductionMethod", "TerritoryService.CreateRegionAsync(string code, string name, string? description, CancellationToken cancellationToken)")]
public sealed class TerritoryRegionCreateTests
{
    [Fact, Trait("CaseId", "TERRITORY-REGIONCREATE-01"), Trait("Classification", "N")]
    public async Task Business_code_and_details_are_normalized_before_persisting_an_active_region()
    {
        using var f = new TerritoryMasterFixture(); f.Created(await f.Create()); Assert.Equal("DN", f.Store.Calls.Single(c => c.Method == "FindRegionByCodeAsync").Argument);
    }

    [Fact, Trait("CaseId", "TERRITORY-REGIONCREATE-02"), Trait("Classification", "N")]
    public async Task Blank_optional_description_is_stored_as_null()
    {
        using var f = new TerritoryMasterFixture(); f.Created(await f.Create(description: "  "), description: null);
    }

    [Fact, Trait("CaseId", "TERRITORY-REGIONCREATE-03"), Trait("Classification", "A")]
    public async Task Existing_region_code_is_rejected_after_case_normalization()
    {
        using var f = new TerritoryMasterFixture(); await f.Error(() => f.Create(code: " hcm "), "conflict", "Region code 'HCM' already exists."); f.Unchanged();
    }

    [Fact, Trait("CaseId", "TERRITORY-REGIONCREATE-04"), Trait("Classification", "A")]
    public async Task Code_punctuation_is_rejected_before_store_lookup()
    {
        using var f = new TerritoryMasterFixture(); await f.Error(() => f.Create(code: "D-N"), "validation_error", "Region code must contain 2 to 4 uppercase letters or digits."); Assert.Empty(f.Store.Calls);
    }

    [Fact, Trait("CaseId", "TERRITORY-REGIONCREATE-05"), Trait("Classification", "B")]
    public async Task Two_character_alphanumeric_code_is_accepted()
    {
        using var f = new TerritoryMasterFixture(); f.Created(await f.Create(code: "q1"), code: "Q1");
    }

    [Fact, Trait("CaseId", "TERRITORY-REGIONCREATE-06"), Trait("Classification", "B")]
    public async Task Four_character_alphanumeric_code_is_accepted()
    {
        using var f = new TerritoryMasterFixture(); f.Created(await f.Create(code: "q123"), code: "Q123");
    }

    [Fact, Trait("CaseId", "TERRITORY-REGIONCREATE-07"), Trait("Classification", "B")]
    public async Task Five_character_code_is_rejected()
    {
        using var f = new TerritoryMasterFixture(); await f.Error(() => f.Create(code: "Q1234"), "validation_error", "Region code must contain 2 to 4 uppercase letters or digits."); Assert.Empty(f.Store.Calls);
    }

    [Fact, Trait("CaseId", "TERRITORY-REGIONCREATE-08"), Trait("Classification", "B")]
    public async Task One_character_trimmed_name_is_rejected()
    {
        using var f = new TerritoryMasterFixture(); await f.Error(() => f.Create(name: " A "), "validation_error", "Region name must contain 2 to 150 characters."); Assert.Empty(f.Store.Calls);
    }

    [Fact, Trait("CaseId", "TERRITORY-REGIONCREATE-09"), Trait("Classification", "B")]
    public async Task One_hundred_and_fifty_character_name_is_accepted()
    {
        using var f = new TerritoryMasterFixture(); var name = new string('n', 150); f.Created(await f.Create(name: " " + name + " "), name: name);
    }

    [Fact, Trait("CaseId", "TERRITORY-REGIONCREATE-10"), Trait("Classification", "B")]
    public async Task Normalized_description_above_one_thousand_characters_is_rejected()
    {
        using var f = new TerritoryMasterFixture(); await f.Error(() => f.Create(description: new string('d', 1001)), "validation_error", "Region description cannot exceed 1000 characters."); Assert.Empty(f.Store.Calls);
    }

}

[Trait("ProductionMethod", "TerritoryService.UpdateRegionAsync(Guid regionId, string name, string? description, CancellationToken cancellationToken)")]
public sealed class TerritoryRegionUpdateTests
{
    [Fact, Trait("CaseId", "TERRITORY-REGIONUPDATE-01"), Trait("Classification", "N")]
    public async Task Updated_details_preserve_region_code_identity_active_state_and_creation_date()
    {
        using var f = new TerritoryMasterFixture(); f.Updated(await f.Update()); Assert.Equal(RegionId, f.Store.Calls.Single(c => c.Method == "FindRegionAsync").Argument);
    }

    [Fact, Trait("CaseId", "TERRITORY-REGIONUPDATE-02"), Trait("Classification", "N")]
    public async Task Blank_description_clears_the_existing_optional_value()
    {
        using var f = new TerritoryMasterFixture(); f.Updated(await f.Update(description: "  "), description: null);
    }

    [Fact, Trait("CaseId", "TERRITORY-REGIONUPDATE-03"), Trait("Classification", "N")]
    public async Task Inactive_region_details_can_be_edited_without_reactivating_it()
    {
        using var f = new TerritoryMasterFixture(); f.Region.IsActive = false; foreach (var group in f.Store.Groups) group.IsActive = false;
        f.Updated(await f.Update(), active: false); Assert.All(f.Store.Groups, g => Assert.False(g.IsActive));
    }

    [Fact, Trait("CaseId", "TERRITORY-REGIONUPDATE-04"), Trait("Classification", "A")]
    public async Task Unknown_region_is_rejected_before_validating_details()
    {
        using var f = new TerritoryMasterFixture(); await f.Error(() => f.Service.UpdateRegionAsync(Guid.Parse("da000000-0000-0000-0000-000000000002"), "Revised", null, f.Token), "not_found", "Region was not found."); f.Unchanged();
    }

    [Fact, Trait("CaseId", "TERRITORY-REGIONUPDATE-05"), Trait("Classification", "A")]
    public async Task Region_read_failure_propagates_without_mutation()
    {
        using var f = new TerritoryMasterFixture(); var error = new IOException("read failed"); f.Store.RegionReadFailure = error;
        Assert.Same(error, await Assert.ThrowsAsync<IOException>(() => f.Update())); f.Unchanged(); f.NoWrites();
    }

    [Fact, Trait("CaseId", "TERRITORY-REGIONUPDATE-06"), Trait("Classification", "A")]
    public async Task Save_failure_propagates_after_the_in_memory_details_are_assigned()
    {
        using var f = new TerritoryMasterFixture(); var error = new IOException("save failed"); f.Store.SaveFailure = error;
        Assert.Same(error, await Assert.ThrowsAsync<IOException>(() => f.Update())); Assert.Equal("Revised", f.Region.Name); Assert.Equal("Updated", f.Region.Description);
        Assert.Equal("HCM", f.Region.Code); Assert.Equal(Now, f.Region.UpdatedAt); Assert.Equal(1, f.Store.Saves); f.Tokens();
    }

    [Fact, Trait("CaseId", "TERRITORY-REGIONUPDATE-07"), Trait("Classification", "B")]
    public async Task Two_character_trimmed_name_is_accepted()
    {
        using var f = new TerritoryMasterFixture(); f.Updated(await f.Update(name: " AB "), name: "AB");
    }

    [Fact, Trait("CaseId", "TERRITORY-REGIONUPDATE-08"), Trait("Classification", "B")]
    public async Task Maximum_name_length_is_accepted()
    {
        using var f = new TerritoryMasterFixture(); var name = new string('n', 150); f.Updated(await f.Update(name: name), name: name);
    }

    [Fact, Trait("CaseId", "TERRITORY-REGIONUPDATE-09"), Trait("Classification", "B")]
    public async Task Name_above_maximum_length_does_not_change_existing_region()
    {
        using var f = new TerritoryMasterFixture(); await f.Error(() => f.Update(name: new string('n', 151)), "validation_error", "Region name must contain 2 to 150 characters."); f.Unchanged();
    }

    [Fact, Trait("CaseId", "TERRITORY-REGIONUPDATE-10"), Trait("Classification", "B")]
    public async Task Description_limit_is_checked_after_trimming_outer_whitespace()
    {
        using var f = new TerritoryMasterFixture(); var description = new string('d', 1000); f.Updated(await f.Update(description: " " + description + " "), description: description);
    }

}

[Trait("ProductionMethod", "TerritoryService.CreateSalesGroupAsync(Guid regionId, string code, string name, CancellationToken cancellationToken)")]
public sealed class TerritoryGroupCreateTests
{
    [Fact, Trait("CaseId", "TERRITORY-GROUPCREATE-01"), Trait("Classification", "N")]
    public async Task Group_code_is_normalized_and_projected_with_parent_region_details()
    {
        using var f = new TerritoryMasterFixture(); f.GroupCreated(await f.CreateGroup()); Assert.Equal("HCM-C", f.Store.Calls.Single(c => c.Method == "FindSalesGroupByCodeAsync").Argument);
    }

    [Fact, Trait("CaseId", "TERRITORY-GROUPCREATE-02"), Trait("Classification", "N")]
    public async Task Unicode_group_name_is_trimmed_without_reinterpretation()
    {
        using var f = new TerritoryMasterFixture(); f.GroupCreated(await f.CreateGroup(name: "  Nhóm bán hàng  "), name: "Nhóm bán hàng");
    }

    [Fact, Trait("CaseId", "TERRITORY-GROUPCREATE-03"), Trait("Classification", "A")]
    public async Task Unknown_region_prevents_code_lookup_and_creation()
    {
        using var f = new TerritoryMasterFixture(); await f.Error(() => f.CreateGroup(region: Guid.Parse("da000000-0000-0000-0000-000000000002")), "not_found", "Region was not found."); Assert.Equal("FindRegionAsync", Assert.Single(f.Store.Calls).Method);
    }

    [Fact, Trait("CaseId", "TERRITORY-GROUPCREATE-04"), Trait("Classification", "A")]
    public async Task Inactive_region_cannot_receive_a_new_sales_group()
    {
        using var f = new TerritoryMasterFixture(); f.Region.IsActive = false; foreach (var group in f.Store.Groups) group.IsActive = false;
        await f.Error(() => f.CreateGroup(), "conflict", "Cannot create a sales group in an inactive region.");
    }

    [Fact, Trait("CaseId", "TERRITORY-GROUPCREATE-05"), Trait("Classification", "A")]
    public async Task Existing_group_code_is_rejected_after_normalization()
    {
        using var f = new TerritoryMasterFixture(); await f.Error(() => f.CreateGroup(code: " hcm-a "), "conflict", "Sales group code 'HCM-A' already exists."); Assert.Equal(2, f.Store.Groups.Count);
    }

    [Fact, Trait("CaseId", "TERRITORY-GROUPCREATE-06"), Trait("Classification", "A")]
    public async Task Code_with_a_different_region_prefix_is_rejected()
    {
        using var f = new TerritoryMasterFixture(); await f.Error(() => f.CreateGroup(code: "DN-C"), "validation_error", "Sales group code must use the format HCM-A."); Assert.DoesNotContain(f.Store.Calls, c => c.Method == "FindSalesGroupByCodeAsync");
    }

    [Fact, Trait("CaseId", "TERRITORY-GROUPCREATE-07"), Trait("Classification", "B")]
    public async Task Alphabet_first_suffix_is_valid_when_not_already_used()
    {
        using var f = new TerritoryMasterFixture(); f.Store.Groups.Single(g => g.Id == SourceId).Code = "HCM-D"; f.GroupCreated(await f.CreateGroup(code: "HCM-A"), code: "HCM-A");
    }

    [Fact, Trait("CaseId", "TERRITORY-GROUPCREATE-08"), Trait("Classification", "B")]
    public async Task Alphabet_last_suffix_is_valid()
    {
        using var f = new TerritoryMasterFixture(); f.GroupCreated(await f.CreateGroup(code: "hcm-z"), code: "HCM-Z");
    }

    [Fact, Trait("CaseId", "TERRITORY-GROUPCREATE-09"), Trait("Classification", "B")]
    public async Task Maximum_group_name_length_is_accepted()
    {
        using var f = new TerritoryMasterFixture(); var name = new string('n', 150); f.GroupCreated(await f.CreateGroup(name: name), name: name);
    }

    [Fact, Trait("CaseId", "TERRITORY-GROUPCREATE-10"), Trait("Classification", "B")]
    public async Task Group_name_above_maximum_is_rejected_before_duplicate_lookup()
    {
        using var f = new TerritoryMasterFixture(); await f.Error(() => f.CreateGroup(name: new string('n', 151)), "validation_error", "Sales group name must contain 2 to 150 characters."); Assert.DoesNotContain(f.Store.Calls, c => c.Method == "FindSalesGroupByCodeAsync");
    }

}

[Trait("ProductionMethod", "TerritoryService.UpdateSalesGroupAsync(Guid salesGroupId, string name, CancellationToken cancellationToken)")]
public sealed class TerritoryGroupUpdateTests
{
    [Fact, Trait("CaseId", "TERRITORY-GROUPUPDATE-01"), Trait("Classification", "N")]
    public async Task Changing_name_preserves_group_code_region_status_and_creation_time()
    {
        using var f = new TerritoryMasterFixture(); f.GroupUpdated(await f.UpdateGroup());
        Assert.Equal(new[] { "FindSalesGroupAsync", "SaveChangesAsync", "FindSalesGroupViewAsync" }, f.Store.Calls.Select(c => c.Method));
    }

    [Fact, Trait("CaseId", "TERRITORY-GROUPUPDATE-02"), Trait("Classification", "N")]
    public async Task Inactive_group_can_be_renamed_without_being_activated()
    {
        using var f = new TerritoryMasterFixture(); f.Source.IsActive = false; f.GroupUpdated(await f.UpdateGroup(), active: false);
    }

    [Fact, Trait("CaseId", "TERRITORY-GROUPUPDATE-03"), Trait("Classification", "A")]
    public async Task Missing_group_is_rejected_before_name_validation()
    {
        using var f = new TerritoryMasterFixture(); await f.Error(() => f.Service.UpdateSalesGroupAsync(Guid.Parse("db000000-0000-0000-0000-000000000002"), "New name", f.Token), "not_found", "Sales group was not found.");
    }

    [Fact, Trait("CaseId", "TERRITORY-GROUPUPDATE-04"), Trait("Classification", "A")]
    public async Task Group_read_failure_prevents_name_assignment()
    {
        using var f = new TerritoryMasterFixture(); var error = new IOException("read failed"); f.Store.GroupReadFailure = error;
        Assert.Same(error, await Assert.ThrowsAsync<IOException>(() => f.UpdateGroup())); Assert.Equal("Source", f.Source.Name); Assert.Equal(Now.AddDays(-1), f.Source.UpdatedAt); f.NoWrites();
    }

    [Fact, Trait("CaseId", "TERRITORY-GROUPUPDATE-05"), Trait("Classification", "A")]
    public async Task Save_failure_propagates_after_name_and_timestamp_assignment()
    {
        using var f = new TerritoryMasterFixture(); var error = new IOException("save failed"); f.Store.SaveFailure = error;
        Assert.Same(error, await Assert.ThrowsAsync<IOException>(() => f.UpdateGroup())); Assert.Equal("Revised", f.Source.Name); Assert.Equal(Now, f.Source.UpdatedAt); Assert.Equal(1, f.Store.Saves); f.Tokens();
    }

    [Fact, Trait("CaseId", "TERRITORY-GROUPUPDATE-06"), Trait("Classification", "B")]
    public async Task Two_character_name_is_accepted_after_trimming()
    {
        using var f = new TerritoryMasterFixture(); f.GroupUpdated(await f.UpdateGroup(" AB "), name: "AB");
    }

    [Fact, Trait("CaseId", "TERRITORY-GROUPUPDATE-07"), Trait("Classification", "B")]
    public async Task Maximum_length_name_is_accepted()
    {
        using var f = new TerritoryMasterFixture(); var name = new string('n', 150); f.GroupUpdated(await f.UpdateGroup(name), name: name);
    }

    [Fact, Trait("CaseId", "TERRITORY-GROUPUPDATE-08"), Trait("Classification", "B")]
    public async Task One_character_name_is_rejected_without_mutation()
    {
        using var f = new TerritoryMasterFixture(); await f.Error(() => f.UpdateGroup(" A "), "validation_error", "Sales group name must contain 2 to 150 characters."); Assert.Equal("Source", f.Source.Name); Assert.Equal(Now.AddDays(-1), f.Source.UpdatedAt);
    }

    [Fact, Trait("CaseId", "TERRITORY-GROUPUPDATE-09"), Trait("Classification", "B")]
    public async Task Name_above_maximum_length_is_rejected_without_mutation()
    {
        using var f = new TerritoryMasterFixture(); await f.Error(() => f.UpdateGroup(new string('n', 151)), "validation_error", "Sales group name must contain 2 to 150 characters."); Assert.Equal("Source", f.Source.Name); Assert.Equal(Now.AddDays(-1), f.Source.UpdatedAt);
    }

    [Fact, Trait("CaseId", "TERRITORY-GROUPUPDATE-10"), Trait("Classification", "B")]
    public async Task Equal_trimmed_name_still_updates_timestamp_and_saves_in_current_implementation()
    {
        using var f = new TerritoryMasterFixture(); f.GroupUpdated(await f.UpdateGroup(" Source "), name: "Source");
    }

}

[Trait("ProductionMethod", "TerritoryService.SetRegionStatusAsync(Guid regionId, bool isActive, CancellationToken cancellationToken)")]
public sealed class TerritoryRegionStatusTests
{
    [Fact, Trait("CaseId", "TERRITORY-REGIONSTATUS-01"), Trait("Classification", "N")]
    public async Task Inactive_region_is_activated_without_dependent_inactivation_queries()
    {
        using var f = new TerritoryMasterFixture(); f.Region.IsActive = false; f.InactivateSeededGroups(); await f.RegionStatus(true); f.RegionState(true);
        Assert.DoesNotContain(f.Store.Calls, c => c.Method is "RegionHasActiveGroupsAsync" or "RegionHasActiveWarehousesAsync");
    }

    [Fact, Trait("CaseId", "TERRITORY-REGIONSTATUS-02"), Trait("Classification", "N")]
    public async Task Region_without_active_groups_or_warehouses_can_be_inactivated()
    {
        using var f = new TerritoryMasterFixture(); f.InactivateSeededGroups(); await f.RegionStatus(false); f.RegionState(false);
        Assert.Equal(new[] { "FindRegionAsync", "RegionHasActiveGroupsAsync", "RegionHasActiveWarehousesAsync", "SaveChangesAsync" }, f.Store.Calls.Select(c => c.Method));
    }

    [Fact, Trait("CaseId", "TERRITORY-REGIONSTATUS-03"), Trait("Classification", "A")]
    public async Task Unknown_region_returns_not_found()
    {
        using var f = new TerritoryMasterFixture(); await f.Error(() => f.Service.SetRegionStatusAsync(Guid.Parse("da000000-0000-0000-0000-000000000002"), false, f.Token), "not_found", "Region was not found.");
    }

    [Fact, Trait("CaseId", "TERRITORY-REGIONSTATUS-04"), Trait("Classification", "A")]
    public async Task Active_group_blocks_inactivation_and_short_circuits_warehouse_query()
    {
        using var f = new TerritoryMasterFixture(); await f.Error(() => f.RegionStatus(false), "conflict", "A region with active sales groups or warehouses cannot be inactivated.");
        Assert.True(f.Region.IsActive); f.Unchanged(); Assert.DoesNotContain(f.Store.Calls, c => c.Method == "RegionHasActiveWarehousesAsync");
    }

    [Fact, Trait("CaseId", "TERRITORY-REGIONSTATUS-05"), Trait("Classification", "A")]
    public async Task Active_warehouse_blocks_inactivation_after_groups_check()
    {
        using var f = new TerritoryMasterFixture(); f.InactivateSeededGroups(); f.Store.HasActiveWarehouses = true;
        await f.Error(() => f.RegionStatus(false), "conflict", "A region with active sales groups or warehouses cannot be inactivated."); Assert.True(f.Region.IsActive); f.Unchanged();
    }

    [Fact, Trait("CaseId", "TERRITORY-REGIONSTATUS-06"), Trait("Classification", "A")]
    public async Task Region_read_failure_is_propagated_without_state_change()
    {
        using var f = new TerritoryMasterFixture(); var error = new IOException("read failed"); f.Store.RegionReadFailure = error;
        Assert.Same(error, await Assert.ThrowsAsync<IOException>(() => f.RegionStatus(false))); f.Unchanged(); f.NoWrites();
    }

    [Fact, Trait("CaseId", "TERRITORY-REGIONSTATUS-07"), Trait("Classification", "A")]
    public async Task Warehouse_query_failure_prevents_transition_and_save()
    {
        using var f = new TerritoryMasterFixture(); f.InactivateSeededGroups(); var error = new IOException("warehouse query failed"); f.Store.WarehouseQueryFailure = error;
        Assert.Same(error, await Assert.ThrowsAsync<IOException>(() => f.RegionStatus(false))); Assert.True(f.Region.IsActive); f.Unchanged(); f.NoWrites();
    }

    [Fact, Trait("CaseId", "TERRITORY-REGIONSTATUS-08"), Trait("Classification", "A")]
    public async Task Save_failure_propagates_with_the_assigned_in_memory_state()
    {
        using var f = new TerritoryMasterFixture(); f.InactivateSeededGroups(); var error = new IOException("save failed"); f.Store.SaveFailure = error;
        Assert.Same(error, await Assert.ThrowsAsync<IOException>(() => f.RegionStatus(false))); Assert.False(f.Region.IsActive); Assert.Equal(Now, f.Region.UpdatedAt); Assert.Equal(1, f.Store.Saves); f.Tokens();
    }

    [Fact, Trait("CaseId", "TERRITORY-REGIONSTATUS-09"), Trait("Classification", "B")]
    public async Task Already_active_region_still_refreshes_timestamp_and_saves()
    {
        using var f = new TerritoryMasterFixture(); await f.RegionStatus(true); f.RegionState(true); Assert.Equal(2, f.Store.Calls.Count);
    }

    [Fact, Trait("CaseId", "TERRITORY-REGIONSTATUS-10"), Trait("Classification", "B")]
    public async Task Already_inactive_region_still_checks_dependencies_and_saves()
    {
        using var f = new TerritoryMasterFixture(); f.Region.IsActive = false; f.InactivateSeededGroups(); await f.RegionStatus(false); f.RegionState(false);
        Assert.Contains(f.Store.Calls, c => c.Method == "RegionHasActiveGroupsAsync"); Assert.Contains(f.Store.Calls, c => c.Method == "RegionHasActiveWarehousesAsync");
    }

}

[Trait("ProductionMethod", "TerritoryService.SetSalesGroupStatusAsync(Guid salesGroupId, bool isActive, CancellationToken cancellationToken)")]
public sealed class TerritoryGroupStatusTests
{
    [Fact, Trait("CaseId", "TERRITORY-GROUPSTATUS-01"), Trait("Classification", "N")]
    public async Task Inactive_group_can_be_activated_in_an_active_region()
    {
        using var f = new TerritoryMasterFixture(); f.Source.IsActive = false; await f.GroupStatus(true); f.GroupState(true);
        Assert.Contains(f.Store.Calls, c => c.Method == "FindRegionAsync"); Assert.DoesNotContain(f.Store.Calls, c => c.Method == "SalesGroupHasActiveAssignmentsAsync");
    }

    [Fact, Trait("CaseId", "TERRITORY-GROUPSTATUS-02"), Trait("Classification", "N")]
    public async Task Unassigned_active_group_can_be_inactivated_without_parent_lookup()
    {
        using var f = new TerritoryMasterFixture(); await f.GroupStatus(false); f.GroupState(false); Assert.DoesNotContain(f.Store.Calls, c => c.Method == "FindRegionAsync");
    }

    [Fact, Trait("CaseId", "TERRITORY-GROUPSTATUS-03"), Trait("Classification", "A")]
    public async Task Unknown_group_returns_not_found()
    {
        using var f = new TerritoryMasterFixture(); await f.Error(() => f.Service.SetSalesGroupStatusAsync(Guid.Parse("db000000-0000-0000-0000-000000000002"), false, f.Token), "not_found", "Sales group was not found.");
    }

    [Fact, Trait("CaseId", "TERRITORY-GROUPSTATUS-04"), Trait("Classification", "A")]
    public async Task Inactive_parent_region_prevents_activation()
    {
        using var f = new TerritoryMasterFixture(); f.Region.IsActive = false; f.InactivateSeededGroups();
        await f.Error(() => f.GroupStatus(true), "conflict", "A sales group in an inactive region cannot be activated."); Assert.False(f.Source.IsActive); Assert.Equal(Now.AddDays(-1), f.Source.UpdatedAt);
    }

    [Fact, Trait("CaseId", "TERRITORY-GROUPSTATUS-05"), Trait("Classification", "A")]
    public async Task Active_sales_membership_blocks_group_inactivation()
    {
        using var f = new TerritoryMasterFixture(); f.Store.Members.Add(new() { Id = Guid.NewGuid(), SalesGroupId = SourceId, UserAccountId = SalesId, AssignedAt = Now.AddDays(-2), IsActive = true });
        await f.Error(() => f.GroupStatus(false), "conflict", "A sales group with active Sales or Retailer assignments cannot be inactivated."); Assert.True(f.Source.IsActive); Assert.Equal(Now.AddDays(-1), f.Source.UpdatedAt);
    }

    [Fact, Trait("CaseId", "TERRITORY-GROUPSTATUS-06"), Trait("Classification", "A")]
    public async Task Active_retailer_assignment_blocks_group_inactivation()
    {
        using var f = new TerritoryMasterFixture(); f.Store.Assignments.Add(new() { Id = Guid.NewGuid(), SalesGroupId = SourceId, RetailerId = RetailerId, AssignedAt = Now.AddDays(-2), IsActive = true });
        await f.Error(() => f.GroupStatus(false), "conflict", "A sales group with active Sales or Retailer assignments cannot be inactivated."); Assert.True(f.Source.IsActive); Assert.Equal(Now.AddDays(-1), f.Source.UpdatedAt);
    }

    [Fact, Trait("CaseId", "TERRITORY-GROUPSTATUS-07"), Trait("Classification", "A")]
    public async Task Group_read_failure_prevents_transition()
    {
        using var f = new TerritoryMasterFixture(); var error = new IOException("read failed"); f.Store.GroupReadFailure = error;
        Assert.Same(error, await Assert.ThrowsAsync<IOException>(() => f.GroupStatus(false))); Assert.True(f.Source.IsActive); Assert.Equal(Now.AddDays(-1), f.Source.UpdatedAt); f.NoWrites();
    }

    [Fact, Trait("CaseId", "TERRITORY-GROUPSTATUS-08"), Trait("Classification", "A")]
    public async Task Save_failure_propagates_after_the_group_state_is_assigned()
    {
        using var f = new TerritoryMasterFixture(); var error = new IOException("save failed"); f.Store.SaveFailure = error;
        Assert.Same(error, await Assert.ThrowsAsync<IOException>(() => f.GroupStatus(false))); Assert.False(f.Source.IsActive); Assert.Equal(Now, f.Source.UpdatedAt); Assert.Equal(1, f.Store.Saves); f.Tokens();
    }

    [Fact, Trait("CaseId", "TERRITORY-GROUPSTATUS-09"), Trait("Classification", "B")]
    public async Task Already_active_group_still_validates_parent_and_saves()
    {
        using var f = new TerritoryMasterFixture(); await f.GroupStatus(true); f.GroupState(true); Assert.Contains(f.Store.Calls, c => c.Method == "FindRegionAsync");
    }

    [Fact, Trait("CaseId", "TERRITORY-GROUPSTATUS-10"), Trait("Classification", "B")]
    public async Task Already_inactive_group_still_checks_assignments_and_saves()
    {
        using var f = new TerritoryMasterFixture(); f.Source.IsActive = false; await f.GroupStatus(false); f.GroupState(false); Assert.Contains(f.Store.Calls, c => c.Method == "SalesGroupHasActiveAssignmentsAsync");
    }

}
