using System.Text.Json;
using FSCM.Application.Features.Identity;
using FSCM.Application.Features.Retailers;
using FSCM.Domain.Authorization;
using FSCM.Domain.Entities;
using static FSCM.UnitTests.Identity.RecoveryFixture;

namespace FSCM.UnitTests.Identity;

internal sealed class IdentityAssignmentFixture : IDisposable
{
    private readonly RecoveryFixture recovery = new();
    internal static readonly Guid Resource = Guid.Parse("ab000000-0000-0000-0000-000000000001");
    internal static readonly Guid Other = Guid.Parse("ab000000-0000-0000-0000-000000000002");
    internal static readonly Guid OtherUser = Guid.Parse("ab000000-0000-0000-0000-000000000003");
    internal RecoveryStore Store => recovery.Store;
    internal UserAccount User => recovery.User;
    internal IdentityService Service => recovery.Service;
    internal CancellationToken Token => recovery.Token;
    internal IdentityAssignmentFixture(string role)
    {
        Role(role);
        Store.Warehouses[Resource] = true; Store.Warehouses[Other] = true;
        Store.Regions[Resource] = true; Store.Regions[Other] = true;
        Store.Groups[Resource] = true; Store.Groups[Other] = true;
    }
    internal void Role(string role)
    {
        var definition = new RoleDefinition { Id = Guid.NewGuid(), Code = "ASSIGN_" + role.ToUpperInvariant(), Name = "Assignment " + role,
            BaseRole = role, CreatedAt = Now.AddDays(-40), UpdatedAt = Now.AddDays(-40) };
        User.Role = role; User.RoleDefinitionId = definition.Id; User.RoleDefinition = definition;
    }
    internal UserWarehouseAssignment Warehouse(bool active = true, Guid? id = null)
    {
        var row = new UserWarehouseAssignment { Id = Guid.NewGuid(), UserAccountId = UserId, WarehouseId = id ?? Resource, AssignedAt = Now.AddDays(-5), IsActive = active };
        Store.WarehouseAssignments.Add(row); return row;
    }
    internal UserRegionAssignment Region(bool active = true, Guid? id = null)
    {
        var row = new UserRegionAssignment { Id = Guid.NewGuid(), UserAccountId = UserId, RegionId = id ?? Resource, AssignedAt = Now.AddDays(-5), IsActive = active,
            UnassignedAt = active ? null : Now.AddDays(-2) };
        Store.RegionAssignments.Add(row); return row;
    }
    internal SalesGroupMember Member(bool active = true, Guid? id = null)
    {
        var row = new SalesGroupMember { Id = Guid.NewGuid(), UserAccountId = UserId, SalesGroupId = id ?? Resource, AssignedAt = Now.AddDays(-5), IsActive = active,
            UnassignedAt = active ? null : Now.AddDays(-2) };
        Store.Members.Add(row); return row;
    }
    internal Retailer Retailer(Guid? owner = null, Guid? id = null, string status = RetailerStatuses.Active)
    {
        var row = new Retailer { Id = id ?? Resource, UserAccountId = owner, RegionId = Resource, Code = id == Other ? "R02" : "R01", Name = "Corner store",
            Status = status, RetailerType = RetailerTypes.GroceryStore, DeclaredByUserId = Actor, CreatedAt = Now.AddDays(-20), UpdatedAt = Now.AddDays(-3) };
        Store.Retailers.Add(row);
        if (owner == OtherUser && Store.Directory.All(u => u.Id != OtherUser))
        {
            var role = new RoleDefinition { Id = Guid.NewGuid(), Code = "OTHER_RETAILER", Name = "Other retailer", BaseRole = SystemRoles.Retailer };
            Store.Directory.Add(new UserAccount { Id = OtherUser, Email = "other@example.test", Phone = "0912345678", FullName = "Other retailer",
                Role = SystemRoles.Retailer, RoleDefinitionId = role.Id, RoleDefinition = role, IdentityProvider = "Local", IsActive = true });
        }
        return row;
    }
    internal Task AssignWarehouse() => Service.AssignWarehouseAsync(UserId, Resource, Actor, Token);
    internal Task UnassignWarehouse() => Service.UnassignWarehouseAsync(UserId, Resource, Actor, Token);
    internal Task AssignRegion() => Service.AssignRegionAsync(UserId, Resource, Actor, Token);
    internal Task UnassignRegion() => Service.UnassignRegionAsync(UserId, Resource, Actor, Token);
    internal Task AssignGroup() => Service.AssignSalesGroupAsync(UserId, Resource, Actor, Token);
    internal Task UnassignGroup() => Service.UnassignSalesGroupAsync(UserId, Resource, Actor, Token);
    internal Task AssignRetailer() => Service.AssignRetailerAsync(UserId, Resource, Actor, Token);
    internal Task UnassignRetailer() => Service.UnassignRetailerAsync(UserId, Resource, Actor, Token);
    internal async Task Error(Func<Task> act, string code, string message)
    { await recovery.Error(act, code, message); NoWrites(); }
    internal void NoWrites()
    {
        recovery.NoWrites(); UnrelatedUnchanged(); Assert.Empty(Store.AddedWarehouses); Assert.Empty(Store.AddedRegions); Assert.Empty(Store.AddedMembers);
    }
    internal void Written(string action, string key, bool assigned, int saves = 1)
    {
        var audit = recovery.Audit(action, Actor); Assert.Null(audit.Reason);
        Assert.Null(assigned ? audit.OldValues : audit.NewValues);
        using var json = JsonDocument.Parse((assigned ? audit.NewValues : audit.OldValues)!);
        Assert.Equal(Resource, json.RootElement.GetProperty(key).GetGuid()); Assert.Single(json.RootElement.EnumerateObject());
        Assert.Equal(saves, Store.Saves); UnrelatedUnchanged(); recovery.AllTokens();
        var lookup = Store.Calls.First(); Assert.Equal("FindUserByIdAsync", lookup.Method); Assert.Equal(UserId, lookup.Argument);
        Assert.Equal("SaveChangesAsync", Store.Calls.Last().Method);
        foreach (var call in Store.Calls.Where(c => c.Method.StartsWith("Find") && c.Method.EndsWith("AssignmentAsync")))
            Assert.Equal((UserId, Resource), Assert.IsType<(Guid, Guid)>(call.Argument));
    }
    internal void UnrelatedUnchanged()
    {
        Assert.Equal(Now.AddDays(-2), User.UpdatedAt); Assert.Equal("reset@example.test", User.Email); Assert.Equal("Sales User", User.FullName);
        recovery.NoCredentialsChanged(); Assert.Null(recovery.Active.RevokedAt); Assert.Null(recovery.Expired.RevokedAt);
        Assert.Empty(Store.AddedUsers); Assert.Empty(Store.AddedAccounts); Assert.Empty(Store.AddedRefresh); Assert.Empty(Store.AddedCredentials);
        Assert.Equal(0, recovery.Tokens.Generated); Assert.Empty(recovery.Passwords.Verifications);
    }
    internal void WarehouseAssigned(UserWarehouseAssignment? existing = null)
    {
        var row = existing ?? Assert.Single(Store.AddedWarehouses); Assert.NotEqual(Guid.Empty, row.Id); Assert.Equal(UserId, row.UserAccountId);
        Assert.Equal(Resource, row.WarehouseId); Assert.True(row.IsActive); Assert.Equal(Now, row.AssignedAt);
        if (existing is not null) Assert.Empty(Store.AddedWarehouses);
        Assert.Empty(Store.AddedRegions); Assert.Empty(Store.AddedMembers); Written("WarehouseAssigned", "WarehouseId", true);
    }
    internal void RegionAssigned(UserRegionAssignment? existing = null)
    {
        var row = existing ?? Assert.Single(Store.AddedRegions); Assert.NotEqual(Guid.Empty, row.Id); Assert.Equal(UserId, row.UserAccountId);
        Assert.Equal(Resource, row.RegionId); Assert.True(row.IsActive); Assert.Equal(Now, row.AssignedAt); Assert.Null(row.UnassignedAt);
        if (existing is not null) Assert.Empty(Store.AddedRegions);
        Assert.Empty(Store.AddedWarehouses); Assert.Empty(Store.AddedMembers); Written("RegionAssigned", "RegionId", true);
    }
    internal void GroupAssigned()
    {
        var row = Assert.Single(Store.AddedMembers); Assert.NotEqual(Guid.Empty, row.Id); Assert.Equal(UserId, row.UserAccountId); Assert.Equal(Resource, row.SalesGroupId);
        Assert.True(row.IsActive); Assert.Null(row.UnassignedAt); Assert.Equal(Now, row.AssignedAt);
        Assert.Same(row, Assert.Single(Store.Members.Where(m => m.IsActive && m.UserAccountId == UserId)));
        Assert.Empty(Store.AddedWarehouses); Assert.Empty(Store.AddedRegions); Written("SalesGroupAssigned", "SalesGroupId", true);
    }
    internal void RetailerWritten(Retailer row, bool assigned)
    {
        Assert.Equal(assigned ? UserId : (Guid?)null, row.UserAccountId); Assert.Equal(Now, row.UpdatedAt); Assert.Equal(Now.AddDays(-20), row.CreatedAt);
        Assert.Equal("Corner store", row.Name); Assert.Equal(Resource, row.RegionId); Assert.Equal(Actor, row.DeclaredByUserId);
        Assert.Empty(Store.AddedMembers); Assert.Empty(Store.AddedWarehouses); Assert.Empty(Store.AddedRegions);
        Written(assigned ? "RetailerAssigned" : "RetailerUnassigned", "RetailerId", assigned);
    }
    public void Dispose() => recovery.Dispose();
}

// Predicates mirror IdentityStore: only group membership lookup filters IsActive;
// warehouse/region lookup includes inactive history and resource existence requires active resources.
internal sealed partial class RecoveryStore
{
    internal Dictionary<Guid, bool> Warehouses { get; } = [];
    internal Dictionary<Guid, bool> Regions { get; } = [];
    internal Dictionary<Guid, bool> Groups { get; } = [];
    internal List<UserWarehouseAssignment> WarehouseAssignments { get; } = [];
    internal List<UserRegionAssignment> RegionAssignments { get; } = [];
    internal List<SalesGroupMember> Members { get; } = [];
    internal List<Retailer> Retailers { get; } = [];
    internal List<UserWarehouseAssignment> AddedWarehouses { get; } = [];
    internal List<UserRegionAssignment> AddedRegions { get; } = [];
    internal List<SalesGroupMember> AddedMembers { get; } = [];
    public Task<bool> WarehouseExistsAsync(Guid id, CancellationToken ct)
    { Call(nameof(WarehouseExistsAsync), id, ct); return Task.FromResult(Warehouses.GetValueOrDefault(id)); }
    public Task<bool> RegionExistsAsync(Guid id, CancellationToken ct)
    { Call(nameof(RegionExistsAsync), id, ct); return Task.FromResult(Regions.GetValueOrDefault(id)); }
    public Task<bool> SalesGroupExistsAsync(Guid id, CancellationToken ct)
    { Call(nameof(SalesGroupExistsAsync), id, ct); return Task.FromResult(Groups.GetValueOrDefault(id)); }
    public Task<UserWarehouseAssignment?> FindWarehouseAssignmentAsync(Guid userId, Guid id, CancellationToken ct)
    { Call(nameof(FindWarehouseAssignmentAsync), (userId, id), ct); return Task.FromResult(WarehouseAssignments.SingleOrDefault(a => a.UserAccountId == userId && a.WarehouseId == id)); }
    public Task<UserRegionAssignment?> FindRegionAssignmentAsync(Guid userId, Guid id, CancellationToken ct)
    { Call(nameof(FindRegionAssignmentAsync), (userId, id), ct); return Task.FromResult(RegionAssignments.SingleOrDefault(a => a.UserAccountId == userId && a.RegionId == id)); }
    public Task<SalesGroupMember?> FindSalesGroupMembershipAsync(Guid userId, Guid id, CancellationToken ct)
    { Call(nameof(FindSalesGroupMembershipAsync), (userId, id), ct); return Task.FromResult(Members.SingleOrDefault(a => a.UserAccountId == userId && a.SalesGroupId == id && a.IsActive)); }
    public Task<IReadOnlyCollection<SalesGroupMember>> ListActiveSalesGroupMembershipsAsync(Guid userId, CancellationToken ct)
    { Call(nameof(ListActiveSalesGroupMembershipsAsync), userId, ct); return Task.FromResult<IReadOnlyCollection<SalesGroupMember>>(Members.Where(a => a.UserAccountId == userId && a.IsActive).ToArray()); }
    public Task<Retailer?> FindRetailerAsync(Guid id, CancellationToken ct)
    { Call(nameof(FindRetailerAsync), id, ct); return Task.FromResult(Retailers.SingleOrDefault(r => r.Id == id)); }
    public Task<Retailer?> FindRetailerByUserIdAsync(Guid userId, CancellationToken ct)
    { Call(nameof(FindRetailerByUserIdAsync), userId, ct); return Task.FromResult(Retailers.SingleOrDefault(r => r.UserAccountId == userId)); }
    public void AddWarehouseAssignment(UserWarehouseAssignment row) { WarehouseAssignments.Add(row); AddedWarehouses.Add(row); }
    public void AddRegionAssignment(UserRegionAssignment row) { RegionAssignments.Add(row); AddedRegions.Add(row); }
    public void AddSalesGroupMembership(SalesGroupMember row) { Members.Add(row); AddedMembers.Add(row); }
}
