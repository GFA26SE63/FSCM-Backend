using FSCM.Application.Features.Roles;
using FSCM.Domain.Authorization;
using static FSCM.UnitTests.Roles.RoleFixture;

namespace FSCM.UnitTests.Roles;

[Trait("ProductionMethod", "RoleService.CreateRoleAsync(CreateRoleRequest request, Guid actorUserId, CancellationToken ct)")]
public sealed class CreateRoleTests
{
    [Fact, Trait("CaseId", "ROLE-CREATEROLE-01"), Trait("Classification", "N")]
    public async Task Selected_screens_are_canonicalized_and_shared_APIs_are_granted_once()
    {
        using var f = new RoleFixture(); f.Mapping("warehouse-outbound", "api:PickingLists.Scan"); f.Mapping("mobile-wk-picking", "api:PickingLists.Scan");
        var result = await f.Create(new(" NEW ", " New role ", " New description ", BaseRole: SystemRoles.WarehouseKeeper,
            SelectedScreenCodes: ["WAREHOUSE-OUTBOUND", "mobile-wk-picking", "warehouse-outbound", "unknown", "api:WarehouseDocuments.Factory", null!]));
        f.Created(result, ["api:PickingLists.Scan", "mobile-wk-picking", "warehouse-outbound"]);
        Assert.Equal(SystemRoles.WarehouseKeeper, f.Store.Calls.Single(c => c.Method == "GetScreenApiMappingsAsync").Argument);
    }

    [Fact, Trait("CaseId", "ROLE-CREATEROLE-02"), Trait("Classification", "N")]
    public async Task Retailer_gift_grants_use_its_persisted_mapping_without_staff_or_orphan_APIs()
    {
        using var f = new RoleFixture(); f.Mapping("mobile-rt-gifts", "api:LoyaltyRedemptions.Create", SystemRoles.Retailer); f.Mapping("mobile-rt-gifts", "api:LoyaltyRedemptionWorkflow.Complete", SystemRoles.Retailer);
        f.Mapping("mobile-rt-gifts", "api:LoyaltyRedemptionWorkflow.Approve", SystemRoles.Operator);
        var result = await f.Create(new("NEW", "New role", "New description", ["mobile-rt-gifts", "api:LoyaltyRedemptionWorkflow.Approve", "api:LoyaltyRedemptionWorkflow.Deliver"], SystemRoles.Retailer));
        f.Created(result, ["api:LoyaltyRedemptionWorkflow.Complete", "api:LoyaltyRedemptions.Create", "mobile-rt-gifts"], business: SystemRoles.Retailer);
    }

    [Fact, Trait("CaseId", "ROLE-CREATEROLE-03"), Trait("Classification", "N")]
    public async Task Explicit_persisted_stocktake_review_mapping_is_accepted_without_a_role_ceiling()
    {
        using var f = new RoleFixture(); f.Mapping("stocktakes", "api:Stocktakes.Approve"); f.Mapping("stocktakes", "api:Stocktakes.SaveCounts");
        var result = await f.Create(new("NEW", "New role", "New description", ["stocktakes", "api:Stocktakes.Reject"], SystemRoles.WarehouseKeeper));
        f.Created(result, ["api:Stocktakes.Approve", "api:Stocktakes.SaveCounts", "stocktakes"]);
    }

    [Fact, Trait("CaseId", "ROLE-CREATEROLE-04"), Trait("Classification", "A")]
    public async Task Admin_business_scope_is_rejected_before_checking_code_uniqueness()
    {
        using var f = new RoleFixture(); var error = await Assert.ThrowsAsync<ArgumentException>(() => f.Create(new("CUSTOM", "Name", null, BaseRole: SystemRoles.Admin))); Assert.Equal("Phạm vi nghiệp vụ phải là vai trò hệ thống không phải Admin.", error.Message); f.NoWrites(1); Assert.Single(f.Store.Calls);
    }

    [Fact, Trait("CaseId", "ROLE-CREATEROLE-05"), Trait("Classification", "A")]
    public async Task Reserved_admin_code_is_rejected_case_insensitively()
    {
        using var f = new RoleFixture(); var error = await Assert.ThrowsAsync<InvalidOperationException>(() => f.Create(new("aDmIn", "Name", null, BaseRole: SystemRoles.Sales))); Assert.Equal("Không thể tạo hoặc trùng với vai trò Quản trị viên (Admin).", error.Message); f.NoWrites(1);
    }

    [Fact, Trait("CaseId", "ROLE-CREATEROLE-06"), Trait("Classification", "A")]
    public async Task Existing_code_is_rejected_case_insensitively_after_trimming()
    {
        using var f = new RoleFixture(); f.Seed("new"); var error = await Assert.ThrowsAsync<InvalidOperationException>(() => f.Create()); Assert.Equal("Mã vai trò 'NEW' đã tồn tại trong hệ thống.", error.Message); f.NoWrites(1); Assert.Equal("NEW", f.Store.Calls.Last().Argument);
    }

    [Fact, Trait("CaseId", "ROLE-CREATEROLE-07"), Trait("Classification", "B")]
    public async Task Code_at_50_characters_is_accepted_after_trimming()
    {
        using var f = new RoleFixture(); var code = new string('c', 50);
        f.Created(await f.Create(new(" " + code + " ", "New role", "New description", BaseRole: SystemRoles.WarehouseKeeper, SelectedScreenCodes: [])), [], code);
    }

    [Fact, Trait("CaseId", "ROLE-CREATEROLE-08"), Trait("Classification", "B")]
    public async Task Code_at_51_characters_is_rejected_before_store_lookup()
    {
        using var f = new RoleFixture(); var error = await Assert.ThrowsAsync<ArgumentException>(() => f.Create(new(new string('c', 51), "Name", null))); Assert.Equal("Mã vai trò không được vượt quá 50 ký tự.", error.Message); f.NoWrites(1); Assert.Single(f.Store.Calls);
    }

    [Fact, Trait("CaseId", "ROLE-CREATEROLE-09"), Trait("Classification", "B")]
    public async Task Name_at_101_characters_is_rejected_before_store_lookup()
    {
        using var f = new RoleFixture(); var error = await Assert.ThrowsAsync<ArgumentException>(() => f.Create(new("CODE", new string('n', 101), null))); Assert.Equal("Tên vai trò không được vượt quá 100 ký tự.", error.Message); f.NoWrites(1);
    }

    [Fact, Trait("CaseId", "ROLE-CREATEROLE-10"), Trait("Classification", "B")]
    public async Task Description_at_501_characters_is_rejected_before_store_lookup()
    {
        using var f = new RoleFixture(); var error = await Assert.ThrowsAsync<ArgumentException>(() => f.Create(new("CODE", "Name", new string('d', 501)))); Assert.Equal("Mô tả không được vượt quá 500 ký tự.", error.Message); f.NoWrites(1);
    }

}

[Trait("ProductionMethod", "RoleService.UpdateRoleAsync(Guid roleId, UpdateRoleRequest request, Guid actorUserId, CancellationToken ct)")]
public sealed class UpdateRoleTests
{
    [Fact, Trait("CaseId", "ROLE-UPDATEROLE-01"), Trait("Classification", "N")]
    public async Task Inbound_selection_removes_outbound_grants_but_keeps_shared_inbound_APIs()
    {
        using var f = new RoleFixture(); var row = f.Seed(permissions: ["api:PickingLists.Scan", "api:WarehouseDocuments.PrepareCartons", "warehouse-outbound"]);
        f.Mapping("warehouse-inbound", "api:WarehouseDocuments.Factory"); f.Mapping("warehouse-inbound", "api:WarehouseDocuments.Scan"); f.Mapping("warehouse-outbound", "api:PickingLists.Scan");
        var result = await f.Update(new(" New role ", " New description ", ["warehouse-inbound", "api:PickingLists.Scan", "api:WarehouseDocuments.PrepareCartons"]));
        f.Updated(result, row, ["api:WarehouseDocuments.Factory", "api:WarehouseDocuments.Scan", "warehouse-inbound"], oldPermissions: ["api:PickingLists.Scan", "api:WarehouseDocuments.PrepareCartons", "warehouse-outbound"]);
    }

    [Fact, Trait("CaseId", "ROLE-UPDATEROLE-02"), Trait("Classification", "N")]
    public async Task Admin_profile_changes_preserve_every_existing_permission_without_querying_mappings()
    {
        using var f = new RoleFixture(); var keys = SystemPermissionKeys.All.OrderBy(k => k).ToArray(); var row = f.Seed(SystemRoles.Admin, business: SystemRoles.Admin, system: true, permissions: keys);
        var original = row.Permissions.ToArray(); var result = await f.Update(new("New role", "New description", SelectedScreenCodes: []));
        f.Updated(result, row, keys, oldPermissions: keys, admin: true); Assert.True(row.IsSystem); Assert.Equal(SystemRoles.Admin, row.Code);
        Assert.Equal(original, row.Permissions); Assert.All(row.Permissions, p => Assert.Equal(Now.AddDays(-3), p.CreatedAt)); Assert.DoesNotContain(f.Store.Calls, c => c.Method == "GetScreenApiMappingsAsync");
    }

    [Fact, Trait("CaseId", "ROLE-UPDATEROLE-03"), Trait("Classification", "A")]
    public async Task Missing_role_is_rejected_inside_the_transaction()
    {
        using var f = new RoleFixture(); var error = await Assert.ThrowsAsync<KeyNotFoundException>(() => f.Update()); Assert.Equal("Không tìm thấy vai trò cần chỉnh sửa.", error.Message); f.NoWrites(1);
    }

    [Fact, Trait("CaseId", "ROLE-UPDATEROLE-04"), Trait("Classification", "A")]
    public async Task Blank_name_does_not_mutate_the_existing_role()
    {
        using var f = new RoleFixture(); var row = f.Seed(permissions: ["dashboard"]); var error = await Assert.ThrowsAsync<ArgumentException>(() => f.Update(new("  ", null))); Assert.Equal("Tên vai trò không được để trống.", error.Message); f.NoWrites(1); Assert.Equal("Old role", row.Name); Assert.Equal(Now.AddDays(-3), row.UpdatedAt); Assert.Equal("dashboard", Assert.Single(row.Permissions).PermissionKey);
    }

    [Fact, Trait("CaseId", "ROLE-UPDATEROLE-05"), Trait("Classification", "A")]
    public async Task Mapping_failure_propagates_after_profile_fields_are_staged_but_before_audit()
    {
        using var f = new RoleFixture(); var row = f.Seed(permissions: ["dashboard"]); var failure = new IOException("role provider failed"); f.Store.FailingMethod = "GetScreenApiMappingsAsync"; f.Store.Failure = failure; Assert.Same(failure, await Assert.ThrowsAsync<IOException>(() => f.Update())); f.NoWrites(1); Assert.Equal("New role", row.Name); Assert.Equal("New description", row.Description); Assert.Equal(Now, row.UpdatedAt); Assert.Equal("dashboard", Assert.Single(row.Permissions).PermissionKey); Assert.Equal(0, f.Store.Completed);
    }

    [Fact, Trait("CaseId", "ROLE-UPDATEROLE-06"), Trait("Classification", "B")]
    public async Task Name_at_100_characters_is_saved_after_trimming()
    {
        using var f = new RoleFixture(); var row = f.Seed(permissions: ["dashboard"]); var name = new string('n', 100);
        f.Updated(await f.Update(new(" " + name + " ", "New description", SelectedScreenCodes: [])), row, [], name);
    }

    [Fact, Trait("CaseId", "ROLE-UPDATEROLE-07"), Trait("Classification", "B")]
    public async Task Name_one_character_over_limit_is_rejected_without_mutation()
    {
        using var f = new RoleFixture(); var row = f.Seed(); var error = await Assert.ThrowsAsync<ArgumentException>(() => f.Update(new(new string('n', 101), null))); Assert.Equal("Tên vai trò không được vượt quá 100 ký tự.", error.Message); f.NoWrites(1); Assert.Equal("Old role", row.Name); Assert.Equal(Now.AddDays(-3), row.UpdatedAt);
    }

    [Fact, Trait("CaseId", "ROLE-UPDATEROLE-08"), Trait("Classification", "B")]
    public async Task Description_one_character_over_limit_is_rejected_without_mutation()
    {
        using var f = new RoleFixture(); var row = f.Seed(); var error = await Assert.ThrowsAsync<ArgumentException>(() => f.Update(new("New role", new string('d', 501)))); Assert.Equal("Mô tả không được vượt quá 500 ký tự.", error.Message); f.NoWrites(1); Assert.Equal("Old description", row.Description); Assert.Equal(Now.AddDays(-3), row.UpdatedAt);
    }

    [Fact, Trait("CaseId", "ROLE-UPDATEROLE-09"), Trait("Classification", "B")]
    public async Task Explicit_zero_selected_screens_overrides_stale_permissions_and_clears_grants()
    {
        using var f = new RoleFixture(); var row = f.Seed(permissions: ["dashboard"]); f.Mapping("warehouse-outbound", "api:PickingLists.Scan");
        f.Updated(await f.Update(new("New role", "  ", ["warehouse-outbound", "api:PickingLists.Scan"], [])), row, [], description: null);
    }

    [Fact, Trait("CaseId", "ROLE-UPDATEROLE-10"), Trait("Classification", "B")]
    public async Task One_remaining_screen_preserves_the_API_shared_with_a_removed_screen()
    {
        using var f = new RoleFixture(); var row = f.Seed(permissions: ["api:PickingLists.Scan", "mobile-wk-picking", "warehouse-outbound"]);
        f.Mapping("warehouse-outbound", "api:PickingLists.Scan"); f.Mapping("mobile-wk-picking", "api:PickingLists.Scan");
        f.Updated(await f.Update(new("New role", "New description", SelectedScreenCodes: ["mobile-wk-picking"])), row, ["api:PickingLists.Scan", "mobile-wk-picking"],
            oldPermissions: ["api:PickingLists.Scan", "mobile-wk-picking", "warehouse-outbound"]);
    }

}

[Trait("ProductionMethod", "RoleService.DeleteRoleAsync(Guid roleId, Guid actorUserId, CancellationToken ct)")]
public sealed class DeleteRoleTests
{
    [Fact, Trait("CaseId", "ROLE-DELETEROLE-01"), Trait("Classification", "N")]
    public async Task Custom_role_is_audited_and_removed_without_touching_other_roles()
    {
        using var f = new RoleFixture(); var row = f.Seed(permissions: ["orders"]); var other = f.Seed("OTHER"); await f.Delete(); f.Deleted(row, ["orders"]); Assert.Same(other, Assert.Single(f.Store.Roles)); Assert.Equal("Old role", other.Name);
    }

    [Fact, Trait("CaseId", "ROLE-DELETEROLE-02"), Trait("Classification", "N")]
    public async Task Users_of_another_custom_role_with_the_same_business_scope_do_not_block_deletion()
    {
        using var f = new RoleFixture(); var row = f.Seed(business: SystemRoles.Sales, permissions: ["orders"]); f.Seed("OTHER", business: SystemRoles.Sales); f.Store.Users.Add(("OTHER", true));
        await f.Delete(); f.Deleted(row, ["orders"]); Assert.Single(f.Store.Users); Assert.Equal("CUSTOM", f.Store.Calls.Single(c => c.Method == "HasUsersAssignedAsync").Argument);
    }

    [Fact, Trait("CaseId", "ROLE-DELETEROLE-03"), Trait("Classification", "A")]
    public async Task Missing_role_is_reported_before_usage_lookup()
    {
        using var f = new RoleFixture(); var error = await Assert.ThrowsAsync<KeyNotFoundException>(f.Delete); Assert.Equal("Không tìm thấy vai trò cần xóa.", error.Message); f.NoWrites(0); Assert.Single(f.Store.Calls);
    }

    [Fact, Trait("CaseId", "ROLE-DELETEROLE-04"), Trait("Classification", "A")]
    public async Task System_role_is_protected_before_checking_assigned_users()
    {
        using var f = new RoleFixture(); var row = f.Seed(SystemRoles.Operator, business: SystemRoles.Operator, system: true); var error = await Assert.ThrowsAsync<InvalidOperationException>(f.Delete); Assert.Equal("Không thể xóa vai trò hệ thống.", error.Message); f.NoWrites(0); Assert.Contains(row, f.Store.Roles); Assert.Single(f.Store.Calls);
    }

    [Fact, Trait("CaseId", "ROLE-DELETEROLE-05"), Trait("Classification", "A")]
    public async Task Role_lookup_failure_propagates_without_deletion()
    {
        using var f = new RoleFixture(); var row = f.Seed(); var failure = new IOException("role provider failed"); f.Store.FailingMethod = "FindByIdAsync"; f.Store.Failure = failure; Assert.Same(failure, await Assert.ThrowsAsync<IOException>(f.Delete)); f.NoWrites(); Assert.Contains(row, f.Store.Roles);
    }

    [Fact, Trait("CaseId", "ROLE-DELETEROLE-06"), Trait("Classification", "A")]
    public async Task Usage_lookup_failure_propagates_before_audit_or_deletion()
    {
        using var f = new RoleFixture(); var row = f.Seed(); var failure = new IOException("role provider failed"); f.Store.FailingMethod = "HasUsersAssignedAsync"; f.Store.Failure = failure; Assert.Same(failure, await Assert.ThrowsAsync<IOException>(f.Delete)); f.NoWrites(); Assert.Contains(row, f.Store.Roles);
    }

    [Fact, Trait("CaseId", "ROLE-DELETEROLE-07"), Trait("Classification", "A")]
    public async Task Save_failure_propagates_after_in_memory_removal_and_audit()
    {
        using var f = new RoleFixture(); var row = f.Seed(permissions: ["orders"]); var failure = new IOException("role provider failed"); f.Store.FailingMethod = "SaveChangesAsync"; f.Store.Failure = failure; Assert.Same(failure, await Assert.ThrowsAsync<IOException>(f.Delete)); f.Deleted(row, ["orders"]);
    }

    [Fact, Trait("CaseId", "ROLE-DELETEROLE-08"), Trait("Classification", "A")]
    public async Task Cancelled_request_is_forwarded_to_the_initial_store_lookup()
    {
        using var f = new RoleFixture(); var row = f.Seed(); f.Cancel(); var error = await Assert.ThrowsAnyAsync<OperationCanceledException>(f.Delete);
        Assert.Equal(f.Token, error.CancellationToken); f.NoWrites(); Assert.Contains(row, f.Store.Roles); Assert.Single(f.Store.Calls);
    }

    [Fact, Trait("CaseId", "ROLE-DELETEROLE-09"), Trait("Classification", "B")]
    public async Task Role_with_zero_permissions_and_zero_users_can_be_removed()
    {
        using var f = new RoleFixture(); var row = f.Seed(); await f.Delete(); f.Deleted(row, []); Assert.Empty(f.Store.Roles);
    }

    [Fact, Trait("CaseId", "ROLE-DELETEROLE-10"), Trait("Classification", "B")]
    public async Task One_inactive_assigned_user_is_enough_to_block_deletion()
    {
        using var f = new RoleFixture(); var row = f.Seed(); f.Store.Users.Add(("custom", false)); var error = await Assert.ThrowsAsync<InvalidOperationException>(f.Delete); Assert.Equal("Không thể xóa vai trò 'Old role' vì đang có người dùng được gán vai trò này. Hãy chuyển vai trò của người dùng trước khi xóa.", error.Message); f.NoWrites(0); Assert.Contains(row, f.Store.Roles); Assert.Single(f.Store.Users);
    }

}
