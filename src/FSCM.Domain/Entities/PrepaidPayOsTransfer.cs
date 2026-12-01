namespace FSCM.Domain.Entities;

public sealed class PrepaidPayOsTransfer
{
    public string Reference { get; set; } = string.Empty;
    public Guid PaymentId { get; set; }
    public long OrderCode { get; set; }
    public string PaymentLinkId { get; set; } = string.Empty;
    public long Amount { get; set; }
    public string Currency { get; set; } = string.Empty;
    public DateTimeOffset TransferredAt { get; set; }
    public DateTimeOffset RecordedAt { get; set; }
    public string? ExceptionReason { get; set; }
    public DateTimeOffset? ResolvedAt { get; set; }
    public Guid? ResolvedByUserId { get; set; }
    public string? ResolutionNote { get; set; }
    public string? EvidenceReference { get; set; }
}
