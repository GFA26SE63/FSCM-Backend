using System.Security.Claims;
using FSCM.Application.Features.WarehouseConfiguration;
using FSCM.Application.Features.TransitTables;
using FSCM.Application.Features.DeliveryEta;
using FSCM.Application.Features.EntityQueries;
using FSCM.Application.Features.Identity;
using FSCM.Application.Features.Notifications;
using FSCM.Application.Features.Loyalty;
using FSCM.Application.Features.Payments;
using FSCM.Application.Features.Reports;
using FSCM.Application.Features.QrLabels;
using FSCM.Application.Features.Stocktakes;
using FSCM.Persistence.Stocktakes;
using FSCM.Application.Features.Dashboard;
using FSCM.Application.Features.Territory;
using FSCM.Application.Features.ShelfLifeDiscounts;
using FSCM.API.Security;
using FSCM.Domain.Entities;
using FSCM.Persistence.DbContexts;
using Microsoft.EntityFrameworkCore;
using FSCM.Persistence.WarehouseWork;
using FSCM.Domain.Authorization;
using HotChocolate.Authorization;

namespace FSCM.API.GraphQL;

public sealed partial class SystemQuery
{
    [Authorize(Policy = "operation:DeliveryPlans.BillingStatuses")]
    public Task<FSCM.Application.Features.DeliveryWaves.BillingSummary[]> OrderBillingStatuses(
        Guid[] ids, [Service] FSCM.Persistence.DeliveryWaves.DeliveryPlanningStore plans,
        [Service] IHttpContextAccessor accessor, CancellationToken ct) =>
        plans.BillingStatusesAsync(ids, CurrentUser.Id(accessor), CurrentUser.Role(accessor), ct);

    [Authorize]
    public Task<IReadOnlyList<FSCM.Application.Features.Retailers.RetailerModelOption>> RetailerModelTypes(
        [Service] FSCM.Application.Features.Retailers.RetailerService service, CancellationToken ct) =>
        service.ModelTypesAsync(ct);

    [Authorize]
    public Task<int[]> RetailerCreditTermDays(
        [Service] FSCM.Application.Features.Retailers.RetailerService service, CancellationToken ct) =>
        service.CreditTermDaysAsync(ct);

    [Authorize(Policy = "operation:Payments.List")]
    public async Task<ReceivablesPortalPage> ReceivablesPage(
        int page, int pageSize, string? status, string? search, bool oldestFirst, string? sortField,
        [Service] PaymentService service, [Service] AppDbContext db, [Service] OperationAccess operations,
        [Service] IHttpContextAccessor accessor, CancellationToken ct)
    {
        if (page is < 1 or > 1_000_000 || pageSize is < 1 or > 100)
            throw new GraphQLException("Invalid receivables pagination.");

        var actorId = CurrentUser.Id(accessor);
        var rows = await service.ListAsync(actorId, CurrentUser.Role(accessor), null, ct);
        var totals = new ReceivablesPortalTotals(
            rows.Where(r => r.Status is PaymentStatuses.Unpaid or PaymentStatuses.PartiallyPaid).Sum(r => r.OutstandingAmount),
            rows.Where(r => r.Status == PaymentStatuses.Overdue).Sum(r => r.OutstandingAmount),
            rows.Count(r => r.Status == PaymentStatuses.Overdue),
            rows.Count(r => r.Status == PaymentStatuses.Paid));

        IEnumerable<PaymentResult> matches = rows;
        if (!string.IsNullOrWhiteSpace(status))
            matches = matches.Where(r => r.Status == status);

        var term = search?.Trim();
        if (!string.IsNullOrEmpty(term))
        {
            var canReadUsers = await operations.AllowsAsync(accessor.HttpContext!.User, "Users", "Get", ct);
            var salesIds = rows.Select(r => r.SalesUserId).Distinct().ToArray();
            var names = await db.UserAccountRecords.AsNoTracking()
                .Where(u => salesIds.Contains(u.Id) && (canReadUsers || u.Id == actorId))
                .Select(u => new { u.Id, u.FullName, u.Email }).ToArrayAsync(ct);
            var matchingSalesIds = names.Where(u => u.FullName.Contains(term, StringComparison.OrdinalIgnoreCase) ||
                    u.Email.Contains(term, StringComparison.OrdinalIgnoreCase))
                .Select(u => u.Id).ToHashSet();
            matches = matches.Where(r => r.OrderCode.Contains(term, StringComparison.OrdinalIgnoreCase) ||
                r.InvoiceCode?.Contains(term, StringComparison.OrdinalIgnoreCase) == true ||
                r.RetailerCode.Contains(term, StringComparison.OrdinalIgnoreCase) ||
                r.RetailerName.Contains(term, StringComparison.OrdinalIgnoreCase) || matchingSalesIds.Contains(r.SalesUserId));
        }

        Func<PaymentResult, DateOnly?> date = sortField switch
        {
            "delivered" => row => row.DeliveredDate,
            "due" => row => row.DueDate,
            _ => row => row.DueDate ?? row.DeliveredDate
        };
        var datedFirst = matches.OrderBy(row => date(row) is null);
        var ordered = oldestFirst ? datedFirst.ThenBy(date) : datedFirst.ThenByDescending(date);
        var filtered = ordered.ThenBy(r => r.OrderCode, StringComparer.Ordinal).ToArray();
        var currentPage = Math.Min(page, Math.Max(1, (int)Math.Ceiling(filtered.Length / (double)pageSize)));
        return new(filtered.Skip((currentPage - 1) * pageSize).Take(pageSize).ToArray(),
            currentPage, pageSize, filtered.Length, totals);
    }

    [Authorize(Policy = "operation:Dashboard.Get")]
    public Task<DashboardResult> Dashboard(
        DashboardQuery query, [Service] DashboardService service, [Service] IHttpContextAccessor accessor, CancellationToken ct) =>
        service.GetAsync(CurrentUser.Id(accessor), CurrentUser.Role(accessor), query, ct);

    [Authorize(Policy = "operation:Reports.SalesRanking")]
    public Task<SalesRankingResult> SalesRanking(
        SalesRankingQuery query, [Service] ReportService service, [Service] IHttpContextAccessor accessor, CancellationToken ct) =>
        service.GetSalesRankingAsync(query, CurrentUser.Id(accessor), CurrentUser.Role(accessor), ct);

    [Authorize(Policy = "operation:WarehouseLogisticsReports.Read")]
    public Task<WarehouseLogisticsReport> WarehouseLogistics(
        WarehouseLogisticsReportQuery query, [Service] IWarehouseLogisticsReportStore store,
        [Service] TimeProvider clock, [Service] IHttpContextAccessor accessor, CancellationToken ct)
    {
        WarehouseLogisticsReportBuilder.Validate(query);
        var today = DateOnly.FromDateTime(clock.GetUtcNow().ToOffset(TimeSpan.FromHours(7)).DateTime);
        return store.ReadAsync(query, today, CurrentUser.Id(accessor), CurrentUser.Role(accessor), ct);
    }

    [Authorize(Policy = "operation:Stocktakes.List")]
    public Task<StocktakePage> Stocktakes(Guid? warehouseId, string? status, int page, int pageSize, Guid? regionId, string? search,
        [Service] AppDbContext db, [Service] TimeProvider clock, [Service] IHttpContextAccessor accessor, CancellationToken ct) =>
        new StocktakeService(db, clock).ListAsync(CurrentUser.Id(accessor), CurrentUser.Role(accessor),
            warehouseId, status, page, pageSize, ct, regionId, search);

    [Authorize(Policy = "operation:Stocktakes.Warehouses")]
    public Task<StocktakeWarehouse[]> StocktakeWarehouses(
        [Service] AppDbContext db, [Service] TimeProvider clock, [Service] IHttpContextAccessor accessor, CancellationToken ct) =>
        new StocktakeService(db, clock).WarehousesAsync(CurrentUser.Id(accessor), CurrentUser.Role(accessor), ct);

    [Authorize(Policy = "operation:Stocktakes.Candidates")]
    public Task<StocktakeCandidate[]> StocktakeCandidates(Guid warehouseId,
        [Service] AppDbContext db, [Service] TimeProvider clock, [Service] IHttpContextAccessor accessor, CancellationToken ct) =>
        new StocktakeService(db, clock).CandidatesAsync(warehouseId, CurrentUser.Id(accessor), CurrentUser.Role(accessor), ct);

    [Authorize(Policy = "operation:Stocktakes.Get")]
    public Task<StocktakeResult> Stocktake(Guid id,
        [Service] AppDbContext db, [Service] TimeProvider clock, [Service] IHttpContextAccessor accessor, CancellationToken ct) =>
        new StocktakeService(db, clock).GetAsync(id, CurrentUser.Id(accessor), CurrentUser.Role(accessor), ct);

    [Authorize(Policy = "operation:QrLabels.List")]
    public Task<IReadOnlyCollection<QrLabelResult>> QrLabelReads(
        Guid? warehouseId, Guid? batchId, [Service] QrLabelService service,
        [Service] IHttpContextAccessor accessor, CancellationToken ct) =>
        service.ListAsync(CurrentUser.Id(accessor), CurrentUser.Role(accessor), warehouseId, batchId, ct);

    [Authorize(Policy = "operation:QrLabels.Get")]
    public Task<QrLabelDetailResult> QrLabelRead(
        string qrCode, [Service] QrLabelService service, [Service] IHttpContextAccessor accessor, CancellationToken ct) =>
        service.GetAsync(qrCode, CurrentUser.Id(accessor), CurrentUser.Role(accessor), ct);

    [Authorize(Policy = "operation:QrLabels.GenerationCapacity")]
    public Task<QrGenerationCapacityResult> QrGenerationCapacity(
        Guid batchId, [Service] QrLabelService service, [Service] IHttpContextAccessor accessor, CancellationToken ct) =>
        service.GetGenerationCapacityAsync(batchId, CurrentUser.Id(accessor), CurrentUser.Role(accessor), ct);

    [Authorize(Policy = "operation:Inventory.QrCodes")]
    public Task<FactoryQrInventoryPage> FactoryQrInventory(
        Guid? warehouseId, string? search, string? status, string? syncStatus, int page, int pageSize, Guid? regionId,
        [Service] FactoryQrInventoryService service, [Service] IHttpContextAccessor accessor, CancellationToken ct) =>
        service.ListAsync(CurrentUser.Id(accessor), CurrentUser.Role(accessor), warehouseId, search, status,
            syncStatus, page, pageSize, ct, regionId);



    [Authorize(Policy = "operation:BusinessReports.Financial")]
    public Task<FinancialReportResult> FinancialReport(
        FinancialReportQuery query, [Service] BusinessReportService service, [Service] IHttpContextAccessor accessor, CancellationToken ct) =>
        service.Financial(query, CurrentUser.Id(accessor), CurrentUser.Role(accessor), ct);

    [Authorize(Policy = "operation:BusinessReports.Receivables")]
    public Task<ReceivablesReportResult> ReceivablesReport(
        ReceivablesReportQuery query, [Service] BusinessReportService service, [Service] IHttpContextAccessor accessor, CancellationToken ct) =>
        service.Receivables(query, CurrentUser.Id(accessor), CurrentUser.Role(accessor), ct);

    [Authorize(Policy = "operation:BusinessReports.Promotions")]
    public Task<PromotionsReportResult> PromotionsReport(
        PromotionsReportQuery query, [Service] BusinessReportService service, [Service] IHttpContextAccessor accessor, CancellationToken ct) =>
        service.Promotions(query, CurrentUser.Id(accessor), CurrentUser.Role(accessor), ct);

    [Authorize(Policy = "operation:BusinessReports.Loyalty")]
    public Task<LoyaltyReportResult> LoyaltyReport(
        LoyaltyReportQuery query, [Service] BusinessReportService service, [Service] IHttpContextAccessor accessor, CancellationToken ct) =>
        service.Loyalty(query, CurrentUser.Id(accessor), CurrentUser.Role(accessor), ct);

    [Authorize(Policy = "operation:BusinessReports.Claims")]
    public Task<ClaimsReportResult> ClaimsReport(
        ClaimsReportQuery query, [Service] BusinessReportService service, [Service] IHttpContextAccessor accessor, CancellationToken ct) =>
        service.Claims(query, CurrentUser.Id(accessor), CurrentUser.Role(accessor), ct);

    [Authorize(Policy = "operation:BusinessReports.Fulfillment")]
    public Task<FulfillmentReportResult> FulfillmentReport(
        FulfillmentReportQuery query, [Service] BusinessReportService service, [Service] IHttpContextAccessor accessor, CancellationToken ct) =>
        service.Fulfillment(query, CurrentUser.Id(accessor), CurrentUser.Role(accessor), ct);

    [Authorize(Policy = "operation:BusinessReports.InventoryRisk")]
    public Task<InventoryRiskReportResult> InventoryRiskReport(
        InventoryRiskReportQuery query, [Service] BusinessReportService service, [Service] IHttpContextAccessor accessor, CancellationToken ct) =>
        service.InventoryRisk(query, CurrentUser.Id(accessor), CurrentUser.Role(accessor), ct);

    [Authorize(Policy = "operation:Regions.List")]
    public Task<IReadOnlyCollection<RegionResult>> RegionReads(
        [Service] TerritoryService service, bool includeInactive, CancellationToken ct) =>
        service.ListRegionsAsync(includeInactive, ct);

    [Authorize(Policy = "operation:Regions.Get")]
    public Task<RegionResult> RegionRead(Guid id, [Service] TerritoryService service, CancellationToken ct) =>
        service.GetRegionAsync(id, ct);

    [Authorize(Policy = "operation:SalesGroups.List")]
    public Task<IReadOnlyCollection<SalesGroupResult>> SalesGroupReads(
        Guid? regionId, bool includeInactive, [Service] TerritoryService service, CancellationToken ct) =>
        service.ListSalesGroupsAsync(regionId, includeInactive, ct);

    [Authorize(Policy = "operation:SalesGroups.Get")]
    public Task<SalesGroupResult> SalesGroupRead(Guid id, [Service] TerritoryService service, CancellationToken ct) =>
        service.GetSalesGroupAsync(id, ct);

    [Authorize(Policy = "operation:TerritoryAssignments.ListSales")]
    public Task<IReadOnlyCollection<SalesGroupMembershipResult>> SalesMembershipReads(
        Guid? salesGroupId, Guid? userId, bool includeInactive, [Service] TerritoryService service,
        [Service] IHttpContextAccessor accessor, CancellationToken ct) =>
        service.ListMembershipsAsync(salesGroupId, userId, includeInactive, CurrentUser.Id(accessor),
            accessor.HttpContext!.User.HasClaim(PermissionAuthorizationHandler.GlobalScopeClaim, "true"), ct);

    [Authorize(Policy = "operation:TerritoryAssignments.ListRetailers")]
    public Task<IReadOnlyCollection<RetailerTerritoryAssignmentResult>> RetailerAssignmentReads(
        Guid? salesGroupId, Guid? retailerId, bool includeInactive, [Service] TerritoryService service,
        [Service] IHttpContextAccessor accessor, CancellationToken ct) =>
        service.ListRetailerAssignmentsAsync(retailerId, salesGroupId, includeInactive, CurrentUser.Id(accessor),
            accessor.HttpContext!.User.HasClaim(PermissionAuthorizationHandler.GlobalScopeClaim, "true"), ct);

    [Authorize(Policy = "operation:Loyalty.List")]
    public Task<IReadOnlyCollection<LoyaltyProgramResult>> LoyaltyProgramReads(
        bool includeInactive, [Service] LoyaltyService service, CancellationToken ct) =>
        service.ListAsync(includeInactive, ct);

    [Authorize(Policy = "operation:ShelfLifeDiscounts.Current")]
    public Task<ShelfLifeDiscountTableResult> CurrentShelfLifeDiscount(
        [Service] ShelfLifeDiscountService service, CancellationToken ct) => service.GetCurrentAsync(ct);

    [Authorize(Policy = "operation:ShelfLifeDiscounts.History")]
    public Task<IReadOnlyCollection<ShelfLifeDiscountTableResult>> ShelfLifeDiscountHistory(
        [Service] ShelfLifeDiscountService service, CancellationToken ct) => service.ListHistoryAsync(ct);

    [Authorize(Policy = "operation:BusinessConfigurations.List")]
    public async Task<IReadOnlyCollection<ConfigurationResult>> BusinessConfigurations(
        [Service] WarehouseConfigurationService service, [Service] IHttpContextAccessor accessor, CancellationToken ct)
    {
        var all = await service.ListCurrentConfigurationsAsync(ct);
        var user = accessor.HttpContext!.User;
        return user.IsInRole(SystemRoles.Admin) ||
            user.HasClaim(FSCM.API.Security.PermissionAuthorizationHandler.GrantClaim, SystemScreenKeys.Config)
            ? all : all.Where(item => item.Key is BusinessConfigurationKeys.OrderStepCartons
                or BusinessConfigurationKeys.DemoFastScanEnabled
                or BusinessConfigurationKeys.ComplaintMaxEvidenceImages).ToArray();
    }

    [Authorize(Policy = "operation:TransitTables.Current")]
    public Task<TransitTableResult> CurrentTransitTable(
        [Service] TransitTableService service, CancellationToken ct) => service.GetCurrentAsync(ct);

    [Authorize(Policy = "operation:TransitTables.History")]
    public Task<IReadOnlyCollection<TransitTableResult>> TransitTableHistory(
        [Service] TransitTableService service, CancellationToken ct) => service.ListHistoryAsync(ct);

    [Authorize(Policy = "operation:Eta.Schedule")]
    public Task<AllocationScheduleResult> DeliverySchedule(
        [Service] DeliveryEtaService service, CancellationToken ct) => service.GetScheduleAsync(null, ct);

    [Authorize]
    public async Task<EntityQuery> Entities(
        [Service] IdentityService identityService,
        [Service] IHttpContextAccessor accessor,
        CancellationToken cancellationToken)
    {
        var current = await identityService.GetCurrentUserAsync(
            CurrentUser.Id(accessor),
            cancellationToken);

        return new EntityQuery(
            new EntityQueryAccess(current.Id, current.Role, current.Scope, current.Permissions));
    }

    [Authorize]
    [Authorize(Policy = "operation:RetailerReceivables.List")]
    public Task<RetailerReceivablePage> RetailerReceivables(
        RetailerReceivableFilter filter,
        [Service] RetailerReceivableService service,
        [Service] IHttpContextAccessor accessor,
        CancellationToken cancellationToken) =>
        service.ListAsync(CurrentUser.Id(accessor), filter, cancellationToken);

    [Authorize]
    [Authorize(Policy = "operation:RetailerReceivables.GetByOrder")]
    public Task<RetailerReceivableResult> RetailerReceivable(
        Guid orderId,
        [Service] RetailerReceivableService service,
        [Service] IHttpContextAccessor accessor,
        CancellationToken cancellationToken) =>
        service.GetByOrderAsync(CurrentUser.Id(accessor), orderId, cancellationToken);

    [Authorize]
    [Authorize(Policy = "operation:Payments.List")]
    public Task<IReadOnlyCollection<PaymentResult>> Receivables(
        string? status,
        [Service] PaymentService service,
        [Service] IHttpContextAccessor accessor,
        CancellationToken cancellationToken) =>
        service.ListAsync(CurrentUser.Id(accessor), CurrentUser.Role(accessor), status, cancellationToken);

    [Authorize]
    [Authorize(Policy = "operation:Payments.GetByOrder")]
    public Task<PaymentResult> OrderPayment(
        Guid orderId,
        [Service] PaymentService service,
        [Service] IHttpContextAccessor accessor,
        CancellationToken ct) =>
        service.GetByOrderAsync(orderId, CurrentUser.Id(accessor), CurrentUser.Role(accessor), ct);

    [Authorize]
    [Authorize(Policy = "operation:Reports.SalesKpis")]
    public Task<SalesKpiResult> SalesKpis(
        SalesKpiQuery query,
        [Service] ReportService service,
        [Service] IHttpContextAccessor accessor,
        CancellationToken cancellationToken) =>
        service.GetSalesKpiAsync(query, CurrentUser.Id(accessor), CurrentUser.Role(accessor), cancellationToken);

    [Authorize]
    [Authorize(Policy = "operation:Reports.BestSellingProducts")]
    public Task<ProductRankingResult> BestSellingProducts(
        ProductRankingQuery query,
        [Service] ReportService service,
        [Service] IHttpContextAccessor accessor,
        CancellationToken cancellationToken) =>
        service.GetProductRankingAsync(query, CurrentUser.Id(accessor), CurrentUser.Role(accessor), cancellationToken);

    [Authorize]
    public Task<NotificationPage> Notifications(
        NotificationFilter filter,
        [Service] NotificationService service,
        [Service] IHttpContextAccessor accessor,
        CancellationToken cancellationToken) =>
        service.ListAsync(CurrentUser.Id(accessor), filter, cancellationToken);

    [Authorize]
    public Task<NotificationBadgeResult> NotificationBadges(
        [Service] NotificationService service,
        [Service] IHttpContextAccessor accessor,
        CancellationToken cancellationToken) =>
        service.GetBadgesAsync(CurrentUser.Id(accessor), cancellationToken);
}

public sealed record ReceivablesPortalTotals(decimal UnpaidAmount, decimal OverdueAmount, int OverdueCount, int PaidCount);

public sealed record ReceivablesPortalPage(
    IReadOnlyCollection<PaymentResult> Items, int Page, int PageSize, int TotalCount, ReceivablesPortalTotals Totals);

internal static class CurrentUser
{
    public static Guid Id(IHttpContextAccessor accessor)
    {
        var principal = accessor.HttpContext?.User
            ?? throw IdentityOperationException.InvalidToken();
        var rawId = principal.FindFirstValue(ClaimTypes.NameIdentifier);

        return Guid.TryParse(rawId, out var id)
            ? id
            : throw IdentityOperationException.InvalidToken();
    }

    public static string Role(IHttpContextAccessor accessor) =>
        accessor.HttpContext?.User.FindFirstValue(ClaimTypes.Role)
        ?? throw IdentityOperationException.InvalidToken();
}
