using System.Text.Json;
using FSCM.Application.Features.Roles;
using FSCM.Domain.Authorization;
using FSCM.Domain.Entities;

namespace FSCM.UnitTests.Roles;

internal sealed class RoleFixture : IDisposable
{
    internal static readonly DateTimeOffset Now = new(2027, 1, 10, 3, 0, 0, TimeSpan.Zero);
    internal static readonly Guid RoleId = Guid.Parse("ad000000-0000-0000-0000-000000000001");
    internal static readonly Guid Actor = Guid.Parse("ad000000-0000-0000-0000-000000000002");
    private readonly CancellationTokenSource cancellation = new();
    internal CancellationToken Token => cancellation.Token;
    internal RoleCommandStore Store { get; } = new();
    internal RoleService Service => new(Store, new Clock());
    internal RoleDefinition Seed(string code = "CUSTOM", string name = "Old role", string business = SystemRoles.WarehouseKeeper, bool system = false, params string[] permissions)
    {
        var row = new RoleDefinition { Id = Store.Roles.Count == 0 ? RoleId : Guid.NewGuid(), Code = code, Name = name, BaseRole = business,
            Description = "Old description", IsSystem = system, CreatedAt = Now.AddDays(-20), UpdatedAt = Now.AddDays(-3) };
        foreach (var key in permissions) row.Permissions.Add(new RolePermission { Id = Guid.NewGuid(), RoleId = row.Id, PermissionKey = key, CreatedAt = Now.AddDays(-3) });
        Store.Roles.Add(row); return row;
    }
    internal void Mapping(string screen, string api, string business = SystemRoles.WarehouseKeeper) => Store.Mappings.Add(new ScreenApiMapping
        { BusinessRole = business, ScreenCode = screen, ApiCode = api });
    internal Task<RoleDetailsDto> Create(CreateRoleRequest? request = null) => Service.CreateRoleAsync(request ?? new(" NEW ", " New role ", " New description ",
        BaseRole: SystemRoles.WarehouseKeeper, SelectedScreenCodes: ["orders"]), Actor, Token);
    internal Task<RoleDetailsDto> Update(UpdateRoleRequest? request = null) => Service.UpdateRoleAsync(RoleId, request ?? new(" New role ", " New description ", SelectedScreenCodes: ["orders"]), Actor, Token);
    internal Task Delete() => Service.DeleteRoleAsync(RoleId, Actor, Token);
    internal Task<RoleDetailsDto> Read() => Service.GetRoleByIdAsync(RoleId, Token);
    internal Task<IReadOnlyList<RoleSummaryDto>> List(string? search = null) => Service.ListRolesAsync(search, Token);
    internal void Cancel() => cancellation.Cancel();
    internal void NoWrites(int transactions = 0)
    {
        Assert.Empty(Store.Added); Assert.Empty(Store.Removed); Assert.Empty(Store.Replacements); Assert.Empty(Store.Audits); Assert.Equal(0, Store.Saves);
        Assert.Equal(transactions, Store.Transactions); AllTokens();
    }
    internal void AllTokens() => Assert.All(Store.Calls, c => Assert.Equal(Token, c.Token));
    internal void Details(RoleDetailsDto result, RoleDefinition row, string[] permissions, int users = 0)
    {
        Assert.Equal(row.Id, result.Id); Assert.Equal(row.Code, result.Code); Assert.Equal(row.Name, result.Name); Assert.Equal(row.Description, result.Description);
        Assert.Equal(row.BaseRole, result.BaseRole); Assert.Equal(row.IsSystem, result.IsSystem); Assert.Equal(row.CreatedAt, result.CreatedAt); Assert.Equal(row.UpdatedAt, result.UpdatedAt);
        Assert.Equal(permissions.Order(StringComparer.Ordinal), result.Permissions.Order(StringComparer.Ordinal)); Assert.Equal(users, result.UserCount); AllTokens();
    }
    internal void Created(RoleDetailsDto result, string[] permissions, string code = "NEW", string name = "New role", string? description = "New description", string business = SystemRoles.WarehouseKeeper)
    {
        var row = Assert.Single(Store.Added); Assert.NotEqual(Guid.Empty, row.Id); Assert.Equal(code, row.Code); Assert.Equal(name, row.Name); Assert.Equal(description, row.Description);
        Assert.Equal(business, row.BaseRole); Assert.False(row.IsSystem); Assert.Equal(Now, row.CreatedAt); Assert.Equal(Now, row.UpdatedAt);
        Assert.Equal(permissions, row.Permissions.Select(p => p.PermissionKey)); Assert.All(row.Permissions, p => { Assert.NotEqual(Guid.Empty, p.Id); Assert.Equal(row.Id, p.RoleId); Assert.Equal(Now, p.CreatedAt); });
        Assert.Equal(row.Permissions.Count, row.Permissions.Select(p => p.Id).Distinct().Count());
        Details(result, row, permissions); Audit(row, "Create", null, permissions, code, name, description, business);
        Assert.Equal(1, Store.Transactions); Assert.Equal(1, Store.Completed); Assert.Equal(1, Store.Saves); Assert.Empty(Store.Removed); Assert.Empty(Store.Replacements);
    }
    internal void Updated(RoleDetailsDto result, RoleDefinition row, string[] permissions, string name = "New role", string? description = "New description", int users = 0, string[]? oldPermissions = null, bool admin = false)
    {
        Assert.Equal(RoleId, row.Id); Assert.Equal(admin ? SystemRoles.Admin : "CUSTOM", row.Code);
        Assert.Equal(admin ? SystemRoles.Admin : SystemRoles.WarehouseKeeper, row.BaseRole); Assert.Equal(admin, row.IsSystem);
        Assert.Equal(name, row.Name); Assert.Equal(description, row.Description); Assert.Equal(Now, row.UpdatedAt); Assert.Equal(Now.AddDays(-20), row.CreatedAt);
        Assert.Equal(permissions, row.Permissions.Select(p => p.PermissionKey).OrderBy(k => k));
        if (admin) Assert.Empty(Store.Replacements);
        else
        {
            var replacement = Assert.Single(Store.Replacements); Assert.Same(row, replacement.Role); Assert.Equal(permissions, replacement.Keys); Assert.Equal(Now, replacement.At);
            Assert.All(row.Permissions, p => { Assert.Equal(row.Id, p.RoleId); Assert.NotEqual(Guid.Empty, p.Id); Assert.Equal(Now, p.CreatedAt); });
        }
        Details(result, row, permissions, users); Audit(row, "Update", oldPermissions ?? ["dashboard"], permissions, row.Code, name, description, row.BaseRole);
        Assert.Equal(1, Store.Transactions); Assert.Equal(1, Store.Completed); Assert.Equal(1, Store.Saves); Assert.Empty(Store.Added); Assert.Empty(Store.Removed);
    }
    internal void Audit(RoleDefinition row, string action, string[]? oldPermissions, string[] permissions, string code, string name, string? description, string business)
    {
        var audit = Assert.Single(Store.Audits); Assert.NotEqual(Guid.Empty, audit.Id); Assert.Equal(Actor, audit.UserAccountId); Assert.Equal("RoleDefinition", audit.EntityName);
        Assert.Equal(row.Id, audit.EntityId); Assert.Equal(action, audit.Action); Assert.Equal(Now, audit.CreatedAt); Assert.Null(audit.Reason);
        if (oldPermissions is null) Assert.Null(audit.OldValues);
        else Snapshot(audit.OldValues, code, "Old role", "Old description", business, oldPermissions);
        if (action == "Delete") Assert.Null(audit.NewValues); else Snapshot(audit.NewValues, code, name, description, business, permissions);
    }
    internal static void Snapshot(string? json, string code, string name, string? description, string business, string[] permissions)
    {
        using var doc = JsonDocument.Parse(json!); var value = doc.RootElement;
        Assert.Equal(code, value.GetProperty("Code").GetString()); Assert.Equal(name, value.GetProperty("Name").GetString()); Assert.Equal(description, value.GetProperty("Description").GetString());
        Assert.Equal(business, value.GetProperty("BaseRole").GetString()); Assert.Equal(permissions.Order(StringComparer.Ordinal), value.GetProperty("Permissions").EnumerateArray().Select(p => p.GetString()).Order(StringComparer.Ordinal));
    }
    internal void Deleted(RoleDefinition row, string[] permissions)
    {
        Assert.Equal(RoleId, row.Id); Assert.Equal("CUSTOM", row.Code); Assert.Equal("Old role", row.Name); Assert.Equal("Old description", row.Description); Assert.False(row.IsSystem);
        Assert.Equal(Now.AddDays(-20), row.CreatedAt); Assert.Equal(Now.AddDays(-3), row.UpdatedAt);
        Assert.Same(row, Assert.Single(Store.Removed)); Assert.DoesNotContain(row, Store.Roles); Assert.Empty(Store.Added); Assert.Empty(Store.Replacements);
        Audit(row, "Delete", permissions, [], row.Code, row.Name, row.Description, row.BaseRole); Assert.Equal(1, Store.Saves); Assert.Equal(0, Store.Transactions); AllTokens();
    }
    public void Dispose() => cancellation.Dispose();
    private sealed class Clock : TimeProvider { public override DateTimeOffset GetUtcNow() => Now; }
}

internal sealed class RoleCommandStore : IRoleStore
{
    internal List<RoleDefinition> Roles { get; } = [];
    internal List<(string RoleCode, bool Active)> Users { get; } = [];
    internal List<ScreenApiMapping> Mappings { get; } = [];
    internal List<RoleDefinition> Added { get; } = [];
    internal List<RoleDefinition> Removed { get; } = [];
    internal List<AuditLog> Audits { get; } = [];
    internal List<(RoleDefinition Role, string[] Keys, DateTimeOffset At)> Replacements { get; } = [];
    internal List<(string Method, object? Argument, CancellationToken Token)> Calls { get; } = [];
    internal string? FailingMethod { get; set; }
    internal Exception? Failure { get; set; }
    internal int Saves { get; private set; }
    internal int Transactions { get; private set; }
    internal int Completed { get; private set; }
    private void Call(string method, object? argument, CancellationToken ct)
    { Calls.Add((method, argument, ct)); ct.ThrowIfCancellationRequested(); if (method == FailingMethod) throw Failure ?? new IOException("role store failed"); }
    public Task<RoleDefinition?> FindByIdAsync(Guid id, CancellationToken ct)
    { Call(nameof(FindByIdAsync), id, ct); return Task.FromResult(Roles.SingleOrDefault(r => r.Id == id)); }
    public Task<bool> ExistsByCodeAsync(string code, CancellationToken ct)
    { Call(nameof(ExistsByCodeAsync), code, ct); return Task.FromResult(Roles.Any(r => string.Equals(r.Code, code, StringComparison.OrdinalIgnoreCase))); }
    public Task<bool> HasUsersAssignedAsync(string code, CancellationToken ct)
    { Call(nameof(HasUsersAssignedAsync), code, ct); return Task.FromResult(Users.Any(u => string.Equals(u.RoleCode, code, StringComparison.OrdinalIgnoreCase))); }
    public Task<int> CountUsersAssignedAsync(string code, CancellationToken ct)
    { Call(nameof(CountUsersAssignedAsync), code, ct); return Task.FromResult(Users.Count(u => string.Equals(u.RoleCode, code, StringComparison.OrdinalIgnoreCase))); }
    public Task<IReadOnlyList<(RoleDefinition Role, int UserCount)>> ListRolesAsync(string? search, CancellationToken ct)
    {
        Call(nameof(ListRolesAsync), search, ct);
        // Fixtures use literal search terms, without SQL pattern wildcards. Filtering belongs to the provider.
        var rows = Roles.Where(r => string.IsNullOrWhiteSpace(search) || r.Code.Contains(search.Trim(), StringComparison.OrdinalIgnoreCase) || r.Name.Contains(search.Trim(), StringComparison.OrdinalIgnoreCase));
        return Task.FromResult<IReadOnlyList<(RoleDefinition Role, int UserCount)>>(rows.Select(r => (r, Users.Count(u => string.Equals(u.RoleCode, r.Code, StringComparison.OrdinalIgnoreCase)))).ToArray());
    }
    public Task<IReadOnlyList<ScreenApiMapping>> GetScreenApiMappingsAsync(string business, CancellationToken ct)
    { Call(nameof(GetScreenApiMappingsAsync), business, ct); return Task.FromResult<IReadOnlyList<ScreenApiMapping>>(Mappings.Where(m => m.BusinessRole == business).ToArray()); }
    public Task<IReadOnlyList<string>> GetApiScreenCodesAsync(string businessRole, string apiCode, CancellationToken ct) => throw new InvalidOperationException("Role targets do not query reverse mappings.");
    public void AddRole(RoleDefinition row) { Roles.Add(row); Added.Add(row); }
    public void AddAuditLog(AuditLog row) => Audits.Add(row);
    public void RemoveRole(RoleDefinition row) { Removed.Add(row); Roles.Remove(row); }
    public void ReplacePermissions(RoleDefinition role, IEnumerable<string> keys, DateTimeOffset now)
    {
        var values = keys.ToArray(); Replacements.Add((role, values, now)); role.Permissions.Clear();
        foreach (var key in values) role.Permissions.Add(new RolePermission { Id = Guid.NewGuid(), RoleId = role.Id, PermissionKey = key, CreatedAt = now });
    }
    public Task SaveChangesAsync(CancellationToken ct) { Saves++; Call(nameof(SaveChangesAsync), null, ct); return Task.CompletedTask; }
    // Observe transaction usage; this fake does not implement database rollback or commit guarantees.
    public async Task<T> InTransactionAsync<T>(Func<Task<T>> operation, CancellationToken ct)
    { Transactions++; Call(nameof(InTransactionAsync), null, ct); var result = await operation(); Completed++; return result; }
}
