using FSCM.Application.Features.Territory;
using static FSCM.UnitTests.Territory.TerritoryAssignmentFixture;

namespace FSCM.UnitTests.Territory;

[Trait("ProductionMethod", "TerritoryService.TransferSalesAsync(Guid userId, Guid destinationSalesGroupId, Guid actorUserId, bool actorIsAdmin, CancellationToken cancellationToken)")]
public sealed class TerritoryTransferTests
{
    [Fact, Trait("CaseId", "TERRITORY-TRANSFER-01"), Trait("Classification", "N")]
    public async Task Admin_transfer_closes_old_membership_and_releases_former_group_sales_ownership()
    {
        using var f = new TerritoryAssignmentFixture(); var old = f.Member(); var owned = f.Assignment(owned: true);
        f.Transferred(await f.Transfer()); Assert.False(old.IsActive); Assert.Equal(Now, old.UnassignedAt); Assert.Equal(Now.AddDays(-3), old.AssignedAt);
        Assert.Null(owned.ResponsibleSalesUserId); f.Open(owned); Assert.Equal(2, f.Store.Members.Count);
        Assert.DoesNotContain(f.Store.Calls, c => c.Method == "IsActiveMemberAsync");
        var query = Assert.IsType<(Guid, Guid[])>(f.Store.Calls.Single(c => c.Method == "ListActiveSalesOwnershipsAsync").Argument); Assert.Equal(SalesId, query.Item1); Assert.Equal(new[] { SourceId }, query.Item2);
    }

    [Fact, Trait("CaseId", "TERRITORY-TRANSFER-11"), Trait("Classification", "N")]
    public async Task Manager_can_make_the_first_sales_assignment_inside_their_single_active_group()
    {
        using var f = new TerritoryAssignmentFixture(); f.ManageDestination();
        f.Transferred(await f.Transfer(admin: false)); Assert.Single(f.Store.Members);
        Assert.Equal((ActorId, DestinationId), f.Store.Calls.Single(c => c.Method == "IsActiveMemberAsync").Argument);
        Assert.DoesNotContain(f.Store.Calls, c => c.Method == "ListActiveSalesOwnershipsAsync");
    }

    [Fact, Trait("CaseId", "TERRITORY-TRANSFER-03"), Trait("Classification", "A")]
    public async Task Missing_sales_user_is_rejected_before_destination_lookup()
    {
        using var f = new TerritoryAssignmentFixture(); f.Store.User = null; await f.Error(() => f.Transfer(), "not_found", "Sales user was not found."); Assert.Equal("FindUserAsync", Assert.Single(f.Store.Calls).Method);
    }

    [Fact, Trait("CaseId", "TERRITORY-TRANSFER-04"), Trait("Classification", "A")]
    public async Task Non_sales_user_cannot_be_assigned_as_sales()
    {
        using var f = new TerritoryAssignmentFixture(); f.Store.User!.Role = "SalesManager"; await f.Error(() => f.Transfer(), "validation_error", "Only users with the Sales role can be assigned to a Sales group."); Assert.DoesNotContain(f.Store.Calls, c => c.Method == "FindSalesGroupAsync");
    }

    [Fact, Trait("CaseId", "TERRITORY-TRANSFER-05"), Trait("Classification", "A")]
    public async Task Inactive_sales_user_cannot_be_transferred()
    {
        using var f = new TerritoryAssignmentFixture(); f.Store.User!.IsActive = false; var old = f.Member();
        await f.Error(() => f.Transfer(), "conflict", "An inactive Sales user cannot be assigned."); f.Open(old);
    }

    [Fact, Trait("CaseId", "TERRITORY-TRANSFER-06"), Trait("Classification", "A")]
    public async Task Inactive_destination_prevents_closing_the_existing_membership()
    {
        using var f = new TerritoryAssignmentFixture(); var old = f.Member(); f.Store.Groups.Single(g => g.Id == DestinationId).IsActive = false;
        await f.Error(() => f.Transfer(), "conflict", "Destination sales group is inactive."); f.Open(old);
    }

    [Fact, Trait("CaseId", "TERRITORY-TRANSFER-07"), Trait("Classification", "A")]
    public async Task Manager_without_destination_scope_cannot_transfer_sales()
    {
        using var f = new TerritoryAssignmentFixture(); var old = f.Member(); f.Store.Managed.Add((ActorId, SourceId));
        await f.Error(() => f.Transfer(admin: false), "forbidden", "Sales Manager can only manage assignments in their own active Sales group."); f.Open(old);
        Assert.DoesNotContain(f.Store.Calls, c => c.Method == "ListActiveMembershipsAsync");
    }

    [Fact, Trait("CaseId", "TERRITORY-TRANSFER-08"), Trait("Classification", "A")]
    public async Task Manager_without_source_scope_cannot_close_membership_or_clear_ownership()
    {
        using var f = new TerritoryAssignmentFixture(); var old = f.Member(); var owned = f.Assignment(owned: true); f.Store.Managed.Add((ActorId, DestinationId));
        await f.Error(() => f.Transfer(admin: false), "forbidden", "Sales Manager can only manage assignments in their own active Sales group."); f.Open(old); f.Open(owned); Assert.Equal(SalesId, owned.ResponsibleSalesUserId);
        Assert.DoesNotContain(f.Store.Calls, c => c.Method == "ListActiveSalesOwnershipsAsync");
    }

    [Fact, Trait("CaseId", "TERRITORY-TRANSFER-09"), Trait("Classification", "B")]
    public async Task Zero_current_memberships_creates_the_first_assignment_without_an_ownership_query()
    {
        using var f = new TerritoryAssignmentFixture(); f.Transferred(await f.Transfer()); Assert.Single(f.Store.Members);
        Assert.DoesNotContain(f.Store.Calls, c => c.Method == "ListActiveSalesOwnershipsAsync");
    }

    [Fact, Trait("CaseId", "TERRITORY-TRANSFER-10"), Trait("Classification", "B")]
    public async Task Single_membership_already_in_destination_is_replayed_without_saving()
    {
        using var f = new TerritoryAssignmentFixture(); var old = f.Member(DestinationId); var owned = f.Assignment(DestinationId, owned: true);
        var result = await f.Transfer(); Assert.Equal(old.Id, result.Id); Assert.Equal(DestinationId, result.SalesGroupId); Assert.Equal("HCM-B", result.SalesGroupCode);
        Assert.Equal(SalesId, result.UserId); Assert.Equal("sales@example.test", result.UserEmail); Assert.Equal("Sales An", result.UserFullName);
        Assert.Equal(Now.AddDays(-3), result.AssignedAt); Assert.Null(result.UnassignedAt); Assert.True(result.IsActive); f.Open(old); f.Open(owned); Assert.Equal(SalesId, owned.ResponsibleSalesUserId); f.NoWrites();
        Assert.DoesNotContain(f.Store.Calls, c => c.Method == "ListActiveSalesOwnershipsAsync");
    }

}

[Trait("ProductionMethod", "TerritoryService.AssignRetailerAsync(Guid retailerId, Guid destinationSalesGroupId, Guid actorUserId, bool actorIsAdmin, CancellationToken cancellationToken)")]
public sealed class TerritoryAssignTests
{
    [Fact, Trait("CaseId", "TERRITORY-ASSIGN-01"), Trait("Classification", "N")]
    public async Task Admin_transfer_closes_old_retailer_assignment_and_preserves_its_ownership_history()
    {
        using var f = new TerritoryAssignmentFixture(); var old = f.Assignment(owned: true); f.Member(); f.Assigned(await f.Assign());
        Assert.False(old.IsActive); Assert.Equal(Now, old.UnassignedAt); Assert.Equal(Now.AddDays(-2), old.AssignedAt); Assert.Equal(SalesId, old.ResponsibleSalesUserId); Assert.Equal(2, f.Store.Assignments.Count);
        Assert.DoesNotContain(f.Store.Calls, c => c.Method == "IsActiveMemberAsync");
    }

    [Fact, Trait("CaseId", "TERRITORY-ASSIGN-11"), Trait("Classification", "N")]
    public async Task Manager_can_make_the_first_retailer_assignment_inside_their_single_active_group()
    {
        using var f = new TerritoryAssignmentFixture(); f.ManageDestination(); f.Assigned(await f.Assign(admin: false)); Assert.Single(f.Store.Assignments);
        Assert.Equal((ActorId, DestinationId), f.Store.Calls.Single(c => c.Method == "IsActiveMemberAsync").Argument);
    }

    [Fact, Trait("CaseId", "TERRITORY-ASSIGN-03"), Trait("Classification", "A")]
    public async Task Missing_retailer_is_rejected_before_destination_lookup()
    {
        using var f = new TerritoryAssignmentFixture(); f.Store.Retailer = null; await f.Error(() => f.Assign(), "not_found", "Retailer was not found."); Assert.Equal("FindRetailerAsync", Assert.Single(f.Store.Calls).Method);
    }

    [Fact, Trait("CaseId", "TERRITORY-ASSIGN-04"), Trait("Classification", "A")]
    public async Task Missing_destination_does_not_close_the_current_assignment()
    {
        using var f = new TerritoryAssignmentFixture(); var old = f.Assignment(); f.Store.Groups.RemoveAll(g => g.Id == DestinationId);
        await f.Error(() => f.Assign(), "not_found", "Destination sales group was not found."); f.Open(old);
    }

    [Fact, Trait("CaseId", "TERRITORY-ASSIGN-05"), Trait("Classification", "A")]
    public async Task Inactive_destination_does_not_close_the_current_assignment()
    {
        using var f = new TerritoryAssignmentFixture(); var old = f.Assignment(); f.Store.Groups.Single(g => g.Id == DestinationId).IsActive = false;
        await f.Error(() => f.Assign(), "conflict", "Destination sales group is inactive."); f.Open(old);
    }

    [Fact, Trait("CaseId", "TERRITORY-ASSIGN-06"), Trait("Classification", "A")]
    public async Task Retailer_and_destination_must_share_a_region()
    {
        using var f = new TerritoryAssignmentFixture(); var old = f.Assignment(); f.Store.Groups.Single(g => g.Id == DestinationId).RegionId = Guid.Parse("da000000-0000-0000-0000-000000000002");
        await f.Error(() => f.Assign(), "validation_error", "Retailer and Sales group must belong to the same region."); f.Open(old); Assert.DoesNotContain(f.Store.Calls, c => c.Method == "ListActiveRetailerAssignmentsAsync");
    }

    [Fact, Trait("CaseId", "TERRITORY-ASSIGN-07"), Trait("Classification", "A")]
    public async Task Manager_without_destination_scope_cannot_assign_a_retailer()
    {
        using var f = new TerritoryAssignmentFixture(); var old = f.Assignment(); f.Store.Managed.Add((ActorId, SourceId));
        await f.Error(() => f.Assign(admin: false), "forbidden", "Sales Manager can only manage assignments in their own active Sales group."); f.Open(old);
    }

    [Fact, Trait("CaseId", "TERRITORY-ASSIGN-08"), Trait("Classification", "A")]
    public async Task Manager_without_source_scope_cannot_close_the_existing_assignment()
    {
        using var f = new TerritoryAssignmentFixture(); var old = f.Assignment(); f.Store.Managed.Add((ActorId, DestinationId));
        await f.Error(() => f.Assign(admin: false), "forbidden", "Sales Manager can only manage assignments in their own active Sales group."); f.Open(old);
    }

    [Fact, Trait("CaseId", "TERRITORY-ASSIGN-09"), Trait("Classification", "B")]
    public async Task Zero_current_assignments_creates_the_first_retailer_territory_record()
    {
        using var f = new TerritoryAssignmentFixture(); f.Assigned(await f.Assign()); Assert.Single(f.Store.Assignments);
    }

    [Fact, Trait("CaseId", "TERRITORY-ASSIGN-10"), Trait("Classification", "B")]
    public async Task Single_assignment_already_in_destination_replays_existing_profile_without_saving()
    {
        using var f = new TerritoryAssignmentFixture(); var old = f.Assignment(DestinationId); var result = await f.Assign();
        Assert.Equal(old.Id, result.Id); Assert.Equal(RetailerId, result.RetailerId); Assert.Equal("RT-001", result.RetailerCode); Assert.Equal("Shop An", result.RetailerName);
        Assert.Equal("12 Test Street", result.Address); Assert.Null(result.ContactName); Assert.Null(result.Phone); Assert.Equal("Minimart", result.RetailerType); Assert.Equal(45.5m, result.StoreSizeSquareMeters);
        Assert.Equal(DestinationId, result.SalesGroupId); Assert.Equal("HCM-B", result.SalesGroupCode); Assert.Equal(Now.AddDays(-2), result.AssignedAt); Assert.Null(result.UnassignedAt); Assert.True(result.IsActive); Assert.Equal("Active", result.RetailerStatus); f.Open(old); f.NoWrites();
    }

}
