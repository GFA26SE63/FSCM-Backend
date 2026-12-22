namespace FSCM.Application.Features.Dashboard;

public sealed record DashboardQuery(DateOnly? FromDate = null, DateOnly? ToDate = null,
    Guid? RegionId = null, Guid? WarehouseId = null, Guid? SalesGroupId = null);
public sealed record DashboardOption(Guid Id, string Code, string Name, Guid? RegionId = null);
public sealed record DashboardScope(bool IsGlobal, bool HasAssignments, string Description,
    IReadOnlyCollection<DashboardOption> Regions, IReadOnlyCollection<DashboardOption> Warehouses,
    IReadOnlyCollection<DashboardOption> SalesGroups);
/// <summary>A KPI tile. <paramref name="PreviousValue"/> is the same figure for the preceding period of equal length, when it is comparable.</summary>
public sealed record DashboardCard(string Key, string Label, decimal Value, string Unit, string Note, string Tone = "neutral", string? Href = null,
    decimal? PreviousValue = null);
public sealed record DashboardStatus(string Status, int Count);
public sealed record DashboardDay(DateOnly Date, decimal RecognizedRevenue, decimal CollectedAmount);
public sealed record DashboardProduct(Guid Id, string Sku, string Name, decimal Quantity, decimal Revenue);
public sealed record DashboardSalesPerson(Guid Id, string Name, Guid GroupId, string GroupCode,
    int CompletedOrders, int RetailersServed, decimal Revenue, decimal? KpiCompletion = null);
public sealed record DashboardWarehouse(Guid Id, string Code, string Name, decimal OnHand,
    decimal Reserved, decimal Locked, decimal Available, decimal NearExpiry, decimal Expired);
public sealed record DashboardExpiry(Guid Id, string BatchCode, string WarehouseCode, string Sku,
    DateOnly ExpirationDate, decimal OnHand, decimal Available, string Status);
public sealed record DashboardWorkItem(string Kind, Guid Id, string Code, string Title, string Status,
    string Reason, DateTimeOffset Since, int Priority, string? Href, decimal? Amount = null);
public sealed record DashboardCustomer(Guid Id, string Code, string Name, string Status,
    int PeriodOrders, DateTimeOffset? LastOrderAt, int ExpectedFrequencyPerMonth, decimal Outstanding, decimal Overdue,
    bool CycleOverdue = false);
/// <summary>Credit receivables still open, grouped by how far past the due date they are.</summary>
public sealed record DashboardAgingBucket(string Key, string Label, int Count, decimal Amount);
/// <summary>
/// One SKU in one region not selling, or stocked beyond its shelf life at the recent sales pace.
/// MinimumStock is a legacy compatibility field, always zero; no minimum-stock alert is generated.
/// </summary>
public sealed record DashboardStockCover(Guid ProductId, string Sku, string Name, Guid RegionId, string RegionCode,
    decimal Available, decimal SoldLast30Days, decimal? DaysOfSupply, int ShelfLifeDays, decimal MinimumStock, string Flag);
public sealed record DashboardHealth(DateTimeOffset? ExpiryLastRunAt, string? ExpiryStatus,
    int PendingEvents, int FailedEvents, int AbandonedAllocations);
public sealed record DashboardResult(string Role, DateTimeOffset AsOf, DateOnly FromDate, DateOnly ToDate,
    DashboardScope Scope, IReadOnlyCollection<DashboardCard> Cards, IReadOnlyCollection<DashboardStatus> OrdersByStatus,
    IReadOnlyCollection<DashboardDay> RevenueByDay, IReadOnlyCollection<DashboardProduct> TopProducts,
    IReadOnlyCollection<DashboardSalesPerson> SalesTeam, IReadOnlyCollection<DashboardWarehouse> Inventory,
    IReadOnlyCollection<DashboardExpiry> ExpiryRisks, IReadOnlyCollection<DashboardWorkItem> WorkItems,
    IReadOnlyCollection<DashboardCustomer> Customers, DashboardHealth? Health, decimal? UnattributedRevenue,
    IReadOnlyCollection<string> Notes,
    IReadOnlyCollection<DashboardAgingBucket>? DebtAging = null,
    IReadOnlyCollection<DashboardStockCover>? StockCover = null,
    int ExpiryRiskTotal = 0);

public interface IDashboardStore
{
    Task<DashboardResult> ReadAsync(Guid userId, string role, DashboardQuery query, DateTimeOffset now, CancellationToken ct);
}
