namespace FSCM.Application.Features.DeliveryWaves;

public sealed record ProductionDeliverySupply(Guid Id, Guid ProductId, Guid DestinationWarehouseId,
    decimal Quantity, DateOnly ReadyAtWarehouseDate)
{
    public Guid? PlanId { get; init; }
    public int Version { get; init; }
    public string Status { get; init; } = "Published";
    public decimal PlannedQuantity { get; init; }
    public decimal ReceivedQuantity { get; init; }
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public DateOnly? ProductionDate { get; init; }
}
public sealed record DeliveryWaveLineResult(Guid ProductId, string Sku, decimal Quantity, string? SourceKey, string SourceKind);
public sealed record DeliveryWaveResult(Guid Id, int Sequence, Guid? WarehouseId, string? WarehouseCode,
    DateOnly? DeliveryDate, string Status, Guid? ExecutionOrderId, string? DocumentCode,
    string? ExecutionStatus, decimal? OfficialAmount, string? PaymentStatus, int Version,
    IReadOnlyCollection<DeliveryWaveLineResult> Lines)
{
    public bool CanPrepare { get; init; }
    public DateTimeOffset? PreparationOpensAt { get; init; }
    public DateTimeOffset? NextPreparationAttemptAt { get; init; }
    public string? PreparationError { get; init; }
    public string? PreparationBlockReason { get; init; }
    public DeliveryWaveBooking Booking { get; init; } = new();
    public string? CancellationReason { get; init; }
}
// Status Completed closes delivery coordination; inspect the SO/DO state separately for financial completion.
public sealed record DeliveryPlanResult(Guid SalesOrderId, bool IsDemandOrder, Guid? ParentSalesOrderId,
    Guid? PlanId, string Status, int Version, string? Note, decimal OrderedQuantity, decimal ReceivedQuantity,
    decimal RemainingQuantity, IReadOnlyCollection<DeliveryWaveResult> Waves)
{
    public DeliveryBillingView? Billing { get; init; }
    public DateTimeOffset? CutoffAt { get; init; }
    public DateTimeOffset? PlannedAt { get; init; }
    public string? ImpactReason { get; init; }
    public bool RequiresReconfirmation { get; init; }
    public bool CanWithdraw { get; init; }
    public bool CustomerConfirmationValid { get; init; }
    public DateTimeOffset? CustomerConfirmedAt { get; init; }
    public DeliveryPlanTerms Terms { get; init; } = new();
    public DateOnly? AcceptedLatestArrivalDate { get; init; }
    public string HoldStatus { get; init; } = "Active";
    public DateTimeOffset? HoldExpiresAt { get; init; }
    public string ShortageState { get; init; } = "Open";
    public string ShortageDisposition { get; init; } = "Backorder";
    public string? ShortageReason { get; init; }
    public decimal CancelledQuantity { get; init; }
    public decimal ProposedCancelledQuantity { get; init; }
    public string? TermsAcknowledgement { get; init; }
    public IReadOnlyCollection<DeliveryOperationIssue> Issues { get; init; } = [];
    public IReadOnlyCollection<DeliveryDemandLineResult> DemandLines { get; init; } = [];
    public IReadOnlyCollection<DeliveryWarehouseOption> Warehouses { get; init; } = [];
}
public sealed record DeliveryPlanningBatchOrder(Guid SalesOrderId, string OrderCode, string RetailerName,
    string Status, int Version, decimal OrderedQuantity, decimal InventoryQuantity, decimal ProductionQuantity,
    decimal UnscheduledQuantity, string? ImpactReason);
public sealed record DeliveryPlanningBatch(DateTimeOffset? CutoffAt, IReadOnlyCollection<DeliveryPlanningBatchOrder> Orders);
public interface IDeliveryPlanningCoordinator
{
    Task SweepDeadlinesAsync(CancellationToken ct);
    Task<int> ReconcileAsync(CancellationToken ct);
}
public sealed record DeliveryWaveEdit(Guid? Id, Guid? WarehouseId, DateOnly? DeliveryDate,
    IReadOnlyCollection<DeliveryWaveLineResult> Lines)
{
    public DeliveryWaveBooking? Booking { get; init; }
}
public sealed record UpdateDeliveryPlan(int ExpectedVersion, string? Note, IReadOnlyCollection<DeliveryWaveEdit> Waves)
{
    public bool ResolveSources { get; init; }
    public DeliveryPlanTerms? Terms { get; init; }
    public string? ShortageDisposition { get; init; }
    public string? ShortageReason { get; init; }
    public IReadOnlyCollection<DeliveryCancellationInput>? ProposedCancellations { get; init; }
}
public sealed record DeliveryPlanVersion(int ExpectedVersion)
{
    public string? TermsAcknowledgement { get; init; }
    public string? WarningOverrideReason { get; init; }
}
