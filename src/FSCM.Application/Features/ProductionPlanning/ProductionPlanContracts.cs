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
        Guid? productId = null, Guid? warehouseId = null);
}

public sealed record GenerateProductionPlan(string Period, DateOnly StartDate, DateOnly? HistoryStart = null);
public sealed record ProductionChange(DateOnly Month, Guid ProductId, Guid WarehouseId, int PlannedCartons);
public sealed record AdjustProductionPlan(ProductionChange[] Changes, string Reason);
public sealed record RejectProductionPlan(string Reason);
public sealed record ProductionPlanner(Guid Id, string Name, string Role);

public sealed record ProductionPlanSummary(Guid Id, string Period, DateOnly StartDate, DateOnly EndDate,
    DateOnly HistoryStart, DateOnly HistoryEnd, string Status, int Revision, DateTimeOffset CreatedAt,
    string CreatedBy, string? ReviewedBy, DateTimeOffset? ReviewedAt, string? Reason, string? RejectionReason,
    int SkuCount, int WarehouseCount, long PlannedCartons, DateOnly[] ActiveMonths);

public sealed record ProductionPlanItem(DateOnly Month, DateOnly HistoryMonth, Guid ProductId, string Sku,
    string ProductName, Guid WarehouseId, string WarehouseCode, string WarehouseName, int OrderCount,
    decimal OrderedCartons, int SuggestedCartons, int PlannedCartons, int? PreviousCartons, int[] DailyCartons);

public sealed record ProductionPlanDetail(ProductionPlanSummary Run, ProductionPlanItem[] Lines);

// Deliberately omit order history, review notes and operator identities on the factory feed.
public sealed record FactoryScheduleItem(DateOnly Date, Guid ProductId, string Sku, string ProductName,
    Guid WarehouseId, string WarehouseCode, string WarehouseName, int CartonCount,
    Guid ScheduleId, Guid DistributionId, DateOnly PlannedDispatchDate, DateOnly ReadyAtWarehouseDate);

public sealed record FactoryScheduleFeed(DateOnly[] Months, FactoryScheduleItem[] Lines);
