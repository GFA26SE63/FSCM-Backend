namespace FSCM.Domain.Entities;

public sealed class DeliveryPlan
{
    public Guid Id { get; set; }
    public Guid SalesOrderId { get; set; }
    public string Status { get; set; } = "AwaitingApproval";
    public int Version { get; set; } = 1;
    public Guid? ApprovedByUserId { get; set; }
    public DateTimeOffset? ApprovedAt { get; set; }
    public Guid? ConfirmedByUserId { get; set; }
    public DateTimeOffset? ConfirmedAt { get; set; }
    public string? Note { get; set; }
    public DateTimeOffset? CutoffAt { get; set; }
    public DateTimeOffset? PlannedAt { get; set; }
    public string? ImpactReason { get; set; }
    public bool RequiresReconfirmation { get; set; }
    public bool IsManuallyAdjusted { get; set; }
    public DateOnly? LatestArrivalDate { get; set; }
    public decimal MinimumDeliveryCartons { get; set; }
    public int MaximumDeliveries { get; set; } = 100;
    public bool BookingRequired { get; set; }
    public bool CustomerPickup { get; set; }
    public int HoldHours { get; set; } = 24;
    public string ExpiryAction { get; set; } = "AwaitDecision";
    public string ShortageDisposition { get; set; } = "Backorder";
    public string ShortageState { get; set; } = "Open";
    public string? ShortageReason { get; set; }
    public string? ProposedCancellationsJson { get; set; }
    public string? AcceptedTermsJson { get; set; }
    public string? ConfirmedCustomerKey { get; set; }
    public string? MinimumDeliveryOverrideReason { get; set; }
    public string HoldStatus { get; set; } = "Active";
    public DateTimeOffset? HoldExpiresAt { get; set; }
    public int? RetailerPolicyVersion { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }
}

public sealed class DeliveryWave
{
    public Guid Id { get; set; }
    public Guid DeliveryPlanId { get; set; }
    public int Sequence { get; set; }
    public Guid? WarehouseId { get; set; }
    public DateOnly? DeliveryDate { get; set; }
    public string Status { get; set; } = "Planned";
    public Guid? ExecutionOrderId { get; set; }
    public int Version { get; set; } = 1;
    public string BookingStatus { get; set; } = "NotRequired";
    public string? BookingReference { get; set; }
    public string? BookingKey { get; set; }
    public DateTimeOffset? SlotStart { get; set; }
    public DateTimeOffset? SlotEnd { get; set; }
    public DateTimeOffset? CancelledAt { get; set; }
    public string? CancellationReason { get; set; }
    public DateTimeOffset? PreparationAttemptedAt { get; set; }
    public DateTimeOffset? NextPreparationAttemptAt { get; set; }
    public string? PreparationError { get; set; }
}

public sealed class DeliveryWaveLine
{
    public Guid Id { get; set; }
    public Guid DeliveryWaveId { get; set; }
    public Guid ProductId { get; set; }
    public decimal Quantity { get; set; }
    public string? SourceKey { get; set; }
    public string SourceKind { get; set; } = "Unscheduled";
    public int SourceVersion { get; set; }
}

public sealed class DeliveryDemandCancellation
{
    public Guid Id { get; set; }
    public Guid DeliveryPlanId { get; set; }
    public Guid ProductId { get; set; }
    public decimal Quantity { get; set; }
    public string Reason { get; set; } = "";
    public string Source { get; set; } = "CustomerConfirmed";
    public Guid? ActorUserId { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
}

public sealed class DeliveryRetailerPolicy
{
    public Guid RetailerId { get; set; }
    public int Version { get; set; } = 1;
    public string TermsJson { get; set; } = "{}";
    public int? MaximumBackorderDays { get; set; }
    public string? AgreementReference { get; set; }
    public Guid UpdatedByUserId { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }
}
