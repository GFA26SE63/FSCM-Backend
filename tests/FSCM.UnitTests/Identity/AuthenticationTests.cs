using FSCM.Application.Features.Identity;
using FSCM.Domain.Authorization;

namespace FSCM.UnitTests.Identity;

// Replaces legacy login/refresh cases. PasswordSecurityService is deliberately absent:
// these cases own IdentityService default-policy/session rules. Configured notification
// policy is tested at PasswordSecurityPolicy/PasswordSecurityService, not by chaining
// several real services through login. No real hashing, signing, database, or network.

[Trait("ProductionMethod", "IdentityService.LoginAsync(string identifier, string password, string? ipAddress, CancellationToken cancellationToken)")]
public sealed class IdentityLoginTests
{
    [Fact, Trait("CaseId", "AUTH-LOGIN-01"), Trait("Classification", "N")]
    public async Task Email_and_password_whitespace_are_normalized_before_authentication()
    {
        using var f = new AuthenticationFixture();
        f.Credential.FailedLoginCount = 3; f.Credential.LockoutEndAt = AuthenticationFixture.Now.AddHours(-1);
        var result = await f.Login(" SALES@EXAMPLE.TEST ", " Correct#Pass1 "); f.Issued(result);
        Assert.Equal("sales@example.test", Assert.Single(f.Store.Emails)); Assert.Empty(f.Store.Phones);
        Assert.Equal(("Correct#Pass1", "stored-password-digest"), Assert.Single(f.Passwords.Verifications));
        Assert.Equal(0, f.Credential.FailedLoginCount); Assert.Null(f.Credential.LockoutEndAt);
        Assert.Equal(AuthenticationFixture.Now, f.Credential.UpdatedAt); Assert.Equal(1, f.Store.Saves);
        f.AllTokensForwarded();
    }

    [Fact, Trait("CaseId", "AUTH-LOGIN-02"), Trait("Classification", "N")]
    public async Task Phone_login_remains_available_to_a_Google_linked_account_with_a_credential()
    {
        using var f = new AuthenticationFixture();
        f.User.IdentityProvider = IdentityProviders.Google; f.User.GoogleSubject = "linked-subject";
        var result = await f.Login(" 0901234567 "); f.Issued(result);
        Assert.Equal("0901234567", Assert.Single(f.Store.Phones)); Assert.Empty(f.Store.Emails);
        Assert.Equal(("Correct#Pass1", "stored-password-digest"), Assert.Single(f.Passwords.Verifications));
        Assert.Equal(1, f.Store.Saves);
        f.AllTokensForwarded();
    }

    [Fact, Trait("CaseId", "AUTH-LOGIN-03"), Trait("Classification", "A")]
    public async Task An_unknown_user_cannot_verify_a_password_or_receive_tokens()
    {
        using var f = new AuthenticationFixture();
        f.Store.User = null;
        await f.Error(() => f.Login(), "invalid_credentials", "The email address, phone number, or password is invalid.");
        f.NoPasswordVerification(); Assert.Empty(f.Store.CredentialQueries); Assert.Equal(0, f.Store.Saves);
        f.AllTokensForwarded();
    }

    [Fact, Trait("CaseId", "AUTH-LOGIN-04"), Trait("Classification", "A")]
    public async Task An_inactive_account_cannot_log_in_with_a_valid_credential()
    {
        using var f = new AuthenticationFixture();
        f.User.IsActive = false;
        await f.Error(() => f.Login(), "invalid_credentials", "The email address, phone number, or password is invalid.");
        f.NoPasswordVerification(); Assert.Equal(0, f.Store.Saves);
        f.AllTokensForwarded();
    }

    [Fact, Trait("CaseId", "AUTH-LOGIN-05"), Trait("Classification", "A")]
    public async Task A_wrong_password_records_one_failure_without_issuing_a_session()
    {
        using var f = new AuthenticationFixture();
        f.Passwords.Verified = false; f.Credential.FailedLoginCount = 2;
        await f.Error(() => f.Login(password: "Wrong#Pass12"), "invalid_credentials", "The email address, phone number, or password is invalid.");
        Assert.Equal(3, f.Credential.FailedLoginCount); Assert.Null(f.Credential.LockoutEndAt);
        Assert.Equal(AuthenticationFixture.Now, f.Credential.UpdatedAt); Assert.Equal(1, f.Store.Saves);
        Assert.Equal(("Wrong#Pass12", "stored-password-digest"), Assert.Single(f.Passwords.Verifications));
        f.AllTokensForwarded();
    }

    [Fact, Trait("CaseId", "AUTH-LOGIN-06"), Trait("Classification", "A")]
    public async Task An_unactivated_retailer_without_a_credential_is_directed_to_OTP_activation()
    {
        using var f = new AuthenticationFixture();
        f.AsRetailer(active: false); f.Store.Credential = null;
        await f.Error(() => f.Login(password: " "), "retailer_activation_required", "Retailer cần kích hoạt tài khoản bằng OTP trước khi đăng nhập lần đầu.");
        f.NoPasswordVerification(); Assert.Equal(0, f.Store.Saves);
        f.AllTokensForwarded();
    }

    [Fact, Trait("CaseId", "AUTH-LOGIN-07"), Trait("Classification", "B")]
    public async Task One_tick_before_lockout_expiry_still_blocks_password_verification()
    {
        using var f = new AuthenticationFixture();
        f.Credential.LockoutEndAt = AuthenticationFixture.Now.AddTicks(1);
        await f.Error(() => f.Login(), "account_locked", "The account is temporarily locked. Try again later.");
        f.NoPasswordVerification(); Assert.Equal(0, f.Store.Saves);
        f.AllTokensForwarded();
    }

    [Fact, Trait("CaseId", "AUTH-LOGIN-08"), Trait("Classification", "B")]
    public async Task Exactly_at_lockout_expiry_a_valid_password_can_issue_a_session()
    {
        using var f = new AuthenticationFixture();
        f.Credential.LockoutEndAt = AuthenticationFixture.Now; f.Credential.FailedLoginCount = 4;
        var result = await f.Login(); f.Issued(result);
        Assert.Null(f.Credential.LockoutEndAt); Assert.Equal(0, f.Credential.FailedLoginCount);
        Assert.Equal(1, f.Store.Saves); Assert.Single(f.Passwords.Verifications);
        f.AllTokensForwarded();
    }

    [Fact, Trait("CaseId", "AUTH-LOGIN-09"), Trait("Classification", "B")]
    public async Task The_fifth_default_policy_failure_locks_for_fifteen_minutes()
    {
        using var f = new AuthenticationFixture();
        f.Credential.FailedLoginCount = 4; f.Passwords.Verified = false;
        await f.Error(() => f.Login(password: "Wrong#Pass12"), "invalid_credentials", "The email address, phone number, or password is invalid.");
        Assert.Equal(0, f.Credential.FailedLoginCount);
        Assert.Equal(AuthenticationFixture.Now.AddMinutes(15), f.Credential.LockoutEndAt);
        Assert.Equal(1, f.Store.Saves); Assert.Single(f.Passwords.Verifications);
        f.AllTokensForwarded();
    }

    [Fact, Trait("CaseId", "AUTH-LOGIN-10"), Trait("Classification", "B")]
    public async Task An_empty_password_for_an_existing_active_user_is_validation_failure()
    {
        using var f = new AuthenticationFixture();
        await f.Error(() => f.Login(password: " "), "validation_error", "Vui lòng nhập mật khẩu.");
        f.NoPasswordVerification(); Assert.Equal(0, f.Store.Saves);
        f.AllTokensForwarded();
    }

}

[Trait("ProductionMethod", "IdentityService.RefreshAsync(string rawRefreshToken, string? ipAddress, CancellationToken cancellationToken)")]
public sealed class IdentityRefreshTests
{
    [Fact, Trait("CaseId", "AUTH-REFRESH-01"), Trait("Classification", "N")]
    public async Task Local_refresh_revokes_the_old_token_and_links_its_exact_replacement()
    {
        using var f = new AuthenticationFixture();
        var result = await f.Refresh(); f.Rotated(result);
        Assert.Equal(0, f.Credential.FailedLoginCount); Assert.Equal(AuthenticationFixture.Now.AddDays(-1), f.Credential.UpdatedAt);
        f.AllTokensForwarded();
    }

    [Fact, Trait("CaseId", "AUTH-REFRESH-02"), Trait("Classification", "N")]
    public async Task Google_refresh_can_issue_without_a_local_password_credential()
    {
        using var f = new AuthenticationFixture();
        f.User.IdentityProvider = IdentityProviders.Google; f.Store.Credential = null;
        var result = await f.Refresh(" "); f.Rotated(result, ip: null, mustChange: false);
        f.AllTokensForwarded();
    }

    [Fact, Trait("CaseId", "AUTH-REFRESH-03"), Trait("Classification", "A")]
    public async Task An_unknown_refresh_token_cannot_read_the_user_or_issue_a_session()
    {
        using var f = new AuthenticationFixture();
        f.Store.RefreshTokens.Clear();
        await f.Error(() => f.Refresh(), "invalid_token", "The token is invalid or has expired.");
        Assert.Empty(f.Store.UserIdQueries); Assert.Equal(0, f.Store.Saves); Assert.Null(f.Current.RevokedAt);
        f.AllTokensForwarded();
    }

    [Fact, Trait("CaseId", "AUTH-REFRESH-04"), Trait("Classification", "A")]
    public async Task A_revoked_refresh_token_is_not_rotated_again()
    {
        using var f = new AuthenticationFixture();
        f.Current.RevokedAt = AuthenticationFixture.Now.AddMinutes(-1);
        await f.Error(() => f.Refresh(), "invalid_token", "The token is invalid or has expired.");
        Assert.Empty(f.Store.UserIdQueries); Assert.Equal(0, f.Store.Saves); Assert.Equal(AuthenticationFixture.Now.AddMinutes(-1), f.Current.RevokedAt);
        f.AllTokensForwarded();
    }

    [Fact, Trait("CaseId", "AUTH-REFRESH-05"), Trait("Classification", "A")]
    public async Task An_inactive_user_cannot_refresh_a_valid_token()
    {
        using var f = new AuthenticationFixture();
        f.User.IsActive = false;
        await f.Error(() => f.Refresh(), "invalid_token", "The token is invalid or has expired.");
        Assert.Null(f.Current.RevokedAt); Assert.Null(f.Current.ReplacedByTokenId); Assert.Equal(0, f.Store.Saves);
        f.AllTokensForwarded();
    }

    [Fact, Trait("CaseId", "AUTH-REFRESH-06"), Trait("Classification", "A")]
    public async Task A_local_account_without_its_password_credential_cannot_refresh()
    {
        using var f = new AuthenticationFixture();
        f.Store.Credential = null;
        await f.Error(() => f.Refresh(), "invalid_token", "The token is invalid or has expired.");
        Assert.Null(f.Current.RevokedAt); Assert.Equal(0, f.Store.Saves);
        f.AllTokensForwarded();
    }

    [Fact, Trait("CaseId", "AUTH-REFRESH-07"), Trait("Classification", "B")]
    public async Task A_refresh_token_expiring_exactly_now_is_invalid()
    {
        using var f = new AuthenticationFixture();
        f.Current.ExpiresAt = AuthenticationFixture.Now;
        await f.Error(() => f.Refresh(), "invalid_token", "The token is invalid or has expired.");
        Assert.Empty(f.Store.UserIdQueries); Assert.Null(f.Current.RevokedAt); Assert.Equal(0, f.Store.Saves);
        f.AllTokensForwarded();
    }

    [Fact, Trait("CaseId", "AUTH-REFRESH-08"), Trait("Classification", "B")]
    public async Task A_token_with_one_tick_of_lifetime_remaining_can_rotate()
    {
        using var f = new AuthenticationFixture();
        f.Current.ExpiresAt = AuthenticationFixture.Now.AddTicks(1);
        var result = await f.Refresh(); f.Rotated(result);
        f.AllTokensForwarded();
    }

    [Fact, Trait("CaseId", "AUTH-REFRESH-09"), Trait("Classification", "B")]
    public async Task An_IP_at_the_storage_limit_is_preserved()
    {
        using var f = new AuthenticationFixture();
        var ip = new string('a', 64);
        var result = await f.Refresh(ip); f.Rotated(result, ip);
        f.AllTokensForwarded();
    }

    [Fact, Trait("CaseId", "AUTH-REFRESH-10"), Trait("Classification", "B")]
    public async Task An_IP_one_character_over_the_storage_limit_is_truncated()
    {
        using var f = new AuthenticationFixture();
        var ip = new string('a', 64) + "b";
        var result = await f.Refresh(ip); f.Rotated(result, new string('a', 64));
        f.AllTokensForwarded();
    }

}
