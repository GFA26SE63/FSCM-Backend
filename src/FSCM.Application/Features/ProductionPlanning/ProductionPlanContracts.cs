namespace FSCM.Application.Features.ProductionPlanning;

public sealed record ProductionSourceOrder(Guid OrderId, string OrderCode, DateTimeOffset AcceptedAt,
    string? RetailerCode, string? RetailerName, string? Region, decimal Cartons);
public sealed record ProductionOrderDetail(bool Reconstructed, ProductionSourceOrder[] Orders);

// A confirmed order can be split across several lots at the same warehouse.
public sealed record ProductionDemand(DateOnly Month, Guid ProductId, string Sku, string ProductName,
    Guid WarehouseId, string WarehouseCode, string WarehouseName, int OrderCount, decimal OrderedCartons,
    ProductionSourceOrder[]? Orders = null);

public interface IProductionDemandReader
{
    Task<ProductionDemand[]> ReadAsync(DateOnly start, DateOnly endExclusive, CancellationToken ct,
        Guid? productId = null, Guid? warehouseId = null, DateTimeOffset? lockedAt = null);
}

public sealed record GenerateProductionPlan(string? FiscalYearCode = null, string? Period = null);
public sealed record FiscalYearOption(
    string Code, DateOnly StartDate, DateOnly EndDate, DateTimeOffset ClosingAt, bool Closed,
    string? PreviousCode, DateOnly? PreviousEndDate, DateTimeOffset? PreviousClosingAt,
    DateOnly? PlanStartDate, bool CanPlan, string? Blocker);
public sealed record ProductionPlanSettings(bool Enabled, FiscalYearOption[] FiscalYears);
public sealed record ProductionChange(DateOnly Month, Guid ProductId, Guid WarehouseId, int PlannedCartons);
public sealed record AdjustProductionPlan(ProductionChange[] Changes, string Reason);
public sealed record RejectProductionPlan(string Reason);
public sealed record ProductionPlanner(Guid Id, string Name, string Role);

public sealed record ProductionPlanSummary(Guid Id, string Period, DateOnly StartDate, DateOnly EndDate,
    DateOnly HistoryStart, DateOnly HistoryEnd, string Status, int Revision, DateTimeOffset CreatedAt,
    string CreatedBy, string? ReviewedBy, DateTimeOffset? ReviewedAt, string? Reason, string? RejectionReason,
    int SkuCount, int WarehouseCount, long PlannedCartons, DateOnly[] ActiveMonths,
    int AlgorithmVersion = 1, DateOnly? ForecastAsOf = null, string[]? Warnings = null, bool Blocked = false,
    DateTimeOffset? PublishedAt = null, DateOnly[]? OverriddenDates = null, long? EffectiveCartons = null);

public sealed record ProductionPlanItem(DateOnly Month, DateOnly HistoryMonth, Guid ProductId, string Sku,
    string ProductName, Guid WarehouseId, string WarehouseCode, string WarehouseName, int OrderCount,
    decimal OrderedCartons, int SuggestedCartons, int PlannedCartons, int? PreviousCartons, int[] DailyCartons,
    int? PublishedCartons, DateTimeOffset? ModifiedAt, string? ModifiedBy, bool Recalculated);

public sealed record ProductionPlanDetail(ProductionPlanSummary Run, ProductionPlanItem[] Lines);

// Deliberately omit order history, review notes and operator identities on the factory feed.
public sealed record FactoryScheduleItem(DateOnly Date, Guid ProductId, string Sku, string ProductName,
    Guid WarehouseId, string WarehouseCode, string WarehouseName, int CartonCount,
    Guid ScheduleId, Guid DistributionId, DateOnly PlannedDispatchDate, DateOnly ReadyAtWarehouseDate);

public sealed record FactoryScheduleFeed(DateOnly[] Months, FactoryScheduleItem[] Lines,
    Dictionary<DateOnly, DateOnly[]>? PartialMonths = null);

public sealed record FactoryLine(string Code, Guid[] ProductIds);
public sealed record FactoryStandards(Guid[] PackedProducts, FactoryLine[] Lines);

public sealed record ProductionLineLoad(string Code, int Cartons, int[] DailyCartons, int? CapacityPerDay);
public sealed record ScheduleResult(int WorkingDays, int TransitDays, ProductionLineLoad[] Lines, string[] Warnings,
    int UnassignedCartons = 0, bool Blocked = false);
public sealed record ProductionPlanComparison(string Period, int Revision, int PreviousSuggestedCartons,
    int PreviousPlannedCartons, string[] Reasons);
public sealed record ProductionLineAnalysis(DateOnly Month, Guid WarehouseId, string WarehouseCode, string WarehouseName,
    int SuggestedCartons, int PlannedCartons, ForecastResult Forecast, ProductionSupplyBreakdown Supply, ScheduleResult Schedule,
    bool CoveredByMonthlyPlan, DateOnly StockAsOf, ProductionPlanComparison? Comparison = null);
public sealed record ProductionSkuAnalysis(Guid ProductId, string Sku, string ProductName,
    DateOnly HistoryStart, DateOnly HistoryEnd, ProductionDemand[] History, ProductionLineAnalysis[] Lines);
