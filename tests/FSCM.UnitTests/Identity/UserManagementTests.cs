using FSCM.Application.Features.Identity;
using FSCM.Domain.Authorization;
using static FSCM.UnitTests.Identity.RecoveryFixture;

namespace FSCM.UnitTests.Identity;

[Trait("ProductionMethod", "IdentityService.CreateUserAsync(string email, string fullName, string role, string phone, string password, Guid actorUserId, CancellationToken cancellationToken)")]
public sealed class IdentityUserCreateTests
{
    [Fact, Trait("CaseId", "IDENTITY-USER-CREATE-01"), Trait("Classification", "N")]
    public async Task Local_sales_account_normalizes_contacts_and_stores_a_ready_to_use_credential()
    {
        using var f = new UserManagementFixture(); f.Created(await f.Create(password: "  " + Password + "  "));
        Assert.Equal("new@example.test", f.Store.Calls.Single(c => c.Method == "FindUserByEmailAsync").Argument); Assert.Equal("0912345678", f.Store.Calls.Single(c => c.Method == "FindUserByPhoneAsync").Argument);
    }

    [Fact, Trait("CaseId", "IDENTITY-USER-CREATE-02"), Trait("Classification", "N")]
    public async Task Retailer_account_starts_inactive_without_a_password_or_activation_ticket()
    {
        using var f = new UserManagementFixture(); f.Created(await f.Create(role: SystemRoles.Retailer, password: "not-used"), role: SystemRoles.Retailer);
    }

    [Fact, Trait("CaseId", "IDENTITY-USER-CREATE-03"), Trait("Classification", "N")]
    public async Task Custom_role_keeps_definition_identity_while_using_its_warehouse_business_role()
    {
        using var f = new UserManagementFixture(); var definition = f.Definition("WAREHOUSE_AUDIT", SystemRoles.WarehouseKeeper);
        f.Created(await f.Create(role: "warehouse_audit"), role: SystemRoles.WarehouseKeeper, definition: definition);
        Assert.Equal("warehouse_audit", f.Store.Calls.Single(c => c.Method == "FindRoleAsync").Argument);
    }

    [Fact, Trait("CaseId", "IDENTITY-USER-CREATE-04"), Trait("Classification", "A")]
    public async Task Admin_role_is_forbidden_case_insensitively_before_role_lookup()
    {
        using var f = new UserManagementFixture(); await f.Error(() => f.Create(role: "aDmIn"), "forbidden", "Không được phép tạo hoặc gán tài khoản với vai trò Quản trị viên (Admin)."); Assert.Empty(f.Store.Calls);
    }

    [Fact, Trait("CaseId", "IDENTITY-USER-CREATE-05"), Trait("Classification", "A")]
    public async Task Duplicate_normalized_email_is_rejected_before_phone_lookup()
    {
        using var f = new UserManagementFixture(); await f.Error(() => f.Create(email: " RESET@EXAMPLE.TEST "), "conflict", "A user with this email address already exists.");
        Assert.DoesNotContain(f.Store.Calls, c => c.Method == "FindUserByPhoneAsync"); f.Unchanged();
    }

    [Fact, Trait("CaseId", "IDENTITY-USER-CREATE-06"), Trait("Classification", "A")]
    public async Task Duplicate_phone_is_rejected_before_any_user_is_staged()
    {
        using var f = new UserManagementFixture(); await f.Error(() => f.Create(phone: " 0901234567 "), "conflict", "Số điện thoại đã được một tài khoản khác sử dụng."); f.Unchanged();
    }

    [Fact, Trait("CaseId", "IDENTITY-USER-CREATE-07"), Trait("Classification", "B")]
    public async Task Maximum_full_name_length_is_accepted_after_trimming()
    {
        using var f = new UserManagementFixture(); var name = new string('n', 150); f.Created(await f.Create(name: " " + name + " "), name: name);
    }

    [Fact, Trait("CaseId", "IDENTITY-USER-CREATE-08"), Trait("Classification", "B")]
    public async Task Full_name_above_maximum_is_rejected_before_store_access()
    {
        using var f = new UserManagementFixture(); await f.Error(() => f.Create(name: new string('n', 151)), "validation_error", "Full name is required and must not exceed 150 characters."); Assert.Empty(f.Store.Calls);
    }

    [Fact, Trait("CaseId", "IDENTITY-USER-CREATE-09"), Trait("Classification", "A")]
    public async Task Non_ASCII_numeric_phone_character_is_rejected_even_at_ten_characters()
    {
        using var f = new UserManagementFixture(); await f.Error(() => f.Create(phone: "091234567٧"), "validation_error", "Phone number must contain 10 digits and start with 0."); Assert.Empty(f.Store.Calls);
    }

    [Fact, Trait("CaseId", "IDENTITY-USER-CREATE-10"), Trait("Classification", "B")]
    public async Task Eleven_character_password_is_rejected_after_user_staging_but_before_credential_audit_or_save()
    {
        // AddUser occurs before ValidatePassword in the current implementation; staging is not a database commit.
        using var f = new UserManagementFixture(); var error = await Assert.ThrowsAsync<IdentityOperationException>(() => f.Create(password: "New#Pass123"));
        Assert.Equal("validation_error", error.Code); Assert.Equal(PasswordError, error.Message); var staged = Assert.Single(f.Store.AddedUsers);
        Assert.Equal("new@example.test", staged.Email); Assert.Equal("0912345678", staged.Phone); Assert.Equal("Sales", staged.Role); Assert.True(staged.IsActive);
        Assert.Empty(f.Store.AddedCredentials); Assert.Empty(f.Passwords.Hashes); Assert.Empty(f.Store.Audits); Assert.Equal(0, f.Store.Saves); Assert.Empty(f.Store.AddedAccounts); Assert.Empty(f.Store.AddedRefresh); f.Tokens();
    }

}

[Trait("ProductionMethod", "IdentityService.SetActiveStatusAsync(Guid userId, bool isActive, string? reason, Guid actorUserId, CancellationToken cancellationToken)")]
public sealed class IdentityUserStatusTests
{
    [Fact, Trait("CaseId", "IDENTITY-USER-STATUS-01"), Trait("Classification", "N")]
    public async Task Locking_account_revokes_active_sessions_and_audits_trimmed_reason_and_actor()
    {
        using var f = new UserManagementFixture(); await f.Status(false); f.StatusChanged(false);
    }

    [Fact, Trait("CaseId", "IDENTITY-USER-STATUS-02"), Trait("Classification", "N")]
    public async Task Activating_account_requires_no_reason_and_does_not_revoke_sessions()
    {
        using var f = new UserManagementFixture(); f.User.IsActive = false; f.Store.Refresh.Clear(); await f.Status(true, null); f.StatusChanged(true, before: false, reason: null);
        Assert.DoesNotContain(f.Store.Calls, c => c.Method == "GetActiveRefreshTokensAsync");
    }

    [Fact, Trait("CaseId", "IDENTITY-USER-STATUS-03"), Trait("Classification", "A")]
    public async Task Locking_without_a_reason_is_rejected_before_user_lookup()
    {
        using var f = new UserManagementFixture(); await f.Error(() => f.Status(false, "  "), "validation_error", "A reason is required when locking an account."); Assert.Empty(f.Store.Calls); f.Unchanged();
    }

    [Fact, Trait("CaseId", "IDENTITY-USER-STATUS-04"), Trait("Classification", "A")]
    public async Task Admin_account_cannot_be_modified_through_account_management_API()
    {
        using var f = new UserManagementFixture(); f.AsAdmin();
        await f.Error(() => f.Status(false), "forbidden", "Admin accounts cannot be modified through this API."); Assert.True(f.User.IsActive); Assert.Equal(Now.AddDays(-2), f.User.UpdatedAt);
    }

    [Fact, Trait("CaseId", "IDENTITY-USER-STATUS-05"), Trait("Classification", "A")]
    public async Task Unknown_user_returns_not_found_without_an_audit_or_revocation()
    {
        using var f = new UserManagementFixture(); await f.Error(() => f.Service.SetActiveStatusAsync(Guid.Parse("a1000000-0000-0000-0000-000000000002"), false, "reviewed", Actor, f.Token), "not_found", "User account was not found."); f.Unchanged();
    }

    [Fact, Trait("CaseId", "IDENTITY-USER-STATUS-06"), Trait("Classification", "A")]
    public async Task User_lookup_failure_is_propagated_without_changing_account_state()
    {
        using var f = new UserManagementFixture(); var error = new IOException("user lookup failed"); f.Store.Failure = error; f.Store.FailingMethod = "FindUserByIdAsync";
        Assert.Same(error, await Assert.ThrowsAsync<IOException>(() => f.Status(false))); f.NoWrites(); f.Unchanged();
    }

    [Fact, Trait("CaseId", "IDENTITY-USER-STATUS-07"), Trait("Classification", "A")]
    public async Task Save_failure_propagates_after_status_revocation_and_audit_were_staged()
    {
        using var f = new UserManagementFixture(); var error = new IOException("save failed"); f.Store.Failure = error; f.Store.FailingMethod = "SaveChangesAsync";
        Assert.Same(error, await Assert.ThrowsAsync<IOException>(() => f.Status(false))); f.StatusChanged(false);
    }

    [Fact, Trait("CaseId", "IDENTITY-USER-STATUS-08"), Trait("Classification", "B")]
    public async Task Two_thousand_reason_characters_are_accepted_after_trimming()
    {
        using var f = new UserManagementFixture(); var reason = new string('r', 2000); await f.Status(false, " " + reason + " "); f.StatusChanged(false, reason: reason);
    }

    [Fact, Trait("CaseId", "IDENTITY-USER-STATUS-09"), Trait("Classification", "B")]
    public async Task Two_thousand_and_one_reason_characters_are_rejected_before_lookup()
    {
        using var f = new UserManagementFixture(); await f.Error(() => f.Status(false, new string('r', 2001)), "validation_error", "The account status reason must not exceed 2000 characters."); Assert.Empty(f.Store.Calls); f.Unchanged();
    }

    [Fact, Trait("CaseId", "IDENTITY-USER-STATUS-10"), Trait("Classification", "N")]
    public async Task Repeating_activation_still_updates_timestamp_and_records_an_audit()
    {
        using var f = new UserManagementFixture(); await f.Status(true, null); f.StatusChanged(true, reason: null); Assert.DoesNotContain(f.Store.Calls, c => c.Method == "GetActiveRefreshTokensAsync");
    }

}

[Trait("ProductionMethod", "IdentityService.UpdateProfileAsync(Guid userId, string email, string fullName, Guid actorUserId, CancellationToken cancellationToken)")]
public sealed class IdentityUserProfileTests
{
    [Fact, Trait("CaseId", "IDENTITY-USER-PROFILE-01"), Trait("Classification", "N")]
    public async Task Profile_update_normalizes_identity_fields_audits_old_and_new_values_and_reloads_the_principal()
    {
        using var f = new UserManagementFixture(); f.Profiled(await f.Profile());
        Assert.Equal("other@example.test", f.Store.Calls.Single(c => c.Method == "FindUserByEmailAsync").Argument); Assert.Equal(2, f.Store.Calls.Count(c => c.Method == "FindUserByIdAsync"));
    }

    [Fact, Trait("CaseId", "IDENTITY-USER-PROFILE-02"), Trait("Classification", "N")]
    public async Task Own_normalized_email_is_not_treated_as_a_duplicate()
    {
        using var f = new UserManagementFixture(); f.Profiled(await f.Profile(email: " RESET@EXAMPLE.TEST "), email: "reset@example.test");
    }

    [Fact, Trait("CaseId", "IDENTITY-USER-PROFILE-03"), Trait("Classification", "N")]
    public async Task Inactive_non_admin_profile_can_be_edited_without_being_activated()
    {
        using var f = new UserManagementFixture(); f.User.IsActive = false; f.Store.Refresh.Clear(); f.Profiled(await f.Profile(), active: false);
    }

    [Fact, Trait("CaseId", "IDENTITY-USER-PROFILE-04"), Trait("Classification", "A")]
    public async Task Another_users_email_is_rejected_before_profile_mutation()
    {
        using var f = new UserManagementFixture(); var role = f.Store.Roles.Single(r => r.Code == SystemRoles.Sales);
        f.Store.Directory.Add(new() { Id = Guid.Parse("a7000000-0000-0000-0000-000000000001"), Email = "other@example.test", Phone = "0923456789", FullName = "Other User", Role = SystemRoles.Sales, RoleDefinitionId = role.Id, RoleDefinition = role, IdentityProvider = "Local", IsActive = true });
        await f.Error(() => f.Profile(), "conflict", "A user with this email address already exists."); f.Unchanged();
    }

    [Fact, Trait("CaseId", "IDENTITY-USER-PROFILE-05"), Trait("Classification", "A")]
    public async Task Admin_profile_is_protected_before_email_lookup()
    {
        using var f = new UserManagementFixture(); f.AsAdmin(); await f.Error(() => f.Profile(), "forbidden", "Admin accounts cannot be modified through this API."); Assert.DoesNotContain(f.Store.Calls, c => c.Method == "FindUserByEmailAsync");
    }

    [Fact, Trait("CaseId", "IDENTITY-USER-PROFILE-06"), Trait("Classification", "A")]
    public async Task Missing_profile_returns_not_found_without_saving_or_auditing()
    {
        using var f = new UserManagementFixture(); await f.Error(() => f.Service.UpdateProfileAsync(Guid.Parse("a1000000-0000-0000-0000-000000000002"), "other@example.test", "Updated User", Actor, f.Token), "not_found", "User account was not found."); f.Unchanged();
    }

    [Fact, Trait("CaseId", "IDENTITY-USER-PROFILE-07"), Trait("Classification", "A")]
    public async Task Malformed_email_is_rejected_after_manageable_user_lookup_but_before_duplicate_lookup()
    {
        using var f = new UserManagementFixture(); await f.Error(() => f.Profile(email: "not-an-email"), "validation_error", "A valid email address is required."); f.Unchanged(); Assert.Equal("FindUserByIdAsync", Assert.Single(f.Store.Calls).Method);
    }

    [Fact, Trait("CaseId", "IDENTITY-USER-PROFILE-08"), Trait("Classification", "B")]
    public async Task Maximum_trimmed_full_name_length_is_accepted()
    {
        using var f = new UserManagementFixture(); var name = new string('n', 150); f.Profiled(await f.Profile(name: " " + name + " "), name: name);
    }

    [Fact, Trait("CaseId", "IDENTITY-USER-PROFILE-09"), Trait("Classification", "B")]
    public async Task Name_above_maximum_length_is_rejected_without_changing_email()
    {
        using var f = new UserManagementFixture(); await f.Error(() => f.Profile(name: new string('n', 151)), "validation_error", "Full name is required and must not exceed 150 characters."); f.Unchanged();
    }

    [Fact, Trait("CaseId", "IDENTITY-USER-PROFILE-10"), Trait("Classification", "B")]
    public async Task Whitespace_only_name_is_rejected_without_changing_email()
    {
        using var f = new UserManagementFixture(); await f.Error(() => f.Profile(name: "  "), "validation_error", "Full name is required and must not exceed 150 characters."); f.Unchanged();
    }

}

[Trait("ProductionMethod", "IdentityService.ListUsersAsync(UserListQuery query, CancellationToken cancellationToken)")]
public sealed class IdentityUserListTests
{
    [Fact, Trait("CaseId", "IDENTITY-USER-LIST-01"), Trait("Classification", "N")]
    public async Task Search_and_role_are_trimmed_and_the_store_page_is_projected_with_its_total()
    {
        using var f = new UserManagementFixture(); var query = new UserListQuery(" SALES ", " " + RoleCode + " ", true, 1, 20, "asc"); f.Listed(await f.List(query));
        Assert.Equal(new UserListQuery("SALES", RoleCode, true, 1, 20, "asc", null, Now), f.Store.Calls.Single(c => c.Method == "ListUsersAsync").Argument);
        Assert.Equal(RoleCode, f.Store.Calls.Single(c => c.Method == "RoleExistsAsync").Argument);
    }

    [Fact, Trait("CaseId", "IDENTITY-USER-LIST-02"), Trait("Classification", "N")]
    public async Task Custom_role_code_is_projected_instead_of_its_underlying_business_role()
    {
        using var f = new UserManagementFixture(); var definition = f.Definition("SALES_AUDIT", SystemRoles.Sales); f.User.RoleDefinition = definition; f.User.RoleDefinitionId = definition.Id;
        f.Listed(await f.List(new(null, "SALES_AUDIT", null, 1, 20)), role: "SALES_AUDIT"); Assert.Equal(SystemRoles.Sales, f.User.Role);
    }

    [Fact, Trait("CaseId", "IDENTITY-USER-LIST-03"), Trait("Classification", "N")]
    public async Task Lockout_filter_and_projection_use_the_service_clock_instead_of_caller_supplied_as_of()
    {
        using var f = new UserManagementFixture(); var deadline = Now.AddMinutes(15); f.Store.Credential!.LockoutEndAt = deadline;
        f.Listed(await f.List(new(null, null, null, 1, 20, TemporarilyLocked: true, LockoutAsOf: Now.AddYears(1))), locked: deadline);
        var query = Assert.IsType<UserListQuery>(f.Store.Calls.Single(c => c.Method == "ListUsersAsync").Argument); Assert.Equal(true, query.TemporarilyLocked); Assert.Equal(Now, query.LockoutAsOf);
    }

    [Fact, Trait("CaseId", "IDENTITY-USER-LIST-04"), Trait("Classification", "A")]
    public async Task Sort_values_are_case_sensitive_and_uppercase_ASC_is_rejected_before_store_access()
    {
        using var f = new UserManagementFixture(); await f.Error(() => f.List(new(null, null, null, 1, 20, "ASC")), "validation_error", "User sort must be asc or desc."); Assert.Empty(f.Store.Calls);
    }

    [Fact, Trait("CaseId", "IDENTITY-USER-LIST-05"), Trait("Classification", "A")]
    public async Task Unregistered_role_filter_is_rejected_before_reading_users()
    {
        using var f = new UserManagementFixture(); await f.Error(() => f.List(new(null, "UNKNOWN_ROLE", null, 1, 20)), "validation_error", "Role filter is invalid."); Assert.Equal("RoleExistsAsync", Assert.Single(f.Store.Calls).Method);
    }

    [Fact, Trait("CaseId", "IDENTITY-USER-LIST-06"), Trait("Classification", "B")]
    public async Task Page_zero_is_rejected_before_store_access()
    {
        using var f = new UserManagementFixture(); await f.Error(() => f.List(new(null, null, null, 0, 20)), "validation_error", "Page must be greater than zero."); Assert.Empty(f.Store.Calls);
    }

    [Fact, Trait("CaseId", "IDENTITY-USER-LIST-07"), Trait("Classification", "B")]
    public async Task Page_size_zero_is_rejected_before_store_access()
    {
        using var f = new UserManagementFixture(); await f.Error(() => f.List(new(null, null, null, 1, 0)), "validation_error", "Page size must be between 1 and 100."); Assert.Empty(f.Store.Calls);
    }

    [Fact, Trait("CaseId", "IDENTITY-USER-LIST-08"), Trait("Classification", "B")]
    public async Task Minimum_page_size_keeps_total_count_separate_from_the_single_returned_row()
    {
        using var f = new UserManagementFixture(); f.Store.PageTotal = 3; f.Listed(await f.List(new(null, null, null, 1, 1)), size: 1, count: 3);
    }

    [Fact, Trait("CaseId", "IDENTITY-USER-LIST-09"), Trait("Classification", "B")]
    public async Task Maximum_page_size_is_forwarded_without_clamping()
    {
        using var f = new UserManagementFixture(); f.Listed(await f.List(new(null, null, null, 1, 100)), size: 100);
        var query = Assert.IsType<UserListQuery>(f.Store.Calls.Single(c => c.Method == "ListUsersAsync").Argument); Assert.Equal(100, query.PageSize);
    }

    [Fact, Trait("CaseId", "IDENTITY-USER-LIST-10"), Trait("Classification", "B")]
    public async Task Page_size_one_above_maximum_is_rejected_before_store_access()
    {
        using var f = new UserManagementFixture(); await f.Error(() => f.List(new(null, null, null, 1, 101)), "validation_error", "Page size must be between 1 and 100."); Assert.Empty(f.Store.Calls);
    }

}

[Trait("ProductionMethod", "IdentityService.UpdateRoleAsync(Guid userId, string role, Guid actorUserId, CancellationToken cancellationToken)")]
public sealed class IdentityUserRoleTests
{
    [Fact, Trait("CaseId", "IDENTITY-USER-ROLE-01"), Trait("Classification", "N")]
    public async Task Assigning_a_system_role_updates_definition_audits_and_revokes_active_sessions()
    {
        using var f = new UserManagementFixture(); var definition = f.Store.Roles.Single(r => r.Code == SystemRoles.SalesManager); await f.Role(); f.RoleChanged(definition);
    }

    [Fact, Trait("CaseId", "IDENTITY-USER-ROLE-02"), Trait("Classification", "N")]
    public async Task Case_insensitive_custom_role_lookup_uses_its_business_role_and_preserves_requested_audit_code()
    {
        using var f = new UserManagementFixture(); var definition = f.Definition("TEAM_LEAD", SystemRoles.SalesManager); await f.Role("team_lead"); f.RoleChanged(definition, "team_lead");
    }

    [Fact, Trait("CaseId", "IDENTITY-USER-ROLE-03"), Trait("Classification", "A")]
    public async Task Requested_admin_role_is_rejected_before_any_store_access()
    {
        using var f = new UserManagementFixture(); await f.Error(() => f.Role("ADMIN"), "forbidden", "Không được phép tạo hoặc gán tài khoản với vai trò Quản trị viên (Admin)."); Assert.Empty(f.Store.Calls); f.Unchanged();
    }

    [Fact, Trait("CaseId", "IDENTITY-USER-ROLE-04"), Trait("Classification", "A")]
    public async Task Existing_admin_account_cannot_be_reassigned_to_another_role()
    {
        using var f = new UserManagementFixture(); f.AsAdmin(); await f.Error(() => f.Role(), "forbidden", "Admin accounts cannot be modified through this API."); Assert.Equal(SystemRoles.Admin, f.User.Role); Assert.Equal(Now.AddDays(-2), f.User.UpdatedAt);
    }

    [Fact, Trait("CaseId", "IDENTITY-USER-ROLE-05"), Trait("Classification", "A")]
    public async Task Unknown_user_is_rejected_without_mutating_the_existing_user()
    {
        using var f = new UserManagementFixture(); await f.Error(() => f.Service.UpdateRoleAsync(Guid.Parse("a1000000-0000-0000-0000-000000000002"), SystemRoles.SalesManager, Actor, f.Token), "not_found", "User account was not found."); f.Unchanged();
    }

    [Fact, Trait("CaseId", "IDENTITY-USER-ROLE-06"), Trait("Classification", "A")]
    public async Task Unknown_role_is_rejected_before_user_lookup()
    {
        using var f = new UserManagementFixture(); await f.Error(() => f.Role("UNKNOWN_ROLE"), "validation_error", "Vai trò 'UNKNOWN_ROLE' không tồn tại trong hệ thống."); Assert.Equal("RoleExistsAsync", Assert.Single(f.Store.Calls).Method); f.Unchanged();
    }

    [Fact, Trait("CaseId", "IDENTITY-USER-ROLE-07"), Trait("Classification", "A")]
    public async Task Save_failure_propagates_with_role_audit_and_revocations_staged()
    {
        using var f = new UserManagementFixture(); var definition = f.Store.Roles.Single(r => r.Code == SystemRoles.SalesManager); var error = new IOException("save failed"); f.Store.Failure = error; f.Store.FailingMethod = "SaveChangesAsync";
        Assert.Same(error, await Assert.ThrowsAsync<IOException>(() => f.Role())); f.RoleChanged(definition);
    }

    [Fact, Trait("CaseId", "IDENTITY-USER-ROLE-08"), Trait("Classification", "A")]
    public async Task Custom_role_existence_query_failure_propagates_before_mutation()
    {
        using var f = new UserManagementFixture(); f.Definition("TEAM_LEAD", SystemRoles.SalesManager); var error = new IOException("role existence failed"); f.Store.Failure = error; f.Store.FailingMethod = "RoleExistsAsync";
        Assert.Same(error, await Assert.ThrowsAsync<IOException>(() => f.Role("TEAM_LEAD"))); f.NoWrites(); f.Unchanged(); Assert.DoesNotContain(f.Store.Calls, c => c.Method == "FindUserByIdAsync");
    }

    [Fact, Trait("CaseId", "IDENTITY-USER-ROLE-09"), Trait("Classification", "A")]
    public async Task Role_definition_query_failure_propagates_before_user_lookup()
    {
        using var f = new UserManagementFixture(); var error = new IOException("role definition failed"); f.Store.Failure = error; f.Store.FailingMethod = "FindRoleAsync";
        Assert.Same(error, await Assert.ThrowsAsync<IOException>(() => f.Role())); f.NoWrites(); f.Unchanged(); Assert.DoesNotContain(f.Store.Calls, c => c.Method == "FindUserByIdAsync");
    }

    [Fact, Trait("CaseId", "IDENTITY-USER-ROLE-10"), Trait("Classification", "B")]
    public async Task Zero_active_refresh_tokens_does_not_prevent_role_change_and_audit()
    {
        using var f = new UserManagementFixture(); f.Store.Refresh.Clear(); var definition = f.Store.Roles.Single(r => r.Code == SystemRoles.SalesManager);
        await f.Role(); f.RoleChanged(definition, hasActiveRefresh: false); Assert.Equal((UserId, Now), f.Store.Calls.Single(c => c.Method == "GetActiveRefreshTokensAsync").Argument);
    }

}

[Trait("ProductionMethod", "IdentityService.GetCurrentUserAsync(Guid userId, CancellationToken cancellationToken)")]
public sealed class IdentityUserCurrentTests
{
    [Fact, Trait("CaseId", "IDENTITY-USER-CURRENT-01"), Trait("Classification", "N")]
    public async Task Current_user_projects_linked_role_password_change_flag_and_empty_grants()
    {
        using var f = new UserManagementFixture(); f.Principal(await f.Read());
    }

    [Fact, Trait("CaseId", "IDENTITY-USER-CURRENT-02"), Trait("Classification", "N")]
    public async Task Google_only_user_without_a_credential_has_no_password_change_requirement()
    {
        using var f = new UserManagementFixture(); f.User.IdentityProvider = "Google"; f.User.GoogleSubject = "subject-001"; f.Store.Credential = null; f.Store.Accounts.Clear(); f.Principal(await f.Read(), credential: false);
    }

    [Fact, Trait("CaseId", "IDENTITY-USER-CURRENT-03"), Trait("Classification", "N")]
    public async Task Inactive_user_is_returned_as_inactive_without_a_new_activation_rule()
    {
        using var f = new UserManagementFixture(); f.User.IsActive = false; f.Store.Refresh.Clear(); f.Principal(await f.Read(), active: false);
    }

    [Fact, Trait("CaseId", "IDENTITY-USER-CURRENT-04"), Trait("Classification", "N")]
    public async Task Warehouse_keeper_scope_and_human_readable_labels_are_forwarded_as_provided_by_the_store()
    {
        using var f = new UserManagementFixture(); var definition = f.Definition("WAREHOUSE_READ", SystemRoles.WarehouseKeeper); f.User.Role = SystemRoles.WarehouseKeeper; f.User.RoleDefinition = definition; f.User.RoleDefinitionId = definition.Id;
        var warehouse = Guid.Parse("a8000000-0000-0000-0000-000000000001"); var region = Guid.Parse("a9000000-0000-0000-0000-000000000001");
        f.Store.ReadScope = new([warehouse], [region], [], []); f.Store.ReadLabels = new([new(warehouse, "WH-001", "Warehouse One")], [new(region, "HCM", "Ho Chi Minh")], [], []);
        var result = await f.Read(); f.Principal(result, role: SystemRoles.WarehouseKeeper, definitionId: definition.Id, definitionCode: "WAREHOUSE_READ", definitionName: "WAREHOUSE_READ name");
        Assert.Equal(new[] { warehouse }, result.Scope.WarehouseIds); Assert.Equal(new[] { region }, result.Scope.RegionIds); Assert.Empty(result.Scope.SalesGroupIds); Assert.Empty(result.Scope.RetailerIds);
        Assert.Equal(new ScopeLabel(warehouse, "WH-001", "Warehouse One"), Assert.Single(result.ScopeLabels.Warehouses)); Assert.Equal(new ScopeLabel(region, "HCM", "Ho Chi Minh"), Assert.Single(result.ScopeLabels.Regions));
    }

    [Fact, Trait("CaseId", "IDENTITY-USER-CURRENT-05"), Trait("Classification", "A")]
    public async Task Unknown_current_user_returns_not_found_before_credential_and_scope_queries()
    {
        using var f = new UserManagementFixture(); await f.Error(() => f.Service.GetCurrentUserAsync(Guid.Parse("a1000000-0000-0000-0000-000000000002"), f.Token), "not_found", "User account was not found."); Assert.Equal("FindUserByIdAsync", Assert.Single(f.Store.Calls).Method);
    }

    [Fact, Trait("CaseId", "IDENTITY-USER-CURRENT-06"), Trait("Classification", "A")]
    public async Task User_lookup_failure_is_propagated_without_authentication_or_writes()
    {
        using var f = new UserManagementFixture(); var error = new IOException("current user failed"); f.Store.Failure = error; f.Store.FailingMethod = "FindUserByIdAsync";
        Assert.Same(error, await Assert.ThrowsAsync<IOException>(() => f.Read())); f.NoWrites(); f.Unchanged();
    }

    [Fact, Trait("CaseId", "IDENTITY-USER-CURRENT-07"), Trait("Classification", "A")]
    public async Task Scope_lookup_failure_stops_before_labels_and_permissions_are_read()
    {
        using var f = new UserManagementFixture(); var error = new IOException("scope failed"); f.Store.Failure = error; f.Store.FailingMethod = "GetScopeAsync";
        Assert.Same(error, await Assert.ThrowsAsync<IOException>(() => f.Read())); f.NoWrites(); Assert.DoesNotContain(f.Store.Calls, c => c.Method is "GetScopeLabelsAsync" or "GetUserPermissionsAsync");
    }

    [Fact, Trait("CaseId", "IDENTITY-USER-CURRENT-08"), Trait("Classification", "B")]
    public async Task Lock_expiring_exactly_now_is_hidden_from_the_projection_without_mutating_the_credential()
    {
        using var f = new UserManagementFixture(); f.Store.Credential!.LockoutEndAt = Now; f.Principal(await f.Read()); Assert.Equal(Now, f.Store.Credential.LockoutEndAt);
    }

    [Fact, Trait("CaseId", "IDENTITY-USER-CURRENT-09"), Trait("Classification", "B")]
    public async Task Lock_expiring_one_tick_later_is_included_in_the_projection()
    {
        using var f = new UserManagementFixture(); var deadline = Now.AddTicks(1); f.Store.Credential!.LockoutEndAt = deadline; f.Principal(await f.Read(), locked: deadline); Assert.Equal(deadline, f.Store.Credential.LockoutEndAt);
    }

    [Fact, Trait("CaseId", "IDENTITY-USER-CURRENT-10"), Trait("Classification", "B")]
    public async Task Lock_expired_one_tick_ago_is_hidden_without_clearing_stored_lock_history()
    {
        using var f = new UserManagementFixture(); var deadline = Now.AddTicks(-1); f.Store.Credential!.LockoutEndAt = deadline; f.Principal(await f.Read()); Assert.Equal(deadline, f.Store.Credential.LockoutEndAt);
    }

}
