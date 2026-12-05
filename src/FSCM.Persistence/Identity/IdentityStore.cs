using FSCM.Application.Features.Identity;
using FSCM.Domain.Entities;
using FSCM.Persistence.DbContexts;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace FSCM.Persistence.Identity;

public sealed class IdentityStore(AppDbContext dbContext) : IIdentityStore
{
    public async Task<IReadOnlyDictionary<Guid, IdentityScope>> GetScopesAsync(Guid[] ids, CancellationToken ct)
    {
        var users = await dbContext.UserAccountRecords.AsNoTracking().Where(u => ids.Contains(u.Id))
            .Select(u => new { u.Id, u.Role, u.IsActive }).ToArrayAsync(ct);
        var warehouses = await dbContext.UserWarehouseAssignmentRecords.AsNoTracking()
            .Where(a => ids.Contains(a.UserAccountId) && a.IsActive).ToArrayAsync(ct);
        var regions = await dbContext.UserRegionAssignmentRecords.AsNoTracking()
            .Where(a => ids.Contains(a.UserAccountId) && a.IsActive).ToArrayAsync(ct);
        var members = await dbContext.SalesGroupMemberRecords.AsNoTracking()
            .Where(a => ids.Contains(a.UserAccountId) && a.IsActive).ToArrayAsync(ct);
        var groupIds = members.Select(m => m.SalesGroupId).Distinct().ToArray();
        var regionIds = regions.Select(r => r.RegionId).Distinct().ToArray();
        var groups = await dbContext.SalesGroupRecords.AsNoTracking()
            .Where(g => g.IsActive && (groupIds.Contains(g.Id) || regionIds.Contains(g.RegionId))).ToArrayAsync(ct);
        var warehouseIds = warehouses.Select(a => a.WarehouseId).Distinct().ToArray();
        var warehouseRows = await dbContext.WarehouseRecords.AsNoTracking()
            .Where(w => warehouseIds.Contains(w.Id) || regionIds.Contains(w.RegionId)).ToArrayAsync(ct);
        var allGroupIds = groups.Select(g => g.Id).ToArray();
        var retailers = await dbContext.RetailerSalesAssignmentRecords.AsNoTracking()
            .Where(a => allGroupIds.Contains(a.SalesGroupId) && a.IsActive).ToArrayAsync(ct);
        var owned = await dbContext.RetailerRecords.AsNoTracking()
            .Where(r => r.UserAccountId.HasValue && ids.Contains(r.UserAccountId.Value))
            .Select(r => new { r.Id, r.UserAccountId, r.RegionId }).ToArrayAsync(ct);
        var result = new Dictionary<Guid, IdentityScope>();
        foreach (var user in users)
        {
            var assigned = regions.Where(r => r.UserAccountId == user.Id).Select(r => r.RegionId).ToHashSet();
            var ownGroups = groups.Where(g => members.Any(m => m.UserAccountId == user.Id && m.SalesGroupId == g.Id) ||
                (user.Role == FSCM.Domain.Authorization.SystemRoles.SalesManager && user.IsActive && assigned.Contains(g.RegionId))).ToArray();
            if (user.Role is not (FSCM.Domain.Authorization.SystemRoles.Sales or FSCM.Domain.Authorization.SystemRoles.SalesManager)) ownGroups = [];
            var ownWarehouses = user.Role == FSCM.Domain.Authorization.SystemRoles.WarehouseKeeper
                ? warehouseRows.Where(w => warehouses.Any(a => a.UserAccountId == user.Id && a.WarehouseId == w.Id) ||
                    (user.IsActive && assigned.Contains(w.RegionId))).ToArray() : [];
            var ownRetailers = user.Role == FSCM.Domain.Authorization.SystemRoles.Retailer
                ? owned.Where(r => r.UserAccountId == user.Id).ToArray() : [];
            result[user.Id] = new IdentityScope(ownWarehouses.Select(w => w.Id).Distinct().ToArray(),
                (user.Role is FSCM.Domain.Authorization.SystemRoles.SalesManager or FSCM.Domain.Authorization.SystemRoles.WarehouseKeeper
                    ? assigned : Enumerable.Empty<Guid>()).Concat(ownGroups.Select(g => g.RegionId))
                    .Concat(ownWarehouses.Select(w => w.RegionId)).Concat(ownRetailers.Select(r => r.RegionId)).Distinct().ToArray(),
                ownGroups.Select(g => g.Id).ToArray(),
                retailers.Where(a => ownGroups.Any(g => g.Id == a.SalesGroupId)).Select(a => a.RetailerId)
                    .Concat(ownRetailers.Select(r => r.Id)).Distinct().ToArray());
        }
        return result;
    }

    public Task<UserAccount?> FindUserByEmailAsync(
        string normalizedEmail,
        CancellationToken cancellationToken) =>
        dbContext.UserAccountRecords.SingleOrDefaultAsync(
            user => user.Email == normalizedEmail,
            cancellationToken);

    public Task<UserAccount?> FindUserByPhoneAsync(
        string normalizedPhone,
        CancellationToken cancellationToken) =>
        dbContext.UserAccountRecords.SingleOrDefaultAsync(
            user => user.Phone == normalizedPhone,
            cancellationToken);

    public Task<UserAccount?> FindUserByIdAsync(Guid userId, CancellationToken cancellationToken) =>
        dbContext.UserAccountRecords.SingleOrDefaultAsync(user => user.Id == userId, cancellationToken);

    public Task<UserAccount?> FindUserByGoogleSubjectAsync(
        string googleSubject,
        CancellationToken cancellationToken) =>
        dbContext.UserAccountRecords.SingleOrDefaultAsync(
            user => user.GoogleSubject == googleSubject,
            cancellationToken);

    public async Task<(IReadOnlyCollection<UserAccount> Items, int TotalCount)> ListUsersAsync(
        UserListQuery query,
        CancellationToken cancellationToken)
    {
        var users = dbContext.UserAccountRecords.AsNoTracking().AsQueryable();
        if (!string.IsNullOrWhiteSpace(query.Search))
        {
            var pattern = $"%{query.Search.Trim()}%";
            users = users.Where(user =>
                EF.Functions.ILike(user.Email, pattern) ||
                EF.Functions.ILike(user.FullName, pattern) ||
                (user.Phone != null && EF.Functions.ILike(user.Phone, pattern)));
        }
        if (!string.IsNullOrWhiteSpace(query.Role))
            users = users.Where(user => user.RoleDefinition != null
                ? user.RoleDefinition.Code == query.Role : user.Role == query.Role);
        if (query.IsActive.HasValue)
            users = users.Where(user => user.IsActive == query.IsActive.Value);
        if (query.TemporarilyLocked is { } temporarilyLocked)
        {
            var asOf = query.LockoutAsOf ?? DateTimeOffset.UtcNow;
            users = users.Where(user => dbContext.UserCredentials.Any(credential =>
                credential.UserAccountId == user.Id && credential.LockoutEndAt > asOf) == temporarilyLocked);
        }

        var totalCount = await users.CountAsync(cancellationToken);
        var ordered = query.Sort == "asc"
            ? users.OrderBy(user => user.CreatedAt).ThenBy(user => user.Id)
            : users.OrderByDescending(user => user.CreatedAt).ThenByDescending(user => user.Id);
        var items = await ordered
            .Skip((query.Page - 1) * query.PageSize)
            .Take(query.PageSize)
            .ToArrayAsync(cancellationToken);
        return (items, totalCount);
    }

    public Task<UserCredential?> FindCredentialAsync(Guid userId, CancellationToken cancellationToken) =>
        dbContext.UserCredentials.SingleOrDefaultAsync(
            credential => credential.UserAccountId == userId,
            cancellationToken);

    public async Task<IReadOnlyDictionary<Guid, DateTimeOffset>> GetLoginLockoutsAsync(
        Guid[] userIds, DateTimeOffset now, CancellationToken ct) =>
        await dbContext.UserCredentials.AsNoTracking()
            .Where(credential => userIds.Contains(credential.UserAccountId) && credential.LockoutEndAt > now)
            .Select(credential => new { credential.UserAccountId, credential.LockoutEndAt })
            .ToDictionaryAsync(credential => credential.UserAccountId, credential => credential.LockoutEndAt!.Value, ct);

    public Task<RefreshToken?> FindRefreshTokenAsync(
        string tokenHash,
        CancellationToken cancellationToken) =>
        dbContext.RefreshTokens.SingleOrDefaultAsync(
            token => token.TokenHash == tokenHash,
            cancellationToken);

    public Task<AccountToken?> FindAccountTokenAsync(
        string tokenHash,
        string purpose,
        CancellationToken cancellationToken) =>
        dbContext.AccountTokens.SingleOrDefaultAsync(
            token => token.TokenHash == tokenHash && token.Purpose == purpose,
            cancellationToken);

    public Task<DateTimeOffset?> FindLatestAccountTokenCreatedAtAsync(
        Guid userId,
        string purpose,
        CancellationToken cancellationToken) =>
        dbContext.AccountTokens
            .Where(token => token.UserAccountId == userId && token.Purpose == purpose)
            .MaxAsync(token => (DateTimeOffset?)token.CreatedAt, cancellationToken);

    public async Task<IdentityScope> GetScopeAsync(Guid userId, CancellationToken cancellationToken)
    {
        var role = await dbContext.UserAccountRecords
            .Where(user => user.Id == userId)
            .Select(user => user.Role)
            .SingleOrDefaultAsync(cancellationToken);
        var warehouseIds = role == FSCM.Domain.Authorization.SystemRoles.WarehouseKeeper
            ? await ReportingScopeQueries.ManagedWarehouses(dbContext, userId)
            .Select(warehouse => warehouse.Id)
            .Distinct()
            .ToArrayAsync(cancellationToken)
            : [];
        var salesGroupIds = role is FSCM.Domain.Authorization.SystemRoles.Sales or
            FSCM.Domain.Authorization.SystemRoles.SalesManager
            ? await ReportingScopeQueries.ManagedGroups(dbContext, userId)
            .Select(group => group.Id)
            .Distinct()
            .ToArrayAsync(cancellationToken)
            : [];
        var assignedRegionIds = role is FSCM.Domain.Authorization.SystemRoles.SalesManager or FSCM.Domain.Authorization.SystemRoles.WarehouseKeeper
            ? await dbContext.UserRegionAssignmentRecords
            .Where(assignment => assignment.UserAccountId == userId && assignment.IsActive)
            .Select(assignment => assignment.RegionId)
            .Distinct()
            .ToArrayAsync(cancellationToken)
            : [];
        var salesGroupRegionIds = await dbContext.SalesGroupRecords
            .Where(group => salesGroupIds.Contains(group.Id))
            .Select(group => group.RegionId)
            .Distinct()
            .ToArrayAsync(cancellationToken);
        var retailerIds = role is FSCM.Domain.Authorization.SystemRoles.Sales or
            FSCM.Domain.Authorization.SystemRoles.SalesManager
            ? await dbContext.RetailerSalesAssignmentRecords
            .Where(assignment => salesGroupIds.Contains(assignment.SalesGroupId) && assignment.IsActive)
            .Select(assignment => assignment.RetailerId)
            .Distinct()
            .ToArrayAsync(cancellationToken)
            : [];

        var ownedRetailerIds = role == FSCM.Domain.Authorization.SystemRoles.Retailer
            ? await dbContext.RetailerRecords
            .Where(retailer => retailer.UserAccountId == userId)
            .Select(retailer => retailer.Id)
            .ToArrayAsync(cancellationToken)
            : [];

        var ownedRetailerRegionIds = role == FSCM.Domain.Authorization.SystemRoles.Retailer
            ? await dbContext.RetailerRecords
            .Where(retailer => retailer.UserAccountId == userId)
            .Select(retailer => retailer.RegionId)
            .Distinct()
            .ToArrayAsync(cancellationToken)
            : [];

        var warehouseRegionIds = await dbContext.WarehouseRecords.Where(w => warehouseIds.Contains(w.Id))
            .Select(w => w.RegionId).Distinct().ToArrayAsync(cancellationToken);
        return new IdentityScope(
            warehouseIds,
            assignedRegionIds.Concat(salesGroupRegionIds).Concat(ownedRetailerRegionIds).Concat(warehouseRegionIds).Distinct().ToArray(),
            salesGroupIds,
            retailerIds.Concat(ownedRetailerIds).Distinct().ToArray());
    }

    public async Task<IdentityScopeLabels> GetScopeLabelsAsync(
        IdentityScope scope, CancellationToken cancellationToken)
    {
        var warehouses = await dbContext.WarehouseRecords.AsNoTracking()
            .Where(item => scope.WarehouseIds.Contains(item.Id))
            .Select(item => new ScopeLabel(item.Id, item.Code, item.Name, item.Address))
            .ToArrayAsync(cancellationToken);
        var regions = await dbContext.RegionRecords.AsNoTracking()
            .Where(item => scope.RegionIds.Contains(item.Id))
            .Select(item => new ScopeLabel(item.Id, item.Code, item.Name))
            .ToArrayAsync(cancellationToken);
        var salesGroups = await dbContext.SalesGroupRecords.AsNoTracking()
            .Where(item => scope.SalesGroupIds.Contains(item.Id))
            .Select(item => new ScopeLabel(item.Id, item.Code, item.Name))
            .ToArrayAsync(cancellationToken);
        var retailers = await dbContext.RetailerRecords.AsNoTracking()
            .Where(item => scope.RetailerIds.Contains(item.Id))
            .Select(item => new ScopeLabel(item.Id, item.Code, item.Name))
            .ToArrayAsync(cancellationToken);
        return new IdentityScopeLabels(warehouses, regions, salesGroups, retailers);
    }

    public Task<bool> WarehouseExistsAsync(Guid warehouseId, CancellationToken cancellationToken) =>
        dbContext.WarehouseRecords.AnyAsync(
            warehouse => warehouse.Id == warehouseId && warehouse.IsActive,
            cancellationToken);

    public Task<bool> SalesGroupExistsAsync(Guid salesGroupId, CancellationToken cancellationToken) =>
        dbContext.SalesGroupRecords.AnyAsync(
            salesGroup => salesGroup.Id == salesGroupId && salesGroup.IsActive,
            cancellationToken);

    public Task<bool> RegionExistsAsync(Guid regionId, CancellationToken cancellationToken) =>
        dbContext.RegionRecords.AnyAsync(
            region => region.Id == regionId && region.IsActive,
            cancellationToken);

    public Task<Retailer?> FindRetailerAsync(Guid retailerId, CancellationToken cancellationToken) =>
        dbContext.RetailerRecords.SingleOrDefaultAsync(
            retailer => retailer.Id == retailerId,
            cancellationToken);

    public Task<Retailer?> FindRetailerByUserIdAsync(Guid userId, CancellationToken cancellationToken) =>
        dbContext.RetailerRecords.SingleOrDefaultAsync(
            retailer => retailer.UserAccountId == userId,
            cancellationToken);

    public Task<UserWarehouseAssignment?> FindWarehouseAssignmentAsync(
        Guid userId,
        Guid warehouseId,
        CancellationToken cancellationToken) =>
        dbContext.UserWarehouseAssignmentRecords.SingleOrDefaultAsync(
            assignment => assignment.UserAccountId == userId && assignment.WarehouseId == warehouseId,
            cancellationToken);

    public Task<SalesGroupMember?> FindSalesGroupMembershipAsync(
        Guid userId,
        Guid salesGroupId,
        CancellationToken cancellationToken) =>
        dbContext.SalesGroupMemberRecords.SingleOrDefaultAsync(
            membership => membership.UserAccountId == userId &&
                membership.SalesGroupId == salesGroupId &&
                membership.IsActive,
            cancellationToken);

    public async Task<IReadOnlyCollection<SalesGroupMember>> ListActiveSalesGroupMembershipsAsync(
        Guid userId,
        CancellationToken cancellationToken) =>
        await dbContext.SalesGroupMemberRecords
            .Where(membership => membership.UserAccountId == userId && membership.IsActive)
            .ToArrayAsync(cancellationToken);

    public Task<UserRegionAssignment?> FindRegionAssignmentAsync(
        Guid userId,
        Guid regionId,
        CancellationToken cancellationToken) =>
        dbContext.UserRegionAssignmentRecords.SingleOrDefaultAsync(
            assignment => assignment.UserAccountId == userId && assignment.RegionId == regionId,
            cancellationToken);

    public async Task<IReadOnlyCollection<RefreshToken>> GetActiveRefreshTokensAsync(
        Guid userId,
        DateTimeOffset now,
        CancellationToken cancellationToken) =>
        await dbContext.RefreshTokens
            .Where(token => token.UserAccountId == userId && token.RevokedAt == null && token.ExpiresAt > now)
            .ToArrayAsync(cancellationToken);

    public async Task<IReadOnlyCollection<string>> GetRolePermissionsAsync(
        string role,
        CancellationToken cancellationToken)
    {
        if (string.Equals(role, FSCM.Domain.Authorization.SystemRoles.Admin, StringComparison.OrdinalIgnoreCase))
        {
            return FSCM.Domain.Authorization.SystemPermissionKeys.All;
        }

        var perms = await dbContext.RolePermissionRecords
            .Where(p => p.Role!.Code.ToLower() == role.ToLower())
            .Select(p => p.PermissionKey)
            .ToListAsync(cancellationToken);

        return perms;
    }

    public Task<RoleDefinition?> FindRoleAsync(string code, CancellationToken cancellationToken) =>
        dbContext.RoleDefinitionRecords.SingleOrDefaultAsync(r => r.Code.ToLower() == code.ToLower(), cancellationToken);

    public async Task<IReadOnlyCollection<string>> GetUserPermissionsAsync(Guid userId, CancellationToken cancellationToken)
    {
        var user = await dbContext.UserAccountRecords.AsNoTracking()
            .Where(u => u.Id == userId && u.IsActive)
            .Select(u => new { u.RoleDefinitionId, Code = u.RoleDefinition == null ? null : u.RoleDefinition.Code })
            .SingleOrDefaultAsync(cancellationToken);
        if (user?.RoleDefinitionId is null) return [];
        if (user.Code == FSCM.Domain.Authorization.SystemRoles.Admin) return FSCM.Domain.Authorization.SystemPermissionKeys.All;
        return await dbContext.RolePermissionRecords.Where(p => p.RoleId == user.RoleDefinitionId)
            .Select(p => p.PermissionKey).ToArrayAsync(cancellationToken);
    }

    public async Task<bool> RoleExistsAsync(
        string role,
        CancellationToken cancellationToken)
    {
        if (FSCM.Domain.Authorization.SystemRoles.All.Contains(role))
            return true;

        return await dbContext.RoleDefinitionRecords
            .AnyAsync(r => r.Code.ToLower() == role.ToLower(), cancellationToken);
    }

    public void AddUser(UserAccount user) => dbContext.UserAccountRecords.Add(user);

    public void AddCredential(UserCredential credential) => dbContext.UserCredentials.Add(credential);

    public void AddRefreshToken(RefreshToken refreshToken) => dbContext.RefreshTokens.Add(refreshToken);

    public void AddAccountToken(AccountToken accountToken) => dbContext.AccountTokens.Add(accountToken);

    public void AddWarehouseAssignment(UserWarehouseAssignment assignment) =>
        dbContext.UserWarehouseAssignmentRecords.Add(assignment);

    public void AddSalesGroupMembership(SalesGroupMember membership) =>
        dbContext.SalesGroupMemberRecords.Add(membership);

    public void AddRegionAssignment(UserRegionAssignment assignment) =>
        dbContext.UserRegionAssignmentRecords.Add(assignment);

    public void AddAuditLog(AuditLog auditLog) => dbContext.AuditLogRecords.Add(auditLog);

    public async Task SaveChangesAsync(CancellationToken cancellationToken)
    {
        try { await dbContext.SaveChangesAsync(cancellationToken); }
        catch (DbUpdateConcurrencyException)
        {
            dbContext.ChangeTracker.Clear();
            throw IdentityOperationException.Conflict("Thông tin tài khoản vừa thay đổi. Vui lòng thử lại.");
        }
        catch (DbUpdateException exception) when (exception.InnerException is PostgresException
            { SqlState: PostgresErrorCodes.UniqueViolation, ConstraintName: var constraint } &&
            constraint is "IX_USER_ACCOUNT_Phone" or "IX_USER_ACCOUNT_Email")
        {
            dbContext.ChangeTracker.Clear();
            throw IdentityOperationException.Conflict(constraint == "IX_USER_ACCOUNT_Phone"
                ? "Số điện thoại đã được một tài khoản khác sử dụng."
                : "Email đã được một tài khoản khác sử dụng.");
        }
    }
}

