using FSCM.Domain.Authorization;
using static FSCM.UnitTests.Roles.RoleFixture;

namespace FSCM.UnitTests.Roles;

[Trait("ProductionMethod", "RoleService.GetRoleByIdAsync(Guid roleId, CancellationToken ct)")]
public sealed class GetRoleByIdTests
{
    [Fact, Trait("CaseId", "ROLE-GETROLEBYID-01"), Trait("Classification", "N")]
    public async Task Custom_role_projects_its_identity_timestamps_and_sorted_permissions()
    {
        using var f = new RoleFixture(); var row = f.Seed(permissions: ["orders", "dashboard"]); var original = row.Permissions.ToArray();
        var result = await f.Read(); f.Details(result, row, ["dashboard", "orders"]); Assert.Equal("CUSTOM", result.Code); Assert.Equal("Old role", result.Name); Assert.Equal("Old description", result.Description);
        Assert.Equal(Now.AddDays(-20), result.CreatedAt); Assert.Equal(Now.AddDays(-3), result.UpdatedAt); Assert.Equal(original, row.Permissions); f.NoWrites();
        Assert.Equal(new[] { "FindByIdAsync", "CountUsersAssignedAsync" }, f.Store.Calls.Select(c => c.Method)); Assert.Equal(RoleId, f.Store.Calls[0].Argument); Assert.Equal("CUSTOM", f.Store.Calls[1].Argument);
    }

    [Fact, Trait("CaseId", "ROLE-GETROLEBYID-02"), Trait("Classification", "N")]
    public async Task System_role_remains_identifiable_without_running_permission_reconstruction()
    {
        using var f = new RoleFixture(); var row = f.Seed(SystemRoles.Operator, business: SystemRoles.Operator, system: true, permissions: ["reports"]);
        var result = await f.Read(); f.Details(result, row, ["reports"]); Assert.True(result.IsSystem); Assert.Equal(SystemRoles.Operator, result.Code); Assert.Equal(SystemRoles.Operator, result.BaseRole); f.NoWrites();
    }

    [Fact, Trait("CaseId", "ROLE-GETROLEBYID-03"), Trait("Classification", "N")]
    public async Task Custom_manager_role_counts_users_by_definition_code_including_inactive_accounts()
    {
        using var f = new RoleFixture(); var row = f.Seed("AREA_LEAD", business: SystemRoles.SalesManager, permissions: ["orders"]); f.Store.Users.AddRange([("AREA_LEAD", true), ("area_lead", false), (SystemRoles.SalesManager, true)]);
        var result = await f.Read(); f.Details(result, row, ["orders"], 2); Assert.Equal("AREA_LEAD", result.Code); Assert.Equal(SystemRoles.SalesManager, result.BaseRole); Assert.Equal("AREA_LEAD", f.Store.Calls.Last().Argument); f.NoWrites();
    }

    [Fact, Trait("CaseId", "ROLE-GETROLEBYID-04"), Trait("Classification", "N")]
    public async Task Stored_API_grant_is_returned_even_after_its_screen_mapping_is_removed()
    {
        using var f = new RoleFixture(); var row = f.Seed(permissions: ["api:PickingLists.Scan"]); Assert.Empty(f.Store.Mappings);
        var result = await f.Read(); f.Details(result, row, ["api:PickingLists.Scan"]); Assert.Equal("api:PickingLists.Scan", Assert.Single(row.Permissions).PermissionKey); f.NoWrites(); Assert.DoesNotContain(f.Store.Calls, c => c.Method == "GetScreenApiMappingsAsync");
    }

    [Fact, Trait("CaseId", "ROLE-GETROLEBYID-05"), Trait("Classification", "A")]
    public async Task Unknown_role_throws_before_user_count_lookup()
    {
        using var f = new RoleFixture(); var error = await Assert.ThrowsAsync<KeyNotFoundException>(() => f.Read()); Assert.Equal("Không tìm thấy vai trò với ID đã cung cấp.", error.Message); f.NoWrites(); Assert.Single(f.Store.Calls);
    }

    [Fact, Trait("CaseId", "ROLE-GETROLEBYID-06"), Trait("Classification", "A")]
    public async Task Role_lookup_failure_is_preserved()
    {
        using var f = new RoleFixture(); var failure = new IOException("role read failed"); f.Store.FailingMethod = "FindByIdAsync"; f.Store.Failure = failure; Assert.Same(failure, await Assert.ThrowsAsync<IOException>(() => f.Read())); f.NoWrites();
    }

    [Fact, Trait("CaseId", "ROLE-GETROLEBYID-07"), Trait("Classification", "A")]
    public async Task User_count_failure_is_preserved_without_changing_the_role()
    {
        using var f = new RoleFixture(); var row = f.Seed(); var failure = new IOException("role read failed"); f.Store.FailingMethod = "CountUsersAssignedAsync"; f.Store.Failure = failure; Assert.Same(failure, await Assert.ThrowsAsync<IOException>(() => f.Read())); f.NoWrites(); Assert.Equal("Old role", row.Name); Assert.Equal(Now.AddDays(-3), row.UpdatedAt);
    }

    [Fact, Trait("CaseId", "ROLE-GETROLEBYID-08"), Trait("Classification", "A")]
    public async Task Cancellation_reaches_the_initial_lookup_with_the_same_token()
    {
        using var f = new RoleFixture(); f.Seed(); f.Cancel(); var error = await Assert.ThrowsAnyAsync<OperationCanceledException>(() => f.Read()); Assert.Equal(f.Token, error.CancellationToken); f.NoWrites(); Assert.Single(f.Store.Calls);
    }

    [Fact, Trait("CaseId", "ROLE-GETROLEBYID-09"), Trait("Classification", "B")]
    public async Task Role_with_zero_permissions_and_zero_users_returns_empty_grants_and_zero_count()
    {
        using var f = new RoleFixture(); var row = f.Seed(); row.Description = null; f.Details(await f.Read(), row, []); Assert.Null(row.Description); f.NoWrites();
    }

    [Fact, Trait("CaseId", "ROLE-GETROLEBYID-10"), Trait("Classification", "B")]
    public async Task Exactly_one_permission_and_one_assigned_user_are_projected_without_loss()
    {
        using var f = new RoleFixture(); var row = f.Seed(permissions: ["orders"]); f.Store.Users.Add(("CUSTOM", true)); var result = await f.Read(); f.Details(result, row, ["orders"], 1); Assert.Single(result.Permissions); f.NoWrites();
    }

}

[Trait("ProductionMethod", "RoleService.ListRolesAsync(string? search, CancellationToken ct)")]
public sealed class ListRolesTests
{
    [Fact, Trait("CaseId", "ROLE-LISTROLES-01"), Trait("Classification", "N")]
    public async Task Admin_system_and_custom_priority_precedes_alphabetical_role_names()
    {
        using var f = new RoleFixture(); var custom = f.Seed("CUSTOM", "A custom"); var system = f.Seed(SystemRoles.Operator, "B operator", SystemRoles.Operator, true); var admin = f.Seed(SystemRoles.Admin, "Z admin", SystemRoles.Admin, true);
        var rows = await f.List(); Assert.Equal(new[] { admin.Id, system.Id, custom.Id }, rows.Select(r => r.Id)); Assert.Equal(new[] { "Z admin", "B operator", "A custom" }, rows.Select(r => r.Name)); f.NoWrites();
    }

    [Fact, Trait("CaseId", "ROLE-LISTROLES-02"), Trait("Classification", "N")]
    public async Task Names_order_roles_within_the_same_custom_tier()
    {
        using var f = new RoleFixture(); var z = f.Seed("Z", "Zulu"); var a = f.Seed("A", "Alpha"); var m = f.Seed("M", "Middle");
        Assert.Equal(new[] { a.Id, m.Id, z.Id }, (await f.List()).Select(r => r.Id)); f.NoWrites();
    }

    [Fact, Trait("CaseId", "ROLE-LISTROLES-03"), Trait("Classification", "N")]
    public async Task Summary_projects_all_fields_and_sorts_permission_keys_without_mutating_storage()
    {
        using var f = new RoleFixture(); var role = f.Seed(permissions: ["orders", "dashboard"]); var original = role.Permissions.ToArray(); var row = Assert.Single(await f.List());
        Assert.Equal(RoleId, row.Id); Assert.Equal("CUSTOM", row.Code); Assert.Equal("Old role", row.Name); Assert.Equal("Old description", row.Description); Assert.False(row.IsSystem); Assert.Equal(SystemRoles.WarehouseKeeper, row.BaseRole);
        Assert.Equal(Now.AddDays(-20), row.CreatedAt); Assert.Equal(Now.AddDays(-3), row.UpdatedAt); Assert.Equal(new[] { "dashboard", "orders" }, row.Permissions); Assert.Equal(0, row.UserCount); Assert.Equal(original, role.Permissions); f.NoWrites();
    }

    [Fact, Trait("CaseId", "ROLE-LISTROLES-04"), Trait("Classification", "N")]
    public async Task Counts_include_inactive_users_of_the_definition_and_exclude_other_role_codes()
    {
        using var f = new RoleFixture(); f.Seed("TEAM", business: SystemRoles.Sales); f.Store.Users.AddRange([("TEAM", true), ("team", false), (SystemRoles.Sales, true)]);
        var row = Assert.Single(await f.List()); Assert.Equal("TEAM", row.Code); Assert.Equal(SystemRoles.Sales, row.BaseRole); Assert.Equal(2, row.UserCount); f.NoWrites();
    }

    [Fact, Trait("CaseId", "ROLE-LISTROLES-05"), Trait("Classification", "N")]
    public async Task Raw_search_is_forwarded_and_the_provider_filtered_result_is_projected()
    {
        using var f = new RoleFixture(); var selected = f.Seed("CUSTOM", "North team"); f.Seed("OTHER", "South team");
        var row = Assert.Single(await f.List(" nOrTh ")); Assert.Equal(selected.Id, row.Id); Assert.Equal("North team", row.Name); Assert.Equal(" nOrTh ", Assert.Single(f.Store.Calls).Argument); f.NoWrites();
    }

    [Fact, Trait("CaseId", "ROLE-LISTROLES-06"), Trait("Classification", "N")]
    public async Task Read_preserves_stored_API_grants_instead_of_rebuilding_from_current_mapping()
    {
        using var f = new RoleFixture(); f.Seed(permissions: ["api:PickingLists.Scan"]); var row = Assert.Single(await f.List()); Assert.Equal(new[] { "api:PickingLists.Scan" }, row.Permissions); f.NoWrites(); Assert.Single(f.Store.Calls);
    }

    [Fact, Trait("CaseId", "ROLE-LISTROLES-07"), Trait("Classification", "A")]
    public async Task Provider_failure_is_preserved_without_writes()
    {
        using var f = new RoleFixture(); var failure = new IOException("role read failed"); f.Store.FailingMethod = "ListRolesAsync"; f.Store.Failure = failure; Assert.Same(failure, await Assert.ThrowsAsync<IOException>(() => f.List())); f.NoWrites();
    }

    [Fact, Trait("CaseId", "ROLE-LISTROLES-08"), Trait("Classification", "A")]
    public async Task Cancelled_list_forwards_the_request_token_to_the_provider()
    {
        using var f = new RoleFixture(); f.Cancel(); var error = await Assert.ThrowsAnyAsync<OperationCanceledException>(() => f.List()); Assert.Equal(f.Token, error.CancellationToken); f.NoWrites(); Assert.Single(f.Store.Calls);
    }

    [Fact, Trait("CaseId", "ROLE-LISTROLES-09"), Trait("Classification", "B")]
    public async Task Zero_matching_roles_returns_an_empty_list()
    {
        using var f = new RoleFixture(); f.Seed(); Assert.Empty(await f.List("absent")); f.NoWrites(); Assert.Equal("absent", Assert.Single(f.Store.Calls).Argument);
    }

    [Fact, Trait("CaseId", "ROLE-LISTROLES-10"), Trait("Classification", "B")]
    public async Task One_role_with_zero_grants_and_users_is_kept_in_the_output()
    {
        using var f = new RoleFixture(); var role = f.Seed(); role.Description = null; var row = Assert.Single(await f.List()); Assert.Equal(RoleId, row.Id); Assert.Null(row.Description); Assert.Empty(row.Permissions); Assert.Equal(0, row.UserCount); f.NoWrites();
    }

}
