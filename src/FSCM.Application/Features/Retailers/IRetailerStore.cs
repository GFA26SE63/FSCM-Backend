using FSCM.Domain.Entities;

namespace FSCM.Application.Features.Retailers;

public sealed record RetailerView(
    Retailer Retailer,
    string ContactName,
    string Phone,
    string Email,
    Guid SalesGroupId,
    string SalesGroupCode,
    MapLocation? Location,
    string? DeclaredByName = null,
    string? ResponsibleSalesName = null);
public sealed record RetailerMlorView(
    RetailerProductMlor Mlor,
    string? CategoryCode,
    string? CategoryName,
    string? ProductSku,
    string? ProductName);
public sealed record RetailerTerritoryAccess(Guid SalesGroupId, string SalesGroupCode);
public sealed record RetailerSalesHistoryItem(
    Guid SalesUserId, string? SalesName, bool IsActive,
    string? SalesGroupCode = null, string? SalesGroupName = null,
    string? SalesManagerName = null, string? RegionCode = null, string? RegionName = null);

public interface IRetailerStore
{
    Task<IReadOnlyCollection<RetailerSalesHistoryItem>> ListSalesHistoryAsync(Guid retailerId, CancellationToken ct) =>
        Task.FromResult<IReadOnlyCollection<RetailerSalesHistoryItem>>([]);
    async Task<IReadOnlyCollection<RetailerView>> ListSelectedAsync(Guid actor, string role, Guid[] ids, CancellationToken ct) =>
        (await ListAsync(actor, role, null, ct)).Where(v => ids.Contains(v.Retailer.Id)).ToArray();
    Task<IReadOnlyCollection<RetailerView>> ListAsync(Guid actorUserId, string actorRole, string? status, CancellationToken cancellationToken);
    Task<RetailerView?> FindViewAsync(Guid retailerId, CancellationToken cancellationToken);
    Task<Retailer?> FindForUpdateAsync(Guid retailerId, CancellationToken cancellationToken);
    Task<RetailerSalesAssignment?> FindActiveAssignmentForUpdateAsync(Guid retailerId, CancellationToken cancellationToken);
    Task<UserAccount?> FindContactAccountForUpdateAsync(Guid accountId, CancellationToken cancellationToken);
    Task<RetailerDeclarationContact?> FindDeclarationContactForUpdateAsync(Guid retailerId, CancellationToken cancellationToken);
    /// <summary>
    /// Returns every inactive Retailer account not yet linked to a Retailer whose email or phone
    /// matches. Phone is not unique in USER_ACCOUNT, so more than one account can match.
    /// </summary>
    Task<IReadOnlyList<UserAccount>> FindUnassignedRetailerAccountsAsync(
        string email, string phone, CancellationToken cancellationToken);
    Task<Retailer?> FindDuplicateAsync(
        string name, string? phone, string? email, string? address,
        Guid? excludedRetailerId, CancellationToken cancellationToken);
    Task<bool> ContactAccountExistsAsync(
        string phone, string email, Guid? excludedRetailerId, CancellationToken cancellationToken);
    Task<IReadOnlyCollection<RetailerMlorView>> ListMlorDeclarationsAsync(
        IReadOnlyCollection<Guid> retailerIds, bool includeInactive, bool tracking,
        CancellationToken cancellationToken);
    Task<ProductCategory?> FindCategoryAsync(Guid categoryId, CancellationToken cancellationToken);
    Task<Product?> FindProductAsync(Guid productId, CancellationToken cancellationToken);
    Task<IReadOnlyCollection<ProductCategory>> ListCategoriesAsync(CancellationToken cancellationToken);
    Task<SystemConfiguration?> FindCurrentConfigurationAsync(string key, CancellationToken cancellationToken);
    Task<MapLocation?> FindLocationForUpdateAsync(Guid retailerId, CancellationToken cancellationToken);
    Task<bool> CanDeclareForGroupAsync(Guid userId, Guid regionId, Guid salesGroupId, CancellationToken cancellationToken);
    /// <summary>The Sales group is active and belongs to the region (Admin-created retailers).</summary>
    Task<bool> IsActiveSalesGroupInRegionAsync(Guid regionId, Guid salesGroupId, CancellationToken cancellationToken);
    Task<RetailerTerritoryAccess?> FindTerritoryAccessAsync(Guid userId, Guid retailerId, CancellationToken cancellationToken);
    Task<bool> IsActiveSalesUserAsync(Guid userId, CancellationToken cancellationToken);
    Task<string> NextDeclarationCodeAsync(CancellationToken cancellationToken);
    Task<string> NextBusinessCodeAsync(CancellationToken cancellationToken);
    void Add(Retailer retailer);
    void AddContactAccount(UserAccount userAccount);
    void AddDeclarationContact(RetailerDeclarationContact contact);
    void RemoveDeclarationContact(RetailerDeclarationContact contact);
    void AddAssignment(RetailerSalesAssignment assignment);
    void AddLocation(MapLocation location);
    void AddMlor(RetailerProductMlor mlor);
    void AddAuditLog(AuditLog auditLog);
    Task SaveChangesAsync(CancellationToken cancellationToken);
}
