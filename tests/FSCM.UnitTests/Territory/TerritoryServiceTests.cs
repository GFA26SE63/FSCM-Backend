using FSCM.Application.Features.Territory;
using FSCM.Application.Features.Retailers;
using FSCM.Domain.Authorization;
using FSCM.Domain.Entities;

namespace FSCM.UnitTests.Territory;

public sealed class TerritoryServiceTests
{
    private static readonly DateTimeOffset Now = new(2026, 10, 13, 4, 0, 0, TimeSpan.Zero);

    private sealed class Fixture
    {
        public Fixture()
        {
            Store = new InMemoryStore();
            Service = new TerritoryService(Store, new TestTimeProvider(Now));
        }

        public InMemoryStore Store { get; }
        public TerritoryService Service { get; }

        public Region AddRegion(string code)
        {
            var item = new Region { Id = Guid.NewGuid(), Code = code, Name = $"Khu vực {code}", IsActive = true };
            Store.Regions.Add(item);
            return item;
        }

        public SalesGroup AddGroup(Guid regionId, string code)
        {
            var item = new SalesGroup { Id = Guid.NewGuid(), RegionId = regionId, Code = code, Name = $"Nhóm {code}", IsActive = true };
            Store.Groups.Add(item);
            return item;
        }

        public UserAccount AddUser(string role)
        {
            var item = new UserAccount
            {
                Id = Guid.NewGuid(),
                Email = $"{Guid.NewGuid():N}@fscm.local",
                FullName = "Nhân viên kiểm thử",
                Role = role,
                IsActive = true
            };
            Store.Users.Add(item);
            return item;
        }

        public Retailer AddRetailer(Guid regionId)
        {
            var item = new Retailer { Id = Guid.NewGuid(), RegionId = regionId, Code = "10004127", Name = "Cửa hàng An Phú", Status = RetailerStatuses.Active };
            Store.Retailers.Add(item);
            return item;
        }

        public SalesGroupMember AddMembership(Guid userId, Guid groupId, DateTimeOffset assignedAt)
        {
            var item = new SalesGroupMember
            {
                Id = Guid.NewGuid(),
                UserAccountId = userId,
                SalesGroupId = groupId,
                AssignedAt = assignedAt,
                IsActive = true
            };
            Store.Memberships.Add(item);
            return item;
        }

        public RetailerSalesAssignment AddRetailerAssignment(Guid retailerId, Guid groupId, DateTimeOffset assignedAt)
        {
            var item = new RetailerSalesAssignment
            {
                Id = Guid.NewGuid(),
                RetailerId = retailerId,
                SalesGroupId = groupId,
                AssignedAt = assignedAt,
                IsActive = true
            };
            Store.RetailerAssignments.Add(item);
            return item;
        }
    }

    private sealed class TestTimeProvider(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }

    private sealed class InMemoryStore : ITerritoryStore
    {
        public List<Region> Regions { get; } = [];
        public List<SalesGroup> Groups { get; } = [];
        public List<UserAccount> Users { get; } = [];
        public List<SalesGroupMember> Memberships { get; } = [];
        public List<Retailer> Retailers { get; } = [];
        public List<RetailerSalesAssignment> RetailerAssignments { get; } = [];
        public HashSet<(Guid UserId, Guid RegionId)> ManagedRegions { get; } = [];

        public Task<IReadOnlyCollection<Region>> ListRegionsAsync(bool includeInactive, CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyCollection<Region>>(Regions.Where(item => includeInactive || item.IsActive).ToArray());
        public Task<Region?> FindRegionAsync(Guid id, CancellationToken cancellationToken) => Task.FromResult(Regions.SingleOrDefault(item => item.Id == id));
        public Task<Region?> FindRegionByCodeAsync(string code, CancellationToken cancellationToken) => Task.FromResult(Regions.SingleOrDefault(item => item.Code == code));
        public bool HasActiveWarehouses { get; set; }
        public Task<bool> RegionHasActiveWarehousesAsync(Guid regionId, CancellationToken cancellationToken) => Task.FromResult(HasActiveWarehouses);
        public Task<bool> RegionHasActiveGroupsAsync(Guid id, CancellationToken cancellationToken) => Task.FromResult(Groups.Any(item => item.RegionId == id && item.IsActive));
        public void AddRegion(Region item) => Regions.Add(item);
        public Task<IReadOnlyCollection<SalesGroupView>> ListSalesGroupsAsync(Guid? regionId, bool includeInactive, CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyCollection<SalesGroupView>>(Groups.Where(item => (!regionId.HasValue || item.RegionId == regionId.Value) && (includeInactive || item.IsActive)).Select(ToGroupView).ToArray());
        public Task<SalesGroupView?> FindSalesGroupViewAsync(Guid id, CancellationToken cancellationToken)
        {
            var item = Groups.SingleOrDefault(value => value.Id == id);
            return Task.FromResult(item is null ? null : ToGroupView(item));
        }
        public Task<SalesGroup?> FindSalesGroupAsync(Guid id, CancellationToken cancellationToken) => Task.FromResult(Groups.SingleOrDefault(item => item.Id == id));
        public Task<SalesGroup?> FindSalesGroupByCodeAsync(string code, CancellationToken cancellationToken) => Task.FromResult(Groups.SingleOrDefault(item => item.Code == code));
        public Task<bool> SalesGroupHasActiveAssignmentsAsync(Guid id, CancellationToken cancellationToken) => Task.FromResult(Memberships.Any(item => item.SalesGroupId == id && item.IsActive) || RetailerAssignments.Any(item => item.SalesGroupId == id && item.IsActive));
        public void AddSalesGroup(SalesGroup item) => Groups.Add(item);
        public Task<UserAccount?> FindUserAsync(Guid id, CancellationToken cancellationToken) => Task.FromResult(Users.SingleOrDefault(item => item.Id == id));
        public Task<IReadOnlyCollection<SalesGroupMembershipView>> ListMembershipsAsync(Guid? groupId, Guid? userId, bool includeInactive, CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyCollection<SalesGroupMembershipView>>(Memberships.Where(item => (!groupId.HasValue || item.SalesGroupId == groupId.Value) && (!userId.HasValue || item.UserAccountId == userId.Value) && (includeInactive || item.IsActive) && Users.Single(value => value.Id == item.UserAccountId).Role == SystemRoles.Sales).Select(item => new SalesGroupMembershipView(item, Groups.Single(value => value.Id == item.SalesGroupId).Code, Users.Single(value => value.Id == item.UserAccountId))).ToArray());
        public Task<IReadOnlyCollection<SalesGroupMember>> ListActiveMembershipsAsync(Guid userId, CancellationToken cancellationToken) => Task.FromResult<IReadOnlyCollection<SalesGroupMember>>(Memberships.Where(item => item.UserAccountId == userId && item.IsActive).ToArray());
        public Task<bool> IsActiveMemberAsync(Guid userId, Guid groupId, CancellationToken cancellationToken) => Task.FromResult(Memberships.Any(item => item.UserAccountId == userId && item.SalesGroupId == groupId && item.IsActive));
        public async Task<bool> CanReadSalesGroupAsync(Guid userId, Guid groupId, CancellationToken cancellationToken) =>
            await IsActiveMemberAsync(userId, groupId, cancellationToken) ||
            Groups.Any(group => group.Id == groupId && group.IsActive && ManagedRegions.Contains((userId, group.RegionId)));
        public void AddMembership(SalesGroupMember item) => Memberships.Add(item);
        public Task<Retailer?> FindRetailerAsync(Guid id, CancellationToken cancellationToken) => Task.FromResult(Retailers.SingleOrDefault(item => item.Id == id));
        public Task<IReadOnlyCollection<RetailerTerritoryAssignmentView>> ListRetailerAssignmentsAsync(Guid? retailerId, Guid? groupId, bool includeInactive, CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyCollection<RetailerTerritoryAssignmentView>>(RetailerAssignments.Where(item => (!retailerId.HasValue || item.RetailerId == retailerId.Value) && (!groupId.HasValue || item.SalesGroupId == groupId.Value) && (includeInactive || item.IsActive)).Select(item => {
                var retailer = Retailers.Single(value => value.Id == item.RetailerId);
                var contact = retailer.UserAccountId.HasValue ? Users.SingleOrDefault(value => value.Id == retailer.UserAccountId.Value) : null;
                return new RetailerTerritoryAssignmentView(item, retailer, Groups.Single(value => value.Id == item.SalesGroupId).Code, contact);
            }).ToArray());
        public Task<IReadOnlyCollection<RetailerSalesAssignment>> ListActiveRetailerAssignmentsAsync(Guid retailerId, CancellationToken cancellationToken) => Task.FromResult<IReadOnlyCollection<RetailerSalesAssignment>>(RetailerAssignments.Where(item => item.RetailerId == retailerId && item.IsActive).ToArray());
        public void AddRetailerAssignment(RetailerSalesAssignment item) => RetailerAssignments.Add(item);
        public Task<TerritoryAccessView?> FindOrderAccessAsync(Guid userId, Guid retailerId, CancellationToken cancellationToken)
        {
            var assignment = RetailerAssignments.SingleOrDefault(item => item.RetailerId == retailerId && item.IsActive);
            var retailer = Retailers.SingleOrDefault(item => item.Id == retailerId);
            var membership = assignment is null ? null : Memberships.SingleOrDefault(item => item.UserAccountId == userId && item.SalesGroupId == assignment.SalesGroupId && item.IsActive);
            var group = membership is null ? null : Groups.Single(item => item.Id == membership.SalesGroupId);
            return Task.FromResult(group is not null && group.IsActive && retailer!.RegionId == group.RegionId
                ? new TerritoryAccessView(group.Id, group.Code) : null);
        }
        public Task SaveChangesAsync(CancellationToken cancellationToken) => Task.CompletedTask;

        private SalesGroupView ToGroupView(SalesGroup item)
        {
            var region = Regions.Single(value => value.Id == item.RegionId);
            return new SalesGroupView(item, region.Code, region.Name);
        }
    }
}
