using FSCM.Application.Features.Shipments;
using FSCM.Application.Features.EntityQueries;
using FSCM.Application.Features.Orders;
using FSCM.Application.Features.Complaints;
using FSCM.Application.Features.Identity;
using FSCM.Application.Features.Inventory;
using FSCM.Application.Features.Loyalty;
using FSCM.Application.Features.Refunds;
using FSCM.Application.Features.Promotions;
using FSCM.Application.Features.Retailers;
using FSCM.Application.Features.WarehouseConfiguration;
using FSCM.Domain.Entities;
using FSCM.Domain.Authorization;
using FSCM.Persistence.DbContexts;
using FSCM.Persistence.Inventory;
using FSCM.Persistence.Shipments;
using HotChocolate.Data;
using HotChocolate.Language;
using HotChocolate.Resolvers;
using HotChocolate.Types;
using Microsoft.EntityFrameworkCore;
using InventoryBatchEntity = FSCM.Domain.Entities.Batch;

namespace FSCM.API.GraphQL;

/// <summary>
/// Composable entity read model for Portal and Mobile. Authorization scope is
/// applied by IEntityQueryService before GraphQL filtering and sorting are composed.
/// Authentication secrets and retired/internal-only aggregates are intentionally absent.
/// </summary>
public sealed class EntityQuery(EntityQueryAccess access)
{
    public async Task<UserScopeRead[]> UserScopeBatchReads(Guid[] ids, [Service] IIdentityStore store,
        [Service] IEntityQueryService source, CancellationToken cancellationToken = default)
    {
        if (ids.Length > 100) throw IdentityOperationException.Validation("At most 100 user IDs may be requested.");
        var unique = ids.Distinct().ToArray();
        if (unique.Length == 0) return [];
        var visible = await source.Query<UserAccount>(access).Where(u => unique.Contains(u.Id)).Select(u => u.Id).ToArrayAsync(cancellationToken);
        if (visible.Length != unique.Length) throw IdentityOperationException.Forbidden("You cannot view all requested user scopes.");
        var scopes = await store.GetScopesAsync(unique, cancellationToken);
        return unique.Select(id => new UserScopeRead(id, scopes[id])).ToArray();
    }

    public Task<FSCM.Application.Features.Loyalty.RewardRedemptionTotalRead[]> RewardRedemptionTotals(
        Guid[] ids, [Service] IEntityQueryService source, CancellationToken cancellationToken = default)
    {
        if (ids.Length > 50) throw FSCM.Application.Features.Loyalty.LoyaltyOperationException.Validation("At most 50 reward IDs may be requested.");
        var quantities = source.Query<RewardRedemption>(access)
            .Where(r => ids.Contains(r.LoyaltyRewardId) && r.Status == "Completed")
            .Select(r => new { r.LoyaltyRewardId, Quantity = r.Quantity.HasValue ? (decimal?)r.Quantity.Value
                : r.RequiredPointsSnapshot > 0 ? (decimal?)r.RedeemedPoints / r.RequiredPointsSnapshot : null });
        return quantities.GroupBy(r => r.LoyaltyRewardId).Select(g => new FSCM.Application.Features.Loyalty.RewardRedemptionTotalRead(
            g.Key, g.Any(r => r.Quantity == null || r.Quantity % 1 != 0) ? null : g.Sum(r => r.Quantity)))
            .ToArrayAsync(cancellationToken);
    }

    public Task<IReadOnlyCollection<FSCM.Application.Features.Shipments.DispatchPickingRead>> DeliveryDispatchPickingReads(
        [Service] FSCM.Application.Features.Shipments.ShipmentDispatchReadService service,
        Guid? orderId = null,
        CancellationToken cancellationToken = default) => service.ListPickingAsync(access.UserId, access.Role, cancellationToken, orderId);

    public Task<TransferDispatchPage> TransferDispatchPage(TransferDispatchPageInput input,
        [Service] IEntityQueryService source, [Service] ShipmentDispatchReadService service, CancellationToken cancellationToken = default) =>
        service.TransferPageAsync(input, source.Query<WarehouseTransfer>(access), cancellationToken);

    public Task<DeliveryDispatchPage> DeliveryDispatchPage(DeliveryDispatchPageInput input,
        [Service] ShipmentDispatchReadService service, CancellationToken cancellationToken = default) =>
        service.PageAsync(input, access.UserId, access.Role, cancellationToken);

    [UsePaging(typeof(DomainEntityObjectType<Shipment>), ConnectionName = "EntityReplacementDispatches",
        DefaultPageSize = 10, MaxPageSize = 50, IncludeTotalCount = true), UseProjection, UseSorting]
    public IQueryable<Shipment> ReplacementDispatches(bool history, Guid? warehouseId, Guid? regionId, string? search, string? status,
        [Service] IEntityQueryService source, [Service] AppDbContext db, bool issuedOnly = false)
    {
        if (search?.Length > 200)
            throw ShipmentOperationException.Validation("Từ khóa không được vượt quá 200 ký tự.");

        var query = source.Query<Shipment>(access, orderByPrimaryKey: false)
            .Where(shipment => shipment.ReplacementCaseId != null);
        query = issuedOnly
            ? query.Where(shipment => shipment.IssuedAt != null)
            : query.Where(shipment =>
                (shipment.Status == ShipmentStatuses.Received || shipment.Status == ShipmentStatuses.ClosedUndelivered) == history);
        if (warehouseId is { } warehouse)
            query = query.Where(shipment => shipment.WarehouseId == warehouse);
        if (regionId is { } region)
            query = query.Where(shipment => db.WarehouseRecords.Any(row => row.Id == shipment.WarehouseId && row.RegionId == region));
        if (!string.IsNullOrEmpty(status))
            query = query.Where(shipment => shipment.Status == status);
        if (!string.IsNullOrWhiteSpace(search))
        {
            var pattern = "%" + search.Trim().Replace(@"\", @"\\").Replace("%", @"\%").Replace("_", @"\_") + "%";
            query = query.Where(shipment => EF.Functions.ILike(shipment.ShipmentCode, pattern, @"\") ||
                (!issuedOnly && (EF.Functions.ILike(shipment.PlateNumberSnapshot ?? "", pattern, @"\") ||
                    EF.Functions.ILike(shipment.DriverNameSnapshot ?? "", pattern, @"\"))) ||
                db.SalesOrderRecords.Any(order => order.Id == shipment.SalesOrderId && EF.Functions.ILike(order.OrderCode, pattern, @"\")));
        }
        return query;
    }

    public Task<IReadOnlyCollection<FSCM.Application.Features.Shipments.OrderShipmentReadinessResult>> ShipmentReadinessBatchRead(
        Guid[] orderIds, [Service] FSCM.Application.Features.Shipments.ShipmentDispatchReadService service,
        CancellationToken cancellationToken = default) => service.ReadAsync(orderIds, access.UserId, access.Role, cancellationToken);

    public Task<IReadOnlyCollection<FSCM.Application.Features.Picking.CurrentPickingResult>> DeliveryPickingReads(
        [Service] FSCM.Application.Features.Picking.CurrentPickingService service,
        Guid? warehouseId = null, string? status = null,
        CancellationToken cancellationToken = default) =>
        service.ListAsync(access.UserId, access.Role, warehouseId, status, cancellationToken);

    public Task<FSCM.Application.Features.Shipments.BusyTransportResult> BusyTransportRead(
        [Service] FSCM.Application.Features.Shipments.ShipmentService service,
        CancellationToken cancellationToken = default) => service.GetBusyTransportAsync(access.Role, cancellationToken, access.UserId);

    public Task<FSCM.Application.Features.Shipments.OrderShipmentReadinessResult> ShipmentReadinessRead(
        Guid orderId, [Service] FSCM.Application.Features.Shipments.ShipmentService service,
        CancellationToken cancellationToken = default) =>
        service.GetOrderReadinessAsync(orderId, access.UserId, access.Role, cancellationToken);

    public Task<OrderShipmentCartonsResult> OrderShipmentCartonsRead(Guid orderId,
        [Service] IEntityQueryService source, [Service] AppDbContext db,
        [Service] FSCM.Application.Features.Shipments.IShipmentStore store, CancellationToken cancellationToken = default)
    {
        if (access.Role is not (SystemRoles.Admin or SystemRoles.Operator or SystemRoles.WarehouseKeeper))
            throw new GraphQLException(ErrorBuilder.New().SetMessage("Access denied.").SetCode("AUTH_NOT_AUTHORIZED").Build());
        return ShipmentCartonReader.ReadAsync(db, store, source.Query<Shipment>(access), orderId, cancellationToken);
    }

    public async Task<TransferDispatchGoodsResult?> TransferDispatchGoodsRead(Guid transferId,
        [Service] IEntityQueryService source, [Service] AppDbContext db, CancellationToken cancellationToken)
    {
        var issue = await (from transfer in source.Query<WarehouseTransfer>(access, orderByPrimaryKey: false)
            join document in db.WarehouseDocuments.AsNoTracking() on transfer.SourceIssueDocumentId equals (Guid?)document.Id
            where transfer.Id == transferId && document.Kind == "Issue" && document.Reason == "Transfer"
                && document.WarehouseId == transfer.SourceWarehouseId
                && document.DestinationWarehouseId == transfer.DestinationWarehouseId
            select new { document.Id, document.Code, document.WarehouseId }).SingleOrDefaultAsync(cancellationToken);
        if (issue is null) return null;

        var lines = await db.WarehouseDocumentLines.AsNoTracking().Where(line => line.DocumentId == issue.Id)
            .OrderBy(line => line.Id)
            .Select(line => new TransferDispatchGoodsLine(line.Id, line.ProductId, line.Sku, line.ProductName, line.Quantity))
            .ToArrayAsync(cancellationToken);
        var cartons = await db.WarehouseDocumentCartons.AsNoTracking().Where(carton => carton.DocumentId == issue.Id)
            .OrderBy(carton => carton.Id)
            .Select(carton => new TransferDispatchGoodsCarton(carton.Id, carton.LineId, carton.CartonId, carton.ScannedAt))
            .ToArrayAsync(cancellationToken);
        return new(issue.Code, issue.WarehouseId, lines, cartons);
    }

    public Task<IReadOnlyList<FSCM.Application.Features.Roles.RoleSummaryDto>> RoleReads(
        [Service] FSCM.Application.Features.Roles.RoleService service, string? search = null,
        CancellationToken cancellationToken = default) => service.ListRolesAsync(search, cancellationToken);

    public Task<FSCM.Application.Features.Roles.RoleDetailsDto> RoleRead(Guid id,
        [Service] FSCM.Application.Features.Roles.RoleService service,
        CancellationToken cancellationToken = default) => service.GetRoleByIdAsync(id, cancellationToken);

    public IReadOnlyList<FSCM.Application.Features.Roles.ScreenFeatureDto> ScreenFeatures(
        [Service] FSCM.Application.Features.Roles.RoleService service) => service.GetScreenFeatures();

    public Task<IReadOnlyCollection<ComplaintResult>> ComplaintReads(
        [Service] ComplaintService service, CancellationToken cancellationToken = default) =>
        service.ListAsync(access.UserId, access.Role, cancellationToken);

    public Task<IReadOnlyCollection<RefundResult>> RefundReads(
        [Service] RefundService service, Guid? orderId = null, string? status = null,
        CancellationToken cancellationToken = default) =>
        service.ListAsync(orderId, status, access.UserId, access.Role, cancellationToken);

    public Task<RefundResult> RefundRead(Guid id, [Service] RefundService service,
        CancellationToken cancellationToken = default) =>
        service.GetAsync(id, access.UserId, access.Role, cancellationToken);

    public Task<IReadOnlyCollection<RefundObligationResult>> RefundObligationReads(
        [Service] RefundService service, CancellationToken cancellationToken = default) =>
        service.ListObligationsAsync(access.UserId, access.Role, cancellationToken);

    public async Task<FSCM.Application.Features.Reports.BusinessPagedList<RefundResult>> RefundPage(
        int page, int pageSize, string? search, [Service] RefundService service,
        CancellationToken cancellationToken = default)
    {
        if (page is < 1 or > 1_000_000 || pageSize is < 1 or > 100)
            throw new GraphQLException("Invalid refunds pagination.");

        var rows = await service.ListAsync(null, null, access.UserId, access.Role, cancellationToken);
        var term = search?.Trim();
        var filtered = string.IsNullOrEmpty(term) ? rows : rows.Where(row =>
            row.Code?.Contains(term, StringComparison.OrdinalIgnoreCase) == true ||
            row.OrderCode.Contains(term, StringComparison.OrdinalIgnoreCase) ||
            row.Recipient.Contains(term, StringComparison.OrdinalIgnoreCase) ||
            row.Reason.Contains(term, StringComparison.OrdinalIgnoreCase)).ToArray();
        var currentPage = Math.Min(page, Math.Max(1, (int)Math.Ceiling(filtered.Count / (double)pageSize)));
        return new(filtered.Skip((currentPage - 1) * pageSize).Take(pageSize).ToArray(), filtered.Count, currentPage, pageSize);
    }

    public Task<IReadOnlyCollection<GoodsReceiptResult>> GoodsReceiptReads(
        [Service] InventoryService service, Guid? warehouseId = null,
        CancellationToken cancellationToken = default) =>
        service.ListReceiptsAsync(access.UserId, access.Role, warehouseId, cancellationToken);

    public Task<GoodsReceiptResult> GoodsReceiptRead(
        Guid id, [Service] InventoryService service, CancellationToken cancellationToken = default) =>
        service.GetReceiptAsync(id, access.UserId, access.Role, cancellationToken);

    public Task<FSCM.Application.Features.Catalog.CatalogPage<FSCM.Application.Features.Catalog.ProductResult>> ProductReads(
        [Service] FSCM.Application.Features.Catalog.CatalogService service, string? search = null,
        Guid? categoryId = null, string? status = null, int page = 1, int pageSize = 20,
        CancellationToken cancellationToken = default) =>
        service.ListProductsAsync(new(search, categoryId, status, page, pageSize), cancellationToken);

    public Task<PagedUserResult> UserReads(
        [Service] IdentityService service, string? search = null, string? role = null,
        bool? isActive = null, int page = 1, int pageSize = 20,
        string sort = "desc", bool? temporarilyLocked = null,
        CancellationToken cancellationToken = default) =>
        service.ListUsersAsync(new UserListQuery(search, role, isActive, page, pageSize, sort, temporarilyLocked), cancellationToken);

    public Task<AuthenticatedUser> UserRead(Guid id, [Service] IdentityService service,
        CancellationToken cancellationToken = default) => service.GetCurrentUserAsync(id, cancellationToken);

    public Task<IReadOnlyCollection<RedemptionResult>> RedemptionReads(
        [Service] RedemptionService service, CancellationToken cancellationToken = default) =>
        service.ListVisibleAsync(access.UserId, access.Role, cancellationToken);

    public Task<DisposalResult[]> DisposalReads(
        [Service] AppDbContext db, [Service] TimeProvider clock,
        CancellationToken cancellationToken = default) =>
        new DisposalService(db, clock).ListAsync(access.UserId, access.Role, null, cancellationToken);

    public Task<IReadOnlyCollection<PromotionResult>> PromotionReads(
        [Service] PromotionService service, bool includeInactive = true,
        CancellationToken cancellationToken = default) =>
        service.ListAsync(includeInactive, cancellationToken);

    /// <summary>F32/F37 scoped order list; mirrors GET /api/v1/orders.</summary>
    public Task<PagedOrderResult> OrderReads(
        [Service] OrderService service,
        string? status = null,
        Guid? retailerId = null,
        bool createdByMe = false,
        string? search = null,
        string sort = "desc",
        int page = 1,
        int pageSize = 20,
        CancellationToken cancellationToken = default) =>
        service.ListAsync(access.UserId, access.Role,
            new OrderListQuery(status, retailerId, createdByMe, search, page, pageSize, sort), cancellationToken);

    /// <summary>F32/F37 scoped order detail with immutable allocation/F98 fragments.</summary>
    public Task<OrderDetailResult> OrderRead(
        Guid id,
        [Service] OrderService service,
        CancellationToken cancellationToken = default) =>
        service.GetAsync(id, access.UserId, access.Role, cancellationToken);

    /// <summary>
    /// Returns the same pre-allocation quote as GET /api/v1/pricing/snapshot.
    /// The quote deliberately has no batch/HSD price because allocation has not selected a batch.
    /// </summary>
    public async Task<PriceSnapshotResult> PricingSnapshot(
        Guid productId,
        decimal quantity,
        Guid? retailerId,
        DateTimeOffset? at,
        [Service] PromotionService promotionService,
        [Service] OrderService orderService,
        CancellationToken cancellationToken = default)
    {
        await orderService.EnsurePricingScopeAsync(
            retailerId, access.UserId, access.Role, cancellationToken);
        return await promotionService.CalculateIndicativePriceAsync(
            productId, quantity, retailerId, at, cancellationToken);
    }

    public Task<IReadOnlyCollection<WarehouseResult>> WarehouseProfiles(
        [Service] WarehouseConfigurationService service,
        bool includeInactive = false,
        CancellationToken cancellationToken = default) =>
        service.ListWarehousesAsync(includeInactive, cancellationToken);

    public Task<WarehouseResult> WarehouseProfile(
        Guid warehouseId,
        [Service] WarehouseConfigurationService service,
        CancellationToken cancellationToken = default) =>
        service.GetWarehouseAsync(warehouseId, cancellationToken);

    public Task<RetailerPage> RetailerProfiles(
        [Service] RetailerService service,
        string? status = null,
        string? search = null,
        string? scope = null,
        int page = 1,
        int pageSize = 20,
        Guid[]? ids = null,
        CancellationToken cancellationToken = default) =>
        service.SearchAsync(access.UserId, access.Role, status, search, scope, page, pageSize, cancellationToken, ids);

    public Task<RetailerDetails> RetailerProfile(
        Guid retailerId,
        [Service] RetailerService service,
        CancellationToken cancellationToken = default) =>
        service.GetAsync(retailerId, access.UserId, access.Role, cancellationToken);

    public Task<RetailerMlorResolutionResult> RetailerMlorResolution(
        Guid retailerId,
        Guid productId,
        [Service] RetailerService service,
        CancellationToken cancellationToken = default) =>
        service.ResolveMlorAsync(retailerId, productId, access.UserId, access.Role, cancellationToken);

    [UsePaging(typeof(DomainEntityObjectType<UserAccount>), ConnectionName = "EntityUserAccounts", DefaultPageSize = 50, MaxPageSize = int.MaxValue, IncludeTotalCount = true, RequirePagingBoundaries = false), UseProjection, UseFiltering, UseSorting]
    public IQueryable<UserAccount> UserAccounts([Service] IEntityQueryService source) => source.Query<UserAccount>(access);
    [UsePaging(typeof(DomainEntityObjectType<Warehouse>), ConnectionName = "EntityWarehouses", DefaultPageSize = 50, MaxPageSize = int.MaxValue, IncludeTotalCount = true, RequirePagingBoundaries = false), UseProjection, UseFiltering, UseSorting]
    public IQueryable<Warehouse> Warehouses([Service] IEntityQueryService source) => source.Query<Warehouse>(access);
    [UsePaging(typeof(DomainEntityObjectType<WarehouseTransfer>), ConnectionName = "EntityWarehouseTransfers", DefaultPageSize = 50, MaxPageSize = int.MaxValue, IncludeTotalCount = true, RequirePagingBoundaries = false), UseProjection, UseFiltering, UseSorting]
    public IQueryable<WarehouseTransfer> WarehouseTransfers([Service] IEntityQueryService source) => source.Query<WarehouseTransfer>(access);
    [UsePaging(typeof(DomainEntityObjectType<UserWarehouseAssignment>), ConnectionName = "EntityUserWarehouseAssignments", DefaultPageSize = 50, MaxPageSize = int.MaxValue, IncludeTotalCount = true, RequirePagingBoundaries = false), UseProjection, UseFiltering, UseSorting]
    public IQueryable<UserWarehouseAssignment> UserWarehouseAssignments([Service] IEntityQueryService source) => source.Query<UserWarehouseAssignment>(access);
    [UsePaging(typeof(DomainEntityObjectType<UserRegionAssignment>), ConnectionName = "EntityUserRegionAssignments", DefaultPageSize = 50, MaxPageSize = int.MaxValue, IncludeTotalCount = true, RequirePagingBoundaries = false), UseProjection, UseFiltering, UseSorting]
    public IQueryable<UserRegionAssignment> UserRegionAssignments([Service] IEntityQueryService source) => source.Query<UserRegionAssignment>(access);
    [UsePaging(typeof(DomainEntityObjectType<Region>), ConnectionName = "EntityRegions", DefaultPageSize = 50, MaxPageSize = int.MaxValue, IncludeTotalCount = true, RequirePagingBoundaries = false), UseProjection, UseFiltering, UseSorting]
    public IQueryable<Region> Regions([Service] IEntityQueryService source) => source.Query<Region>(access);
    [UsePaging(typeof(DomainEntityObjectType<SalesGroup>), ConnectionName = "EntitySalesGroups", DefaultPageSize = 50, MaxPageSize = int.MaxValue, IncludeTotalCount = true, RequirePagingBoundaries = false), UseProjection, UseFiltering, UseSorting]
    public IQueryable<SalesGroup> SalesGroups([Service] IEntityQueryService source) => source.Query<SalesGroup>(access);
    [UsePaging(typeof(DomainEntityObjectType<SalesGroupMember>), ConnectionName = "EntitySalesGroupMembers", DefaultPageSize = 50, MaxPageSize = int.MaxValue, IncludeTotalCount = true, RequirePagingBoundaries = false), UseProjection, UseFiltering, UseSorting]
    public IQueryable<SalesGroupMember> SalesGroupMembers([Service] IEntityQueryService source) => source.Query<SalesGroupMember>(access);
    [UsePaging(typeof(DomainEntityObjectType<Retailer>), ConnectionName = "EntityRetailers", DefaultPageSize = 50, MaxPageSize = int.MaxValue, IncludeTotalCount = true, RequirePagingBoundaries = false), UseProjection, UseFiltering, UseSorting]
    public IQueryable<Retailer> Retailers([Service] IEntityQueryService source, IResolverContext context, string? search = null)
    {
        var order = context.ArgumentLiteral<IValueNode>("order");
        var useDefaultOrder = order is NullValueNode or ListValueNode { Items.Count: 0 };
        return source.SearchRetailers(access, search, orderByPrimaryKey: useDefaultOrder);
    }
    [UsePaging(typeof(DomainEntityObjectType<RetailerSalesAssignment>), ConnectionName = "EntityRetailerSalesAssignments", DefaultPageSize = 50, MaxPageSize = int.MaxValue, IncludeTotalCount = true, RequirePagingBoundaries = false), UseProjection, UseFiltering, UseSorting]
    public IQueryable<RetailerSalesAssignment> RetailerSalesAssignments([Service] IEntityQueryService source) => source.Query<RetailerSalesAssignment>(access);
    [UsePaging(typeof(DomainEntityObjectType<RetailerProductMlor>), ConnectionName = "EntityRetailerProductMlors", DefaultPageSize = 50, MaxPageSize = int.MaxValue, IncludeTotalCount = true, RequirePagingBoundaries = false), UseProjection, UseFiltering, UseSorting]
    public IQueryable<RetailerProductMlor> RetailerProductMlors([Service] IEntityQueryService source) => source.Query<RetailerProductMlor>(access);
    [UsePaging(typeof(DomainEntityObjectType<ProductCategory>), ConnectionName = "EntityProductCategories", DefaultPageSize = 50, MaxPageSize = int.MaxValue, IncludeTotalCount = true, RequirePagingBoundaries = false), UseProjection, UseFiltering, UseSorting]
    public IQueryable<ProductCategory> ProductCategories([Service] IEntityQueryService source) => source.Query<ProductCategory>(access);
    [UsePaging(typeof(DomainEntityObjectType<Product>), ConnectionName = "EntityProducts", DefaultPageSize = 50, MaxPageSize = int.MaxValue, IncludeTotalCount = true, RequirePagingBoundaries = false), UseProjection, UseFiltering, UseSorting]
    public IQueryable<Product> Products([Service] IEntityQueryService source, [Service] AppDbContext db,
        IResolverContext context, string? priceDirection = null)
    {
        var sortByPrice = priceDirection is "asc" or "desc";
        var products = source.Query<Product>(access, orderByPrimaryKey: !sortByPrice && !HasExplicitOrder(context));
        if (!sortByPrice) return products;

        var priced = products.Select(product => new
        {
            Product = product,
            Price = db.ProductPriceRecords.Where(price => price.ProductId == product.Id && price.IsActive)
                .OrderByDescending(price => price.EffectiveFrom).ThenByDescending(price => price.Id)
                .Select(price => (decimal?)price.UnitPrice).FirstOrDefault()
        }).OrderBy(row => row.Price == null);
        var ordered = priceDirection == "asc" ? priced.ThenBy(row => row.Price) : priced.ThenByDescending(row => row.Price);
        return ordered.ThenBy(row => row.Product.Sku).ThenBy(row => row.Product.Id).Select(row => row.Product);
    }
    [UsePaging(typeof(DomainEntityObjectType<ProductPrice>), ConnectionName = "EntityProductPrices", DefaultPageSize = 50, MaxPageSize = int.MaxValue, IncludeTotalCount = true, RequirePagingBoundaries = false), UseProjection, UseFiltering, UseSorting]
    public IQueryable<ProductPrice> ProductPrices([Service] IEntityQueryService source) => source.Query<ProductPrice>(access);

    [UsePaging(typeof(DomainEntityObjectType<AllocationRun>), ConnectionName = "EntityAllocationRuns", DefaultPageSize = 50, MaxPageSize = int.MaxValue, IncludeTotalCount = true, RequirePagingBoundaries = false), UseProjection, UseFiltering<AllocationRunFilterInput>, UseSorting<AllocationRunSortInput>]
    public IQueryable<AllocationRun> AllocationRuns([Service] IEntityQueryService source) => source.Query<AllocationRun>(access);
    [UsePaging(typeof(DomainEntityObjectType<AllocationRunOrder>), ConnectionName = "EntityAllocationRunOrders", DefaultPageSize = 50, MaxPageSize = int.MaxValue, IncludeTotalCount = true, RequirePagingBoundaries = false), UseProjection, UseFiltering, UseSorting]
    public IQueryable<AllocationRunOrder> AllocationRunOrders([Service] IEntityQueryService source) => source.Query<AllocationRunOrder>(access);
    [UsePaging(typeof(DomainEntityObjectType<AllocationRunLine>), ConnectionName = "EntityAllocationRunLines", DefaultPageSize = 50, MaxPageSize = int.MaxValue, IncludeTotalCount = true, RequirePagingBoundaries = false), UseProjection, UseFiltering, UseSorting]
    public IQueryable<AllocationRunLine> AllocationRunLines([Service] IEntityQueryService source) => source.Query<AllocationRunLine>(access);
    [UsePaging(typeof(DomainEntityObjectType<AllocationRunStock>), ConnectionName = "EntityAllocationRunStocks", DefaultPageSize = 50, MaxPageSize = int.MaxValue, IncludeTotalCount = true, RequirePagingBoundaries = false), UseProjection, UseFiltering, UseSorting]
    public IQueryable<AllocationRunStock> AllocationRunStocks([Service] IEntityQueryService source) => source.Query<AllocationRunStock>(access);
    [UsePaging(typeof(DomainEntityObjectType<AllocationRunAllocation>), ConnectionName = "EntityAllocationRunAllocations", DefaultPageSize = 50, MaxPageSize = int.MaxValue, IncludeTotalCount = true, RequirePagingBoundaries = false), UseProjection, UseFiltering, UseSorting]
    public IQueryable<AllocationRunAllocation> AllocationRunAllocations([Service] IEntityQueryService source) => source.Query<AllocationRunAllocation>(access);
    [UsePaging(typeof(DomainEntityObjectType<AllocationPlanPrice>), ConnectionName = "EntityAllocationPlanPrices", DefaultPageSize = 50, MaxPageSize = int.MaxValue, IncludeTotalCount = true, RequirePagingBoundaries = false), UseProjection, UseFiltering, UseSorting]
    public IQueryable<AllocationPlanPrice> AllocationPlanPrices([Service] IEntityQueryService source) => source.Query<AllocationPlanPrice>(access);

    [UsePaging(typeof(DomainEntityObjectType<TransitTable>), ConnectionName = "EntityTransitTables", DefaultPageSize = 50, MaxPageSize = int.MaxValue, IncludeTotalCount = true, RequirePagingBoundaries = false), UseProjection, UseFiltering, UseSorting]
    public IQueryable<TransitTable> TransitTables([Service] IEntityQueryService source) => source.Query<TransitTable>(access);
    [UsePaging(typeof(DomainEntityObjectType<TransitTableBand>), ConnectionName = "EntityTransitTableBands", DefaultPageSize = 50, MaxPageSize = int.MaxValue, IncludeTotalCount = true, RequirePagingBoundaries = false), UseProjection, UseFiltering, UseSorting]
    public IQueryable<TransitTableBand> TransitTableBands([Service] IEntityQueryService source) => source.Query<TransitTableBand>(access);
    [UsePaging(typeof(DomainEntityObjectType<ShelfLifeDiscountTable>), ConnectionName = "EntityShelfLifeDiscountTables", DefaultPageSize = 50, MaxPageSize = int.MaxValue, IncludeTotalCount = true, RequirePagingBoundaries = false), UseProjection, UseFiltering, UseSorting]
    public IQueryable<ShelfLifeDiscountTable> ShelfLifeDiscountTables([Service] IEntityQueryService source) => source.Query<ShelfLifeDiscountTable>(access);
    [UsePaging(typeof(DomainEntityObjectType<ShelfLifeDiscountTier>), ConnectionName = "EntityShelfLifeDiscountTiers", DefaultPageSize = 50, MaxPageSize = int.MaxValue, IncludeTotalCount = true, RequirePagingBoundaries = false), UseProjection, UseFiltering, UseSorting]
    public IQueryable<ShelfLifeDiscountTier> ShelfLifeDiscountTiers([Service] IEntityQueryService source) => source.Query<ShelfLifeDiscountTier>(access);

    [UsePaging(typeof(DomainEntityObjectType<GoodsReceipt>), ConnectionName = "EntityGoodsReceipts", DefaultPageSize = 50, MaxPageSize = int.MaxValue, IncludeTotalCount = true, RequirePagingBoundaries = false), UseProjection, UseFiltering, UseSorting]
    public IQueryable<GoodsReceipt> GoodsReceipts([Service] IEntityQueryService source) => source.Query<GoodsReceipt>(access);
    [UsePaging(typeof(DomainEntityObjectType<GoodsReceiptLine>), ConnectionName = "EntityGoodsReceiptLines", DefaultPageSize = 50, MaxPageSize = int.MaxValue, IncludeTotalCount = true, RequirePagingBoundaries = false), UseProjection, UseFiltering, UseSorting]
    public IQueryable<GoodsReceiptLine> GoodsReceiptLines([Service] IEntityQueryService source) => source.Query<GoodsReceiptLine>(access);
    [UsePaging(typeof(DomainEntityObjectType<InventoryBatchEntity>), ConnectionName = "EntityBatches", DefaultPageSize = 50, MaxPageSize = int.MaxValue, IncludeTotalCount = true, RequirePagingBoundaries = false), UseProjection, UseFiltering, UseSorting]
    public IQueryable<InventoryBatchEntity> Batches([Service] IEntityQueryService source) => source.Query<InventoryBatchEntity>(access);
    [UsePaging(ConnectionName = "EntityManagedBatches", DefaultPageSize = 20, MaxPageSize = 50, IncludeTotalCount = true), UseFiltering, UseSorting]
    public IQueryable<ManagedBatchRead> ManagedBatches([Service] IEntityQueryService source, [Service] AppDbContext db,
        [Service] TimeProvider clock, IResolverContext context, bool issuableOnly = false)
    {
        var batches = BatchManagementQuery.From(source.Query<InventoryBatchEntity>(access, orderByPrimaryKey: false), db,
            DateOnly.FromDateTime(clock.GetUtcNow().ToOffset(TimeSpan.FromHours(7)).DateTime), issuableOnly);
        return HasExplicitOrder(context) ? batches : batches.OrderBy(batch => batch.Id);
    }
    [UsePaging(typeof(DomainEntityObjectType<BatchQrLabel>), ConnectionName = "EntityBatchQrLabels", DefaultPageSize = 50, MaxPageSize = int.MaxValue, IncludeTotalCount = true, RequirePagingBoundaries = false), UseProjection, UseFiltering, UseSorting]
    public IQueryable<BatchQrLabel> BatchQrLabels([Service] IEntityQueryService source) => source.Query<BatchQrLabel>(access);
    [UsePaging(typeof(DomainEntityObjectType<QrLabelEvent>), ConnectionName = "EntityQrLabelEvents", DefaultPageSize = 50, MaxPageSize = int.MaxValue, IncludeTotalCount = true, RequirePagingBoundaries = false), UseProjection, UseFiltering, UseSorting]
    public IQueryable<QrLabelEvent> QrLabelEvents([Service] IEntityQueryService source) => source.Query<QrLabelEvent>(access);
    [UsePaging(typeof(DomainEntityObjectType<InventoryBalance>), ConnectionName = "EntityInventoryBalances", DefaultPageSize = 50, MaxPageSize = int.MaxValue, IncludeTotalCount = true, RequirePagingBoundaries = false), UseProjection, UseFiltering, UseSorting]
    public IQueryable<InventoryBalance> InventoryBalances([Service] IEntityQueryService source) => source.Query<InventoryBalance>(access);
    [UsePaging(typeof(DomainEntityObjectType<InventoryTransaction>), ConnectionName = "EntityInventoryTransactions", DefaultPageSize = 50, MaxPageSize = int.MaxValue, IncludeTotalCount = true, RequirePagingBoundaries = false), UseProjection, UseFiltering, UseSorting]
    public IQueryable<InventoryTransaction> InventoryTransactions([Service] IEntityQueryService source) => source.Query<InventoryTransaction>(access);
    [UsePaging(typeof(DomainEntityObjectType<ExpirySweepRun>), ConnectionName = "EntityExpirySweepRuns", DefaultPageSize = 50, MaxPageSize = int.MaxValue, IncludeTotalCount = true, RequirePagingBoundaries = false), UseProjection, UseFiltering, UseSorting]
    public IQueryable<ExpirySweepRun> ExpirySweepRuns([Service] IEntityQueryService source) => source.Query<ExpirySweepRun>(access);

    [UsePaging(typeof(DomainEntityObjectType<Promotion>), ConnectionName = "EntityPromotions", DefaultPageSize = 50, MaxPageSize = int.MaxValue, IncludeTotalCount = true, RequirePagingBoundaries = false), UseProjection, UseFiltering, UseSorting]
    public IQueryable<Promotion> Promotions([Service] IEntityQueryService source, IResolverContext context, string? search = null)
    {
        var order = context.ArgumentLiteral<IValueNode>("order");
        var useDefaultOrder = order is NullValueNode or ListValueNode { Items.Count: 0 };
        return source.SearchPromotions(access, search, orderByPrimaryKey: useDefaultOrder);
    }
    [UsePaging(typeof(DomainEntityObjectType<PromotionProduct>), ConnectionName = "EntityPromotionProducts", DefaultPageSize = 50, MaxPageSize = int.MaxValue, IncludeTotalCount = true, RequirePagingBoundaries = false), UseProjection, UseFiltering, UseSorting]
    public IQueryable<PromotionProduct> PromotionProducts([Service] IEntityQueryService source) => source.Query<PromotionProduct>(access);
    [UsePaging(typeof(DomainEntityObjectType<PromotionCategory>), ConnectionName = "EntityPromotionCategories", DefaultPageSize = 50, MaxPageSize = int.MaxValue, IncludeTotalCount = true, RequirePagingBoundaries = false), UseProjection, UseFiltering, UseSorting]
    public IQueryable<PromotionCategory> PromotionCategories([Service] IEntityQueryService source) => source.Query<PromotionCategory>(access);
    [UsePaging(typeof(DomainEntityObjectType<PromotionRetailer>), ConnectionName = "EntityPromotionRetailers", DefaultPageSize = 50, MaxPageSize = int.MaxValue, IncludeTotalCount = true, RequirePagingBoundaries = false), UseProjection, UseFiltering, UseSorting]
    public IQueryable<PromotionRetailer> PromotionRetailers([Service] IEntityQueryService source) => source.Query<PromotionRetailer>(access);
    [UsePaging(typeof(DomainEntityObjectType<SalesOrder>), ConnectionName = "EntitySalesOrders", DefaultPageSize = 50, MaxPageSize = int.MaxValue, IncludeTotalCount = true, RequirePagingBoundaries = false), UseProjection, UseFiltering, UseSorting]
    public IQueryable<SalesOrder> SalesOrders([Service] IEntityQueryService source, IResolverContext context,
        string? search = null, string? fulfillmentStatus = null) =>
        source.SearchOrders(access, search, fulfillmentStatus, orderByPrimaryKey: !HasExplicitOrder(context));

    // An existing primary-key ordering would take precedence over the requested sort.
    private static bool HasExplicitOrder(IResolverContext context) =>
        context.ArgumentLiteral<IValueNode>("order") is not (NullValueNode or ListValueNode { Items.Count: 0 });
    [UsePaging(typeof(DomainEntityObjectType<SalesOrderLine>), ConnectionName = "EntitySalesOrderLines", DefaultPageSize = 50, MaxPageSize = int.MaxValue, IncludeTotalCount = true, RequirePagingBoundaries = false), UseProjection, UseFiltering, UseSorting]
    public IQueryable<SalesOrderLine> SalesOrderLines([Service] IEntityQueryService source) => source.Query<SalesOrderLine>(access);
    [UsePaging(typeof(DomainEntityObjectType<OrderPromotion>), ConnectionName = "EntityOrderPromotions", DefaultPageSize = 50, MaxPageSize = int.MaxValue, IncludeTotalCount = true, RequirePagingBoundaries = false), UseProjection, UseFiltering, UseSorting]
    public IQueryable<OrderPromotion> OrderPromotions([Service] IEntityQueryService source) => source.Query<OrderPromotion>(access);
    [UsePaging(typeof(DomainEntityObjectType<OrderStatusHistory>), ConnectionName = "EntityOrderStatusHistories", DefaultPageSize = 50, MaxPageSize = int.MaxValue, IncludeTotalCount = true, RequirePagingBoundaries = false), UseProjection, UseFiltering, UseSorting]
    public IQueryable<OrderStatusHistory> OrderStatusHistories([Service] IEntityQueryService source) => source.Query<OrderStatusHistory>(access);
    [UsePaging(typeof(DomainEntityObjectType<SalesOrderAttachment>), ConnectionName = "EntitySalesOrderAttachments", DefaultPageSize = 50, MaxPageSize = int.MaxValue, IncludeTotalCount = true, RequirePagingBoundaries = false), UseProjection, UseFiltering, UseSorting]
    public IQueryable<SalesOrderAttachment> SalesOrderAttachments([Service] IEntityQueryService source) => source.Query<SalesOrderAttachment>(access);

    [UsePaging(typeof(DomainEntityObjectType<Allocation>), ConnectionName = "EntityAllocations", DefaultPageSize = 50, MaxPageSize = int.MaxValue, IncludeTotalCount = true, RequirePagingBoundaries = false), UseProjection, UseFiltering, UseSorting]
    public IQueryable<Allocation> Allocations([Service] IEntityQueryService source) => source.Query<Allocation>(access);
    [UsePaging(typeof(DomainEntityObjectType<Reservation>), ConnectionName = "EntityReservations", DefaultPageSize = 50, MaxPageSize = int.MaxValue, IncludeTotalCount = true, RequirePagingBoundaries = false), UseProjection, UseFiltering, UseSorting]
    public IQueryable<Reservation> Reservations([Service] IEntityQueryService source) => source.Query<Reservation>(access);
    [UsePaging(typeof(DomainEntityObjectType<PickingList>), ConnectionName = "EntityPickingLists", DefaultPageSize = 50, MaxPageSize = int.MaxValue, IncludeTotalCount = true, RequirePagingBoundaries = false), UseProjection, UseFiltering, UseSorting]
    public IQueryable<PickingList> PickingLists([Service] IEntityQueryService source) => source.Query<PickingList>(access);
    [UsePaging(typeof(DomainEntityObjectType<PickingItem>), ConnectionName = "EntityPickingItems", DefaultPageSize = 50, MaxPageSize = int.MaxValue, IncludeTotalCount = true, RequirePagingBoundaries = false), UseProjection, UseFiltering, UseSorting]
    public IQueryable<PickingItem> PickingItems([Service] IEntityQueryService source) => source.Query<PickingItem>(access);
    [UsePaging(typeof(DomainEntityObjectType<ReceiptConfirmation>), ConnectionName = "EntityReceiptConfirmations", DefaultPageSize = 50, MaxPageSize = int.MaxValue, IncludeTotalCount = true, RequirePagingBoundaries = false), UseProjection, UseFiltering, UseSorting]
    public IQueryable<ReceiptConfirmation> ReceiptConfirmations([Service] IEntityQueryService source) => source.Query<ReceiptConfirmation>(access);
    [UsePaging(typeof(DomainEntityObjectType<ReceiptConfirmationItem>), ConnectionName = "EntityReceiptConfirmationItems", DefaultPageSize = 50, MaxPageSize = int.MaxValue, IncludeTotalCount = true, RequirePagingBoundaries = false), UseProjection, UseFiltering, UseSorting]
    public IQueryable<ReceiptConfirmationItem> ReceiptConfirmationItems([Service] IEntityQueryService source) => source.Query<ReceiptConfirmationItem>(access);
    [UsePaging(typeof(DomainEntityObjectType<ReceiptConfirmationQrLabel>), ConnectionName = "EntityReceiptConfirmationQrLabels", DefaultPageSize = 50, MaxPageSize = int.MaxValue, IncludeTotalCount = true, RequirePagingBoundaries = false), UseProjection, UseFiltering, UseSorting]
    public IQueryable<ReceiptConfirmationQrLabel> ReceiptConfirmationQrLabels([Service] IEntityQueryService source) => source.Query<ReceiptConfirmationQrLabel>(access);
    [UsePaging(typeof(DomainEntityObjectType<ReceiptDiscrepancy>), ConnectionName = "EntityReceiptDiscrepancies", DefaultPageSize = 50, MaxPageSize = int.MaxValue, IncludeTotalCount = true, RequirePagingBoundaries = false), UseProjection, UseFiltering, UseSorting]
    public IQueryable<ReceiptDiscrepancy> ReceiptDiscrepancies([Service] IEntityQueryService source) => source.Query<ReceiptDiscrepancy>(access);
    [UsePaging(typeof(DomainEntityObjectType<ReceiptDiscrepancyItem>), ConnectionName = "EntityReceiptDiscrepancyItems", DefaultPageSize = 50, MaxPageSize = int.MaxValue, IncludeTotalCount = true, RequirePagingBoundaries = false), UseProjection, UseFiltering, UseSorting]
    public IQueryable<ReceiptDiscrepancyItem> ReceiptDiscrepancyItems([Service] IEntityQueryService source) => source.Query<ReceiptDiscrepancyItem>(access);

    [UsePaging(typeof(DomainEntityObjectType<Payment>), ConnectionName = "EntityPayments", DefaultPageSize = 50, MaxPageSize = int.MaxValue, IncludeTotalCount = true, RequirePagingBoundaries = false), UseProjection, UseFiltering, UseSorting]
    public IQueryable<Payment> Payments([Service] IEntityQueryService source) => source.Query<Payment>(access);
    [UsePaging(typeof(DomainEntityObjectType<PaymentReceipt>), ConnectionName = "EntityPaymentReceipts", DefaultPageSize = 50, MaxPageSize = int.MaxValue, IncludeTotalCount = true, RequirePagingBoundaries = false), UseProjection, UseFiltering, UseSorting]
    public IQueryable<PaymentReceipt> PaymentReceipts([Service] IEntityQueryService source) => source.Query<PaymentReceipt>(access);
    [UsePaging(typeof(DomainEntityObjectType<PaymentReceiptAllocation>), ConnectionName = "EntityPaymentReceiptAllocations", DefaultPageSize = 50, MaxPageSize = int.MaxValue, IncludeTotalCount = true, RequirePagingBoundaries = false), UseProjection, UseFiltering, UseSorting]
    public IQueryable<PaymentReceiptAllocation> PaymentReceiptAllocations([Service] IEntityQueryService source) => source.Query<PaymentReceiptAllocation>(access);
    [UsePaging(typeof(DomainEntityObjectType<ReplacementCase>), ConnectionName = "EntityReplacementCases", DefaultPageSize = 50, MaxPageSize = int.MaxValue, IncludeTotalCount = true, RequirePagingBoundaries = false), UseProjection, UseFiltering, UseSorting]
    public IQueryable<ReplacementCase> ReplacementCases([Service] IEntityQueryService source) => source.Query<ReplacementCase>(access);
    [UsePaging(typeof(DomainEntityObjectType<ManualRefund>), ConnectionName = "EntityManualRefunds", DefaultPageSize = 50, MaxPageSize = int.MaxValue, IncludeTotalCount = true, RequirePagingBoundaries = false), UseProjection, UseFiltering, UseSorting]
    public IQueryable<ManualRefund> ManualRefunds([Service] IEntityQueryService source) => source.Query<ManualRefund>(access);
    [UsePaging(typeof(DomainEntityObjectType<Delivery>), ConnectionName = "EntityDeliveries", DefaultPageSize = 50, MaxPageSize = int.MaxValue, IncludeTotalCount = true, RequirePagingBoundaries = false), UseProjection, UseFiltering, UseSorting]
    public IQueryable<Delivery> Deliveries([Service] IEntityQueryService source) => source.Query<Delivery>(access);
    [UsePaging(typeof(DomainEntityObjectType<Shipment>), ConnectionName = "EntityShipments", DefaultPageSize = 50, MaxPageSize = int.MaxValue, IncludeTotalCount = true, RequirePagingBoundaries = false), UseProjection, UseFiltering, UseSorting]
    public IQueryable<Shipment> Shipments([Service] IEntityQueryService source) => source.Query<Shipment>(access);
    [UsePaging(typeof(DomainEntityObjectType<Driver>), ConnectionName = "EntityDrivers", DefaultPageSize = 50, MaxPageSize = int.MaxValue, IncludeTotalCount = true, RequirePagingBoundaries = false), UseProjection, UseFiltering, UseSorting]
    public IQueryable<Driver> Drivers([Service] IEntityQueryService source) => source.Query<Driver>(access);
    [UsePaging(typeof(DomainEntityObjectType<Vehicle>), ConnectionName = "EntityVehicles", DefaultPageSize = 50, MaxPageSize = int.MaxValue, IncludeTotalCount = true, RequirePagingBoundaries = false), UseProjection, UseFiltering, UseSorting]
    public IQueryable<Vehicle> Vehicles([Service] IEntityQueryService source) => source.Query<Vehicle>(access);

    [UsePaging(typeof(DomainEntityObjectType<Notification>), ConnectionName = "EntityNotifications", DefaultPageSize = 50, MaxPageSize = int.MaxValue, IncludeTotalCount = true, RequirePagingBoundaries = false), UseProjection, UseFiltering, UseSorting]
    public IQueryable<Notification> Notifications([Service] IEntityQueryService source) => source.Query<Notification>(access);
    [UsePaging(typeof(DomainEntityObjectType<AuditLog>), ConnectionName = "EntityAuditLogs", DefaultPageSize = 50, MaxPageSize = int.MaxValue, IncludeTotalCount = true, RequirePagingBoundaries = false), UseProjection, UseFiltering, UseSorting]
    public IQueryable<AuditLog> AuditLogs([Service] IEntityQueryService source) =>
        source.Query<AuditLog>(access).Where(entry => entry.Action != Application.Features.DeliveryWaves.DeliveryPlanningTrace.Action);
    [UsePaging(typeof(DomainEntityObjectType<RetailerLoyalty>), ConnectionName = "EntityRetailerLoyalties", DefaultPageSize = 50, MaxPageSize = int.MaxValue, IncludeTotalCount = true, RequirePagingBoundaries = false), UseProjection, UseFiltering, UseSorting]
    public IQueryable<RetailerLoyalty> RetailerLoyalties([Service] IEntityQueryService source) => source.Query<RetailerLoyalty>(access);
    [UsePaging(typeof(DomainEntityObjectType<LoyaltyTransaction>), ConnectionName = "EntityLoyaltyTransactions", DefaultPageSize = 50, MaxPageSize = int.MaxValue, IncludeTotalCount = true, RequirePagingBoundaries = false), UseProjection, UseFiltering, UseSorting]
    public IQueryable<LoyaltyTransaction> LoyaltyTransactions([Service] IEntityQueryService source) => source.Query<LoyaltyTransaction>(access);
    [UsePaging(typeof(DomainEntityObjectType<LoyaltyProgram>), ConnectionName = "EntityLoyaltyPrograms", DefaultPageSize = 50, MaxPageSize = int.MaxValue, IncludeTotalCount = true, RequirePagingBoundaries = false), UseProjection, UseFiltering, UseSorting]
    public IQueryable<LoyaltyProgram> LoyaltyPrograms([Service] IEntityQueryService source) => source.Query<LoyaltyProgram>(access);
    [UsePaging(typeof(DomainEntityObjectType<LoyaltyReward>), ConnectionName = "EntityLoyaltyRewards", DefaultPageSize = 50, MaxPageSize = int.MaxValue, IncludeTotalCount = true, RequirePagingBoundaries = false), UseProjection, UseFiltering, UseSorting]
    public IQueryable<LoyaltyReward> LoyaltyRewards([Service] IEntityQueryService source, IResolverContext context, string? search = null)
    {
        var rewards = source.Query<LoyaltyReward>(access, orderByPrimaryKey: !HasExplicitOrder(context));
        var term = search?.Trim().ToLowerInvariant();
        return string.IsNullOrEmpty(term) ? rewards : rewards.Where(reward => reward.Code.ToLower().Contains(term)
            || reward.Name.ToLower().Contains(term));
    }
    [UsePaging(typeof(DomainEntityObjectType<RewardRedemption>), ConnectionName = "EntityRewardRedemptions", DefaultPageSize = 50, MaxPageSize = int.MaxValue, IncludeTotalCount = true, RequirePagingBoundaries = false), UseProjection, UseFiltering, UseSorting]
    public IQueryable<RewardRedemption> RewardRedemptions([Service] IEntityQueryService source) => source.Query<RewardRedemption>(access);

    [UsePaging(typeof(DomainEntityObjectType<MapLocation>), ConnectionName = "EntityMapLocations", DefaultPageSize = 50, MaxPageSize = int.MaxValue, IncludeTotalCount = true, RequirePagingBoundaries = false), UseProjection, UseFiltering, UseSorting]
    public IQueryable<MapLocation> MapLocations([Service] IEntityQueryService source) => source.Query<MapLocation>(access);
    [UsePaging(typeof(DomainEntityObjectType<MapDistanceCache>), ConnectionName = "EntityMapDistanceCaches", DefaultPageSize = 50, MaxPageSize = int.MaxValue, IncludeTotalCount = true, RequirePagingBoundaries = false), UseProjection, UseFiltering, UseSorting]
    public IQueryable<MapDistanceCache> MapDistanceCaches([Service] IEntityQueryService source) => source.Query<MapDistanceCache>(access);
    [UsePaging(typeof(DomainEntityObjectType<WriteOff>), ConnectionName = "EntityWriteOffs", DefaultPageSize = 50, MaxPageSize = int.MaxValue, IncludeTotalCount = true, RequirePagingBoundaries = false), UseProjection, UseFiltering, UseSorting]
    public IQueryable<WriteOff> WriteOffs([Service] IEntityQueryService source, IResolverContext context,
        string? search = null, Guid[]? searchWarehouseIds = null)
    {
        var writeOffs = source.Query<WriteOff>(access, orderByPrimaryKey: !HasExplicitOrder(context));
        var term = search?.Trim().ToLowerInvariant();
        var warehouses = searchWarehouseIds ?? [];
        return string.IsNullOrEmpty(term) ? writeOffs : writeOffs.Where(writeOff => writeOff.WriteOffCode.ToLower().Contains(term)
            || warehouses.Contains(writeOff.WarehouseId));
    }
    [UsePaging(typeof(DomainEntityObjectType<WriteOffItem>), ConnectionName = "EntityWriteOffItems", DefaultPageSize = 50, MaxPageSize = int.MaxValue, IncludeTotalCount = true, RequirePagingBoundaries = false), UseProjection, UseFiltering, UseSorting]
    public IQueryable<WriteOffItem> WriteOffItems([Service] IEntityQueryService source) => source.Query<WriteOffItem>(access);
    [UsePaging(typeof(DomainEntityObjectType<WriteOffAttachment>), ConnectionName = "EntityWriteOffAttachments", DefaultPageSize = 50, MaxPageSize = int.MaxValue, IncludeTotalCount = true, RequirePagingBoundaries = false), UseProjection, UseFiltering, UseSorting]
    public IQueryable<WriteOffAttachment> WriteOffAttachments([Service] IEntityQueryService source) => source.Query<WriteOffAttachment>(access);
    [UsePaging(typeof(DomainEntityObjectType<SystemConfiguration>), ConnectionName = "EntitySystemConfigurations", DefaultPageSize = 50, MaxPageSize = int.MaxValue, IncludeTotalCount = true, RequirePagingBoundaries = false), UseProjection, UseFiltering, UseSorting]
    public IQueryable<SystemConfiguration> SystemConfigurations([Service] IEntityQueryService source) => source.Query<SystemConfiguration>(access);

    [UsePaging(typeof(DomainEntityObjectType<WarehouseDocument>), ConnectionName = "EntityWarehouseDocuments", DefaultPageSize = 50, MaxPageSize = int.MaxValue, IncludeTotalCount = true, RequirePagingBoundaries = false), UseProjection, UseFiltering, UseSorting]
    public IQueryable<WarehouseDocument> WarehouseDocuments([Service] IEntityQueryService source) => source.Query<WarehouseDocument>(access);
    [UsePaging(typeof(DomainEntityObjectType<WarehouseDocumentLine>), ConnectionName = "EntityWarehouseDocumentLines", DefaultPageSize = 50, MaxPageSize = int.MaxValue, IncludeTotalCount = true, RequirePagingBoundaries = false), UseProjection, UseFiltering, UseSorting]
    public IQueryable<WarehouseDocumentLine> WarehouseDocumentLines([Service] IEntityQueryService source) => source.Query<WarehouseDocumentLine>(access);
    [UsePaging(typeof(DomainEntityObjectType<WarehouseDocumentCarton>), ConnectionName = "EntityWarehouseDocumentCartons", DefaultPageSize = 50, MaxPageSize = int.MaxValue, IncludeTotalCount = true, RequirePagingBoundaries = false), UseProjection, UseFiltering, UseSorting]
    public IQueryable<WarehouseDocumentCarton> WarehouseDocumentCartons([Service] IEntityQueryService source) => source.Query<WarehouseDocumentCarton>(access);
    [UsePaging(typeof(DomainEntityObjectType<RoleDefinition>), ConnectionName = "EntityRoleDefinitions", DefaultPageSize = 50, MaxPageSize = int.MaxValue, IncludeTotalCount = true, RequirePagingBoundaries = false), UseProjection, UseFiltering, UseSorting]
    public IQueryable<RoleDefinition> RoleDefinitions([Service] IEntityQueryService source) => source.Query<RoleDefinition>(access);
    [UsePaging(typeof(DomainEntityObjectType<RolePermission>), ConnectionName = "EntityRolePermissions", DefaultPageSize = 50, MaxPageSize = int.MaxValue, IncludeTotalCount = true, RequirePagingBoundaries = false), UseProjection, UseFiltering, UseSorting]
    public IQueryable<RolePermission> RolePermissions([Service] IEntityQueryService source) => source.Query<RolePermission>(access);
    [UsePaging(typeof(DomainEntityObjectType<RetailerDeclarationContact>), ConnectionName = "EntityRetailerDeclarationContacts", DefaultPageSize = 50, MaxPageSize = int.MaxValue, IncludeTotalCount = true, RequirePagingBoundaries = false), UseProjection, UseFiltering, UseSorting]
    public IQueryable<RetailerDeclarationContact> RetailerDeclarationContacts([Service] IEntityQueryService source) => source.Query<RetailerDeclarationContact>(access);
    [UsePaging(typeof(DomainEntityObjectType<TransitTimeRule>), ConnectionName = "EntityTransitTimeRules", DefaultPageSize = 50, MaxPageSize = int.MaxValue, IncludeTotalCount = true, RequirePagingBoundaries = false), UseProjection, UseFiltering, UseSorting]
    public IQueryable<TransitTimeRule> TransitTimeRules([Service] IEntityQueryService source) => source.Query<TransitTimeRule>(access);
    [UsePaging(typeof(DomainEntityObjectType<AllocationPlanVersion>), ConnectionName = "EntityAllocationPlanVersions", DefaultPageSize = 50, MaxPageSize = int.MaxValue, IncludeTotalCount = true, RequirePagingBoundaries = false), UseProjection, UseFiltering, UseSorting]
    public IQueryable<AllocationPlanVersion> AllocationPlanVersions([Service] IEntityQueryService source) => source.Query<AllocationPlanVersion>(access);
    [UsePaging(typeof(DomainEntityObjectType<SalesOrderQuote>), ConnectionName = "EntitySalesOrderQuotes", DefaultPageSize = 50, MaxPageSize = int.MaxValue, IncludeTotalCount = true, RequirePagingBoundaries = false), UseProjection, UseFiltering, UseSorting]
    public IQueryable<SalesOrderQuote> SalesOrderQuotes([Service] IEntityQueryService source) => source.Query<SalesOrderQuote>(access);
    [UsePaging(typeof(DomainEntityObjectType<PurchaseOrder>), ConnectionName = "EntityPurchaseOrders", DefaultPageSize = 50, MaxPageSize = int.MaxValue, IncludeTotalCount = true, RequirePagingBoundaries = false), UseProjection, UseFiltering, UseSorting]
    public IQueryable<PurchaseOrder> PurchaseOrders([Service] IEntityQueryService source) => source.Query<PurchaseOrder>(access);
    [UsePaging(typeof(DomainEntityObjectType<AllocationLineTrace>), ConnectionName = "EntityAllocationLineTraces", DefaultPageSize = 50, MaxPageSize = int.MaxValue, IncludeTotalCount = true, RequirePagingBoundaries = false), UseProjection, UseFiltering, UseSorting]
    public IQueryable<AllocationLineTrace> AllocationLineTraces([Service] IEntityQueryService source) => source.Query<AllocationLineTrace>(access);
    [UsePaging(typeof(DomainEntityObjectType<AllocationTraceCandidate>), ConnectionName = "EntityAllocationTraceCandidates", DefaultPageSize = 50, MaxPageSize = int.MaxValue, IncludeTotalCount = true, RequirePagingBoundaries = false), UseProjection, UseFiltering, UseSorting]
    public IQueryable<AllocationTraceCandidate> AllocationTraceCandidates([Service] IEntityQueryService source) => source.Query<AllocationTraceCandidate>(access);
    [UsePaging(typeof(DomainEntityObjectType<AllocationTraceScore>), ConnectionName = "EntityAllocationTraceScores", DefaultPageSize = 50, MaxPageSize = int.MaxValue, IncludeTotalCount = true, RequirePagingBoundaries = false), UseProjection, UseFiltering, UseSorting]
    public IQueryable<AllocationTraceScore> AllocationTraceScores([Service] IEntityQueryService source) => source.Query<AllocationTraceScore>(access);
    [UsePaging(typeof(DomainEntityObjectType<RunPickingList>), ConnectionName = "EntityRunPickingLists", DefaultPageSize = 50, MaxPageSize = int.MaxValue, IncludeTotalCount = true, RequirePagingBoundaries = false), UseProjection, UseFiltering, UseSorting]
    public IQueryable<RunPickingList> RunPickingLists([Service] IEntityQueryService source) => source.Query<RunPickingList>(access);
    [UsePaging(typeof(DomainEntityObjectType<RunPickingGather>), ConnectionName = "EntityRunPickingGathers", DefaultPageSize = 50, MaxPageSize = int.MaxValue, IncludeTotalCount = true, RequirePagingBoundaries = false), UseProjection, UseFiltering, UseSorting]
    public IQueryable<RunPickingGather> RunPickingGathers([Service] IEntityQueryService source) => source.Query<RunPickingGather>(access);
    [UsePaging(typeof(DomainEntityObjectType<RunPickingSplit>), ConnectionName = "EntityRunPickingSplits", DefaultPageSize = 50, MaxPageSize = int.MaxValue, IncludeTotalCount = true, RequirePagingBoundaries = false), UseProjection, UseFiltering, UseSorting]
    public IQueryable<RunPickingSplit> RunPickingSplits([Service] IEntityQueryService source) => source.Query<RunPickingSplit>(access);
    [UsePaging(typeof(DomainEntityObjectType<StockHold>), ConnectionName = "EntityStockHolds", DefaultPageSize = 50, MaxPageSize = int.MaxValue, IncludeTotalCount = true, RequirePagingBoundaries = false), UseProjection, UseFiltering, UseSorting]
    public IQueryable<StockHold> StockHolds([Service] IEntityQueryService source) => source.Query<StockHold>(access);
    [UsePaging(typeof(DomainEntityObjectType<ReturnHandlingDocument>), ConnectionName = "EntityReturnHandlingDocuments", DefaultPageSize = 50, MaxPageSize = int.MaxValue, IncludeTotalCount = true, RequirePagingBoundaries = false), UseProjection, UseFiltering, UseSorting]
    public IQueryable<ReturnHandlingDocument> ReturnHandlingDocuments([Service] IEntityQueryService source) => source.Query<ReturnHandlingDocument>(access);
    [UsePaging(typeof(DomainEntityObjectType<ComplaintEvidence>), ConnectionName = "EntityComplaintEvidences", DefaultPageSize = 50, MaxPageSize = int.MaxValue, IncludeTotalCount = true, RequirePagingBoundaries = false), UseProjection, UseFiltering, UseSorting]
    public IQueryable<ComplaintEvidence> ComplaintEvidences([Service] IEntityQueryService source) => source.Query<ComplaintEvidence>(access);
    [UsePaging(typeof(DomainEntityObjectType<RetailerDebtPayOsCheckout>), ConnectionName = "EntityRetailerDebtPayOsCheckouts", DefaultPageSize = 50, MaxPageSize = int.MaxValue, IncludeTotalCount = true, RequirePagingBoundaries = false), UseProjection, UseFiltering, UseSorting]
    public IQueryable<RetailerDebtPayOsCheckout> RetailerDebtPayOsCheckouts([Service] IEntityQueryService source) => source.Query<RetailerDebtPayOsCheckout>(access);
    [UsePaging(typeof(DomainEntityObjectType<RetailerDebtPayOsAllocation>), ConnectionName = "EntityRetailerDebtPayOsAllocations", DefaultPageSize = 50, MaxPageSize = int.MaxValue, IncludeTotalCount = true, RequirePagingBoundaries = false), UseProjection, UseFiltering, UseSorting]
    public IQueryable<RetailerDebtPayOsAllocation> RetailerDebtPayOsAllocations([Service] IEntityQueryService source) => source.Query<RetailerDebtPayOsAllocation>(access);
    [UsePaging(typeof(DomainEntityObjectType<BatchPromotion>), ConnectionName = "EntityBatchPromotions", DefaultPageSize = 50, MaxPageSize = int.MaxValue, IncludeTotalCount = true, RequirePagingBoundaries = false), UseProjection, UseFiltering, UseSorting]
    public IQueryable<BatchPromotion> BatchPromotions([Service] IEntityQueryService source) => source.Query<BatchPromotion>(access);
    [UsePaging(typeof(DomainEntityObjectType<WarehouseTransferItem>), ConnectionName = "EntityWarehouseTransferItems", DefaultPageSize = 50, MaxPageSize = int.MaxValue, IncludeTotalCount = true, RequirePagingBoundaries = false), UseProjection, UseFiltering, UseSorting]
    public IQueryable<WarehouseTransferItem> WarehouseTransferItems([Service] IEntityQueryService source) => source.Query<WarehouseTransferItem>(access);
    [UsePaging(typeof(DomainEntityObjectType<WarehouseTransferEvent>), ConnectionName = "EntityWarehouseTransferEvents", DefaultPageSize = 50, MaxPageSize = int.MaxValue, IncludeTotalCount = true, RequirePagingBoundaries = false), UseProjection, UseFiltering, UseSorting]
    public IQueryable<WarehouseTransferEvent> WarehouseTransferEvents([Service] IEntityQueryService source) => source.Query<WarehouseTransferEvent>(access);
    [UsePaging(typeof(DomainEntityObjectType<WarehouseTransferLabel>), ConnectionName = "EntityWarehouseTransferLabels", DefaultPageSize = 50, MaxPageSize = int.MaxValue, IncludeTotalCount = true, RequirePagingBoundaries = false), UseProjection, UseFiltering, UseSorting]
    public IQueryable<WarehouseTransferLabel> WarehouseTransferLabels([Service] IEntityQueryService source) => source.Query<WarehouseTransferLabel>(access);
    [UsePaging(typeof(DomainEntityObjectType<LoyaltyProgramRetailer>), ConnectionName = "EntityLoyaltyProgramRetailers", DefaultPageSize = 50, MaxPageSize = int.MaxValue, IncludeTotalCount = true, RequirePagingBoundaries = false), UseProjection, UseFiltering, UseSorting]
    public IQueryable<LoyaltyProgramRetailer> LoyaltyProgramRetailers([Service] IEntityQueryService source) => source.Query<LoyaltyProgramRetailer>(access);
}
