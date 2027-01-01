using FSCM.Application.Features.Territory;
using FSCM.Domain.Entities;

namespace FSCM.UnitTests.Territory;

internal sealed class TerritoryAssignmentFixture : IDisposable
{
    internal static readonly Guid RegionId = Guid.Parse("da000000-0000-0000-0000-000000000001");
    internal static readonly Guid SourceId = Guid.Parse("db000000-0000-0000-0000-000000000001");
    internal static readonly Guid DestinationId = Guid.Parse("dc000000-0000-0000-0000-000000000001");
    internal static readonly Guid SalesId = Guid.Parse("dd000000-0000-0000-0000-000000000001");
    internal static readonly Guid ActorId = Guid.Parse("de000000-0000-0000-0000-000000000001");
    internal static readonly Guid RetailerId = Guid.Parse("df000000-0000-0000-0000-000000000001");
    internal static readonly DateTimeOffset Now = new(2027, 1, 11, 3, 0, 0, TimeSpan.Zero);
    private readonly CancellationTokenSource cancellation = new();
    internal CancellationToken Token => cancellation.Token;
    internal AssignmentStoreSpy Store { get; } = new();
    internal TerritoryService Service => new(Store, new Clock());
    internal TerritoryAssignmentFixture()
    {
        Store.User = new UserAccount { Id = SalesId, Email = "sales@example.test", FullName = "Sales An", Role = "Sales", IsActive = true };
        Store.Retailer = new Retailer { Id = RetailerId, Code = "RT-001", Name = "Shop An", RegionId = RegionId, Status = "Active",
            Address = "12 Test Street", RetailerType = "Minimart", StoreSizeSquareMeters = 45.5m };
        Store.Groups.Add(new() { Id = SourceId, RegionId = RegionId, Code = "HCM-A", Name = "Source", IsActive = true, CreatedAt = Now.AddDays(-3), UpdatedAt = Now.AddDays(-1) });
        Store.Groups.Add(new() { Id = DestinationId, RegionId = RegionId, Code = "HCM-B", Name = "Destination", IsActive = true, CreatedAt = Now.AddDays(-3), UpdatedAt = Now.AddDays(-1) });
    }
    internal Task<SalesGroupMembershipResult> Transfer(bool admin = true) => Service.TransferSalesAsync(SalesId, DestinationId, ActorId, admin, Token);
    internal Task<RetailerTerritoryAssignmentResult> Assign(bool admin = true) => Service.AssignRetailerAsync(RetailerId, DestinationId, ActorId, admin, Token);
    internal SalesGroupMember Member(Guid? group = null)
    {
        var row = new SalesGroupMember { Id = Guid.NewGuid(), UserAccountId = SalesId, SalesGroupId = group ?? SourceId, AssignedAt = Now.AddDays(-3), IsActive = true };
        Store.Members.Add(row); return row;
    }
    internal RetailerSalesAssignment Assignment(Guid? group = null, bool owned = false)
    {
        var row = new RetailerSalesAssignment { Id = Guid.NewGuid(), RetailerId = RetailerId, SalesGroupId = group ?? SourceId,
            ResponsibleSalesUserId = owned ? SalesId : null, AssignedAt = Now.AddDays(-2), IsActive = true };
        Store.Assignments.Add(row); return row;
    }
    internal void ManageDestination() => Store.Managed.Add((ActorId, DestinationId));
    internal void Transferred(SalesGroupMembershipResult result)
    {
        var row = Assert.Single(Store.AddedMembers); Assert.NotEqual(Guid.Empty, row.Id); Assert.Equal(DestinationId, row.SalesGroupId); Assert.Equal(SalesId, row.UserAccountId);
        Assert.Equal(Now, row.AssignedAt); Assert.Null(row.UnassignedAt); Assert.True(row.IsActive); Assert.Equal(row.Id, result.Id);
        Assert.Equal(DestinationId, result.SalesGroupId); Assert.Equal("HCM-B", result.SalesGroupCode); Assert.Equal(SalesId, result.UserId); Assert.Equal("sales@example.test", result.UserEmail);
        Assert.Equal("Sales An", result.UserFullName); Assert.Equal(Now, result.AssignedAt); Assert.Null(result.UnassignedAt); Assert.True(result.IsActive);
        Assert.Empty(Store.AddedAssignments); Assert.Equal(1, Store.Saves); Tokens();
    }
    internal void Assigned(RetailerTerritoryAssignmentResult result)
    {
        var row = Assert.Single(Store.AddedAssignments); Assert.NotEqual(Guid.Empty, row.Id); Assert.Equal(RetailerId, row.RetailerId); Assert.Equal(DestinationId, row.SalesGroupId);
        Assert.Null(row.ResponsibleSalesUserId); Assert.True(row.IsActive); Assert.Equal(Now, row.AssignedAt); Assert.Null(row.UnassignedAt);
        Assert.Equal(row.Id, result.Id); Assert.Equal(RetailerId, result.RetailerId); Assert.Equal("RT-001", result.RetailerCode); Assert.Equal("Shop An", result.RetailerName);
        Assert.Equal("12 Test Street", result.Address); Assert.Null(result.ContactName); Assert.Null(result.Phone); Assert.Equal("Minimart", result.RetailerType); Assert.Equal(45.5m, result.StoreSizeSquareMeters);
        Assert.Equal(DestinationId, result.SalesGroupId); Assert.Equal("HCM-B", result.SalesGroupCode); Assert.Equal(Now, result.AssignedAt); Assert.Null(result.UnassignedAt); Assert.True(result.IsActive); Assert.Equal("Active", result.RetailerStatus);
        Assert.Empty(Store.AddedMembers); Assert.Equal(1, Store.Saves); Tokens();
    }
    internal async Task Error(Func<Task> act, string code, string message)
    { var error = await Assert.ThrowsAsync<TerritoryOperationException>(act); Assert.Equal(code, error.Code); Assert.Equal(message, error.Message); NoWrites(); }
    internal void NoWrites() { Assert.Empty(Store.AddedMembers); Assert.Empty(Store.AddedAssignments); Assert.Equal(0, Store.Saves); Tokens(); }
    internal void Tokens() => Assert.All(Store.Calls, c => Assert.Equal(Token, c.Token));
    internal void Open(SalesGroupMember row) { Assert.True(row.IsActive); Assert.Null(row.UnassignedAt); Assert.Equal(Now.AddDays(-3), row.AssignedAt); }
    internal void Open(RetailerSalesAssignment row) { Assert.True(row.IsActive); Assert.Null(row.UnassignedAt); Assert.Equal(Now.AddDays(-2), row.AssignedAt); }
    public void Dispose() => cancellation.Dispose();
    private sealed class Clock : TimeProvider { public override DateTimeOffset GetUtcNow() => Now; }
}

internal sealed partial class AssignmentStoreSpy : ITerritoryStore
{
    internal UserAccount? User { get; set; }
    internal Retailer? Retailer { get; set; }
    internal List<SalesGroup> Groups { get; } = [];
    internal List<SalesGroupMember> Members { get; } = [];
    internal List<RetailerSalesAssignment> Assignments { get; } = [];
    internal List<SalesGroupMember> AddedMembers { get; } = [];
    internal List<RetailerSalesAssignment> AddedAssignments { get; } = [];
    internal HashSet<(Guid Actor, Guid Group)> Managed { get; } = [];
    internal List<(string Method, object? Argument, CancellationToken Token)> Calls { get; } = [];
    internal int Saves { get; private set; }
    public Task<UserAccount?> FindUserAsync(Guid id, CancellationToken ct)
    { Calls.Add((nameof(FindUserAsync), id, ct)); return Task.FromResult(User?.Id == id ? User : null); }
    public Task<Retailer?> FindRetailerAsync(Guid id, CancellationToken ct)
    { Calls.Add((nameof(FindRetailerAsync), id, ct)); return Task.FromResult(Retailer?.Id == id ? Retailer : null); }
    public Task<SalesGroup?> FindSalesGroupAsync(Guid id, CancellationToken ct)
    { Calls.Add((nameof(FindSalesGroupAsync), id, ct)); if (GroupReadFailure is not null) throw GroupReadFailure; return Task.FromResult(Groups.SingleOrDefault(g => g.Id == id)); }
    public Task<bool> IsActiveMemberAsync(Guid actor, Guid group, CancellationToken ct)
    { Calls.Add((nameof(IsActiveMemberAsync), (actor, group), ct)); return Task.FromResult(Managed.Contains((actor, group))); }
    public Task<IReadOnlyCollection<SalesGroupMember>> ListActiveMembershipsAsync(Guid user, CancellationToken ct)
    { Calls.Add((nameof(ListActiveMembershipsAsync), user, ct)); return Task.FromResult<IReadOnlyCollection<SalesGroupMember>>(Members.Where(m => m.UserAccountId == user && m.IsActive).ToArray()); }
    public Task<IReadOnlyCollection<SalesGroupMembershipView>> ListMembershipsAsync(Guid? group, Guid? user, bool includeInactive, CancellationToken ct)
    { Calls.Add((nameof(ListMembershipsAsync), (group, user, includeInactive), ct)); if (ListReadFailure is not null) throw ListReadFailure; return Task.FromResult<IReadOnlyCollection<SalesGroupMembershipView>>(Members.Where(m => (!group.HasValue || m.SalesGroupId == group) && (!user.HasValue || m.UserAccountId == user) && (includeInactive || m.IsActive)).Select(m => new SalesGroupMembershipView(m, Groups.Single(g => g.Id == m.SalesGroupId).Code, User!)).ToArray()); }
    public Task<IReadOnlyCollection<RetailerSalesAssignment>> ListActiveRetailerAssignmentsAsync(Guid retailer, CancellationToken ct)
    { Calls.Add((nameof(ListActiveRetailerAssignmentsAsync), retailer, ct)); return Task.FromResult<IReadOnlyCollection<RetailerSalesAssignment>>(Assignments.Where(a => a.RetailerId == retailer && a.IsActive).ToArray()); }
    public Task<IReadOnlyCollection<RetailerTerritoryAssignmentView>> ListRetailerAssignmentsAsync(Guid? retailer, Guid? group, bool includeInactive, CancellationToken ct)
    { Calls.Add((nameof(ListRetailerAssignmentsAsync), (retailer, group, includeInactive), ct)); if (ListReadFailure is not null) throw ListReadFailure; return Task.FromResult<IReadOnlyCollection<RetailerTerritoryAssignmentView>>(Assignments.Where(a => (!retailer.HasValue || a.RetailerId == retailer) && (!group.HasValue || a.SalesGroupId == group) && (includeInactive || a.IsActive)).Select(a => new RetailerTerritoryAssignmentView(a, Retailer!, Groups.Single(g => g.Id == a.SalesGroupId).Code, ReadContact?.Id == Retailer?.UserAccountId ? ReadContact : null)).ToArray()); }
    public Task<IReadOnlyCollection<RetailerSalesAssignment>> ListActiveSalesOwnershipsAsync(Guid user, IReadOnlyCollection<Guid> groups, CancellationToken ct)
    { Calls.Add((nameof(ListActiveSalesOwnershipsAsync), (user, groups.ToArray()), ct)); return Task.FromResult<IReadOnlyCollection<RetailerSalesAssignment>>(Assignments.Where(a => a.IsActive && a.ResponsibleSalesUserId == user && groups.Contains(a.SalesGroupId)).ToArray()); }
    public void AddMembership(SalesGroupMember member) { Members.Add(member); AddedMembers.Add(member); }
    public void AddRetailerAssignment(RetailerSalesAssignment assignment) { Assignments.Add(assignment); AddedAssignments.Add(assignment); }
    public Task SaveChangesAsync(CancellationToken ct) { Calls.Add((nameof(SaveChangesAsync), null, ct)); Saves++; if (SaveFailure is not null) throw SaveFailure; return Task.CompletedTask; }
}
