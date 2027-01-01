using FSCM.Application.Features.Identity;
using FSCM.Domain.Entities;
using static FSCM.UnitTests.Identity.ActivationFixture;
namespace FSCM.UnitTests.Identity;
[Trait("ProductionMethod", "RetailerActivationService.SetPasswordAsync(string setupToken, string password, string? ipAddress, CancellationToken cancellationToken)")]
public sealed class RetailerActivationPasswordSuccessTests
{
    private sealed class Clock : TimeProvider { public override DateTimeOffset GetUtcNow() => Now; }
    private static async Task Activated(ActivationFixture f, bool created)
    {
        var challenge = f.Seed(setup: true); var loginStore = f.UnusedIdentityStore;
        var user = f.Store.User!; var roleId = Guid.NewGuid(); user.RoleDefinitionId = roleId;
        user.RoleDefinition = new RoleDefinition { Id = roleId, Code = "RETAILER", Name = "Retailer", BaseRole = "Retailer", IsSystem = true };
        loginStore.User = user; var passwords = new AuthenticationPasswords(); var tokens = new AuthenticationTokens();
        f.Store.AfterSave = () => loginStore.Credential = created ? Assert.Single(f.Store.AddedCredentials) : f.Store.Credential;
        var identity = new IdentityService(loginStore, passwords, tokens, new Clock());
        var result = await f.WithIdentity(identity).SetPasswordAsync("setup-value", "  " + Password + "  ", "127.0.0.1", f.Token);
        Assert.Equal("access-token", result.AccessToken); Assert.Equal("new-refresh", result.RefreshToken);
        Assert.Equal(UserId, result.User.Id); Assert.Equal("Retailer", result.User.Role); Assert.False(result.User.MustChangePassword);
        Assert.True(user.IsActive); Assert.Equal(Now, user.UpdatedAt); Assert.Equal(Now, challenge.ConsumedAt);
        var credential = loginStore.Credential!; Assert.Equal(UserId, credential.UserAccountId);
        Assert.Equal("stored-password-digest", credential.PasswordHash); Assert.Equal(0, credential.FailedLoginCount);
        Assert.Null(credential.LockoutEndAt); Assert.False(credential.MustChangePassword);
        Assert.Equal(Now, credential.PasswordChangedAt); Assert.Equal(Now, credential.UpdatedAt);
        Assert.Equal(created ? Now : Now.AddDays(-5), credential.CreatedAt);
        Assert.Equal(created ? 1 : 0, f.Store.AddedCredentials.Count); Assert.Equal(f.Token, Assert.Single(f.Store.SaveTokens));
        Assert.Equal(Password, Assert.Single(f.Passwords.HashCalls)); Assert.Equal((Password, "stored-password-digest"), Assert.Single(passwords.Verifications));
        var refresh = Assert.Single(loginStore.Added); Assert.Equal(UserId, refresh.UserAccountId);
        Assert.Equal("digest:new-refresh", refresh.TokenHash); Assert.Equal("127.0.0.1", refresh.CreatedByIpAddress);
        Assert.Equal(Now, refresh.CreatedAt); Assert.Equal(Now.AddDays(30), refresh.ExpiresAt);
        Assert.Equal(1, loginStore.Saves); Assert.All(loginStore.CancellationTokens, token => Assert.Equal(f.Token, token)); f.AllTokens();
    }
    [Fact, Trait("CaseId", "ACTIVATION-SETPASSWORD-06"), Trait("Classification", "N")]
    public async Task First_password_creates_a_credential_consumes_setup_and_returns_a_real_login_result()
    { using var f = new ActivationFixture(); await Activated(f, true); }
    [Fact, Trait("CaseId", "ACTIVATION-SETPASSWORD-07"), Trait("Classification", "N")]
    public async Task Existing_credential_is_reused_and_login_receives_the_cleared_lockout_state()
    {
        using var f = new ActivationFixture(); f.Store.Credential = new UserCredential
        { Id = Guid.NewGuid(), UserAccountId = UserId, PasswordHash = "old", FailedLoginCount = 3,
            LockoutEndAt = Now.AddMinutes(15), MustChangePassword = true, CreatedAt = Now.AddDays(-5), UpdatedAt = Now.AddDays(-5) };
        await Activated(f, false);
    }
}
