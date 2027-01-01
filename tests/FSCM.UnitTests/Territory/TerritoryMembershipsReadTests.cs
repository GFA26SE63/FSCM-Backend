using FSCM.Application.Features.Territory;
using FSCM.Domain.Entities;
using static FSCM.UnitTests.Territory.TerritoryAssignmentFixture;
namespace FSCM.UnitTests.Territory;
[Trait("ProductionMethod", "TerritoryService.ListMembershipsAsync(Guid? salesGroupId, Guid? userId, bool includeInactive, Guid actorUserId, bool actorIsAdmin, CancellationToken cancellationToken)")]
public sealed class TerritoryMembershipsReadTests
{
    private static Task<IReadOnlyCollection<SalesGroupMembershipResult>> Read(TerritoryAssignmentFixture f, Guid? group = null, Guid? filter = null, bool inactive = false, bool admin = true)
        => f.Service.ListMembershipsAsync(group, filter, inactive, ActorId, admin, f.Token);
    private static void Row(SalesGroupMembershipResult row, Guid id, bool active = true, bool contact = false)
    { Assert.Equal(id, row.Id); Assert.Equal(SourceId, row.SalesGroupId); Assert.Equal("HCM-A", row.SalesGroupCode); Assert.Equal(active, row.IsActive); Assert.Equal(Now.AddDays(-3), row.AssignedAt); Assert.Equal(active ? null : (DateTimeOffset?)Now.AddDays(-1), row.UnassignedAt); Assert.Equal(SalesId, row.UserId); Assert.Equal("sales@example.test", row.UserEmail); Assert.Equal("Sales An", row.UserFullName); }
    [Fact, Trait("CaseId", "TERRITORY-MEMBER-LIST-01"), Trait("Classification", "N")]
    public async Task Admin_can_read_without_a_group_filter_and_maps_the_full_row()
    { using var f = new TerritoryAssignmentFixture(); var source = f.Member(); Row(Assert.Single(await Read(f)), source.Id); Assert.Equal("ListMembershipsAsync", Assert.Single(f.Store.Calls).Method); f.NoWrites(); }
    [Fact, Trait("CaseId", "TERRITORY-MEMBER-LIST-02"), Trait("Classification", "N")]
    public async Task Manager_with_read_scope_can_read_the_selected_active_group()
    { using var f = new TerritoryAssignmentFixture(); var source = f.Member(); f.Store.ReadPermissions.Add((ActorId, SourceId)); Row(Assert.Single(await Read(f, SourceId, admin: false)), source.Id); Assert.Equal(new[] { "CanReadSalesGroupAsync", "ListMembershipsAsync" }, f.Store.Calls.Select(c => c.Method)); Assert.Equal((ActorId, SourceId), f.Store.Calls[0].Argument); f.NoWrites(); }
    [Fact, Trait("CaseId", "TERRITORY-MEMBER-LIST-03"), Trait("Classification", "N")]
    public async Task Include_inactive_preserves_historical_assignment_dates()
    { using var f = new TerritoryAssignmentFixture(); var source = f.Member(); source.IsActive = false; source.UnassignedAt = Now.AddDays(-1); Row(Assert.Single(await Read(f, inactive: true)), source.Id, active: false); f.NoWrites(); }
    [Fact, Trait("CaseId", "TERRITORY-MEMBER-LIST-04"), Trait("Classification", "A")]
    public async Task Manager_must_select_a_group_before_any_provider_read()
    { using var f = new TerritoryAssignmentFixture(); await f.Error(() => Read(f, admin: false), "forbidden", "Select an active Sales group within your assigned scope."); Assert.Empty(f.Store.Calls); }
    [Fact, Trait("CaseId", "TERRITORY-MEMBER-LIST-05"), Trait("Classification", "A")]
    public async Task Manager_outside_the_read_scope_is_forbidden_before_listing()
    { using var f = new TerritoryAssignmentFixture(); await f.Error(() => Read(f, SourceId, admin: false), "forbidden", "Select an active Sales group within your assigned scope."); Assert.Equal("CanReadSalesGroupAsync", Assert.Single(f.Store.Calls).Method); }
    [Fact, Trait("CaseId", "TERRITORY-MEMBER-LIST-06"), Trait("Classification", "A")]
    public async Task Permission_provider_failure_prevents_the_list_read()
    { using var f = new TerritoryAssignmentFixture(); var error = new IOException("scope unavailable"); f.Store.PermissionFailure = error; Assert.Same(error, await Assert.ThrowsAsync<IOException>(() => Read(f, SourceId, admin: false))); Assert.Equal("CanReadSalesGroupAsync", Assert.Single(f.Store.Calls).Method); f.NoWrites(); }
    [Fact, Trait("CaseId", "TERRITORY-MEMBER-LIST-07"), Trait("Classification", "A")]
    public async Task List_provider_failure_is_propagated_without_writes()
    { using var f = new TerritoryAssignmentFixture(); var error = new IOException("territory list unavailable"); f.Store.ListReadFailure = error; Assert.Same(error, await Assert.ThrowsAsync<IOException>(() => Read(f))); Assert.Equal("ListMembershipsAsync", Assert.Single(f.Store.Calls).Method); f.NoWrites(); }
    [Fact, Trait("CaseId", "TERRITORY-MEMBER-LIST-08"), Trait("Classification", "B")]
    public async Task No_matching_rows_returns_an_empty_collection()
    { using var f = new TerritoryAssignmentFixture(); Assert.Empty(await Read(f)); Assert.Equal("ListMembershipsAsync", Assert.Single(f.Store.Calls).Method); f.NoWrites(); }
    [Fact, Trait("CaseId", "TERRITORY-MEMBER-LIST-09"), Trait("Classification", "B")]
    public async Task Entity_filter_with_no_match_is_forwarded_and_returns_no_rows()
    { using var f = new TerritoryAssignmentFixture(); f.Member(); Assert.Empty(await Read(f, filter: ActorId)); Assert.Equal(((Guid?)null, (Guid?)ActorId, false), Assert.Single(f.Store.Calls).Argument); f.NoWrites(); }
    [Fact, Trait("CaseId", "TERRITORY-MEMBER-LIST-10"), Trait("Classification", "B")]
    public async Task Admin_group_filter_with_no_match_returns_no_rows()
    { using var f = new TerritoryAssignmentFixture(); f.Member(); Assert.Empty(await Read(f, group: DestinationId)); Assert.Equal("ListMembershipsAsync", Assert.Single(f.Store.Calls).Method); f.NoWrites(); }
}
