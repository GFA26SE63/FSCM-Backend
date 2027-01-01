using FSCM.Application.Features.Identity;
using static FSCM.UnitTests.Identity.RecoveryFixture;

namespace FSCM.UnitTests.Identity;

[Trait("ProductionMethod", "IdentityService.ActivateAsync(string rawToken, string password, CancellationToken cancellationToken)")]
public sealed class IdentityActivateTests
{
    [Fact, Trait("CaseId", "IDENTITY-ACTIVATE-01"), Trait("Classification", "N")]
    public async Task Activation_creates_a_missing_local_credential_consumes_token_and_activates_user()
    {
        using var f = new RecoveryFixture(activation: true); f.Store.Credential = null; await f.Activate(); f.PasswordUpdated(created: true);
        Assert.True(f.User.IsActive); Assert.Equal(Now, f.User.UpdatedAt); Assert.Null(f.Active.RevokedAt); Assert.Empty(f.Passwords.Verifications);
    }

    [Fact, Trait("CaseId", "IDENTITY-ACTIVATE-02"), Trait("Classification", "N")]
    public async Task Existing_credential_is_reused_and_password_lock_state_is_cleared()
    {
        using var f = new RecoveryFixture(activation: true); f.Credential.LockoutEndAt = Now.AddMinutes(15);
        await f.Activate("  " + Password + "  "); f.PasswordUpdated(); Assert.Same(f.Credential, f.Store.Credential); Assert.True(f.User.IsActive); Assert.Equal(Now, f.User.UpdatedAt); Assert.Null(f.Active.RevokedAt);
    }

    [Fact, Trait("CaseId", "IDENTITY-ACTIVATE-03"), Trait("Classification", "A")]
    public async Task Unknown_activation_token_is_rejected_before_user_lookup()
    {
        using var f = new RecoveryFixture(activation: true); f.Store.Accounts.Clear(); await f.Error(() => f.Activate(), "invalid_token", "The token is invalid or has expired."); f.NoWrites(); f.NoCredentialsChanged(); Assert.DoesNotContain(f.Store.Calls, c => c.Method == "FindUserByIdAsync");
    }

    [Fact, Trait("CaseId", "IDENTITY-ACTIVATE-04"), Trait("Classification", "A")]
    public async Task Consumed_activation_token_cannot_be_used_again()
    {
        using var f = new RecoveryFixture(activation: true); f.Account.ConsumedAt = Now.AddMinutes(-1); await f.Error(() => f.Activate(), "invalid_token", "The token is invalid or has expired."); f.NoWrites(); Assert.Equal(Now.AddMinutes(-1), f.Account.ConsumedAt); Assert.False(f.User.IsActive);
    }

    [Fact, Trait("CaseId", "IDENTITY-ACTIVATE-05"), Trait("Classification", "A")]
    public async Task Nonlocal_account_is_rejected_without_hashing_a_password()
    {
        using var f = new RecoveryFixture(activation: true); f.User.IdentityProvider = "Google"; f.Store.Credential = null;
        await f.Error(() => f.Activate(), "invalid_token", "The token is invalid or has expired."); f.NoWrites(); Assert.Null(f.Account.ConsumedAt); Assert.False(f.User.IsActive);
    }

    [Fact, Trait("CaseId", "IDENTITY-ACTIVATE-06"), Trait("Classification", "A")]
    public async Task User_disappearing_after_token_read_is_rejected_before_credential_lookup()
    {
        using var f = new RecoveryFixture(activation: true); f.Store.User = null;
        await f.Error(() => f.Activate(), "invalid_token", "The token is invalid or has expired."); f.NoWrites(); Assert.DoesNotContain(f.Store.Calls, c => c.Method == "FindCredentialAsync");
    }

    [Fact, Trait("CaseId", "IDENTITY-ACTIVATE-07"), Trait("Classification", "B")]
    public async Task Token_expiring_at_the_exact_current_instant_is_invalid()
    {
        using var f = new RecoveryFixture(activation: true); f.Account.ExpiresAt = Now;
        await f.Error(() => f.Activate(), "invalid_token", "The token is invalid or has expired."); f.NoWrites(); f.NoCredentialsChanged(); Assert.False(f.User.IsActive);
    }

    [Fact, Trait("CaseId", "IDENTITY-ACTIVATE-08"), Trait("Classification", "B")]
    public async Task Token_expiring_one_tick_later_is_still_usable()
    {
        using var f = new RecoveryFixture(activation: true); f.Account.ExpiresAt = Now.AddTicks(1); await f.Activate(); f.PasswordUpdated(); Assert.True(f.User.IsActive);
    }

    [Fact, Trait("CaseId", "IDENTITY-ACTIVATE-09"), Trait("Classification", "B")]
    public async Task Eleven_character_password_is_rejected_before_token_hashing()
    {
        using var f = new RecoveryFixture(activation: true); await f.Error(() => f.Activate("New#Pass123"), "validation_error", PasswordError);
        f.NoWrites(); Assert.Empty(f.Store.Calls); Assert.Empty(f.Tokens.HashCalls);
    }

    [Fact, Trait("CaseId", "IDENTITY-ACTIVATE-10"), Trait("Classification", "B")]
    public async Task Twelve_character_password_is_accepted_after_trimming()
    {
        using var f = new RecoveryFixture(activation: true); await f.Activate(" " + MinimumPassword + " "); f.PasswordUpdated(password: MinimumPassword); Assert.True(f.User.IsActive);
    }

}

[Trait("ProductionMethod", "IdentityService.ResetPasswordAsync(string rawToken, string password, CancellationToken cancellationToken)")]
public sealed class IdentityResetTests
{
    [Fact, Trait("CaseId", "IDENTITY-RESET-01"), Trait("Classification", "N")]
    public async Task Valid_reset_updates_password_and_revokes_only_active_refresh_tokens()
    {
        using var f = new RecoveryFixture(); f.Credential.FailedLoginCount = 3; await f.Reset(); f.PasswordUpdated(); f.Revocations(); Assert.Empty(f.Passwords.Verifications);
        Assert.DoesNotContain(f.Store.Calls, c => c.Method == "FindUserByIdAsync"); Assert.Equal(Now.AddDays(-2), f.User.UpdatedAt);
    }

    [Fact, Trait("CaseId", "IDENTITY-RESET-02"), Trait("Classification", "N")]
    public async Task Reset_trims_new_password_and_clears_an_existing_lock()
    {
        using var f = new RecoveryFixture(); f.Credential.LockoutEndAt = Now.AddMinutes(15); await f.Reset("  " + Password + "  "); f.PasswordUpdated(); f.Revocations();
    }

    [Fact, Trait("CaseId", "IDENTITY-RESET-03"), Trait("Classification", "A")]
    public async Task Unknown_reset_token_is_rejected_without_touching_credentials()
    {
        using var f = new RecoveryFixture(); f.Store.Accounts.Clear(); await f.Error(() => f.Reset(), "invalid_token", "The token is invalid or has expired."); f.NoWrites(); f.NoCredentialsChanged(); Assert.Null(f.Active.RevokedAt);
    }

    [Fact, Trait("CaseId", "IDENTITY-RESET-04"), Trait("Classification", "A")]
    public async Task Consumed_reset_token_is_rejected_without_reissuing_tokens()
    {
        using var f = new RecoveryFixture(); f.Account.ConsumedAt = Now.AddMinutes(-1); await f.Error(() => f.Reset(), "invalid_token", "The token is invalid or has expired."); f.NoWrites(); Assert.Equal(Now.AddMinutes(-1), f.Account.ConsumedAt); Assert.Null(f.Active.RevokedAt);
    }

    [Fact, Trait("CaseId", "IDENTITY-RESET-05"), Trait("Classification", "A")]
    public async Task Missing_credential_does_not_consume_an_otherwise_usable_reset_token()
    {
        using var f = new RecoveryFixture(); f.Store.Credential = null; await f.Error(() => f.Reset(), "invalid_token", "The token is invalid or has expired."); f.NoWrites(); Assert.Null(f.Account.ConsumedAt); Assert.Null(f.Active.RevokedAt);
    }

    [Fact, Trait("CaseId", "IDENTITY-RESET-06"), Trait("Classification", "B")]
    public async Task Reset_token_is_invalid_at_its_exact_expiry()
    {
        using var f = new RecoveryFixture(); f.Account.ExpiresAt = Now; await f.Error(() => f.Reset(), "invalid_token", "The token is invalid or has expired."); f.NoWrites(); f.NoCredentialsChanged();
    }

    [Fact, Trait("CaseId", "IDENTITY-RESET-07"), Trait("Classification", "B")]
    public async Task Reset_token_with_one_tick_remaining_is_accepted()
    {
        using var f = new RecoveryFixture(); f.Account.ExpiresAt = Now.AddTicks(1); await f.Reset(); f.PasswordUpdated(); f.Revocations();
    }

    [Fact, Trait("CaseId", "IDENTITY-RESET-08"), Trait("Classification", "B")]
    public async Task Eleven_character_reset_password_is_rejected_before_store_access()
    {
        using var f = new RecoveryFixture(); await f.Error(() => f.Reset("New#Pass123"), "validation_error", PasswordError); f.NoWrites(); Assert.Empty(f.Store.Calls); Assert.Empty(f.Tokens.HashCalls);
    }

    [Fact, Trait("CaseId", "IDENTITY-RESET-09"), Trait("Classification", "B")]
    public async Task Exactly_twelve_characters_satisfying_all_password_categories_are_accepted()
    {
        using var f = new RecoveryFixture(); await f.Reset(MinimumPassword); f.PasswordUpdated(password: MinimumPassword); f.Revocations();
    }

    [Fact, Trait("CaseId", "IDENTITY-RESET-10"), Trait("Classification", "B")]
    public async Task No_active_refresh_tokens_still_allows_password_reset_to_commit()
    {
        using var f = new RecoveryFixture(); f.Active.ExpiresAt = Now; await f.Reset(); f.PasswordUpdated(); Assert.Null(f.Active.RevokedAt); Assert.Null(f.Expired.RevokedAt); Assert.Equal(Now.AddHours(-1), f.Revoked.RevokedAt);
        Assert.Equal((UserId, Now), f.Store.Calls.Single(c => c.Method == "GetActiveRefreshTokensAsync").Argument);
    }

}

[Trait("ProductionMethod", "IdentityService.RequestPasswordResetAsync(string email, TimeSpan resendCooldown, TimeSpan lifetime, CancellationToken cancellationToken)")]
public sealed class IdentityRequestResetTests
{
    [Fact, Trait("CaseId", "IDENTITY-REQUESTRESET-01"), Trait("Classification", "N")]
    public async Task Normalized_local_email_receives_a_new_reset_ticket_with_the_requested_lifetime()
    {
        using var f = new RecoveryFixture(); f.Store.Accounts.Clear(); f.Store.Refresh.Clear(); f.Ticket(await f.Request());
        Assert.Equal("reset@example.test", f.Store.Calls.Single(c => c.Method == "FindUserByEmailAsync").Argument); Assert.DoesNotContain(f.Store.Calls, c => c.Method == "FindCredentialAsync");
    }

    [Fact, Trait("CaseId", "IDENTITY-REQUESTRESET-02"), Trait("Classification", "N")]
    public async Task Request_after_cooldown_keeps_previous_token_history_instead_of_consuming_it()
    {
        using var f = new RecoveryFixture(); f.Store.Refresh.Clear(); f.Ticket(await f.Request()); Assert.Equal(2, f.Store.Accounts.Count); Assert.Null(f.Account.ConsumedAt); Assert.Equal(Now.AddMinutes(-2), f.Account.CreatedAt);
    }

    [Fact, Trait("CaseId", "IDENTITY-REQUESTRESET-03"), Trait("Classification", "A")]
    public async Task Unknown_email_returns_no_ticket_without_disclosing_or_writing_an_account()
    {
        using var f = new RecoveryFixture(); f.Store.User = null; f.Store.Accounts.Clear(); Assert.Null(await f.Request()); f.NoWrites(); Assert.Equal("FindUserByEmailAsync", Assert.Single(f.Store.Calls).Method);
    }

    [Fact, Trait("CaseId", "IDENTITY-REQUESTRESET-04"), Trait("Classification", "A")]
    public async Task Inactive_account_receives_no_reset_ticket()
    {
        using var f = new RecoveryFixture(); f.User.IsActive = false; f.Store.Refresh.Clear(); Assert.Null(await f.Request()); f.NoWrites(); Assert.DoesNotContain(f.Store.Calls, c => c.Method == "FindLatestAccountTokenCreatedAtAsync");
    }

    [Fact, Trait("CaseId", "IDENTITY-REQUESTRESET-05"), Trait("Classification", "A")]
    public async Task Google_account_receives_no_local_password_reset_ticket()
    {
        using var f = new RecoveryFixture(); f.User.IdentityProvider = "Google"; f.Store.Credential = null; f.Store.Accounts.Clear(); Assert.Null(await f.Request()); f.NoWrites(); Assert.Empty(f.Tokens.HashCalls);
    }

    [Fact, Trait("CaseId", "IDENTITY-REQUESTRESET-06"), Trait("Classification", "A")]
    public async Task Email_lookup_failure_is_propagated_without_generating_a_token()
    {
        using var f = new RecoveryFixture(); var error = new IOException("email lookup failed"); f.Store.Failure = error; f.Store.FailingMethod = "FindUserByEmailAsync";
        Assert.Same(error, await Assert.ThrowsAsync<IOException>(() => f.Request())); f.NoWrites();
    }

    [Fact, Trait("CaseId", "IDENTITY-REQUESTRESET-07"), Trait("Classification", "A")]
    public async Task Save_failure_propagates_after_the_new_token_was_added_to_the_spy()
    {
        using var f = new RecoveryFixture(); f.Store.Accounts.Clear(); var error = new IOException("save failed"); f.Store.Failure = error; f.Store.FailingMethod = "SaveChangesAsync";
        Assert.Same(error, await Assert.ThrowsAsync<IOException>(() => f.Request())); var row = Assert.Single(f.Store.AddedAccounts); Assert.Equal("digest:new-refresh", row.TokenHash); Assert.Equal(Now.AddMinutes(45), row.ExpiresAt);
        Assert.Equal(1, f.Store.Saves); Assert.Equal(1, f.Tokens.Generated); Assert.Null(f.Account.ConsumedAt); f.AllTokens();
    }

    [Fact, Trait("CaseId", "IDENTITY-REQUESTRESET-08"), Trait("Classification", "B")]
    public async Task Exact_sixty_second_cooldown_boundary_allows_another_ticket()
    {
        using var f = new RecoveryFixture(); f.Account.CreatedAt = Now.AddSeconds(-60); f.Ticket(await f.Request()); Assert.Equal(2, f.Store.Accounts.Count);
    }

    [Fact, Trait("CaseId", "IDENTITY-REQUESTRESET-09"), Trait("Classification", "B")]
    public async Task One_tick_before_cooldown_completion_does_not_generate_another_ticket()
    {
        using var f = new RecoveryFixture(); f.Account.CreatedAt = Now.AddSeconds(-60).AddTicks(1); Assert.Null(await f.Request()); f.NoWrites(); Assert.Single(f.Store.Accounts); Assert.Empty(f.Tokens.HashCalls);
    }

    [Fact, Trait("CaseId", "IDENTITY-REQUESTRESET-10"), Trait("Classification", "B")]
    public async Task Positive_subminute_lifetime_preserves_seconds_while_ticket_minutes_truncate_to_zero()
    {
        using var f = new RecoveryFixture(); f.Store.Accounts.Clear(); f.Ticket(await f.Request(TimeSpan.FromSeconds(59)), TimeSpan.FromSeconds(59), minutes: 0);
    }

}

[Trait("ProductionMethod", "IdentityService.VerifyCurrentPasswordAsync(Guid userId, string currentPassword, CancellationToken ct)")]
public sealed class IdentityVerifyPasswordTests
{
    [Fact, Trait("CaseId", "IDENTITY-VERIFYPASSWORD-01"), Trait("Classification", "N")]
    public async Task Correct_trimmed_password_with_clean_credentials_requires_no_save()
    {
        using var f = new RecoveryFixture(); await f.Verify("  Current#Pass1  "); Assert.Equal(("Current#Pass1", "old-digest"), Assert.Single(f.Passwords.Verifications));
        f.NoWrites(); f.NoCredentialsChanged(); Assert.Equal(0, f.Credential.FailedLoginCount); Assert.Null(f.Credential.LockoutEndAt);
    }

    [Fact, Trait("CaseId", "IDENTITY-VERIFYPASSWORD-02"), Trait("Classification", "N")]
    public async Task Successful_verification_clears_previous_failed_attempts_and_saves()
    {
        using var f = new RecoveryFixture(); f.Credential.FailedLoginCount = 3; await f.Verify(); Assert.Equal(0, f.Credential.FailedLoginCount); Assert.Null(f.Credential.LockoutEndAt); Assert.Equal(Now, f.Credential.UpdatedAt);
        Assert.Equal("old-digest", f.Credential.PasswordHash); Assert.True(f.Credential.MustChangePassword); Assert.Equal(1, f.Store.Saves); Assert.Empty(f.Store.Audits); Assert.Empty(f.Passwords.Hashes); Assert.Equal(0, f.Tokens.Generated); f.AllTokens();
    }

    [Fact, Trait("CaseId", "IDENTITY-VERIFYPASSWORD-03"), Trait("Classification", "A")]
    public async Task Blank_current_password_is_rejected_before_user_lookup()
    {
        using var f = new RecoveryFixture(); await f.Error(() => f.Verify("  "), "validation_error", "Vui lòng nhập mật khẩu hiện tại."); f.NoWrites(); Assert.Empty(f.Store.Calls); Assert.Empty(f.Passwords.Verifications);
    }

    [Fact, Trait("CaseId", "IDENTITY-VERIFYPASSWORD-04"), Trait("Classification", "A")]
    public async Task Inactive_user_cannot_verify_a_current_password()
    {
        using var f = new RecoveryFixture(); f.User.IsActive = false; f.Store.Refresh.Clear(); await f.Error(() => f.Verify(), "forbidden", "Tài khoản không còn hoạt động."); f.NoWrites(); Assert.Empty(f.Passwords.Verifications);
    }

    [Fact, Trait("CaseId", "IDENTITY-VERIFYPASSWORD-05"), Trait("Classification", "A")]
    public async Task Active_account_without_a_credential_returns_conflict()
    {
        using var f = new RecoveryFixture(); f.Store.Credential = null; await f.Error(() => f.Verify(), "conflict", "Tài khoản này chưa có mật khẩu để đổi."); f.NoWrites(); Assert.Empty(f.Passwords.Verifications);
    }

    [Fact, Trait("CaseId", "IDENTITY-VERIFYPASSWORD-06"), Trait("Classification", "A")]
    public async Task Wrong_password_increments_existing_failure_count_without_issuing_authentication()
    {
        using var f = new RecoveryFixture(); f.Credential.FailedLoginCount = 2; await f.Error(() => f.Verify("Wrong#Pass1"), "validation_error", "Mật khẩu sai, vui lòng thử lại."); f.Failed(3);
    }

    [Fact, Trait("CaseId", "IDENTITY-VERIFYPASSWORD-07"), Trait("Classification", "B")]
    public async Task Lock_with_one_tick_remaining_is_rejected_before_password_hash_verification()
    {
        using var f = new RecoveryFixture(); f.Credential.LockoutEndAt = Now.AddTicks(1); await f.Error(() => f.Verify(), "account_locked", "The account is temporarily locked. Try again later."); f.NoWrites(); Assert.Empty(f.Passwords.Verifications); Assert.Equal(Now.AddTicks(1), f.Credential.LockoutEndAt);
    }

    [Fact, Trait("CaseId", "IDENTITY-VERIFYPASSWORD-08"), Trait("Classification", "B")]
    public async Task Exact_lock_expiry_allows_verification_and_clears_the_expired_deadline()
    {
        using var f = new RecoveryFixture(); f.Credential.LockoutEndAt = Now; await f.Verify(); Assert.Null(f.Credential.LockoutEndAt); Assert.Equal(0, f.Credential.FailedLoginCount); Assert.Equal(Now, f.Credential.UpdatedAt); Assert.Equal(1, f.Store.Saves); f.AllTokens();
        Assert.Equal(("Current#Pass1", "old-digest"), Assert.Single(f.Passwords.Verifications)); Assert.Empty(f.Passwords.Hashes); Assert.Equal(0, f.Tokens.Generated);
    }

    [Fact, Trait("CaseId", "IDENTITY-VERIFYPASSWORD-09"), Trait("Classification", "B")]
    public async Task Fifth_default_policy_failure_resets_counter_and_locks_for_fifteen_minutes()
    {
        using var f = new RecoveryFixture(); f.Credential.FailedLoginCount = 4; await f.Error(() => f.Verify("Wrong#Pass1"), "validation_error", "Mật khẩu sai, vui lòng thử lại."); f.Failed(0, Now.AddMinutes(15));
    }

    [Fact, Trait("CaseId", "IDENTITY-VERIFYPASSWORD-10"), Trait("Classification", "B")]
    public async Task Wrong_password_after_lock_expiry_starts_a_fresh_counter_and_clears_old_deadline()
    {
        using var f = new RecoveryFixture(); f.Credential.LockoutEndAt = Now.AddTicks(-1); await f.Error(() => f.Verify("Wrong#Pass1"), "validation_error", "Mật khẩu sai, vui lòng thử lại."); f.Failed(1);
    }

}

[Trait("ProductionMethod", "IdentityService.ChangePasswordAsync(Guid userId, string currentPassword, string newPassword, string confirmPassword, string? ipAddress, CancellationToken ct)")]
public sealed class IdentityChangePasswordTests
{
    [Fact, Trait("CaseId", "IDENTITY-CHANGEPASSWORD-01"), Trait("Classification", "N")]
    public async Task Password_change_trims_confirmation_revokes_old_sessions_audits_and_issues_new_authentication()
    {
        using var f = new RecoveryFixture(); var result = await f.Change(next: "  " + Password + "  ", confirm: " " + Password + " "); f.Changed(result);
        Assert.Equal(("Current#Pass1", "old-digest"), Assert.Single(f.Passwords.Verifications)); Assert.Equal(new[] { "new-refresh" }, f.Tokens.HashCalls);
    }

    [Fact, Trait("CaseId", "IDENTITY-CHANGEPASSWORD-02"), Trait("Classification", "A")]
    public async Task Mismatched_confirmation_is_rejected_before_store_access()
    {
        using var f = new RecoveryFixture(); await f.Error(() => f.Change(confirm: "Different#Pass1"), "validation_error", "Mật khẩu nhập lại không khớp."); f.NoWrites(); Assert.Empty(f.Store.Calls); Assert.Empty(f.Passwords.Verifications);
    }

    [Fact, Trait("CaseId", "IDENTITY-CHANGEPASSWORD-03"), Trait("Classification", "A")]
    public async Task New_password_equal_to_trimmed_current_password_is_rejected()
    {
        using var f = new RecoveryFixture(); await f.Error(() => f.Change(current: " Current#Pass1 ", next: "Current#Pass1"), "validation_error", "Mật khẩu mới phải khác mật khẩu hiện tại."); f.NoWrites(); Assert.Empty(f.Store.Calls);
    }

    [Fact, Trait("CaseId", "IDENTITY-CHANGEPASSWORD-04"), Trait("Classification", "A")]
    public async Task Wrong_current_password_records_failure_without_changing_or_issuing_credentials()
    {
        using var f = new RecoveryFixture(); await f.Error(() => f.Change(current: "Wrong#Pass1"), "validation_error", "Mật khẩu sai, vui lòng thử lại."); f.Failed(1);
    }

    [Fact, Trait("CaseId", "IDENTITY-CHANGEPASSWORD-05"), Trait("Classification", "A")]
    public async Task Inactive_user_cannot_change_password_with_a_current_password()
    {
        using var f = new RecoveryFixture(); f.User.IsActive = false; f.Store.Refresh.Clear(); await f.Error(() => f.Change(), "forbidden", "Tài khoản không còn hoạt động."); f.NoWrites(); Assert.Empty(f.Passwords.Verifications);
    }

    [Fact, Trait("CaseId", "IDENTITY-CHANGEPASSWORD-06"), Trait("Classification", "B")]
    public async Task Eleven_character_new_password_is_rejected_before_verifying_the_current_one()
    {
        using var f = new RecoveryFixture(); await f.Error(() => f.Change(next: "New#Pass123"), "validation_error", PasswordError); f.NoWrites(); Assert.Empty(f.Store.Calls); Assert.Empty(f.Passwords.Verifications);
    }

    [Fact, Trait("CaseId", "IDENTITY-CHANGEPASSWORD-07"), Trait("Classification", "B")]
    public async Task Twelve_character_new_password_is_accepted_and_used_for_the_hash()
    {
        using var f = new RecoveryFixture(); var result = await f.Change(next: MinimumPassword); f.Changed(result, MinimumPassword);
    }

    [Fact, Trait("CaseId", "IDENTITY-CHANGEPASSWORD-08"), Trait("Classification", "B")]
    public async Task Fifth_wrong_current_password_locks_instead_of_issuing_new_authentication()
    {
        using var f = new RecoveryFixture(); f.Credential.FailedLoginCount = 4; await f.Error(() => f.Change(current: "Wrong#Pass1"), "validation_error", "Mật khẩu sai, vui lòng thử lại."); f.Failed(0, Now.AddMinutes(15));
    }

    [Fact, Trait("CaseId", "IDENTITY-CHANGEPASSWORD-09"), Trait("Classification", "B")]
    public async Task Exact_expired_lock_boundary_allows_the_password_change()
    {
        using var f = new RecoveryFixture(); f.Credential.LockoutEndAt = Now; var result = await f.Change(); f.Changed(result);
    }

    [Fact, Trait("CaseId", "IDENTITY-CHANGEPASSWORD-10"), Trait("Classification", "B")]
    public async Task One_tick_of_remaining_lock_time_blocks_password_change_before_hash_verification()
    {
        using var f = new RecoveryFixture(); f.Credential.LockoutEndAt = Now.AddTicks(1); await f.Error(() => f.Change(), "account_locked", "The account is temporarily locked. Try again later."); f.NoWrites(); Assert.Empty(f.Passwords.Verifications); Assert.Equal(Now.AddTicks(1), f.Credential.LockoutEndAt);
    }

}

[Trait("ProductionMethod", "IdentityService.UnlockLoginAsync(Guid userId, string? reason, DateTimeOffset? expectedLockedUntil, Guid actorUserId, CancellationToken ct)")]
public sealed class IdentityUnlockTests
{
    [Fact, Trait("CaseId", "IDENTITY-UNLOCK-01"), Trait("Classification", "N")]
    public async Task Matching_active_lock_is_cleared_and_audited_with_a_trimmed_reason()
    {
        using var f = new RecoveryFixture(); f.Credential.LockoutEndAt = Now.AddMinutes(15); await f.Unlock(); f.Unlocked();
    }

    [Fact, Trait("CaseId", "IDENTITY-UNLOCK-02"), Trait("Classification", "N")]
    public async Task Already_unlocked_account_preserves_later_failed_attempts_without_saving()
    {
        using var f = new RecoveryFixture(); f.Credential.FailedLoginCount = 3; await f.Unlock(); f.NoWrites(); Assert.Equal(3, f.Credential.FailedLoginCount); Assert.Null(f.Credential.LockoutEndAt); Assert.Equal(Now.AddDays(-1), f.Credential.UpdatedAt);
    }

    [Fact, Trait("CaseId", "IDENTITY-UNLOCK-03"), Trait("Classification", "A")]
    public async Task Blank_unlock_reason_is_rejected_before_store_access()
    {
        using var f = new RecoveryFixture(); await f.Error(() => f.Unlock("  "), "validation_error", "Lý do gỡ khóa đăng nhập phải có từ 1 đến 2000 ký tự."); f.NoWrites(); Assert.Empty(f.Store.Calls);
    }

    [Fact, Trait("CaseId", "IDENTITY-UNLOCK-04"), Trait("Classification", "A")]
    public async Task Missing_expected_deadline_is_rejected_before_store_access()
    {
        using var f = new RecoveryFixture(); await f.Error(() => f.Service.UnlockLoginAsync(UserId, "reviewed", null, Actor, f.Token), "validation_error", "Cần cung cấp thời hạn khóa đã xem. Vui lòng tải lại tài khoản."); f.NoWrites(); Assert.Empty(f.Store.Calls);
    }

    [Fact, Trait("CaseId", "IDENTITY-UNLOCK-05"), Trait("Classification", "A")]
    public async Task Unknown_user_is_rejected_before_credential_lookup()
    {
        using var f = new RecoveryFixture(); f.Store.User = null; await f.Error(() => f.Unlock(), "not_found", "User account was not found."); f.NoWrites(); Assert.DoesNotContain(f.Store.Calls, c => c.Method == "FindCredentialAsync");
    }

    [Fact, Trait("CaseId", "IDENTITY-UNLOCK-06"), Trait("Classification", "A")]
    public async Task Changed_deadline_is_not_cleared_by_a_stale_unlock_request()
    {
        using var f = new RecoveryFixture(); f.Credential.LockoutEndAt = Now.AddMinutes(30); await f.Error(() => f.Unlock(), "conflict", "Trạng thái khóa đăng nhập đã thay đổi. Vui lòng tải lại tài khoản."); f.NoWrites(); Assert.Equal(Now.AddMinutes(30), f.Credential.LockoutEndAt); Assert.Equal(Now.AddDays(-1), f.Credential.UpdatedAt);
    }

    [Fact, Trait("CaseId", "IDENTITY-UNLOCK-07"), Trait("Classification", "B")]
    public async Task Two_thousand_reason_characters_are_accepted_after_trimming()
    {
        using var f = new RecoveryFixture(); f.Credential.LockoutEndAt = Now.AddMinutes(15); var reason = new string('r', 2000); await f.Unlock(" " + reason + " "); f.Unlocked(reason);
    }

    [Fact, Trait("CaseId", "IDENTITY-UNLOCK-08"), Trait("Classification", "B")]
    public async Task Two_thousand_and_one_reason_characters_are_rejected()
    {
        using var f = new RecoveryFixture(); await f.Error(() => f.Unlock(new string('r', 2001)), "validation_error", "Lý do gỡ khóa đăng nhập phải có từ 1 đến 2000 ký tự."); f.NoWrites(); Assert.Empty(f.Store.Calls);
    }

    [Fact, Trait("CaseId", "IDENTITY-UNLOCK-09"), Trait("Classification", "B")]
    public async Task Lock_expiring_at_exact_current_instant_is_not_mutated_or_audited()
    {
        using var f = new RecoveryFixture(); f.Credential.LockoutEndAt = Now; await f.Unlock(expected: Now); f.NoWrites(); Assert.Equal(Now, f.Credential.LockoutEndAt); Assert.Equal(Now.AddDays(-1), f.Credential.UpdatedAt);
    }

    [Fact, Trait("CaseId", "IDENTITY-UNLOCK-10"), Trait("Classification", "B")]
    public async Task Lock_with_one_tick_remaining_can_be_cleared_with_matching_deadline()
    {
        using var f = new RecoveryFixture(); var deadline = Now.AddTicks(1); f.Credential.LockoutEndAt = deadline; await f.Unlock(expected: deadline); f.Unlocked(deadline: deadline);
    }

}
