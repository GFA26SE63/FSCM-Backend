using FSCM.Domain.Allocation;

namespace FSCM.Application.Features.DeliveryWaves;

public sealed record DeliveryTraceAttempt(Guid RunId, DateTimeOffset PlannedAt, int Version);
public sealed record DeliveryTraceSource(string Key, Guid ProductId, Guid WarehouseId, string? WarehouseCode,
    string Kind, decimal Quantity, decimal AvailableQuantity, DateOnly? AvailableDate, DateOnly? UsableThroughDate,
    int SourceVersion, Guid? BatchId, string? BatchCode, decimal? DistanceMeters,
    DateTimeOffset? EstimatedArrivalAt, DateTimeOffset? ExpiresAt);

public sealed record DeliveryPlanningTrace(Guid RunId, string OrderCode, DateTimeOffset PlannedAt,
    DateTimeOffset? CutoffAt, bool ManualRun, int Version, int PriorityRank, int OrderCount, DateTimeOffset ReceivedAt,
    DateOnly? NotBeforeDate, bool ManualPreserved, IReadOnlyCollection<DeliveryDemand> Demand,
    IReadOnlyList<DeliveryTraceSource> Sources, AllocationWeights Weights, IReadOnlyList<DeliveryStockSelection> Selections,
    IReadOnlyList<ProposedDelivery> Deliveries)
{
    public const string Action = "DeliveryPlanningTrace";
    public IReadOnlyList<DeliveryTraceAttempt> Attempts { get; init; } = [];
}
