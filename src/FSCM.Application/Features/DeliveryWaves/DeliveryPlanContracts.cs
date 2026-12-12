namespace FSCM.Application.Features.DeliveryWaves;

public sealed record ProductionDeliverySupply(Guid Id, Guid ProductId, Guid DestinationWarehouseId,
    decimal Quantity, DateOnly ReadyAtWarehouseDate);
public sealed record DeliveryWaveLineResult(Guid ProductId, string Sku, decimal Quantity, string? SourceKey, string SourceKind);
public sealed record DeliveryWaveResult(Guid Id, int Sequence, Guid? WarehouseId, string? WarehouseCode,
    DateOnly? DeliveryDate, string Status, Guid? ExecutionOrderId, string? DocumentCode,
    string? ExecutionStatus, decimal? OfficialAmount, string? PaymentStatus, int Version,
    IReadOnlyCollection<DeliveryWaveLineResult> Lines);
public sealed record DeliveryPlanResult(Guid SalesOrderId, bool IsDemandOrder, Guid? ParentSalesOrderId,
    Guid? PlanId, string Status, int Version, string? Note, decimal OrderedQuantity, decimal ReceivedQuantity,
    decimal RemainingQuantity, IReadOnlyCollection<DeliveryWaveResult> Waves);
public sealed record DeliveryWaveEdit(Guid? Id, Guid? WarehouseId, DateOnly? DeliveryDate,
    IReadOnlyCollection<DeliveryWaveLineResult> Lines);
public sealed record UpdateDeliveryPlan(int ExpectedVersion, string? Note, IReadOnlyCollection<DeliveryWaveEdit> Waves);
public sealed record DeliveryPlanVersion(int ExpectedVersion);
