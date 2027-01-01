using FSCM.Application.Features.Identity;
using FSCM.Domain.Authorization;
using FSCM.Domain.Entities;

namespace FSCM.UnitTests.Identity;

internal sealed class AuthenticationFixture : IDisposable
{
    internal static readonly DateTimeOffset Now = new(2027, 1, 10, 3, 0, 0, TimeSpan.Zero);
    internal static readonly Guid UserId = Guid.Parse("a1000000-0000-0000-0000-000000000001");
    internal static readonly Guid SalesGroup = Guid.Parse("a2000000-0000-0000-0000-000000000001");
    internal static readonly Guid Region = Guid.Parse("a4000000-0000-0000-0000-000000000001");
    internal static readonly Guid RoleId = Guid.Parse("a5000000-0000-0000-0000-000000000001");
    internal UserAccount User { get; } = new() { Id = UserId, Email = "sales@example.test", Phone = "0901234567",
        FullName = "Sales User", Role = SystemRoles.Sales, IdentityProvider = IdentityProviders.Local, IsActive = true };
    internal UserCredential Credential { get; } = new() { Id = Guid.NewGuid(), UserAccountId = UserId,
        PasswordHash = "stored-password-digest", UpdatedAt = Now.AddDays(-1), MustChangePassword = true };
    internal RefreshToken Current { get; } = new() { Id = Guid.Parse("a3000000-0000-0000-0000-000000000001"),
        UserAccountId = UserId, TokenHash = "digest:old-refresh", CreatedAt = Now.AddDays(-1), ExpiresAt = Now.AddDays(1) };
    internal AuthenticationStore Store { get; } = new();
    internal AuthenticationPasswords Passwords { get; } = new();
    internal AuthenticationTokens Tokens { get; } = new();
    private readonly CancellationTokenSource cancellation = new();
    internal CancellationToken Token => cancellation.Token;
    // Exercise the supported default-policy path without chaining another concrete service.
    internal IdentityService Service => new(Store, Passwords, Tokens, new Clock());
    internal AuthenticationFixture()
    {
        User.RoleDefinition = new() { Id = RoleId, Code = "AUTH_TEST", Name = "Authentication test", BaseRole = SystemRoles.Sales,
            CreatedAt = Now.AddDays(-30), UpdatedAt = Now.AddDays(-30) };
        User.RoleDefinitionId = RoleId;
        Store.User = User; Store.Credential = Credential; Store.RefreshTokens.Add(Current);
    }
    internal void AsRetailer(bool active = true)
    {
        User.Role = SystemRoles.Retailer; User.IsActive = active; User.RoleDefinition!.BaseRole = SystemRoles.Retailer;
        User.RoleDefinition.Code = "RETAILER_TEST"; User.RoleDefinition.Name = "Retailer test";
        Store.Scope = IdentityScope.Empty;
    }
    internal Task<AuthenticationResult> Login(string identifier = "sales@example.test", string password = "Correct#Pass1") =>
        Service.LoginAsync(identifier, password, "127.0.0.1", Token);
    internal Task<AuthenticationResult> Refresh(string? ip = "127.0.0.1") => Service.RefreshAsync("old-refresh", ip, Token);
    internal async Task Error(Func<Task<AuthenticationResult>> action, string code, string message)
    {
        var error = await Assert.ThrowsAsync<IdentityOperationException>(action);
        Assert.Equal(code, error.Code); Assert.Equal(message, error.Message); NoIssuedTokens();
    }
    internal void NoIssuedTokens()
    {
        Assert.Empty(Store.Added); Assert.Empty(Tokens.AccessCalls); Assert.Equal(0, Tokens.Generated);
        Assert.Empty(Store.ScopeQueries); Assert.Empty(Store.PermissionQueries); Assert.Empty(Store.LabelQueries);
    }
    internal void NoPasswordVerification() => Assert.Empty(Passwords.Verifications);
    internal void Issued(AuthenticationResult result, string? ip = "127.0.0.1", bool mustChange = true)
    {
        Assert.Equal("access-token", result.AccessToken); Assert.Equal(Now.AddHours(1), result.AccessTokenExpiresAt);
        Assert.Equal("new-refresh", result.RefreshToken); Assert.Equal(Now.AddDays(30), result.RefreshTokenExpiresAt);
        Assert.Equal(UserId, result.User.Id); Assert.Equal("sales@example.test", result.User.Email);
        Assert.Equal("Sales User", result.User.FullName); Assert.Equal(User.Role, result.User.Role);
        Assert.Equal(mustChange, result.User.MustChangePassword); Assert.True(result.User.IsActive);
        Assert.Empty(result.User.Scope.WarehouseIds); Assert.Empty(result.User.Scope.RetailerIds);
        Assert.Equal(new[] { Region }, result.User.Scope.RegionIds); Assert.Equal(new[] { SalesGroup }, result.User.Scope.SalesGroupIds);
        Assert.Empty(result.User.ScopeLabels.Warehouses); Assert.Empty(result.User.ScopeLabels.Retailers);
        Assert.Equal(new[] { new ScopeLabel(Region, "HCM", "Ho Chi Minh") }, result.User.ScopeLabels.Regions);
        Assert.Equal(new[] { new ScopeLabel(SalesGroup, "HCM-A", "Sales group A") }, result.User.ScopeLabels.SalesGroups);
        // The configured test role has no selected screens/grants, which RoleService permits.
        Assert.Equal(RoleId, result.User.RoleDefinitionId); Assert.Equal("AUTH_TEST", result.User.RoleCode); Assert.Equal("Authentication test", result.User.RoleName); Assert.Empty(result.User.Permissions);
        var issued = Assert.Single(Store.Added); Assert.NotEqual(Guid.Empty, issued.Id);
        Assert.Equal(UserId, issued.UserAccountId); Assert.Equal("digest:new-refresh", issued.TokenHash);
        Assert.Equal(Now, issued.CreatedAt); Assert.Equal(Now.AddDays(30), issued.ExpiresAt);
        Assert.Equal(ip, issued.CreatedByIpAddress); Assert.Null(issued.RevokedAt); Assert.Null(issued.ReplacedByTokenId);
        var access = Assert.Single(Tokens.AccessCalls); Assert.Same(User, access.User); Assert.Equal(Now, access.At);
        Assert.Same(Store.Scope, access.Scope); Assert.Same(Store.Scope, Assert.Single(Store.LabelQueries));
        Assert.Equal(UserId, Assert.Single(Store.ScopeQueries)); Assert.Equal(UserId, Assert.Single(Store.PermissionQueries));
        Assert.Equal(1, Tokens.Generated);
    }
    internal void Rotated(AuthenticationResult result, string? ip = "127.0.0.1", bool mustChange = true)
    {
        Issued(result, ip, mustChange);
        Assert.Equal(Now, Current.RevokedAt); Assert.Equal(ip, Current.RevokedByIpAddress);
        Assert.Equal(Assert.Single(Store.Added).Id, Current.ReplacedByTokenId);
        Assert.Equal(new[] { "digest:old-refresh", "digest:new-refresh" }, Store.RefreshQueries);
        Assert.Equal(new[] { "old-refresh", "new-refresh", "new-refresh" }, Tokens.HashCalls);
        Assert.Equal(UserId, Assert.Single(Store.UserIdQueries)); Assert.Equal(UserId, Assert.Single(Store.CredentialQueries));
        Assert.Equal(2, Store.Saves); NoPasswordVerification();
    }
    internal void AllTokensForwarded() => Assert.All(Store.CancellationTokens, token => Assert.Equal(Token, token));
    public void Dispose() => cancellation.Dispose();
    private sealed class Clock : TimeProvider { public override DateTimeOffset GetUtcNow() => Now; }
}

internal sealed class AuthenticationPasswords : IPasswordHasher
{
    internal bool Verified { get; set; } = true;
    internal List<(string, string)> Verifications { get; } = [];
    public bool Verify(string password, string passwordHash) { Verifications.Add((password, passwordHash)); return Verified; }
    public string Hash(string password) => throw new InvalidOperationException("Authentication must not set a password.");
}

internal sealed class AuthenticationTokens : IIdentityTokenProvider
{
    internal List<(UserAccount User, IdentityScope Scope, DateTimeOffset At)> AccessCalls { get; } = [];
    internal List<string> HashCalls { get; } = [];
    internal int Generated { get; private set; }
    public TimeSpan RefreshTokenLifetime => TimeSpan.FromDays(30);
    public string GenerateOpaqueToken() { Generated++; return "new-refresh"; }
    public string HashOpaqueToken(string token) { HashCalls.Add(token); return "digest:" + token; }
    public IssuedAccessToken CreateAccessToken(UserAccount user, IdentityScope scope, DateTimeOffset issuedAt)
    { AccessCalls.Add((user, scope, issuedAt)); return new("access-token", issuedAt.AddHours(1)); }
}

internal sealed partial class AuthenticationStore : IIdentityStore
{
    internal UserAccount? User { get; set; }
    internal UserAccount? GoogleUser { get; set; }
    internal UserCredential? Credential { get; set; }
    internal List<RefreshToken> RefreshTokens { get; } = [];
    internal List<RefreshToken> Added { get; } = [];
    internal List<string> Emails { get; } = [];
    internal List<string> Phones { get; } = [];
    internal List<string> GoogleSubjects { get; } = [];
    internal List<AuditLog> Audits { get; } = [];
    internal List<Guid> UserIdQueries { get; } = [];
    internal List<Guid> CredentialQueries { get; } = [];
    internal List<string> RefreshQueries { get; } = [];
    internal List<Guid> ScopeQueries { get; } = [];
    internal List<Guid> PermissionQueries { get; } = [];
    internal List<IdentityScope> LabelQueries { get; } = [];
    internal List<CancellationToken> CancellationTokens { get; } = [];
    internal int Saves { get; private set; }
    // A Sales membership supplies the group and its region; Warehouse IDs are restricted to WarehouseKeeper.
    internal IdentityScope Scope { get; set; } = new([], [AuthenticationFixture.Region], [AuthenticationFixture.SalesGroup], []);
    public Task<UserAccount?> FindUserByEmailAsync(string normalizedEmail, CancellationToken cancellationToken)
    { CancellationTokens.Add(cancellationToken); Emails.Add(normalizedEmail); return Task.FromResult(User?.Email == normalizedEmail ? User : null); }
    public Task<UserAccount?> FindUserByPhoneAsync(string normalizedPhone, CancellationToken cancellationToken)
    { CancellationTokens.Add(cancellationToken); Phones.Add(normalizedPhone); return Task.FromResult(User?.Phone == normalizedPhone ? User : null); }
    public Task<UserAccount?> FindUserByGoogleSubjectAsync(string googleSubject, CancellationToken cancellationToken)
    { CancellationTokens.Add(cancellationToken); GoogleSubjects.Add(googleSubject); return Task.FromResult(GoogleUser?.GoogleSubject == googleSubject ? GoogleUser : null); }
    public Task<UserAccount?> FindUserByIdAsync(Guid userId, CancellationToken cancellationToken)
    { CancellationTokens.Add(cancellationToken); UserIdQueries.Add(userId); return Task.FromResult(User?.Id == userId ? User : null); }
    public Task<UserCredential?> FindCredentialAsync(Guid userId, CancellationToken cancellationToken)
    { CancellationTokens.Add(cancellationToken); CredentialQueries.Add(userId); return Task.FromResult(Credential?.UserAccountId == userId ? Credential : null); }
    public Task<RefreshToken?> FindRefreshTokenAsync(string tokenHash, CancellationToken cancellationToken)
    { CancellationTokens.Add(cancellationToken); RefreshQueries.Add(tokenHash); return Task.FromResult(RefreshTokens.SingleOrDefault(t => t.TokenHash == tokenHash)); }
    public Task<IdentityScope> GetScopeAsync(Guid userId, CancellationToken cancellationToken)
    { CancellationTokens.Add(cancellationToken); ScopeQueries.Add(userId); return Task.FromResult(Scope); }
    public Task<IdentityScopeLabels> GetScopeLabelsAsync(IdentityScope scope, CancellationToken cancellationToken)
    { CancellationTokens.Add(cancellationToken); LabelQueries.Add(scope); return Task.FromResult(scope.RegionIds.Count == 0 && scope.SalesGroupIds.Count == 0
        ? IdentityScopeLabels.Empty : new IdentityScopeLabels([], [new(AuthenticationFixture.Region, "HCM", "Ho Chi Minh")], [new(AuthenticationFixture.SalesGroup, "HCM-A", "Sales group A")], [])); }
    public Task<IReadOnlyCollection<string>> GetUserPermissionsAsync(Guid userId, CancellationToken cancellationToken)
    { CancellationTokens.Add(cancellationToken); PermissionQueries.Add(userId); return Task.FromResult<IReadOnlyCollection<string>>([]); }
    public void AddRefreshToken(RefreshToken refreshToken) { Added.Add(refreshToken); RefreshTokens.Add(refreshToken); }
    public void AddAuditLog(AuditLog auditLog) => Audits.Add(auditLog);
    public Task SaveChangesAsync(CancellationToken cancellationToken) { CancellationTokens.Add(cancellationToken); Saves++; return Task.CompletedTask; }
}
