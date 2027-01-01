using static FSCM.UnitTests.Identity.RecoveryFixture;

namespace FSCM.UnitTests.Identity;

[Trait("ProductionMethod", "IdentityService.LogoutAsync(string rawRefreshToken, string? ipAddress, CancellationToken cancellationToken)")]
public sealed class IdentityLogoutTests
{
    [Fact, Trait("CaseId", "IDENTITY-LOGOUT-01"), Trait("Classification", "N")]
    public async Task Active_refresh_token_is_revoked_without_changing_other_sessions()
    {
        using var f = new RecoveryFixture(); await f.Service.LogoutAsync("old-refresh", "127.0.0.1", f.Token);
        Revoked(f, "127.0.0.1");
    }

    [Fact, Trait("CaseId", "IDENTITY-LOGOUT-02"), Trait("Classification", "N")]
    public async Task Nonblank_ip_address_is_preserved_with_surrounding_spaces()
    {
        using var f = new RecoveryFixture(); await f.Service.LogoutAsync("old-refresh", " 127.0.0.1 ", f.Token);
        Revoked(f, " 127.0.0.1 ");
    }

    [Fact, Trait("CaseId", "IDENTITY-LOGOUT-03"), Trait("Classification", "N")]
    public async Task Already_revoked_token_keeps_the_original_revocation_and_replacement()
    {
        using var f = new RecoveryFixture(); f.Active.RevokedAt = Now.AddMinutes(-10); f.Active.RevokedByIpAddress = "192.0.2.1";
        var replacement = Guid.Parse("ac000000-0000-0000-0000-000000000001"); f.Active.ReplacedByTokenId = replacement;
        await f.Service.LogoutAsync("old-refresh", "127.0.0.1", f.Token);
        f.NoWrites(); Assert.Equal(Now.AddMinutes(-10), f.Active.RevokedAt); Assert.Equal("192.0.2.1", f.Active.RevokedByIpAddress);
        Assert.Equal(replacement, f.Active.ReplacedByTokenId); Queried(f, "old-refresh", false);
    }

    [Fact, Trait("CaseId", "IDENTITY-LOGOUT-04"), Trait("Classification", "A")]
    public async Task Token_lookup_failure_propagates_before_revocation()
    {
        using var f = new RecoveryFixture(); var failure = new IOException("token lookup failed");
        f.Store.FailingMethod = "FindRefreshTokenAsync"; f.Store.Failure = failure;
        Assert.Same(failure, await Assert.ThrowsAsync<IOException>(() => f.Service.LogoutAsync("old-refresh", null, f.Token)));
        Assert.Null(f.Active.RevokedAt); Assert.Null(f.Active.RevokedByIpAddress); f.NoWrites(); Queried(f, "old-refresh", false);
    }

    [Fact, Trait("CaseId", "IDENTITY-LOGOUT-05"), Trait("Classification", "A")]
    public async Task Save_failure_propagates_after_the_in_memory_token_has_been_revoked()
    {
        using var f = new RecoveryFixture(); var failure = new IOException("token save failed");
        f.Store.FailingMethod = "SaveChangesAsync"; f.Store.Failure = failure;
        Assert.Same(failure, await Assert.ThrowsAsync<IOException>(() => f.Service.LogoutAsync("old-refresh", "127.0.0.1", f.Token)));
        Revoked(f, "127.0.0.1");
    }

    [Fact, Trait("CaseId", "IDENTITY-LOGOUT-06"), Trait("Classification", "B")]
    public async Task Zero_matching_tokens_is_a_no_op_without_save()
    {
        using var f = new RecoveryFixture(); await f.Service.LogoutAsync("missing", null, f.Token);
        Assert.Null(f.Active.RevokedAt); Assert.Null(f.Active.RevokedByIpAddress); f.NoWrites(); Queried(f, "missing", false);
    }

    [Fact, Trait("CaseId", "IDENTITY-LOGOUT-07"), Trait("Classification", "B")]
    public async Task Empty_ip_is_stored_as_null_when_revoking_the_token()
    {
        using var f = new RecoveryFixture(); await f.Service.LogoutAsync("old-refresh", "", f.Token);
        Revoked(f, null);
    }

    [Fact, Trait("CaseId", "IDENTITY-LOGOUT-08"), Trait("Classification", "B")]
    public async Task Ip_at_the_64_character_limit_is_preserved()
    {
        using var f = new RecoveryFixture(); var ip = new string('a', 64);
        await f.Service.LogoutAsync("old-refresh", ip, f.Token); Revoked(f, ip);
    }

    [Fact, Trait("CaseId", "IDENTITY-LOGOUT-09"), Trait("Classification", "B")]
    public async Task First_character_beyond_the_ip_storage_limit_is_removed()
    {
        using var f = new RecoveryFixture(); var prefix = new string('a', 64);
        await f.Service.LogoutAsync("old-refresh", prefix + "b", f.Token); Revoked(f, prefix);
    }

    [Fact, Trait("CaseId", "IDENTITY-LOGOUT-10"), Trait("Classification", "B")]
    public async Task Token_at_its_expiry_instant_is_still_revoked_because_logout_has_no_expiry_guard()
    {
        using var f = new RecoveryFixture(); f.Active.ExpiresAt = Now;
        await f.Service.LogoutAsync("old-refresh", "127.0.0.1", f.Token); Revoked(f, "127.0.0.1", Now);
    }

    private static void Revoked(RecoveryFixture f, string? ip, DateTimeOffset? expiry = null)
    {
        Assert.Equal(Now, f.Active.RevokedAt); Assert.Equal(ip, f.Active.RevokedByIpAddress); Assert.Null(f.Active.ReplacedByTokenId);
        Assert.Equal(UserId, f.Active.UserAccountId); Assert.Equal("digest:old-refresh", f.Active.TokenHash); Assert.Equal(expiry ?? Now.AddDays(1), f.Active.ExpiresAt);
        Assert.Null(f.Expired.RevokedAt); Assert.Equal(Now.AddHours(-1), f.Revoked.RevokedAt); Assert.Equal(1, f.Store.Saves);
        Assert.Empty(f.Store.Audits); Assert.Empty(f.Store.AddedRefresh); Assert.Empty(f.Store.AddedAccounts); Assert.Empty(f.Store.AddedUsers);
        Assert.Empty(f.Tokens.AccessCalls); Assert.Equal(0, f.Tokens.Generated); Assert.Empty(f.Passwords.Verifications); f.NoCredentialsChanged(); Queried(f, "old-refresh", true);
    }
    private static void Queried(RecoveryFixture f, string raw, bool saved)
    {
        Assert.Equal(new[] { raw }, f.Tokens.HashCalls); Assert.Equal(saved ? new[] { "FindRefreshTokenAsync", "SaveChangesAsync" } : new[] { "FindRefreshTokenAsync" }, f.Store.Calls.Select(c => c.Method));
        Assert.Equal("digest:" + raw, f.Store.Calls[0].Argument); f.AllTokens();
    }
}
