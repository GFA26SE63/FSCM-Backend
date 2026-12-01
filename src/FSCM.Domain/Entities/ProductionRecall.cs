namespace FSCM.Domain.Entities;

public sealed class ProductionRecall
{
    public Guid Id { get; set; }
    public Guid ProductionBatchId { get; set; }
    public string Reason { get; set; } = string.Empty;
    public Guid OpenedByUserId { get; set; }
    public DateTimeOffset OpenedAt { get; set; }
    public Guid? ClosedByUserId { get; set; }
    public DateTimeOffset? ClosedAt { get; set; }
    public int Version { get; set; } = 1;
}

public sealed class ProductionRecallTarget
{
    public Guid Id { get; set; }
    public Guid CaseId { get; set; }
    public Guid? LabelId { get; set; }
    public Guid? BatchId { get; set; }
    public Guid? WarehouseId { get; set; }
    public Guid? SalesOrderId { get; set; }
    public string RootQrCode { get; set; } = string.Empty;
    public string QrCode { get; set; } = string.Empty;
    public string LabelStatus { get; set; } = string.Empty;
    public decimal Quantity { get; set; }
    public bool Superseded { get; set; }
    public Guid? AssignedToUserId { get; set; }
    public string? Outcome { get; set; }
    public string? OutcomeNote { get; set; }
    public string? EvidenceReference { get; set; }
    public string? DocumentReference { get; set; }
    public Guid? ResolvedByUserId { get; set; }
    public DateTimeOffset? ResolvedAt { get; set; }
}
