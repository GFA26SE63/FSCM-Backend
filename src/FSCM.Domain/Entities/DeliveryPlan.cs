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
