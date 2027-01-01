using System.Text.Json;
using FSCM.Application.Features.Identity;
using FSCM.Domain.Authorization;
using FSCM.Domain.Entities;

namespace FSCM.UnitTests.Identity;

internal sealed class RecoveryFixture : IDisposable
{
    internal static readonly DateTimeOffset Now = AuthenticationFixture.Now;
    internal static readonly Guid UserId = AuthenticationFixture.UserId;
    internal static readonly Guid Actor = Guid.Parse("a4000000-0000-0000-0000-000000000001");
    internal static readonly Guid RoleId = Guid.Parse("a6000000-0000-0000-0000-000000000001");
    internal const string RoleCode = "RECOVERY_TEST";
    internal const string Password = "Another#Pass2";
    internal const string MinimumPassword = "New#Pass1234";
    internal const string PasswordError = "Password must be at least 12 characters and contain uppercase, lowercase, numeric, and special characters.";
    private readonly CancellationTokenSource cancellation = new();
    internal CancellationToken Token => cancellation.Token;
    internal void Cancel() => cancellation.Cancel();
    internal UserAccount User { get; } = new() { Id = UserId, Email = "reset@example.test", FullName = "Sales User", Phone = "0901234567", Role = "Sales", IdentityProvider = "Local", IsActive = true, CreatedAt = Now.AddDays(-30), UpdatedAt = Now.AddDays(-2) };
    internal UserCredential Credential { get; } = new() { Id = Guid.NewGuid(), UserAccountId = UserId, PasswordHash = "old-digest", CreatedAt = Now.AddDays(-10), UpdatedAt = Now.AddDays(-1), MustChangePassword = true };
    internal AccountToken Account { get; }
    internal RefreshToken Active { get; } = new() { Id = Guid.NewGuid(), UserAccountId = UserId, TokenHash = "digest:old-refresh", CreatedAt = Now.AddDays(-1), ExpiresAt = Now.AddDays(1) };
    internal RefreshToken Expired { get; } = new() { Id = Guid.NewGuid(), UserAccountId = UserId, TokenHash = "digest:expired-refresh", CreatedAt = Now.AddDays(-2), ExpiresAt = Now.AddTicks(-1) };
    internal RefreshToken Revoked { get; } = new() { Id = Guid.NewGuid(), UserAccountId = UserId, TokenHash = "digest:revoked-refresh", CreatedAt = Now.AddDays(-2), ExpiresAt = Now.AddDays(1), RevokedAt = Now.AddHours(-1) };
    internal RecoveryStore Store { get; } = new();
    internal RecoveryPasswords Passwords { get; } = new();
    internal AuthenticationTokens Tokens { get; } = new();
    // Optional PasswordSecurityService uses its supported default-policy path (5 attempts / 15 minutes).
    // Configured host policy and notification orchestration require separate verification.
    internal IdentityService Service => new(Store, Passwords, Tokens, new Clock());
    internal RecoveryFixture(bool activation = false)
    {
        User.RoleDefinition = new() { Id = RoleId, Code = RoleCode, Name = "Recovery test", BaseRole = "Sales", CreatedAt = Now.AddDays(-40), UpdatedAt = Now.AddDays(-40) };
        User.RoleDefinitionId = RoleId;
        Account = new() { Id = Guid.NewGuid(), UserAccountId = UserId, TokenHash = "digest:recovery-token",
            Purpose = activation ? AccountTokenPurposes.Activation : AccountTokenPurposes.PasswordReset, CreatedAt = Now.AddMinutes(-2), ExpiresAt = Now.AddMinutes(45) };
        User.IsActive = !activation; Store.User = User; Store.Credential = Credential; Store.Accounts.Add(Account); Store.Refresh.AddRange([Active, Expired, Revoked]);
    }
    internal Task Activate(string password = Password) => Service.ActivateAsync("recovery-token", password, Token);
    internal Task Reset(string password = Password) => Service.ResetPasswordAsync("recovery-token", password, Token);
    internal Task<PasswordResetTicket?> Request(TimeSpan? lifetime = null) => Service.RequestPasswordResetAsync(" RESET@example.test ", TimeSpan.FromSeconds(60), lifetime ?? TimeSpan.FromMinutes(45), Token);
    internal Task Verify(string password = "Current#Pass1") => Service.VerifyCurrentPasswordAsync(UserId, password, Token);
    internal Task<AuthenticationResult> Change(string current = "Current#Pass1", string next = Password, string? confirm = null) => Service.ChangePasswordAsync(UserId, current, next, confirm ?? next, "127.0.0.1", Token);
    internal Task Unlock(string? reason = "  verified by admin  ", DateTimeOffset? expected = null) => Service.UnlockLoginAsync(UserId, reason, expected ?? Now.AddMinutes(15), Actor, Token);
    internal void PasswordUpdated(bool created = false, string password = Password)
    {
        var credential = Store.Credential!; Assert.Equal(UserId, credential.UserAccountId); Assert.NotEqual(Guid.Empty, credential.Id);
        Assert.Equal("new-digest", credential.PasswordHash); Assert.Equal(0, credential.FailedLoginCount); Assert.Null(credential.LockoutEndAt); Assert.False(credential.MustChangePassword);
        Assert.Equal(Now, credential.PasswordChangedAt); Assert.Equal(Now, credential.UpdatedAt); Assert.Equal(created ? Now : Now.AddDays(-10), credential.CreatedAt);
        Assert.Equal(new[] { password }, Passwords.Hashes);
        if (created) Assert.Same(credential, Assert.Single(Store.AddedCredentials)); else Assert.Empty(Store.AddedCredentials);
        Assert.Equal(Now, Account.ConsumedAt); Assert.Equal(1, Store.Saves); Assert.Empty(Store.AddedRefresh); Assert.Empty(Store.AddedAccounts); Assert.Empty(Store.Audits); AllTokens();
        Assert.Equal(new[] { "recovery-token" }, Tokens.HashCalls); Assert.Equal(0, Tokens.Generated); Assert.Empty(Tokens.AccessCalls);
    }
    internal void Revocations()
    { Assert.Equal(Now, Active.RevokedAt); Assert.Null(Active.RevokedByIpAddress); Assert.Null(Expired.RevokedAt); Assert.Equal(Now.AddHours(-1), Revoked.RevokedAt); }
    internal void NoCredentialsChanged()
    {
        Assert.Equal("old-digest", Credential.PasswordHash); Assert.True(Credential.MustChangePassword); Assert.Null(Credential.PasswordChangedAt);
        Assert.Equal(Now.AddDays(-1), Credential.UpdatedAt); Assert.Empty(Passwords.Hashes); Assert.Empty(Store.AddedCredentials); Assert.Null(Account.ConsumedAt);
    }
    internal async Task Error(Func<Task> act, string code, string message)
    { var error = await Assert.ThrowsAsync<IdentityOperationException>(act); Assert.Equal(code, error.Code); Assert.Equal(message, error.Message); AllTokens(); }
    internal void NoWrites()
    {
        Assert.Equal(0, Store.Saves); Assert.Empty(Store.AddedCredentials); Assert.Empty(Store.AddedAccounts); Assert.Empty(Store.AddedRefresh); Assert.Empty(Store.Audits);
        Assert.Empty(Passwords.Hashes); Assert.Equal(0, Tokens.Generated); Assert.Empty(Tokens.AccessCalls); AllTokens();
    }
    internal void Ticket(PasswordResetTicket? ticket, TimeSpan? lifetime = null, int minutes = 45)
    {
        Assert.NotNull(ticket); Assert.Equal("reset@example.test", ticket.Email); Assert.Equal("Sales User", ticket.FullName); Assert.Equal("new-refresh", ticket.RawToken); Assert.Equal(minutes, ticket.LifetimeMinutes);
        var row = Assert.Single(Store.AddedAccounts); Assert.NotEqual(Guid.Empty, row.Id); Assert.Equal(UserId, row.UserAccountId); Assert.Equal(AccountTokenPurposes.PasswordReset, row.Purpose);
        Assert.Equal("digest:new-refresh", row.TokenHash); Assert.Equal(Now, row.CreatedAt); Assert.Equal(Now.Add(lifetime ?? TimeSpan.FromMinutes(45)), row.ExpiresAt); Assert.Null(row.ConsumedAt);
        Assert.Equal(1, Tokens.Generated); Assert.Equal(new[] { "new-refresh" }, Tokens.HashCalls); Assert.Empty(Tokens.AccessCalls); Assert.Empty(Passwords.Hashes); Assert.Empty(Passwords.Verifications);
        Assert.Empty(Store.AddedCredentials); Assert.Empty(Store.AddedRefresh); Assert.Empty(Store.Audits); Assert.Equal(1, Store.Saves); Assert.Equal(Now.AddDays(-2), User.UpdatedAt); AllTokens();
    }
    internal void Changed(AuthenticationResult result, string password = Password)
    {
        Assert.Equal("new-digest", Credential.PasswordHash); Assert.Equal(0, Credential.FailedLoginCount); Assert.Null(Credential.LockoutEndAt); Assert.False(Credential.MustChangePassword);
        Assert.Equal(Now, Credential.PasswordChangedAt); Assert.Equal(Now, Credential.UpdatedAt); Assert.Equal(new[] { password }, Passwords.Hashes); Revocations();
        var audit = Audit("PasswordChanged", UserId); Assert.Null(audit.OldValues); Assert.Null(audit.NewValues); Assert.Null(audit.Reason);
        Assert.Equal("access-token", result.AccessToken); Assert.Equal(Now.AddHours(1), result.AccessTokenExpiresAt); Assert.Equal("new-refresh", result.RefreshToken); Assert.Equal(Now.AddDays(30), result.RefreshTokenExpiresAt);
        Assert.Equal(UserId, result.User.Id); Assert.Equal("reset@example.test", result.User.Email); Assert.Equal("Sales User", result.User.FullName); Assert.Equal("Sales", result.User.Role); Assert.True(result.User.IsActive); Assert.False(result.User.MustChangePassword);
        Assert.Same(IdentityScope.Empty, result.User.Scope); Assert.Same(IdentityScopeLabels.Empty, result.User.ScopeLabels); Assert.Equal(RoleId, result.User.RoleDefinitionId); Assert.Equal(RoleCode, result.User.RoleCode); Assert.Equal("Recovery test", result.User.RoleName); Assert.Empty(result.User.Permissions);
        var refresh = Assert.Single(Store.AddedRefresh); Assert.NotEqual(Guid.Empty, refresh.Id); Assert.Equal(UserId, refresh.UserAccountId); Assert.Equal("digest:new-refresh", refresh.TokenHash);
        Assert.Equal(Now, refresh.CreatedAt); Assert.Equal(Now.AddDays(30), refresh.ExpiresAt); Assert.Equal("127.0.0.1", refresh.CreatedByIpAddress); Assert.Null(refresh.RevokedAt);
        var access = Assert.Single(Tokens.AccessCalls); Assert.Same(User, access.User); Assert.Same(IdentityScope.Empty, access.Scope); Assert.Equal(Now, access.At);
        Assert.Equal(1, Tokens.Generated); Assert.Equal(1, Store.Saves); Assert.Empty(Store.AddedAccounts); Assert.Empty(Store.AddedCredentials); Assert.Null(Account.ConsumedAt); AllTokens();
    }
    internal AuditLog Audit(string action, Guid actor)
    {
        var row = Assert.Single(Store.Audits); Assert.NotEqual(Guid.Empty, row.Id); Assert.Equal(UserId, row.EntityId); Assert.Equal("UserAccount", row.EntityName);
        Assert.Equal(actor, row.UserAccountId); Assert.Equal(action, row.Action); Assert.Equal(Now, row.CreatedAt); return row;
    }
    internal void Unlocked(string reason = "verified by admin", int before = 0, DateTimeOffset? deadline = null)
    {
        Assert.Equal(0, Credential.FailedLoginCount); Assert.Null(Credential.LockoutEndAt); Assert.Equal(Now, Credential.UpdatedAt); Assert.Equal("old-digest", Credential.PasswordHash);
        Assert.True(Credential.MustChangePassword); Assert.Null(Credential.PasswordChangedAt); var row = Audit("LoginLockoutCleared", Actor); Assert.Equal(reason, row.Reason);
        using var old = JsonDocument.Parse(row.OldValues!); Assert.Equal(before, old.RootElement.GetProperty("FailedLoginCount").GetInt32()); Assert.Equal(deadline ?? Now.AddMinutes(15), old.RootElement.GetProperty("LockoutEndAt").GetDateTimeOffset());
        using var updated = JsonDocument.Parse(row.NewValues!); Assert.Equal(0, updated.RootElement.GetProperty("FailedLoginCount").GetInt32()); Assert.Equal(JsonValueKind.Null, updated.RootElement.GetProperty("LockoutEndAt").ValueKind);
        Assert.Equal(1, Store.Saves); Assert.Empty(Passwords.Hashes); Assert.Empty(Passwords.Verifications); Assert.Equal(0, Tokens.Generated); Assert.Empty(Store.AddedRefresh); AllTokens();
    }
    internal void Failed(int count, DateTimeOffset? lockedUntil = null)
    {
        Assert.Equal(count, Credential.FailedLoginCount); Assert.Equal(lockedUntil, Credential.LockoutEndAt); Assert.Equal(Now, Credential.UpdatedAt);
        Assert.Equal("old-digest", Credential.PasswordHash); Assert.True(Credential.MustChangePassword); Assert.Null(Credential.PasswordChangedAt);
        Assert.Equal(("Wrong#Pass1", "old-digest"), Assert.Single(Passwords.Verifications)); Assert.Empty(Passwords.Hashes); Assert.Equal(1, Store.Saves);
        Assert.Equal(0, Tokens.Generated); Assert.Empty(Tokens.AccessCalls); Assert.Empty(Store.Audits); Assert.Empty(Store.AddedAccounts); Assert.Empty(Store.AddedRefresh);
        Assert.Null(Active.RevokedAt); Assert.Null(Account.ConsumedAt); AllTokens();
    }
    internal void AllTokens() => Assert.All(Store.Calls, call => Assert.Equal(Token, call.Token));
    public void Dispose() => cancellation.Dispose();
    private sealed class Clock : TimeProvider { public override DateTimeOffset GetUtcNow() => Now; }
}

internal sealed class RecoveryPasswords : IPasswordHasher
{
    internal List<string> Hashes { get; } = [];
    internal List<(string Password, string Hash)> Verifications { get; } = [];
    public string Hash(string password) { Hashes.Add(password); return "new-digest"; }
    public bool Verify(string password, string hash) { Verifications.Add((password, hash)); return password == "Current#Pass1" && hash == "old-digest"; }
}

internal sealed partial class RecoveryStore : IIdentityStore
{
    internal UserAccount? User { get; set; }
    internal UserCredential? Credential { get; set; }
    internal List<AccountToken> Accounts { get; } = [];
    internal List<RefreshToken> Refresh { get; } = [];
    internal List<AccountToken> AddedAccounts { get; } = [];
    internal List<RefreshToken> AddedRefresh { get; } = [];
    internal List<UserCredential> AddedCredentials { get; } = [];
    internal List<AuditLog> Audits { get; } = [];
    internal List<(string Method, object? Argument, CancellationToken Token)> Calls { get; } = [];
    internal string? FailingMethod { get; set; }
    internal Exception? Failure { get; set; }
    internal int Saves { get; private set; }
    private void Call(string method, object? argument, CancellationToken ct)
    { Calls.Add((method, argument, ct)); if (method == FailingMethod) throw Failure ?? new IOException("store failed"); }
    public Task<UserAccount?> FindUserByIdAsync(Guid id, CancellationToken ct)
    { Call(nameof(FindUserByIdAsync), id, ct); return Task.FromResult(User?.Id == id ? User : Directory.Concat(AddedUsers).SingleOrDefault(u => u.Id == id)); }
    public Task<UserAccount?> FindUserByEmailAsync(string email, CancellationToken ct)
    { Call(nameof(FindUserByEmailAsync), email, ct); return Task.FromResult(User?.Email == email ? User : Directory.Concat(AddedUsers).SingleOrDefault(u => u.Email == email)); }
    public Task<UserCredential?> FindCredentialAsync(Guid id, CancellationToken ct)
    { Call(nameof(FindCredentialAsync), id, ct); return Task.FromResult(Credential?.UserAccountId == id ? Credential : AddedCredentials.SingleOrDefault(c => c.UserAccountId == id)); }
    public Task<AccountToken?> FindAccountTokenAsync(string hash, string purpose, CancellationToken ct)
    { Call(nameof(FindAccountTokenAsync), (hash, purpose), ct); return Task.FromResult(Accounts.SingleOrDefault(t => t.TokenHash == hash && t.Purpose == purpose)); }
    public Task<DateTimeOffset?> FindLatestAccountTokenCreatedAtAsync(Guid id, string purpose, CancellationToken ct)
    { Call(nameof(FindLatestAccountTokenCreatedAtAsync), (id, purpose), ct); return Task.FromResult(Accounts.Where(t => t.UserAccountId == id && t.Purpose == purpose).Select(t => (DateTimeOffset?)t.CreatedAt).Max()); }
    public Task<RefreshToken?> FindRefreshTokenAsync(string hash, CancellationToken ct)
    { Call(nameof(FindRefreshTokenAsync), hash, ct); return Task.FromResult(Refresh.SingleOrDefault(t => t.TokenHash == hash)); }
    public Task<IReadOnlyCollection<RefreshToken>> GetActiveRefreshTokensAsync(Guid id, DateTimeOffset at, CancellationToken ct)
    { Call(nameof(GetActiveRefreshTokensAsync), (id, at), ct); return Task.FromResult<IReadOnlyCollection<RefreshToken>>(Refresh.Where(t => t.UserAccountId == id && t.RevokedAt is null && t.ExpiresAt > at).ToArray()); }
    public Task<IdentityScope> GetScopeAsync(Guid id, CancellationToken ct)
    { Call(nameof(GetScopeAsync), id, ct); return Task.FromResult(ReadScope); }
    public Task<IdentityScopeLabels> GetScopeLabelsAsync(IdentityScope scope, CancellationToken ct)
    { Call(nameof(GetScopeLabelsAsync), scope, ct); return Task.FromResult(ReadLabels); }
    public Task<IReadOnlyCollection<string>> GetUserPermissionsAsync(Guid id, CancellationToken ct)
    { Call(nameof(GetUserPermissionsAsync), id, ct); return Task.FromResult<IReadOnlyCollection<string>>([]); }
    public void AddCredential(UserCredential credential) { if (Credential is null || Credential.UserAccountId == credential.UserAccountId) Credential = credential; AddedCredentials.Add(credential); }
    public void AddAccountToken(AccountToken token) { Accounts.Add(token); AddedAccounts.Add(token); }
    public void AddRefreshToken(RefreshToken token) { Refresh.Add(token); AddedRefresh.Add(token); }
    public void AddAuditLog(AuditLog audit) => Audits.Add(audit);
    public Task SaveChangesAsync(CancellationToken ct) { Saves++; Call(nameof(SaveChangesAsync), null, ct); return Task.CompletedTask; }
}
