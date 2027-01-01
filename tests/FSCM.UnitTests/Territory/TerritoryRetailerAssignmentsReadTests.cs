using FSCM.Application.Features.Territory;
using FSCM.Domain.Entities;
using static FSCM.UnitTests.Territory.TerritoryAssignmentFixture;
namespace FSCM.UnitTests.Territory;
[Trait("ProductionMethod", "TerritoryService.ListRetailerAssignmentsAsync(Guid? retailerId, Guid? salesGroupId, bool includeInactive, Guid actorUserId, bool actorIsAdmin, CancellationToken cancellationToken)")]
public sealed class TerritoryRetailerAssignmentsReadTests
{
    private static Task<IReadOnlyCollection<RetailerTerritoryAssignmentResult>> Read(TerritoryAssignmentFixture f, Guid? group = null, Guid? filter = null, bool inactive = false, bool admin = true)
        => f.Service.ListRetailerAssignmentsAsync(filter, group, inactive, ActorId, admin, f.Token);
    private static void Row(RetailerTerritoryAssignmentResult row, Guid id, bool active = true, bool contact = false)
    { Assert.Equal(id, row.Id); Assert.Equal(SourceId, row.SalesGroupId); Assert.Equal("HCM-A", row.SalesGroupCode); Assert.Equal(active, row.IsActive); Assert.Equal(Now.AddDays(-2), row.AssignedAt); Assert.Equal(active ? null : (DateTimeOffset?)Now.AddDays(-1), row.UnassignedAt); Assert.Equal(RetailerId, row.RetailerId); Assert.Equal("RT-001", row.RetailerCode); Assert.Equal("Shop An", row.RetailerName); Assert.Equal("12 Test Street", row.Address); Assert.Equal("Minimart", row.RetailerType); Assert.Equal(45.5m, row.StoreSizeSquareMeters); Assert.Equal("Active", row.RetailerStatus); Assert.Equal(contact ? "Shop owner" : null, row.ContactName); Assert.Equal(contact ? "0901234567" : null, row.Phone); }
    [Fact, Trait("CaseId", "TERRITORY-ASSIGNMENT-LIST-01"), Trait("Classification", "N")]
    public async Task Admin_can_read_without_a_group_filter_and_maps_the_full_row()
    { using var f = new TerritoryAssignmentFixture(); var source = f.Assignment(); var contactId = Guid.Parse("de000000-0000-0000-0000-000000000002"); f.Store.ReadContact = new UserAccount { Id = contactId, Role = "Retailer", IsActive = true, FullName = "Shop owner", Phone = "0901234567" }; f.Store.Retailer!.UserAccountId = contactId; Row(Assert.Single(await Read(f)), source.Id, contact: true); Assert.Equal("ListRetailerAssignmentsAsync", Assert.Single(f.Store.Calls).Method); f.NoWrites(); }
    [Fact, Trait("CaseId", "TERRITORY-ASSIGNMENT-LIST-02"), Trait("Classification", "N")]
    public async Task Manager_with_read_scope_can_read_the_selected_active_group()
    { using var f = new TerritoryAssignmentFixture(); var source = f.Assignment(); f.Store.ReadPermissions.Add((ActorId, SourceId)); Row(Assert.Single(await Read(f, SourceId, admin: false)), source.Id); Assert.Equal(new[] { "CanReadSalesGroupAsync", "ListRetailerAssignmentsAsync" }, f.Store.Calls.Select(c => c.Method)); Assert.Equal((ActorId, SourceId), f.Store.Calls[0].Argument); f.NoWrites(); }
    [Fact, Trait("CaseId", "TERRITORY-ASSIGNMENT-LIST-03"), Trait("Classification", "N")]
    public async Task Include_inactive_preserves_historical_assignment_dates()
    { using var f = new TerritoryAssignmentFixture(); var source = f.Assignment(); source.IsActive = false; source.UnassignedAt = Now.AddDays(-1); Row(Assert.Single(await Read(f, inactive: true)), source.Id, active: false); f.NoWrites(); }
    [Fact, Trait("CaseId", "TERRITORY-ASSIGNMENT-LIST-04"), Trait("Classification", "A")]
    public async Task Manager_must_select_a_group_before_any_provider_read()
    { using var f = new TerritoryAssignmentFixture(); await f.Error(() => Read(f, admin: false), "forbidden", "Select an active Sales group within your assigned scope."); Assert.Empty(f.Store.Calls); }
    [Fact, Trait("CaseId", "TERRITORY-ASSIGNMENT-LIST-05"), Trait("Classification", "A")]
    public async Task Manager_outside_the_read_scope_is_forbidden_before_listing()
    { using var f = new TerritoryAssignmentFixture(); await f.Error(() => Read(f, SourceId, admin: false), "forbidden", "Select an active Sales group within your assigned scope."); Assert.Equal("CanReadSalesGroupAsync", Assert.Single(f.Store.Calls).Method); }
    [Fact, Trait("CaseId", "TERRITORY-ASSIGNMENT-LIST-06"), Trait("Classification", "A")]
    public async Task Permission_provider_failure_prevents_the_list_read()
    { using var f = new TerritoryAssignmentFixture(); var error = new IOException("scope unavailable"); f.Store.PermissionFailure = error; Assert.Same(error, await Assert.ThrowsAsync<IOException>(() => Read(f, SourceId, admin: false))); Assert.Equal("CanReadSalesGroupAsync", Assert.Single(f.Store.Calls).Method); f.NoWrites(); }
    [Fact, Trait("CaseId", "TERRITORY-ASSIGNMENT-LIST-07"), Trait("Classification", "A")]
    public async Task List_provider_failure_is_propagated_without_writes()
    { using var f = new TerritoryAssignmentFixture(); var error = new IOException("territory list unavailable"); f.Store.ListReadFailure = error; Assert.Same(error, await Assert.ThrowsAsync<IOException>(() => Read(f))); Assert.Equal("ListRetailerAssignmentsAsync", Assert.Single(f.Store.Calls).Method); f.NoWrites(); }
    [Fact, Trait("CaseId", "TERRITORY-ASSIGNMENT-LIST-08"), Trait("Classification", "B")]
    public async Task No_matching_rows_returns_an_empty_collection()
    { using var f = new TerritoryAssignmentFixture(); Assert.Empty(await Read(f)); Assert.Equal("ListRetailerAssignmentsAsync", Assert.Single(f.Store.Calls).Method); f.NoWrites(); }
    [Fact, Trait("CaseId", "TERRITORY-ASSIGNMENT-LIST-09"), Trait("Classification", "B")]
    public async Task Entity_filter_with_no_match_is_forwarded_and_returns_no_rows()
    { using var f = new TerritoryAssignmentFixture(); f.Assignment(); Assert.Empty(await Read(f, filter: ActorId)); Assert.Equal(((Guid?)ActorId, (Guid?)null, false), Assert.Single(f.Store.Calls).Argument); f.NoWrites(); }
    [Fact, Trait("CaseId", "TERRITORY-ASSIGNMENT-LIST-10"), Trait("Classification", "B")]
    public async Task Admin_group_filter_with_no_match_returns_no_rows()
    { using var f = new TerritoryAssignmentFixture(); f.Assignment(); Assert.Empty(await Read(f, group: DestinationId)); Assert.Equal("ListRetailerAssignmentsAsync", Assert.Single(f.Store.Calls).Method); f.NoWrites(); }
}
