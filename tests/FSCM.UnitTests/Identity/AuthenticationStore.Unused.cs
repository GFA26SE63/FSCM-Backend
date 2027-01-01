using FSCM.Application.Features.Identity;
using FSCM.Domain.Entities;

namespace FSCM.UnitTests.Identity;

// Strict unused interface members: unexpected account-management operations fail immediately.
internal sealed partial class AuthenticationStore
{
    public Task<IReadOnlyDictionary<Guid, IdentityScope>> GetScopesAsync(Guid[] ids, CancellationToken ct) => throw new InvalidOperationException("Unexpected identity-store operation: GetScopesAsync");
    public Task<(IReadOnlyCollection<UserAccount> Items, int TotalCount)> ListUsersAsync(
        UserListQuery query,
        CancellationToken cancellationToken) => throw new InvalidOperationException("Unexpected identity-store operation: ListUsersAsync");
    public Task<IReadOnlyDictionary<Guid, DateTimeOffset>> GetLoginLockoutsAsync(
        Guid[] userIds, DateTimeOffset now, CancellationToken ct) => throw new InvalidOperationException("Unexpected identity-store operation: GetLoginLockoutsAsync");
    public Task<AccountToken?> FindAccountTokenAsync(
        string tokenHash,
        string purpose,
        CancellationToken cancellationToken) => throw new InvalidOperationException("Unexpected identity-store operation: FindAccountTokenAsync");
    public Task<DateTimeOffset?> FindLatestAccountTokenCreatedAtAsync(
        Guid userId,
        string purpose,
        CancellationToken cancellationToken) => throw new InvalidOperationException("Unexpected identity-store operation: FindLatestAccountTokenCreatedAtAsync");
    public Task<bool> WarehouseExistsAsync(Guid warehouseId, CancellationToken cancellationToken) => throw new InvalidOperationException("Unexpected identity-store operation: WarehouseExistsAsync");
    public Task<bool> SalesGroupExistsAsync(Guid salesGroupId, CancellationToken cancellationToken) => throw new InvalidOperationException("Unexpected identity-store operation: SalesGroupExistsAsync");
    public Task<bool> RegionExistsAsync(Guid regionId, CancellationToken cancellationToken) => throw new InvalidOperationException("Unexpected identity-store operation: RegionExistsAsync");
    public Task<Retailer?> FindRetailerAsync(Guid retailerId, CancellationToken cancellationToken) => throw new InvalidOperationException("Unexpected identity-store operation: FindRetailerAsync");
    public Task<Retailer?> FindRetailerByUserIdAsync(Guid userId, CancellationToken cancellationToken) => throw new InvalidOperationException("Unexpected identity-store operation: FindRetailerByUserIdAsync");
    public Task<UserWarehouseAssignment?> FindWarehouseAssignmentAsync(
        Guid userId,
        Guid warehouseId,
        CancellationToken cancellationToken) => throw new InvalidOperationException("Unexpected identity-store operation: FindWarehouseAssignmentAsync");
    public Task<SalesGroupMember?> FindSalesGroupMembershipAsync(
        Guid userId,
        Guid salesGroupId,
        CancellationToken cancellationToken) => throw new InvalidOperationException("Unexpected identity-store operation: FindSalesGroupMembershipAsync");
    public Task<IReadOnlyCollection<SalesGroupMember>> ListActiveSalesGroupMembershipsAsync(
        Guid userId,
        CancellationToken cancellationToken) => throw new InvalidOperationException("Unexpected identity-store operation: ListActiveSalesGroupMembershipsAsync");
    public Task<UserRegionAssignment?> FindRegionAssignmentAsync(
        Guid userId,
        Guid regionId,
        CancellationToken cancellationToken) => throw new InvalidOperationException("Unexpected identity-store operation: FindRegionAssignmentAsync");
    public Task<IReadOnlyCollection<RefreshToken>> GetActiveRefreshTokensAsync(
        Guid userId,
        DateTimeOffset now,
        CancellationToken cancellationToken) => throw new InvalidOperationException("Unexpected identity-store operation: GetActiveRefreshTokensAsync");
    public Task<IReadOnlyCollection<string>> GetRolePermissionsAsync(string role, CancellationToken cancellationToken) => throw new InvalidOperationException("Unexpected identity-store operation: GetRolePermissionsAsync");
    public Task<RoleDefinition?> FindRoleAsync(string code, CancellationToken cancellationToken) => throw new InvalidOperationException("Unexpected identity-store operation: FindRoleAsync");
    public Task<bool> RoleExistsAsync(string role, CancellationToken cancellationToken) => throw new InvalidOperationException("Unexpected identity-store operation: RoleExistsAsync");
    public void AddUser(UserAccount user) => throw new InvalidOperationException("Unexpected identity-store operation: AddUser");
    public void AddCredential(UserCredential credential) => throw new InvalidOperationException("Unexpected identity-store operation: AddCredential");
    public void AddAccountToken(AccountToken accountToken) => throw new InvalidOperationException("Unexpected identity-store operation: AddAccountToken");
    public void AddWarehouseAssignment(UserWarehouseAssignment assignment) => throw new InvalidOperationException("Unexpected identity-store operation: AddWarehouseAssignment");
    public void AddSalesGroupMembership(SalesGroupMember membership) => throw new InvalidOperationException("Unexpected identity-store operation: AddSalesGroupMembership");
    public void AddRegionAssignment(UserRegionAssignment assignment) => throw new InvalidOperationException("Unexpected identity-store operation: AddRegionAssignment");
}
