namespace FSCM.Application.Features.DeliveryWaves;

public sealed record ProductionDeliverySupply(Guid Id, Guid ProductId, Guid DestinationWarehouseId,
    decimal Quantity, DateOnly ReadyAtWarehouseDate)
{
    public Guid? PlanId { get; init; }
    public int Version { get; init; }
    public string Status { get; init; } = "Published";
    public decimal PlannedQuantity { get; init; }
    public decimal ReceivedQuantity { get; init; }
}
public sealed record DeliveryWaveLineResult(Guid ProductId, string Sku, decimal Quantity, string? SourceKey, string SourceKind);
public sealed record DeliveryWaveResult(Guid Id, int Sequence, Guid? WarehouseId, string? WarehouseCode,
    DateOnly? DeliveryDate, string Status, Guid? ExecutionOrderId, string? DocumentCode,
    string? ExecutionStatus, decimal? OfficialAmount, string? PaymentStatus, int Version,
    IReadOnlyCollection<DeliveryWaveLineResult> Lines)
{
    public bool CanPrepare { get; init; }
}
public sealed record DeliveryPlanResult(Guid SalesOrderId, bool IsDemandOrder, Guid? ParentSalesOrderId,
    Guid? PlanId, string Status, int Version, string? Note, decimal OrderedQuantity, decimal ReceivedQuantity,
    decimal RemainingQuantity, IReadOnlyCollection<DeliveryWaveResult> Waves)
{
    public DateTimeOffset? CutoffAt { get; init; }
    public DateTimeOffset? PlannedAt { get; init; }
    public string? ImpactReason { get; init; }
    public bool RequiresReconfirmation { get; init; }
    public bool CanWithdraw { get; init; }
}
public sealed record DeliveryPlanningBatchOrder(Guid SalesOrderId, string OrderCode, string RetailerName,
    string Status, int Version, decimal OrderedQuantity, decimal InventoryQuantity, decimal ProductionQuantity,
    decimal UnscheduledQuantity, string? ImpactReason);
public sealed record DeliveryPlanningBatch(DateTimeOffset? CutoffAt, IReadOnlyCollection<DeliveryPlanningBatchOrder> Orders);
public interface IDeliveryPlanningCoordinator
{
    Task<int> ReconcileAsync(CancellationToken ct);
}
public sealed record DeliveryWaveEdit(Guid? Id, Guid? WarehouseId, DateOnly? DeliveryDate,
    IReadOnlyCollection<DeliveryWaveLineResult> Lines);
public sealed record UpdateDeliveryPlan(int ExpectedVersion, string? Note, IReadOnlyCollection<DeliveryWaveEdit> Waves);
public sealed record DeliveryPlanVersion(int ExpectedVersion);
