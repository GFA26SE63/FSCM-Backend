using FSCM.Application.Features.Territory;
using FSCM.Domain.Entities;
using static FSCM.UnitTests.Territory.TerritoryAssignmentFixture;

namespace FSCM.UnitTests.Territory;

internal sealed class TerritoryMasterFixture : IDisposable
{
    private readonly TerritoryAssignmentFixture assignment = new();
    internal AssignmentStoreSpy Store => assignment.Store;
    internal TerritoryService Service => assignment.Service;
    internal CancellationToken Token => assignment.Token;
    internal Region Region { get; }
    internal TerritoryMasterFixture()
    {
        Region = new() { Id = RegionId, Code = "HCM", Name = "Ho Chi Minh", Description = "South", IsActive = true,
            CreatedAt = Now.AddDays(-3), UpdatedAt = Now.AddDays(-1) };
        Store.Regions.Add(Region);
    }
    internal Task<RegionResult> Create(string code = " dn ", string name = " Da Nang ", string? description = " Central ") => Service.CreateRegionAsync(code, name, description, Token);
    internal Task<RegionResult> Update(string name = " Revised ", string? description = " Updated ") => Service.UpdateRegionAsync(RegionId, name, description, Token);
    internal Task<SalesGroupResult> CreateGroup(string code = " hcm-c ", string name = " New group ", Guid? region = null) => Service.CreateSalesGroupAsync(region ?? RegionId, code, name, Token);
    internal Task<SalesGroupResult> UpdateGroup(string name = " Revised ") => Service.UpdateSalesGroupAsync(SourceId, name, Token);
    internal Task RegionStatus(bool active) => Service.SetRegionStatusAsync(RegionId, active, Token);
    internal Task GroupStatus(bool active) => Service.SetSalesGroupStatusAsync(SourceId, active, Token);
    internal SalesGroup Source => Store.Groups.Single(g => g.Id == SourceId);
    internal void InactivateSeededGroups() { foreach (var group in Store.Groups) group.IsActive = false; }
    internal void GroupUpdated(SalesGroupResult result, string name = "Revised", bool active = true)
    {
        Assert.Equal(SourceId, Source.Id); Assert.Equal(RegionId, Source.RegionId); Assert.Equal("HCM-A", Source.Code); Assert.Equal(name, Source.Name); Assert.Equal(active, Source.IsActive);
        Assert.Equal(Now.AddDays(-3), Source.CreatedAt); Assert.Equal(Now, Source.UpdatedAt); Assert.Equal(SourceId, result.Id); Assert.Equal(RegionId, result.RegionId);
        Assert.Equal("HCM", result.RegionCode); Assert.Equal("Ho Chi Minh", result.RegionName); Assert.Equal("HCM-A", result.Code); Assert.Equal(name, result.Name); Assert.Equal(active, result.IsActive);
        Assert.Equal(Now.AddDays(-3), result.CreatedAt); Assert.Equal(Now, result.UpdatedAt); Assert.Empty(Store.AddedGroups); Assert.Empty(Store.AddedRegions); Saved();
    }
    internal void RegionState(bool active)
    {
        Assert.Equal(active, Region.IsActive); Assert.Equal(Now, Region.UpdatedAt); Assert.Equal("Ho Chi Minh", Region.Name); Assert.Equal("HCM", Region.Code);
        Assert.Equal("South", Region.Description); Assert.Equal(Now.AddDays(-3), Region.CreatedAt); Assert.Empty(Store.AddedGroups); Assert.Empty(Store.AddedRegions); Saved();
    }
    internal void GroupState(bool active)
    {
        Assert.Equal(active, Source.IsActive); Assert.Equal(Now, Source.UpdatedAt); Assert.Equal("HCM-A", Source.Code); Assert.Equal("Source", Source.Name);
        Assert.Equal(RegionId, Source.RegionId); Assert.Equal(Now.AddDays(-3), Source.CreatedAt); Assert.Empty(Store.AddedGroups); Assert.Empty(Store.AddedRegions); Saved();
    }
    internal void Created(RegionResult result, string code = "DN", string name = "Da Nang", string? description = "Central")
    {
        var row = Assert.Single(Store.AddedRegions); Assert.NotEqual(Guid.Empty, row.Id); Assert.Equal(code, row.Code); Assert.Equal(name, row.Name); Assert.Equal(description, row.Description);
        Assert.True(row.IsActive); Assert.Equal(Now, row.CreatedAt); Assert.Equal(Now, row.UpdatedAt); RegionProjection(result, row); Saved();
    }
    internal void Updated(RegionResult result, string name = "Revised", string? description = "Updated", bool active = true)
    {
        Assert.Equal(RegionId, Region.Id); Assert.Equal("HCM", Region.Code); Assert.Equal(name, Region.Name); Assert.Equal(description, Region.Description); Assert.Equal(active, Region.IsActive);
        Assert.Equal(Now.AddDays(-3), Region.CreatedAt); Assert.Equal(Now, Region.UpdatedAt); Assert.Empty(Store.AddedRegions); RegionProjection(result, Region); Saved();
    }
    private static void RegionProjection(RegionResult result, Region region)
    { Assert.Equal(region.Id, result.Id); Assert.Equal(region.Code, result.Code); Assert.Equal(region.Name, result.Name); Assert.Equal(region.Description, result.Description); Assert.Equal(region.IsActive, result.IsActive); Assert.Equal(region.CreatedAt, result.CreatedAt); Assert.Equal(region.UpdatedAt, result.UpdatedAt); }
    internal void GroupCreated(SalesGroupResult result, string code = "HCM-C", string name = "New group")
    {
        var row = Assert.Single(Store.AddedGroups); Assert.NotEqual(Guid.Empty, row.Id); Assert.Equal(RegionId, row.RegionId); Assert.Equal(code, row.Code); Assert.Equal(name, row.Name);
        Assert.True(row.IsActive); Assert.Equal(Now, row.CreatedAt); Assert.Equal(Now, row.UpdatedAt); Assert.Equal(row.Id, result.Id); Assert.Equal(RegionId, result.RegionId);
        Assert.Equal("HCM", result.RegionCode); Assert.Equal("Ho Chi Minh", result.RegionName); Assert.Equal(code, result.Code); Assert.Equal(name, result.Name); Assert.True(result.IsActive);
        Assert.Equal(Now, result.CreatedAt); Assert.Equal(Now, result.UpdatedAt); Assert.Empty(Store.AddedRegions); Saved();
    }
    internal void Unchanged()
    { Assert.Equal("HCM", Region.Code); Assert.Equal("Ho Chi Minh", Region.Name); Assert.Equal("South", Region.Description); Assert.Equal(Now.AddDays(-1), Region.UpdatedAt); }
    private void Saved() { Assert.Equal(1, Store.Saves); Assert.Empty(Store.AddedMembers); Assert.Empty(Store.AddedAssignments); assignment.Tokens(); }
    internal async Task Error(Func<Task> act, string code, string message)
    { var error = await Assert.ThrowsAsync<TerritoryOperationException>(act); Assert.Equal(code, error.Code); Assert.Equal(message, error.Message); NoWrites(); }
    internal void NoWrites() { assignment.NoWrites(); Assert.Empty(Store.AddedRegions); Assert.Empty(Store.AddedGroups); }
    internal void Tokens() => assignment.Tokens();
    public void Dispose() => assignment.Dispose();
}

internal sealed partial class AssignmentStoreSpy
{
    internal List<Region> Regions { get; } = [];
    internal List<Region> AddedRegions { get; } = [];
    internal List<SalesGroup> AddedGroups { get; } = [];
    internal Exception? RegionReadFailure { get; set; }
    internal Exception? SaveFailure { get; set; }
    internal Exception? GroupReadFailure { get; set; }
    internal Exception? WarehouseQueryFailure { get; set; }
    internal bool HasActiveWarehouses { get; set; }
    public Task<Region?> FindRegionAsync(Guid id, CancellationToken ct)
    { Calls.Add((nameof(FindRegionAsync), id, ct)); if (RegionReadFailure is not null) throw RegionReadFailure; return Task.FromResult(Regions.SingleOrDefault(r => r.Id == id)); }
    public Task<Region?> FindRegionByCodeAsync(string code, CancellationToken ct)
    { Calls.Add((nameof(FindRegionByCodeAsync), code, ct)); return Task.FromResult(Regions.SingleOrDefault(r => r.Code == code)); }
    public Task<SalesGroup?> FindSalesGroupByCodeAsync(string code, CancellationToken ct)
    { Calls.Add((nameof(FindSalesGroupByCodeAsync), code, ct)); return Task.FromResult(Groups.SingleOrDefault(g => g.Code == code)); }
    public Task<SalesGroupView?> FindSalesGroupViewAsync(Guid id, CancellationToken ct)
    {
        Calls.Add((nameof(FindSalesGroupViewAsync), id, ct)); if (GroupReadFailure is not null) throw GroupReadFailure; var group = Groups.SingleOrDefault(g => g.Id == id);
        if (group is null) return Task.FromResult<SalesGroupView?>(null);
        var region = Regions.Single(r => r.Id == group.RegionId); return Task.FromResult<SalesGroupView?>(new(group, region.Code, region.Name));
    }
    public Task<bool> RegionHasActiveGroupsAsync(Guid id, CancellationToken ct)
    { Calls.Add((nameof(RegionHasActiveGroupsAsync), id, ct)); return Task.FromResult(Groups.Any(g => g.RegionId == id && g.IsActive)); }
    public Task<bool> RegionHasActiveWarehousesAsync(Guid id, CancellationToken ct)
    { Calls.Add((nameof(RegionHasActiveWarehousesAsync), id, ct)); if (WarehouseQueryFailure is not null) throw WarehouseQueryFailure; return Task.FromResult(HasActiveWarehouses); }
    public Task<bool> SalesGroupHasActiveAssignmentsAsync(Guid id, CancellationToken ct)
    { Calls.Add((nameof(SalesGroupHasActiveAssignmentsAsync), id, ct)); return Task.FromResult(Members.Any(m => m.SalesGroupId == id && m.IsActive) || Assignments.Any(a => a.SalesGroupId == id && a.IsActive)); }
    public void AddRegion(Region region) { Regions.Add(region); AddedRegions.Add(region); }
    public void AddSalesGroup(SalesGroup group) { Groups.Add(group); AddedGroups.Add(group); }
}
