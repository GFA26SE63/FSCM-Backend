using FSCM.Application.Features.Retailers;
using FSCM.Domain.Authorization;
using static FSCM.UnitTests.Identity.RecoveryFixture;
using static FSCM.UnitTests.Identity.IdentityAssignmentFixture;

namespace FSCM.UnitTests.Identity;

[Trait("ProductionMethod", "IdentityService.AssignWarehouseAsync(Guid userId, Guid warehouseId, Guid actorUserId, CancellationToken cancellationToken)")]
public sealed class IdentityAssignWarehouseTests
{
    [Fact, Trait("CaseId", "IDENTITY-ASSIGNWAREHOUSE-01"), Trait("Classification", "N")]
    public async Task Adding_another_warehouse_preserves_the_existing_grant()
    {
        using var f = new IdentityAssignmentFixture(SystemRoles.WarehouseKeeper); var other = f.Warehouse(id: Other); await f.AssignWarehouse(); f.WarehouseAssigned(); Assert.True(other.IsActive); Assert.Equal(Now.AddDays(-5), other.AssignedAt); Assert.Equal(2, f.Store.WarehouseAssignments.Count);
    }

    [Fact, Trait("CaseId", "IDENTITY-ASSIGNWAREHOUSE-02"), Trait("Classification", "N")]
    public async Task Reactivation_reuses_the_inactive_assignment_identity()
    {
        using var f = new IdentityAssignmentFixture(SystemRoles.WarehouseKeeper); var row = f.Warehouse(false); var id = row.Id; await f.AssignWarehouse(); f.WarehouseAssigned(row); Assert.Equal(id, row.Id); Assert.Single(f.Store.WarehouseAssignments);
    }

    [Fact, Trait("CaseId", "IDENTITY-ASSIGNWAREHOUSE-03"), Trait("Classification", "N")]
    public async Task Assigning_an_already_active_warehouse_refreshes_its_timestamp_and_audit()
    {
        using var f = new IdentityAssignmentFixture(SystemRoles.WarehouseKeeper); var row = f.Warehouse(); await f.AssignWarehouse(); f.WarehouseAssigned(row); Assert.Single(f.Store.WarehouseAssignments);
    }

    [Fact, Trait("CaseId", "IDENTITY-ASSIGNWAREHOUSE-04"), Trait("Classification", "A")]
    public async Task Unknown_user_stops_before_resource_lookup()
    {
        using var f = new IdentityAssignmentFixture(SystemRoles.WarehouseKeeper); f.Store.User = null; await f.Error(f.AssignWarehouse, "not_found", "User account was not found."); Assert.Single(f.Store.Calls); Assert.Empty(f.Store.WarehouseAssignments);
    }

    [Fact, Trait("CaseId", "IDENTITY-ASSIGNWAREHOUSE-05"), Trait("Classification", "A")]
    public async Task Admin_account_is_protected_before_resource_lookup()
    {
        using var f = new IdentityAssignmentFixture(SystemRoles.Admin);  await f.Error(f.AssignWarehouse, "forbidden", "Admin accounts cannot be modified through this API."); Assert.Single(f.Store.Calls);
    }

    [Fact, Trait("CaseId", "IDENTITY-ASSIGNWAREHOUSE-06"), Trait("Classification", "A")]
    public async Task Sales_user_cannot_receive_a_warehouse_grant()
    {
        using var f = new IdentityAssignmentFixture(SystemRoles.Sales);  await f.Error(f.AssignWarehouse, "validation_error", "Only Warehouse Keeper users can be assigned to a warehouse."); Assert.Single(f.Store.Calls);
    }

    [Fact, Trait("CaseId", "IDENTITY-ASSIGNWAREHOUSE-07"), Trait("Classification", "A")]
    public async Task Missing_warehouse_is_rejected_without_adding_a_grant()
    {
        using var f = new IdentityAssignmentFixture(SystemRoles.WarehouseKeeper); f.Store.Warehouses.Remove(Resource); await f.Error(f.AssignWarehouse, "not_found", "Warehouse was not found."); Assert.Empty(f.Store.WarehouseAssignments); Assert.Equal(Resource, f.Store.Calls.Last().Argument);
    }

    [Fact, Trait("CaseId", "IDENTITY-ASSIGNWAREHOUSE-08"), Trait("Classification", "A")]
    public async Task Save_failure_propagates_after_staging_the_grant_and_audit()
    {
        using var f = new IdentityAssignmentFixture(SystemRoles.WarehouseKeeper);  var failure = new IOException("assignment store failed"); f.Store.Failure = failure; f.Store.FailingMethod = "SaveChangesAsync"; Assert.Same(failure, await Assert.ThrowsAsync<IOException>(f.AssignWarehouse)); f.WarehouseAssigned();
    }

    [Fact, Trait("CaseId", "IDENTITY-ASSIGNWAREHOUSE-09"), Trait("Classification", "B")]
    public async Task First_warehouse_grant_moves_from_zero_to_one_active_assignment()
    {
        using var f = new IdentityAssignmentFixture(SystemRoles.WarehouseKeeper); await f.AssignWarehouse(); f.WarehouseAssigned(); Assert.Single(f.Store.WarehouseAssignments);
    }

    [Fact, Trait("CaseId", "IDENTITY-ASSIGNWAREHOUSE-10"), Trait("Classification", "B")]
    public async Task Inactive_warehouse_cannot_be_the_first_grant()
    {
        using var f = new IdentityAssignmentFixture(SystemRoles.WarehouseKeeper); f.Store.Warehouses[Resource] = false; await f.Error(f.AssignWarehouse, "not_found", "Warehouse was not found."); Assert.Empty(f.Store.WarehouseAssignments); Assert.DoesNotContain(f.Store.Calls, c => c.Method == "FindWarehouseAssignmentAsync");
    }

}

[Trait("ProductionMethod", "IdentityService.AssignRegionAsync(Guid userId, Guid regionId, Guid actorUserId, CancellationToken cancellationToken)")]
public sealed class IdentityAssignRegionTests
{
    [Fact, Trait("CaseId", "IDENTITY-ASSIGNREGION-01"), Trait("Classification", "N")]
    public async Task Manager_can_add_a_region_without_replacing_another_region()
    {
        using var f = new IdentityAssignmentFixture(SystemRoles.SalesManager); var other = f.Region(id: Other); await f.AssignRegion(); f.RegionAssigned(); Assert.True(other.IsActive); Assert.Null(other.UnassignedAt); Assert.Equal(Now.AddDays(-5), other.AssignedAt); Assert.Equal(2, f.Store.RegionAssignments.Count);
    }

    [Fact, Trait("CaseId", "IDENTITY-ASSIGNREGION-02"), Trait("Classification", "N")]
    public async Task Keeper_reactivates_the_same_region_row_and_clears_its_unassignment()
    {
        using var f = new IdentityAssignmentFixture(SystemRoles.WarehouseKeeper); var row = f.Region(false); var id = row.Id; await f.AssignRegion(); f.RegionAssigned(row); Assert.Equal(id, row.Id); Assert.Single(f.Store.RegionAssignments);
    }

    [Fact, Trait("CaseId", "IDENTITY-ASSIGNREGION-03"), Trait("Classification", "N")]
    public async Task Reassigning_an_active_region_refreshes_assigned_time_and_still_saves()
    {
        using var f = new IdentityAssignmentFixture(SystemRoles.SalesManager); var row = f.Region(); await f.AssignRegion(); f.RegionAssigned(row); Assert.Single(f.Store.RegionAssignments);
    }

    [Fact, Trait("CaseId", "IDENTITY-ASSIGNREGION-04"), Trait("Classification", "A")]
    public async Task Unknown_user_stops_before_region_lookup()
    {
        using var f = new IdentityAssignmentFixture(SystemRoles.SalesManager); f.Store.User = null; await f.Error(f.AssignRegion, "not_found", "User account was not found."); Assert.Single(f.Store.Calls);
    }

    [Fact, Trait("CaseId", "IDENTITY-ASSIGNREGION-05"), Trait("Classification", "A")]
    public async Task Admin_cannot_receive_a_direct_region_assignment()
    {
        using var f = new IdentityAssignmentFixture(SystemRoles.Admin);  await f.Error(f.AssignRegion, "forbidden", "Admin accounts cannot be modified through this API."); Assert.Single(f.Store.Calls);
    }

    [Fact, Trait("CaseId", "IDENTITY-ASSIGNREGION-06"), Trait("Classification", "A")]
    public async Task Sales_role_is_rejected_before_checking_region_existence()
    {
        using var f = new IdentityAssignmentFixture(SystemRoles.Sales);  await f.Error(f.AssignRegion, "validation_error", "Only Sales Manager and Warehouse Keeper users can be assigned directly to a region."); Assert.Single(f.Store.Calls);
    }

    [Fact, Trait("CaseId", "IDENTITY-ASSIGNREGION-07"), Trait("Classification", "A")]
    public async Task Missing_region_is_rejected_before_assignment_lookup()
    {
        using var f = new IdentityAssignmentFixture(SystemRoles.WarehouseKeeper); f.Store.Regions.Remove(Resource); await f.Error(f.AssignRegion, "not_found", "Region was not found."); Assert.Equal(Resource, f.Store.Calls.Last().Argument); Assert.Empty(f.Store.RegionAssignments);
    }

    [Fact, Trait("CaseId", "IDENTITY-ASSIGNREGION-08"), Trait("Classification", "A")]
    public async Task Save_failure_leaves_the_in_memory_reactivation_visible()
    {
        using var f = new IdentityAssignmentFixture(SystemRoles.WarehouseKeeper); var row = f.Region(false); var failure = new IOException("assignment store failed"); f.Store.Failure = failure; f.Store.FailingMethod = "SaveChangesAsync"; Assert.Same(failure, await Assert.ThrowsAsync<IOException>(f.AssignRegion)); f.RegionAssigned(row);
    }

    [Fact, Trait("CaseId", "IDENTITY-ASSIGNREGION-09"), Trait("Classification", "B")]
    public async Task Keeper_can_receive_the_first_direct_region_grant()
    {
        using var f = new IdentityAssignmentFixture(SystemRoles.WarehouseKeeper); await f.AssignRegion(); f.RegionAssigned(); Assert.Single(f.Store.RegionAssignments);
    }

    [Fact, Trait("CaseId", "IDENTITY-ASSIGNREGION-10"), Trait("Classification", "B")]
    public async Task Inactive_region_is_not_eligible_for_a_first_grant()
    {
        using var f = new IdentityAssignmentFixture(SystemRoles.SalesManager); f.Store.Regions[Resource] = false; await f.Error(f.AssignRegion, "not_found", "Region was not found."); Assert.Empty(f.Store.RegionAssignments); Assert.DoesNotContain(f.Store.Calls, c => c.Method == "FindRegionAssignmentAsync");
    }

}

[Trait("ProductionMethod", "IdentityService.AssignSalesGroupAsync(Guid userId, Guid salesGroupId, Guid actorUserId, CancellationToken cancellationToken)")]
public sealed class IdentityAssignSalesGroupTests
{
    [Fact, Trait("CaseId", "IDENTITY-ASSIGNSALESGROUP-01"), Trait("Classification", "N")]
    public async Task Sales_transfer_closes_the_previous_membership_and_adds_the_destination()
    {
        using var f = new IdentityAssignmentFixture(SystemRoles.Sales); var previous = f.Member(id: Other); await f.AssignGroup(); f.GroupAssigned(); Assert.False(previous.IsActive); Assert.Equal(Now, previous.UnassignedAt); Assert.Equal(Now.AddDays(-5), previous.AssignedAt); Assert.Equal(2, f.Store.Members.Count);
    }

    [Fact, Trait("CaseId", "IDENTITY-ASSIGNSALESGROUP-02"), Trait("Classification", "N")]
    public async Task Manager_transfer_obeys_the_same_single_active_membership_rule()
    {
        using var f = new IdentityAssignmentFixture(SystemRoles.SalesManager); var previous = f.Member(id: Other); await f.AssignGroup(); f.GroupAssigned(); Assert.False(previous.IsActive); Assert.Equal(Now, previous.UnassignedAt); Assert.Equal(2, f.Store.Members.Count);
    }

    [Fact, Trait("CaseId", "IDENTITY-ASSIGNSALESGROUP-03"), Trait("Classification", "N")]
    public async Task Returning_to_a_previous_group_creates_new_history_instead_of_reactivating_it()
    {
        using var f = new IdentityAssignmentFixture(SystemRoles.Sales); var history = f.Member(false); var previous = f.Member(id: Other); await f.AssignGroup(); f.GroupAssigned(); Assert.False(history.IsActive); Assert.Equal(Now.AddDays(-2), history.UnassignedAt); Assert.Equal(Now.AddDays(-5), history.AssignedAt); Assert.NotEqual(history.Id, Assert.Single(f.Store.AddedMembers).Id); Assert.False(previous.IsActive); Assert.Equal(Now, previous.UnassignedAt); Assert.Equal(3, f.Store.Members.Count);
    }

    [Fact, Trait("CaseId", "IDENTITY-ASSIGNSALESGROUP-04"), Trait("Classification", "A")]
    public async Task Unknown_user_cannot_join_a_group()
    {
        using var f = new IdentityAssignmentFixture(SystemRoles.Sales); f.Store.User = null; await f.Error(f.AssignGroup, "not_found", "User account was not found."); Assert.Single(f.Store.Calls);
    }

    [Fact, Trait("CaseId", "IDENTITY-ASSIGNSALESGROUP-05"), Trait("Classification", "A")]
    public async Task Admin_account_is_protected_before_group_validation()
    {
        using var f = new IdentityAssignmentFixture(SystemRoles.Admin);  await f.Error(f.AssignGroup, "forbidden", "Admin accounts cannot be modified through this API."); Assert.Single(f.Store.Calls);
    }

    [Fact, Trait("CaseId", "IDENTITY-ASSIGNSALESGROUP-06"), Trait("Classification", "A")]
    public async Task Warehouse_keeper_cannot_join_a_sales_group()
    {
        using var f = new IdentityAssignmentFixture(SystemRoles.WarehouseKeeper);  await f.Error(f.AssignGroup, "validation_error", "Only Sales and Sales Manager users can be assigned to a Sales group."); Assert.Single(f.Store.Calls);
    }

    [Fact, Trait("CaseId", "IDENTITY-ASSIGNSALESGROUP-07"), Trait("Classification", "A")]
    public async Task Inactive_destination_does_not_close_the_current_membership()
    {
        using var f = new IdentityAssignmentFixture(SystemRoles.Sales); var previous = f.Member(id: Other); f.Store.Groups[Resource] = false; await f.Error(f.AssignGroup, "not_found", "Sales group was not found."); Assert.True(previous.IsActive); Assert.Null(previous.UnassignedAt); Assert.Empty(f.Store.AddedMembers);
    }

    [Fact, Trait("CaseId", "IDENTITY-ASSIGNSALESGROUP-08"), Trait("Classification", "A")]
    public async Task Save_failure_propagates_after_transfer_mutation_without_claiming_rollback()
    {
        using var f = new IdentityAssignmentFixture(SystemRoles.Sales); var previous = f.Member(id: Other); var failure = new IOException("assignment store failed"); f.Store.Failure = failure; f.Store.FailingMethod = "SaveChangesAsync"; Assert.Same(failure, await Assert.ThrowsAsync<IOException>(f.AssignGroup)); f.GroupAssigned(); Assert.False(previous.IsActive); Assert.Equal(Now, previous.UnassignedAt);
    }

    [Fact, Trait("CaseId", "IDENTITY-ASSIGNSALESGROUP-09"), Trait("Classification", "B")]
    public async Task First_membership_can_be_created_with_no_active_history()
    {
        using var f = new IdentityAssignmentFixture(SystemRoles.Sales); await f.AssignGroup(); f.GroupAssigned(); Assert.Single(f.Store.Members);
    }

    [Fact, Trait("CaseId", "IDENTITY-ASSIGNSALESGROUP-10"), Trait("Classification", "B")]
    public async Task The_existing_single_active_destination_is_a_no_op_without_audit_or_save()
    {
        using var f = new IdentityAssignmentFixture(SystemRoles.SalesManager); var row = f.Member(); await f.AssignGroup(); f.NoWrites(); Assert.True(row.IsActive); Assert.Null(row.UnassignedAt); Assert.Equal(Now.AddDays(-5), row.AssignedAt); Assert.Single(f.Store.Members); Assert.Equal("ListActiveSalesGroupMembershipsAsync", f.Store.Calls.Last().Method);
    }

}

[Trait("ProductionMethod", "IdentityService.AssignRetailerAsync(Guid userId, Guid retailerId, Guid actorUserId, CancellationToken cancellationToken)")]
public sealed class IdentityAssignRetailerTests
{
    [Fact, Trait("CaseId", "IDENTITY-ASSIGNRETAILER-01"), Trait("Classification", "N")]
    public async Task Inactive_retailer_account_is_linked_without_activation_or_password_creation()
    {
        using var f = new IdentityAssignmentFixture(SystemRoles.Retailer); f.User.IsActive = false; f.Store.Credential = null; var row = f.Retailer(); await f.AssignRetailer(); f.RetailerWritten(row, true); Assert.False(f.User.IsActive); Assert.Null(f.Store.Credential); Assert.Equal(RetailerStatuses.Active, row.Status);
    }

    [Fact, Trait("CaseId", "IDENTITY-ASSIGNRETAILER-02"), Trait("Classification", "N")]
    public async Task Active_retailer_account_keeps_its_existing_credential_when_linked()
    {
        using var f = new IdentityAssignmentFixture(SystemRoles.Retailer); var credential = f.Store.Credential; var row = f.Retailer(); await f.AssignRetailer(); f.RetailerWritten(row, true); Assert.True(f.User.IsActive); Assert.Same(credential, f.Store.Credential);
    }

    [Fact, Trait("CaseId", "IDENTITY-ASSIGNRETAILER-03"), Trait("Classification", "A")]
    public async Task Unknown_user_cannot_be_linked_to_a_retailer()
    {
        using var f = new IdentityAssignmentFixture(SystemRoles.Retailer); f.Store.User = null; var row = f.Retailer(); await f.Error(f.AssignRetailer, "not_found", "User account was not found."); Assert.Null(row.UserAccountId); Assert.Equal(Now.AddDays(-3), row.UpdatedAt); Assert.Single(f.Store.Calls);
    }

    [Fact, Trait("CaseId", "IDENTITY-ASSIGNRETAILER-04"), Trait("Classification", "A")]
    public async Task Admin_account_is_protected_before_profile_lookup()
    {
        using var f = new IdentityAssignmentFixture(SystemRoles.Admin);  await f.Error(f.AssignRetailer, "forbidden", "Admin accounts cannot be modified through this API."); Assert.Single(f.Store.Calls);
    }

    [Fact, Trait("CaseId", "IDENTITY-ASSIGNRETAILER-05"), Trait("Classification", "A")]
    public async Task Sales_account_is_rejected_before_profile_lookup()
    {
        using var f = new IdentityAssignmentFixture(SystemRoles.Sales);  await f.Error(f.AssignRetailer, "validation_error", "Only Retailer users can be assigned to a Retailer profile."); Assert.Single(f.Store.Calls);
    }

    [Fact, Trait("CaseId", "IDENTITY-ASSIGNRETAILER-06"), Trait("Classification", "A")]
    public async Task Missing_retailer_profile_is_reported_without_saving()
    {
        using var f = new IdentityAssignmentFixture(SystemRoles.Retailer);  await f.Error(f.AssignRetailer, "not_found", "Retailer was not found."); Assert.Equal(Resource, f.Store.Calls.Last().Argument);
    }

    [Fact, Trait("CaseId", "IDENTITY-ASSIGNRETAILER-07"), Trait("Classification", "A")]
    public async Task Draft_profile_cannot_receive_the_login_account()
    {
        using var f = new IdentityAssignmentFixture(SystemRoles.Retailer); var row = f.Retailer(status: RetailerStatuses.Draft); await f.Error(f.AssignRetailer, "validation_error", "Only an approved, active Retailer can receive a login account."); Assert.Null(row.UserAccountId); Assert.Equal(Now.AddDays(-3), row.UpdatedAt); Assert.DoesNotContain(f.Store.Calls, c => c.Method == "FindRetailerByUserIdAsync");
    }

    [Fact, Trait("CaseId", "IDENTITY-ASSIGNRETAILER-08"), Trait("Classification", "B")]
    public async Task Repeating_the_same_single_profile_link_refreshes_timestamp_and_audit()
    {
        using var f = new IdentityAssignmentFixture(SystemRoles.Retailer); var row = f.Retailer(UserId); await f.AssignRetailer(); f.RetailerWritten(row, true); Assert.Single(f.Store.Retailers); Assert.Equal(UserId, f.Store.Calls.Single(c => c.Method == "FindRetailerByUserIdAsync").Argument);
    }

    [Fact, Trait("CaseId", "IDENTITY-ASSIGNRETAILER-09"), Trait("Classification", "B")]
    public async Task A_user_already_linked_to_one_other_profile_cannot_receive_a_second()
    {
        using var f = new IdentityAssignmentFixture(SystemRoles.Retailer); var row = f.Retailer(); var current = f.Retailer(UserId, Other); await f.Error(f.AssignRetailer, "conflict", "The user is already assigned to another Retailer."); Assert.Null(row.UserAccountId); Assert.Equal(UserId, current.UserAccountId); Assert.Equal(Now.AddDays(-3), row.UpdatedAt); Assert.Equal(Now.AddDays(-3), current.UpdatedAt);
    }

    [Fact, Trait("CaseId", "IDENTITY-ASSIGNRETAILER-10"), Trait("Classification", "B")]
    public async Task A_profile_with_one_other_owner_cannot_be_reassigned()
    {
        using var f = new IdentityAssignmentFixture(SystemRoles.Retailer); var row = f.Retailer(OtherUser); await f.Error(f.AssignRetailer, "conflict", "The Retailer is already assigned to another user."); Assert.Equal(OtherUser, row.UserAccountId); Assert.Equal(Now.AddDays(-3), row.UpdatedAt); Assert.DoesNotContain(f.Store.Calls, c => c.Method == "FindRetailerByUserIdAsync");
    }

}

[Trait("ProductionMethod", "IdentityService.UnassignWarehouseAsync(Guid userId, Guid warehouseId, Guid actorUserId, CancellationToken cancellationToken)")]
public sealed class IdentityUnassignWarehouseTests
{
    [Fact, Trait("CaseId", "IDENTITY-UNASSIGNWAREHOUSE-01"), Trait("Classification", "N")]
    public async Task Removing_one_grant_preserves_the_other_active_resource()
    {
        using var f = new IdentityAssignmentFixture(SystemRoles.WarehouseKeeper); var row = f.Warehouse(); var other = f.Warehouse(id: Other); await f.UnassignWarehouse(); Assert.False(row.IsActive); Assert.Equal(Now.AddDays(-5), row.AssignedAt); Assert.Empty(f.Store.AddedWarehouses); f.Written("WarehouseUnassigned", "WarehouseId", false); Assert.True(other.IsActive); Assert.Equal(Now.AddDays(-5), other.AssignedAt); Assert.Equal(2, f.Store.WarehouseAssignments.Count);
    }

    [Fact, Trait("CaseId", "IDENTITY-UNASSIGNWAREHOUSE-02"), Trait("Classification", "N")]
    public async Task Inactive_account_with_a_changed_role_can_have_its_old_grant_removed()
    {
        using var f = new IdentityAssignmentFixture(SystemRoles.Sales); f.User.IsActive = false; var row = f.Warehouse(); await f.UnassignWarehouse(); Assert.False(row.IsActive); Assert.Equal(Now.AddDays(-5), row.AssignedAt); Assert.Empty(f.Store.AddedWarehouses); f.Written("WarehouseUnassigned", "WarehouseId", false); Assert.False(f.User.IsActive); Assert.Equal(SystemRoles.Sales, f.User.Role);
    }

    [Fact, Trait("CaseId", "IDENTITY-UNASSIGNWAREHOUSE-03"), Trait("Classification", "N")]
    public async Task Inactive_resource_does_not_prevent_revoking_its_existing_grant()
    {
        using var f = new IdentityAssignmentFixture(SystemRoles.WarehouseKeeper); var row = f.Warehouse(); f.Store.Warehouses[Resource] = false; await f.UnassignWarehouse(); Assert.False(row.IsActive); Assert.Equal(Now.AddDays(-5), row.AssignedAt); Assert.Empty(f.Store.AddedWarehouses); f.Written("WarehouseUnassigned", "WarehouseId", false); Assert.DoesNotContain(f.Store.Calls, c => c.Method == "WarehouseExistsAsync");
    }

    [Fact, Trait("CaseId", "IDENTITY-UNASSIGNWAREHOUSE-04"), Trait("Classification", "A")]
    public async Task Unknown_user_is_rejected_before_assignment_lookup()
    {
        using var f = new IdentityAssignmentFixture(SystemRoles.WarehouseKeeper); var row = f.Warehouse(); f.Store.User = null; await f.Error(f.UnassignWarehouse, "not_found", "User account was not found."); Assert.True(row.IsActive); Assert.Equal(Now.AddDays(-5), row.AssignedAt);  Assert.Single(f.Store.Calls);
    }

    [Fact, Trait("CaseId", "IDENTITY-UNASSIGNWAREHOUSE-05"), Trait("Classification", "A")]
    public async Task Admin_account_keeps_its_assignment_unchanged()
    {
        using var f = new IdentityAssignmentFixture(SystemRoles.Admin); var row = f.Warehouse(); await f.Error(f.UnassignWarehouse, "forbidden", "Admin accounts cannot be modified through this API."); Assert.True(row.IsActive); Assert.Equal(Now.AddDays(-5), row.AssignedAt);  Assert.Single(f.Store.Calls);
    }

    [Fact, Trait("CaseId", "IDENTITY-UNASSIGNWAREHOUSE-06"), Trait("Classification", "A")]
    public async Task Unknown_resource_assignment_is_reported_without_touching_other_grants()
    {
        using var f = new IdentityAssignmentFixture(SystemRoles.WarehouseKeeper); var other = f.Warehouse(id: Other); await f.Error(f.UnassignWarehouse, "not_found", "Warehouse assignment was not found."); Assert.True(other.IsActive); Assert.Equal(Now.AddDays(-5), other.AssignedAt);
    }

    [Fact, Trait("CaseId", "IDENTITY-UNASSIGNWAREHOUSE-07"), Trait("Classification", "A")]
    public async Task Assignment_lookup_failure_propagates_before_mutation()
    {
        using var f = new IdentityAssignmentFixture(SystemRoles.WarehouseKeeper); var row = f.Warehouse(); var failure = new IOException("assignment store failed"); f.Store.Failure = failure; f.Store.FailingMethod = "FindWarehouseAssignmentAsync"; Assert.Same(failure, await Assert.ThrowsAsync<IOException>(f.UnassignWarehouse)); f.NoWrites(); Assert.True(row.IsActive); Assert.Equal(Now.AddDays(-5), row.AssignedAt);
    }

    [Fact, Trait("CaseId", "IDENTITY-UNASSIGNWAREHOUSE-08"), Trait("Classification", "A")]
    public async Task Save_failure_propagates_after_staging_revocation_and_audit()
    {
        using var f = new IdentityAssignmentFixture(SystemRoles.WarehouseKeeper); var row = f.Warehouse(); var failure = new IOException("assignment store failed"); f.Store.Failure = failure; f.Store.FailingMethod = "SaveChangesAsync"; Assert.Same(failure, await Assert.ThrowsAsync<IOException>(f.UnassignWarehouse)); Assert.False(row.IsActive); Assert.Equal(Now.AddDays(-5), row.AssignedAt); Assert.Empty(f.Store.AddedWarehouses); f.Written("WarehouseUnassigned", "WarehouseId", false);
    }

    [Fact, Trait("CaseId", "IDENTITY-UNASSIGNWAREHOUSE-09"), Trait("Classification", "B")]
    public async Task Removing_the_last_active_grant_leaves_zero_active_assignments()
    {
        using var f = new IdentityAssignmentFixture(SystemRoles.WarehouseKeeper); var row = f.Warehouse(); await f.UnassignWarehouse(); Assert.False(row.IsActive); Assert.Equal(Now.AddDays(-5), row.AssignedAt); Assert.Empty(f.Store.AddedWarehouses); f.Written("WarehouseUnassigned", "WarehouseId", false); Assert.Single(f.Store.WarehouseAssignments); Assert.DoesNotContain(f.Store.WarehouseAssignments, a => a.IsActive);
    }

    [Fact, Trait("CaseId", "IDENTITY-UNASSIGNWAREHOUSE-10"), Trait("Classification", "B")]
    public async Task Already_inactive_assignment_is_still_audited_and_saved()
    {
        using var f = new IdentityAssignmentFixture(SystemRoles.WarehouseKeeper); var row = f.Warehouse(false); await f.UnassignWarehouse(); Assert.False(row.IsActive); Assert.Equal(Now.AddDays(-5), row.AssignedAt); Assert.Empty(f.Store.AddedWarehouses); f.Written("WarehouseUnassigned", "WarehouseId", false); Assert.Single(f.Store.WarehouseAssignments);
    }

}

[Trait("ProductionMethod", "IdentityService.UnassignRegionAsync(Guid userId, Guid regionId, Guid actorUserId, CancellationToken cancellationToken)")]
public sealed class IdentityUnassignRegionTests
{
    [Fact, Trait("CaseId", "IDENTITY-UNASSIGNREGION-01"), Trait("Classification", "N")]
    public async Task Removing_one_grant_preserves_the_other_active_resource()
    {
        using var f = new IdentityAssignmentFixture(SystemRoles.SalesManager); var row = f.Region(); var other = f.Region(id: Other); await f.UnassignRegion(); Assert.False(row.IsActive); Assert.Equal(Now.AddDays(-5), row.AssignedAt); Assert.Equal(Now, row.UnassignedAt); Assert.Empty(f.Store.AddedRegions); f.Written("RegionUnassigned", "RegionId", false); Assert.True(other.IsActive); Assert.Equal(Now.AddDays(-5), other.AssignedAt); Assert.Equal(2, f.Store.RegionAssignments.Count);
    }

    [Fact, Trait("CaseId", "IDENTITY-UNASSIGNREGION-02"), Trait("Classification", "N")]
    public async Task Inactive_account_with_a_changed_role_can_have_its_old_grant_removed()
    {
        using var f = new IdentityAssignmentFixture(SystemRoles.Sales); f.User.IsActive = false; var row = f.Region(); await f.UnassignRegion(); Assert.False(row.IsActive); Assert.Equal(Now.AddDays(-5), row.AssignedAt); Assert.Equal(Now, row.UnassignedAt); Assert.Empty(f.Store.AddedRegions); f.Written("RegionUnassigned", "RegionId", false); Assert.False(f.User.IsActive); Assert.Equal(SystemRoles.Sales, f.User.Role);
    }

    [Fact, Trait("CaseId", "IDENTITY-UNASSIGNREGION-03"), Trait("Classification", "N")]
    public async Task Inactive_resource_does_not_prevent_revoking_its_existing_grant()
    {
        using var f = new IdentityAssignmentFixture(SystemRoles.SalesManager); var row = f.Region(); f.Store.Regions[Resource] = false; await f.UnassignRegion(); Assert.False(row.IsActive); Assert.Equal(Now.AddDays(-5), row.AssignedAt); Assert.Equal(Now, row.UnassignedAt); Assert.Empty(f.Store.AddedRegions); f.Written("RegionUnassigned", "RegionId", false); Assert.DoesNotContain(f.Store.Calls, c => c.Method == "RegionExistsAsync");
    }

    [Fact, Trait("CaseId", "IDENTITY-UNASSIGNREGION-04"), Trait("Classification", "A")]
    public async Task Unknown_user_is_rejected_before_assignment_lookup()
    {
        using var f = new IdentityAssignmentFixture(SystemRoles.SalesManager); var row = f.Region(); f.Store.User = null; await f.Error(f.UnassignRegion, "not_found", "User account was not found."); Assert.True(row.IsActive); Assert.Equal(Now.AddDays(-5), row.AssignedAt); Assert.Null(row.UnassignedAt); Assert.Single(f.Store.Calls);
    }

    [Fact, Trait("CaseId", "IDENTITY-UNASSIGNREGION-05"), Trait("Classification", "A")]
    public async Task Admin_account_keeps_its_assignment_unchanged()
    {
        using var f = new IdentityAssignmentFixture(SystemRoles.Admin); var row = f.Region(); await f.Error(f.UnassignRegion, "forbidden", "Admin accounts cannot be modified through this API."); Assert.True(row.IsActive); Assert.Equal(Now.AddDays(-5), row.AssignedAt); Assert.Null(row.UnassignedAt); Assert.Single(f.Store.Calls);
    }

    [Fact, Trait("CaseId", "IDENTITY-UNASSIGNREGION-06"), Trait("Classification", "A")]
    public async Task Unknown_resource_assignment_is_reported_without_touching_other_grants()
    {
        using var f = new IdentityAssignmentFixture(SystemRoles.SalesManager); var other = f.Region(id: Other); await f.Error(f.UnassignRegion, "not_found", "Region assignment was not found."); Assert.True(other.IsActive); Assert.Equal(Now.AddDays(-5), other.AssignedAt);
    }

    [Fact, Trait("CaseId", "IDENTITY-UNASSIGNREGION-07"), Trait("Classification", "A")]
    public async Task Assignment_lookup_failure_propagates_before_mutation()
    {
        using var f = new IdentityAssignmentFixture(SystemRoles.SalesManager); var row = f.Region(); var failure = new IOException("assignment store failed"); f.Store.Failure = failure; f.Store.FailingMethod = "FindRegionAssignmentAsync"; Assert.Same(failure, await Assert.ThrowsAsync<IOException>(f.UnassignRegion)); f.NoWrites(); Assert.True(row.IsActive); Assert.Equal(Now.AddDays(-5), row.AssignedAt); Assert.Null(row.UnassignedAt);
    }

    [Fact, Trait("CaseId", "IDENTITY-UNASSIGNREGION-08"), Trait("Classification", "A")]
    public async Task Save_failure_propagates_after_staging_revocation_and_audit()
    {
        using var f = new IdentityAssignmentFixture(SystemRoles.SalesManager); var row = f.Region(); var failure = new IOException("assignment store failed"); f.Store.Failure = failure; f.Store.FailingMethod = "SaveChangesAsync"; Assert.Same(failure, await Assert.ThrowsAsync<IOException>(f.UnassignRegion)); Assert.False(row.IsActive); Assert.Equal(Now.AddDays(-5), row.AssignedAt); Assert.Equal(Now, row.UnassignedAt); Assert.Empty(f.Store.AddedRegions); f.Written("RegionUnassigned", "RegionId", false);
    }

    [Fact, Trait("CaseId", "IDENTITY-UNASSIGNREGION-09"), Trait("Classification", "B")]
    public async Task Removing_the_last_active_grant_leaves_zero_active_assignments()
    {
        using var f = new IdentityAssignmentFixture(SystemRoles.SalesManager); var row = f.Region(); await f.UnassignRegion(); Assert.False(row.IsActive); Assert.Equal(Now.AddDays(-5), row.AssignedAt); Assert.Equal(Now, row.UnassignedAt); Assert.Empty(f.Store.AddedRegions); f.Written("RegionUnassigned", "RegionId", false); Assert.Single(f.Store.RegionAssignments); Assert.DoesNotContain(f.Store.RegionAssignments, a => a.IsActive);
    }

    [Fact, Trait("CaseId", "IDENTITY-UNASSIGNREGION-10"), Trait("Classification", "B")]
    public async Task Already_inactive_assignment_is_still_audited_and_saved()
    {
        using var f = new IdentityAssignmentFixture(SystemRoles.SalesManager); var row = f.Region(false); await f.UnassignRegion(); Assert.False(row.IsActive); Assert.Equal(Now.AddDays(-5), row.AssignedAt); Assert.Equal(Now, row.UnassignedAt); Assert.Empty(f.Store.AddedRegions); f.Written("RegionUnassigned", "RegionId", false); Assert.Single(f.Store.RegionAssignments);
    }

}

[Trait("ProductionMethod", "IdentityService.UnassignSalesGroupAsync(Guid userId, Guid salesGroupId, Guid actorUserId, CancellationToken cancellationToken)")]
public sealed class IdentityUnassignSalesGroupTests
{
    [Fact, Trait("CaseId", "IDENTITY-UNASSIGNSALESGROUP-01"), Trait("Classification", "N")]
    public async Task Revocation_closes_only_the_active_membership_and_keeps_older_history()
    {
        using var f = new IdentityAssignmentFixture(SystemRoles.Sales); var row = f.Member(); var history = f.Member(false, Other); await f.UnassignGroup(); Assert.False(row.IsActive); Assert.Equal(Now, row.UnassignedAt); Assert.Equal(Now.AddDays(-5), row.AssignedAt); Assert.False(history.IsActive); Assert.Equal(Now.AddDays(-2), history.UnassignedAt); Assert.Empty(f.Store.AddedMembers); f.Written("SalesGroupUnassigned", "SalesGroupId", false); Assert.Equal(2, f.Store.Members.Count);
    }

    [Fact, Trait("CaseId", "IDENTITY-UNASSIGNSALESGROUP-02"), Trait("Classification", "N")]
    public async Task Inactive_account_with_a_changed_role_can_have_its_old_membership_removed()
    {
        using var f = new IdentityAssignmentFixture(SystemRoles.WarehouseKeeper); f.User.IsActive = false; var row = f.Member(); await f.UnassignGroup(); Assert.False(row.IsActive); Assert.Equal(Now, row.UnassignedAt); f.Written("SalesGroupUnassigned", "SalesGroupId", false); Assert.False(f.User.IsActive); Assert.Equal(SystemRoles.WarehouseKeeper, f.User.Role);
    }

    [Fact, Trait("CaseId", "IDENTITY-UNASSIGNSALESGROUP-03"), Trait("Classification", "N")]
    public async Task Inactive_group_does_not_prevent_removing_an_existing_membership()
    {
        using var f = new IdentityAssignmentFixture(SystemRoles.SalesManager); var row = f.Member(); f.Store.Groups[Resource] = false; await f.UnassignGroup(); Assert.False(row.IsActive); Assert.Equal(Now, row.UnassignedAt); f.Written("SalesGroupUnassigned", "SalesGroupId", false); Assert.DoesNotContain(f.Store.Calls, c => c.Method == "SalesGroupExistsAsync");
    }

    [Fact, Trait("CaseId", "IDENTITY-UNASSIGNSALESGROUP-04"), Trait("Classification", "A")]
    public async Task Unknown_user_is_rejected_before_membership_lookup()
    {
        using var f = new IdentityAssignmentFixture(SystemRoles.Sales); var row = f.Member(); f.Store.User = null; await f.Error(f.UnassignGroup, "not_found", "User account was not found."); Assert.True(row.IsActive); Assert.Null(row.UnassignedAt); Assert.Single(f.Store.Calls);
    }

    [Fact, Trait("CaseId", "IDENTITY-UNASSIGNSALESGROUP-05"), Trait("Classification", "A")]
    public async Task Admin_account_cannot_have_its_membership_removed()
    {
        using var f = new IdentityAssignmentFixture(SystemRoles.Admin); var row = f.Member(); await f.Error(f.UnassignGroup, "forbidden", "Admin accounts cannot be modified through this API."); Assert.True(row.IsActive); Assert.Null(row.UnassignedAt);
    }

    [Fact, Trait("CaseId", "IDENTITY-UNASSIGNSALESGROUP-06"), Trait("Classification", "A")]
    public async Task Missing_membership_is_reported_without_saving()
    {
        using var f = new IdentityAssignmentFixture(SystemRoles.Sales);  await f.Error(f.UnassignGroup, "not_found", "Sales group membership was not found."); Assert.Empty(f.Store.Members);
    }

    [Fact, Trait("CaseId", "IDENTITY-UNASSIGNSALESGROUP-07"), Trait("Classification", "A")]
    public async Task Membership_lookup_failure_propagates_without_mutating_history()
    {
        using var f = new IdentityAssignmentFixture(SystemRoles.Sales); var row = f.Member(); var failure = new IOException("assignment store failed"); f.Store.Failure = failure; f.Store.FailingMethod = "FindSalesGroupMembershipAsync"; Assert.Same(failure, await Assert.ThrowsAsync<IOException>(f.UnassignGroup)); f.NoWrites(); Assert.True(row.IsActive); Assert.Null(row.UnassignedAt);
    }

    [Fact, Trait("CaseId", "IDENTITY-UNASSIGNSALESGROUP-08"), Trait("Classification", "A")]
    public async Task Save_failure_leaves_the_staged_unassignment_visible_in_memory()
    {
        using var f = new IdentityAssignmentFixture(SystemRoles.Sales); var row = f.Member(); var failure = new IOException("assignment store failed"); f.Store.Failure = failure; f.Store.FailingMethod = "SaveChangesAsync"; Assert.Same(failure, await Assert.ThrowsAsync<IOException>(f.UnassignGroup)); Assert.False(row.IsActive); Assert.Equal(Now, row.UnassignedAt); Assert.Equal(Now.AddDays(-5), row.AssignedAt); Assert.Empty(f.Store.AddedMembers); f.Written("SalesGroupUnassigned", "SalesGroupId", false);
    }

    [Fact, Trait("CaseId", "IDENTITY-UNASSIGNSALESGROUP-09"), Trait("Classification", "B")]
    public async Task Zero_active_memberships_with_inactive_history_is_not_an_idempotent_success()
    {
        using var f = new IdentityAssignmentFixture(SystemRoles.Sales); var row = f.Member(false); await f.Error(f.UnassignGroup, "not_found", "Sales group membership was not found."); Assert.False(row.IsActive); Assert.Equal(Now.AddDays(-2), row.UnassignedAt); Assert.Equal(Now.AddDays(-5), row.AssignedAt);
    }

    [Fact, Trait("CaseId", "IDENTITY-UNASSIGNSALESGROUP-10"), Trait("Classification", "B")]
    public async Task Membership_can_be_closed_at_the_exact_instant_it_was_assigned()
    {
        using var f = new IdentityAssignmentFixture(SystemRoles.Sales); var row = f.Member(); row.AssignedAt = Now; await f.UnassignGroup(); Assert.False(row.IsActive); Assert.Equal(Now, row.AssignedAt); Assert.Equal(Now, row.UnassignedAt); Assert.Single(f.Store.Members); Assert.Empty(f.Store.AddedMembers); f.Written("SalesGroupUnassigned", "SalesGroupId", false);
    }

}

[Trait("ProductionMethod", "IdentityService.UnassignRetailerAsync(Guid userId, Guid retailerId, Guid actorUserId, CancellationToken cancellationToken)")]
public sealed class IdentityUnassignRetailerTests
{
    [Fact, Trait("CaseId", "IDENTITY-UNASSIGNRETAILER-01"), Trait("Classification", "N")]
    public async Task Inactive_profile_can_be_unlinked_without_changing_its_status()
    {
        using var f = new IdentityAssignmentFixture(SystemRoles.Retailer); var row = f.Retailer(UserId, status: RetailerStatuses.Inactive); await f.UnassignRetailer(); f.RetailerWritten(row, false); Assert.Equal(RetailerStatuses.Inactive, row.Status);
    }

    [Fact, Trait("CaseId", "IDENTITY-UNASSIGNRETAILER-02"), Trait("Classification", "N")]
    public async Task Inactive_account_with_a_changed_role_can_have_its_profile_link_removed()
    {
        using var f = new IdentityAssignmentFixture(SystemRoles.Sales); f.User.IsActive = false; var row = f.Retailer(UserId); await f.UnassignRetailer(); f.RetailerWritten(row, false); Assert.False(f.User.IsActive); Assert.Equal(SystemRoles.Sales, f.User.Role);
    }

    [Fact, Trait("CaseId", "IDENTITY-UNASSIGNRETAILER-03"), Trait("Classification", "A")]
    public async Task Unknown_user_keeps_the_existing_profile_link()
    {
        using var f = new IdentityAssignmentFixture(SystemRoles.Retailer); var row = f.Retailer(UserId); f.Store.User = null; await f.Error(f.UnassignRetailer, "not_found", "User account was not found."); Assert.Equal(UserId, row.UserAccountId); Assert.Equal(Now.AddDays(-3), row.UpdatedAt);
    }

    [Fact, Trait("CaseId", "IDENTITY-UNASSIGNRETAILER-04"), Trait("Classification", "A")]
    public async Task Admin_account_is_protected_before_retailer_lookup()
    {
        using var f = new IdentityAssignmentFixture(SystemRoles.Admin);  await f.Error(f.UnassignRetailer, "forbidden", "Admin accounts cannot be modified through this API."); Assert.Single(f.Store.Calls);
    }

    [Fact, Trait("CaseId", "IDENTITY-UNASSIGNRETAILER-05"), Trait("Classification", "A")]
    public async Task Missing_retailer_is_reported_before_ownership_check()
    {
        using var f = new IdentityAssignmentFixture(SystemRoles.Retailer);  await f.Error(f.UnassignRetailer, "not_found", "Retailer was not found."); Assert.Equal(Resource, f.Store.Calls.Last().Argument);
    }

    [Fact, Trait("CaseId", "IDENTITY-UNASSIGNRETAILER-06"), Trait("Classification", "A")]
    public async Task Profile_owned_by_another_user_cannot_be_unlinked()
    {
        using var f = new IdentityAssignmentFixture(SystemRoles.Retailer); var row = f.Retailer(OtherUser); await f.Error(f.UnassignRetailer, "not_found", "Retailer assignment was not found."); Assert.Equal(OtherUser, row.UserAccountId); Assert.Equal(Now.AddDays(-3), row.UpdatedAt);
    }

    [Fact, Trait("CaseId", "IDENTITY-UNASSIGNRETAILER-07"), Trait("Classification", "A")]
    public async Task Profile_lookup_failure_propagates_before_unlinking()
    {
        using var f = new IdentityAssignmentFixture(SystemRoles.Retailer); var row = f.Retailer(UserId); var failure = new IOException("assignment store failed"); f.Store.Failure = failure; f.Store.FailingMethod = "FindRetailerAsync"; Assert.Same(failure, await Assert.ThrowsAsync<IOException>(f.UnassignRetailer)); f.NoWrites(); Assert.Equal(UserId, row.UserAccountId); Assert.Equal(Now.AddDays(-3), row.UpdatedAt);
    }

    [Fact, Trait("CaseId", "IDENTITY-UNASSIGNRETAILER-08"), Trait("Classification", "A")]
    public async Task Save_failure_propagates_after_staging_the_unlink_and_audit()
    {
        using var f = new IdentityAssignmentFixture(SystemRoles.Retailer); var row = f.Retailer(UserId); var failure = new IOException("assignment store failed"); f.Store.Failure = failure; f.Store.FailingMethod = "SaveChangesAsync"; Assert.Same(failure, await Assert.ThrowsAsync<IOException>(f.UnassignRetailer)); f.RetailerWritten(row, false);
    }

    [Fact, Trait("CaseId", "IDENTITY-UNASSIGNRETAILER-09"), Trait("Classification", "B")]
    public async Task Removing_the_single_link_leaves_the_account_without_a_retailer_profile()
    {
        using var f = new IdentityAssignmentFixture(SystemRoles.Retailer); var row = f.Retailer(UserId); var other = f.Retailer(OtherUser, Other); await f.UnassignRetailer(); f.RetailerWritten(row, false); Assert.DoesNotContain(f.Store.Retailers, r => r.UserAccountId == UserId); Assert.Equal(OtherUser, other.UserAccountId); Assert.Equal(Now.AddDays(-3), other.UpdatedAt);
    }

    [Fact, Trait("CaseId", "IDENTITY-UNASSIGNRETAILER-10"), Trait("Classification", "B")]
    public async Task Zero_existing_owner_is_reported_as_missing_assignment_without_saving()
    {
        using var f = new IdentityAssignmentFixture(SystemRoles.Retailer); var row = f.Retailer(); await f.Error(f.UnassignRetailer, "not_found", "Retailer assignment was not found."); Assert.Null(row.UserAccountId); Assert.Equal(Now.AddDays(-3), row.UpdatedAt);
    }

}
