using System.Text.Json;
using FSCM.Application.Features.Identity;
using FSCM.Domain.Authorization;
using FSCM.Domain.Entities;
using static FSCM.UnitTests.Identity.RecoveryFixture;

namespace FSCM.UnitTests.Identity;

internal sealed class UserManagementFixture : IDisposable
{
    private readonly RecoveryFixture recovery = new();
    internal RecoveryStore Store => recovery.Store;
    internal RecoveryPasswords Passwords => recovery.Passwords;
    internal UserAccount User => recovery.User;
    internal CancellationToken Token => recovery.Token;
    internal IdentityService Service => recovery.Service;
    internal UserManagementFixture()
    {
        Definition(SystemRoles.Sales, SystemRoles.Sales, true);
        Definition(SystemRoles.Retailer, SystemRoles.Retailer, true);
        Definition(SystemRoles.SalesManager, SystemRoles.SalesManager, true);
        Store.Roles.Add(User.RoleDefinition!);
        Store.PageRows.Add(User);
    }
    internal RoleDefinition Definition(string code, string role, bool system = false)
    {
        var row = new RoleDefinition { Id = Guid.NewGuid(), Code = code, Name = code + " name", BaseRole = role, IsSystem = system,
            CreatedAt = Now.AddDays(-20), UpdatedAt = Now.AddDays(-20) }; Store.Roles.Add(row); return row;
    }
    internal Task<CreatedUserResult> Create(string email = " NEW@example.test ", string name = " New User ", string role = SystemRoles.Sales,
        string phone = " 0912345678 ", string password = Password) => Service.CreateUserAsync(email, name, role, phone, password, Actor, Token);
    internal Task Status(bool active, string? reason = " reviewed ") => Service.SetActiveStatusAsync(UserId, active, reason, Actor, Token);
    internal void AsAdmin()
    {
        var definition = Definition(SystemRoles.Admin, SystemRoles.Admin, true); User.Role = SystemRoles.Admin;
        User.RoleDefinition = definition; User.RoleDefinitionId = definition.Id;
    }
    internal Task<AuthenticatedUser> Profile(string email = " OTHER@example.test ", string name = " Updated User ") => Service.UpdateProfileAsync(UserId, email, name, Actor, Token);
    internal Task<PagedUserResult> List(UserListQuery? query = null) => Service.ListUsersAsync(query ?? new(null, null, null, 1, 20), Token);
    internal Task Role(string role = SystemRoles.SalesManager) => Service.UpdateRoleAsync(UserId, role, Actor, Token);
    internal Task<AuthenticatedUser> Read() => Service.GetCurrentUserAsync(UserId, Token);
    internal void RoleChanged(RoleDefinition definition, string requested = SystemRoles.SalesManager, bool hasActiveRefresh = true)
    {
        Assert.Equal(definition.BaseRole, User.Role); Assert.Equal(definition.Id, User.RoleDefinitionId); Assert.Same(definition, User.RoleDefinition); Assert.Equal(Now, User.UpdatedAt);
        Assert.Equal("reset@example.test", User.Email); Assert.Equal("Sales User", User.FullName); Assert.True(User.IsActive);
        var audit = recovery.Audit("RoleUpdated", Actor); Assert.Null(audit.Reason);
        using var old = JsonDocument.Parse(audit.OldValues!); Assert.Equal(RoleCode, old.RootElement.GetProperty("Role").GetString());
        using var current = JsonDocument.Parse(audit.NewValues!); Assert.Equal(requested, current.RootElement.GetProperty("Role").GetString()); Assert.Equal(definition.Id, current.RootElement.GetProperty("RoleDefinitionId").GetGuid());
        if (hasActiveRefresh) recovery.Revocations(); else Assert.Null(recovery.Active.RevokedAt);
        Assert.Equal("old-digest", recovery.Credential.PasswordHash); Assert.Equal(Now.AddDays(-1), recovery.Credential.UpdatedAt);
        Assert.Equal(1, Store.Saves); Assert.Empty(Store.AddedUsers); Assert.Empty(Store.AddedCredentials); Assert.Empty(Store.AddedAccounts); Assert.Empty(Store.AddedRefresh);
        Assert.Empty(Passwords.Hashes); Assert.Empty(Passwords.Verifications); Assert.Equal(0, recovery.Tokens.Generated); recovery.AllTokens();
    }
    internal void Principal(AuthenticatedUser result, string role = SystemRoles.Sales, bool credential = true, bool active = true, DateTimeOffset? locked = null,
        Guid? definitionId = null, string definitionCode = RoleCode, string definitionName = "Recovery test")
    {
        Assert.Equal(UserId, result.Id); Assert.Equal("reset@example.test", result.Email); Assert.Equal("Sales User", result.FullName); Assert.Equal(role, result.Role);
        Assert.Equal(credential, result.MustChangePassword); Assert.Equal(active, result.IsActive); Assert.Equal(definitionId ?? RoleId, result.RoleDefinitionId);
        Assert.Equal(definitionCode, result.RoleCode); Assert.Equal(definitionName, result.RoleName); Assert.Equal(locked, result.LockedUntil);
        Assert.Same(Store.ReadScope, result.Scope); Assert.Same(Store.ReadLabels, result.ScopeLabels); Assert.Empty(result.Permissions); NoWrites();
        Assert.Equal(role, User.Role); Assert.Equal(definitionId ?? RoleId, User.RoleDefinitionId); Assert.Equal(definitionCode, User.RoleDefinition!.Code); Assert.Equal(definitionName, User.RoleDefinition.Name);
        Assert.Equal(Now.AddDays(-2), User.UpdatedAt); recovery.NoCredentialsChanged();
        Assert.Equal(new[] { "FindUserByIdAsync", "FindCredentialAsync", "GetScopeAsync", "GetScopeLabelsAsync", "GetUserPermissionsAsync" }, Store.Calls.Select(c => c.Method));
    }
    internal void Profiled(AuthenticatedUser result, string email = "other@example.test", string name = "Updated User", bool active = true)
    {
        Assert.Equal(UserId, User.Id); Assert.Equal(email, User.Email); Assert.Equal(name, User.FullName); Assert.Equal(Now, User.UpdatedAt); Assert.Equal(Now.AddDays(-30), User.CreatedAt);
        Assert.Equal("0901234567", User.Phone); Assert.Equal("Sales", User.Role); Assert.Equal("Local", User.IdentityProvider); Assert.Equal(active, User.IsActive);
        var audit = recovery.Audit("ProfileUpdated", Actor);
        using var old = JsonDocument.Parse(audit.OldValues!); Assert.Equal("reset@example.test", old.RootElement.GetProperty("Email").GetString()); Assert.Equal("Sales User", old.RootElement.GetProperty("FullName").GetString());
        using var current = JsonDocument.Parse(audit.NewValues!); Assert.Equal(email, current.RootElement.GetProperty("Email").GetString()); Assert.Equal(name, current.RootElement.GetProperty("FullName").GetString());
        Assert.Equal(UserId, result.Id); Assert.Equal(email, result.Email); Assert.Equal(name, result.FullName); Assert.Equal("Sales", result.Role); Assert.True(result.MustChangePassword); Assert.Equal(active, result.IsActive);
        Assert.Same(IdentityScope.Empty, result.Scope); Assert.Same(IdentityScopeLabels.Empty, result.ScopeLabels); Assert.Empty(result.Permissions); Assert.Equal(RoleId, result.RoleDefinitionId); Assert.Equal(RoleCode, result.RoleCode); Assert.Equal("Recovery test", result.RoleName); Assert.Null(result.LockedUntil);
        Assert.Equal(1, Store.Saves); Assert.Empty(Store.AddedUsers); Assert.Empty(Store.AddedAccounts); Assert.Empty(Store.AddedRefresh); Assert.Empty(Store.AddedCredentials);
        Assert.Empty(Passwords.Hashes); Assert.Empty(Passwords.Verifications); Assert.Equal(0, recovery.Tokens.Generated); Assert.Null(recovery.Active.RevokedAt); recovery.AllTokens();
    }
    internal void Listed(PagedUserResult result, int size = 20, int count = 1, string role = RoleCode, DateTimeOffset? locked = null)
    {
        Assert.Equal(1, result.Page); Assert.Equal(size, result.PageSize); Assert.Equal(count, result.TotalCount);
        var row = Assert.Single(result.Items); Assert.Equal(UserId, row.Id); Assert.Equal("reset@example.test", row.Email); Assert.Equal("0901234567", row.Phone); Assert.Equal("Sales User", row.FullName);
        Assert.Equal(role, row.Role); Assert.True(row.IsActive); Assert.Equal("Local", row.IdentityProvider); Assert.Equal(Now.AddDays(-30), row.CreatedAt); Assert.Equal(Now.AddDays(-2), row.UpdatedAt); Assert.Equal(locked, row.LockedUntil);
        var query = Assert.IsType<UserListQuery>(Store.Calls.Single(c => c.Method == "ListUsersAsync").Argument); Assert.Equal(Now, query.LockoutAsOf);
        var lookup = Assert.IsType<(Guid[], DateTimeOffset)>(Store.Calls.Single(c => c.Method == "GetLoginLockoutsAsync").Argument); Assert.Equal(new[] { UserId }, lookup.Item1); Assert.Equal(Now, lookup.Item2);
        NoWrites();
    }
    internal void Created(CreatedUserResult result, string role = SystemRoles.Sales, string name = "New User", RoleDefinition? definition = null)
    {
        definition ??= Store.Roles.Single(r => r.Code == role);
        var row = Assert.Single(Store.AddedUsers); Assert.NotEqual(Guid.Empty, row.Id); Assert.NotEqual(UserId, row.Id);
        Assert.Equal("new@example.test", row.Email); Assert.Equal("0912345678", row.Phone); Assert.Equal(name, row.FullName); Assert.Equal(role, row.Role);
        Assert.Equal(definition.Id, row.RoleDefinitionId); Assert.Same(definition, row.RoleDefinition); Assert.Equal("Local", row.IdentityProvider);
        Assert.Equal(role != SystemRoles.Retailer, row.IsActive); Assert.Equal(Now, row.CreatedAt); Assert.Equal(Now, row.UpdatedAt);
        if (role == SystemRoles.Retailer) { Assert.Empty(Store.AddedCredentials); Assert.Empty(Passwords.Hashes); }
        else
        {
            var credential = Assert.Single(Store.AddedCredentials); Assert.NotEqual(Guid.Empty, credential.Id); Assert.Equal(row.Id, credential.UserAccountId);
            Assert.Equal("new-digest", credential.PasswordHash); Assert.Equal(0, credential.FailedLoginCount); Assert.Null(credential.LockoutEndAt); Assert.False(credential.MustChangePassword);
            Assert.Equal(Now, credential.PasswordChangedAt); Assert.Equal(Now, credential.CreatedAt); Assert.Equal(Now, credential.UpdatedAt); Assert.Equal(new[] { Password }, Passwords.Hashes);
        }
        Assert.Equal(row.Id, result.UserId); Assert.Equal("new@example.test", result.Email); Assert.Equal(definition.Code, result.Role); Assert.Equal("Local", result.IdentityProvider);
        Assert.Null(result.ActivationToken); Assert.Null(result.ActivationTokenExpiresAt);
        var audit = Assert.Single(Store.Audits); Assert.NotEqual(Guid.Empty, audit.Id); Assert.Equal(Actor, audit.UserAccountId); Assert.Equal("UserAccount", audit.EntityName);
        Assert.Equal(row.Id, audit.EntityId); Assert.Equal("Created", audit.Action); Assert.Null(audit.OldValues); Assert.Equal(Now, audit.CreatedAt);
        using var json = JsonDocument.Parse(audit.NewValues!); Assert.Equal("new@example.test", json.RootElement.GetProperty("Email").GetString()); Assert.Equal("0912345678", json.RootElement.GetProperty("Phone").GetString());
        Assert.Equal(name, json.RootElement.GetProperty("FullName").GetString()); Assert.Equal(role, json.RootElement.GetProperty("Role").GetString()); Assert.Equal("Local", json.RootElement.GetProperty("IdentityProvider").GetString());
        Assert.Equal(row.IsActive, json.RootElement.GetProperty("IsActive").GetBoolean()); Assert.Equal(1, Store.Saves); Assert.Empty(Store.AddedAccounts); Assert.Empty(Store.AddedRefresh);
        Assert.Empty(Passwords.Verifications); recovery.AllTokens();
    }
    internal void StatusChanged(bool active, bool before = true, string? reason = "reviewed")
    {
        Assert.Equal(active, User.IsActive); Assert.Equal(Now, User.UpdatedAt); Assert.Equal("reset@example.test", User.Email); Assert.Equal("Sales User", User.FullName);
        var audit = recovery.Audit(active ? "Activated" : "Deactivated", Actor); Assert.Equal(reason, audit.Reason);
        using var old = JsonDocument.Parse(audit.OldValues!); Assert.Equal(before, old.RootElement.GetProperty("IsActive").GetBoolean());
        using var current = JsonDocument.Parse(audit.NewValues!); Assert.Equal(active, current.RootElement.GetProperty("IsActive").GetBoolean());
        if (!active) recovery.Revocations();
        Assert.Equal("old-digest", recovery.Credential.PasswordHash); Assert.Equal(Now.AddDays(-1), recovery.Credential.UpdatedAt);
        Assert.Equal(1, Store.Saves); Assert.Empty(Store.AddedUsers); Assert.Empty(Store.AddedCredentials); Assert.Empty(Store.AddedAccounts); Assert.Empty(Store.AddedRefresh);
        Assert.Empty(Passwords.Hashes); Assert.Empty(Passwords.Verifications); recovery.AllTokens();
    }
    internal async Task Error(Func<Task> act, string code, string message)
    { await recovery.Error(act, code, message); NoWrites(); }
    internal void NoWrites() { recovery.NoWrites(); Assert.Empty(Store.AddedUsers); }
    internal void Unchanged()
    { Assert.True(User.IsActive); Assert.Equal(Now.AddDays(-2), User.UpdatedAt); Assert.Equal("reset@example.test", User.Email); Assert.Equal("Sales User", User.FullName); }
    internal void Tokens() => recovery.AllTokens();
    public void Dispose() => recovery.Dispose();
}

internal sealed partial class RecoveryStore
{
    internal List<RoleDefinition> Roles { get; } = [];
    internal List<UserAccount> Directory { get; } = [];
    internal List<UserAccount> AddedUsers { get; } = [];
    // Rows are an already filtered store page; tests separately assert every normalized query field.
    internal List<UserAccount> PageRows { get; } = [];
    internal int PageTotal { get; set; } = 1;
    internal IdentityScope ReadScope { get; set; } = IdentityScope.Empty;
    internal IdentityScopeLabels ReadLabels { get; set; } = IdentityScopeLabels.Empty;
    public Task<bool> RoleExistsAsync(string role, CancellationToken ct)
    { Call(nameof(RoleExistsAsync), role, ct); return Task.FromResult(SystemRoles.All.Contains(role) || Roles.Any(r => r.Code.Equals(role, StringComparison.OrdinalIgnoreCase))); }
    public Task<RoleDefinition?> FindRoleAsync(string code, CancellationToken ct)
    { Call(nameof(FindRoleAsync), code, ct); return Task.FromResult(Roles.SingleOrDefault(r => r.Code.Equals(code, StringComparison.OrdinalIgnoreCase))); }
    public Task<UserAccount?> FindUserByPhoneAsync(string phone, CancellationToken ct)
    { Call(nameof(FindUserByPhoneAsync), phone, ct); return Task.FromResult(User?.Phone == phone ? User : Directory.Concat(AddedUsers).SingleOrDefault(u => u.Phone == phone)); }
    public void AddUser(UserAccount user) => AddedUsers.Add(user);
    public Task<(IReadOnlyCollection<UserAccount> Items, int TotalCount)> ListUsersAsync(UserListQuery query, CancellationToken ct)
    { Call(nameof(ListUsersAsync), query, ct); return Task.FromResult<(IReadOnlyCollection<UserAccount>, int)>((PageRows.ToArray(), PageTotal)); }
    public Task<IReadOnlyDictionary<Guid, DateTimeOffset>> GetLoginLockoutsAsync(Guid[] ids, DateTimeOffset at, CancellationToken ct)
    {
        Call(nameof(GetLoginLockoutsAsync), (ids.ToArray(), at), ct); var result = new Dictionary<Guid, DateTimeOffset>();
        if (Credential?.LockoutEndAt is DateTimeOffset deadline && deadline > at && ids.Contains(Credential.UserAccountId)) result.Add(Credential.UserAccountId, deadline);
        return Task.FromResult<IReadOnlyDictionary<Guid, DateTimeOffset>>(result);
    }
}
