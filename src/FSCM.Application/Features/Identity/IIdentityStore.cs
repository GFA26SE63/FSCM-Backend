using FSCM.Domain.Entities;

namespace FSCM.Application.Features.Identity;

public interface IIdentityStore
{
    async Task<IReadOnlyDictionary<Guid, IdentityScope>> GetScopesAsync(Guid[] ids, CancellationToken ct)
    {
        var result = new Dictionary<Guid, IdentityScope>();
        foreach (var id in ids.Distinct()) result[id] = await GetScopeAsync(id, ct);
        return result;
    }
    Task<UserAccount?> FindUserByEmailAsync(string normalizedEmail, CancellationToken cancellationToken);

    Task<UserAccount?> FindUserByPhoneAsync(string normalizedPhone, CancellationToken cancellationToken);

    Task<UserAccount?> FindUserByIdAsync(Guid userId, CancellationToken cancellationToken);

    Task<UserAccount?> FindUserByGoogleSubjectAsync(string googleSubject, CancellationToken cancellationToken);

    Task<(IReadOnlyCollection<UserAccount> Items, int TotalCount)> ListUsersAsync(
        UserListQuery query,
        CancellationToken cancellationToken);

    Task<UserCredential?> FindCredentialAsync(Guid userId, CancellationToken cancellationToken);

    async Task<IReadOnlyDictionary<Guid, DateTimeOffset>> GetLoginLockoutsAsync(
        Guid[] userIds, DateTimeOffset now, CancellationToken ct)
    {
        var lockouts = new Dictionary<Guid, DateTimeOffset>();
        foreach (var id in userIds)
            if ((await FindCredentialAsync(id, ct))?.LockoutEndAt is { } end && end > now)
                lockouts[id] = end;
        return lockouts;
    }

    Task<RefreshToken?> FindRefreshTokenAsync(string tokenHash, CancellationToken cancellationToken);

    Task<AccountToken?> FindAccountTokenAsync(
        string tokenHash,
        string purpose,
        CancellationToken cancellationToken);

    Task<DateTimeOffset?> FindLatestAccountTokenCreatedAtAsync(
        Guid userId,
        string purpose,
        CancellationToken cancellationToken);

    Task<IdentityScope> GetScopeAsync(Guid userId, CancellationToken cancellationToken);

    Task<IdentityScopeLabels> GetScopeLabelsAsync(IdentityScope scope, CancellationToken cancellationToken);

    Task<bool> WarehouseExistsAsync(Guid warehouseId, CancellationToken cancellationToken);

    Task<bool> SalesGroupExistsAsync(Guid salesGroupId, CancellationToken cancellationToken);

    Task<bool> RegionExistsAsync(Guid regionId, CancellationToken cancellationToken);

    Task<Retailer?> FindRetailerAsync(Guid retailerId, CancellationToken cancellationToken);

    Task<Retailer?> FindRetailerByUserIdAsync(Guid userId, CancellationToken cancellationToken);

    Task<UserWarehouseAssignment?> FindWarehouseAssignmentAsync(
        Guid userId,
        Guid warehouseId,
        CancellationToken cancellationToken);

    Task<SalesGroupMember?> FindSalesGroupMembershipAsync(
        Guid userId,
        Guid salesGroupId,
        CancellationToken cancellationToken);

    Task<IReadOnlyCollection<SalesGroupMember>> ListActiveSalesGroupMembershipsAsync(
        Guid userId,
        CancellationToken cancellationToken);

    Task<UserRegionAssignment?> FindRegionAssignmentAsync(
        Guid userId,
        Guid regionId,
        CancellationToken cancellationToken);

    Task<IReadOnlyCollection<RefreshToken>> GetActiveRefreshTokensAsync(
        Guid userId,
        DateTimeOffset now,
        CancellationToken cancellationToken);

    Task<IReadOnlyCollection<string>> GetRolePermissionsAsync(string role, CancellationToken cancellationToken);

    async Task<IReadOnlyCollection<string>> GetUserPermissionsAsync(Guid userId, CancellationToken cancellationToken)
    {
        var user = await FindUserByIdAsync(userId, cancellationToken);
        return user is null ? [] : await GetRolePermissionsAsync(user.RoleDefinition?.Code ?? user.Role, cancellationToken);
    }

    Task<RoleDefinition?> FindRoleAsync(string code, CancellationToken cancellationToken) =>
        Task.FromResult<RoleDefinition?>(null);

    Task<bool> RoleExistsAsync(string role, CancellationToken cancellationToken);

    void AddUser(UserAccount user);

    void AddCredential(UserCredential credential);

    void AddRefreshToken(RefreshToken refreshToken);

    void AddAccountToken(AccountToken accountToken);

    void AddWarehouseAssignment(UserWarehouseAssignment assignment);

    void AddSalesGroupMembership(SalesGroupMember membership);

    void AddRegionAssignment(UserRegionAssignment assignment);

    void AddAuditLog(AuditLog auditLog);

    Task SaveChangesAsync(CancellationToken cancellationToken);
}

