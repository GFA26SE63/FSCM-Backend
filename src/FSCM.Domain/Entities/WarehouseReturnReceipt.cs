namespace FSCM.Domain.Entities;

public sealed class WarehouseReturnReceipt
{
    public Guid Id { get; set; }
    public string SourceKind { get; set; } = string.Empty;
    public Guid SourceId { get; set; }
    public Guid ShipmentId { get; set; }
    public Guid WarehouseId { get; set; }
    public string Code { get; set; } = string.Empty;
    public string Status { get; set; } = "Open";
    public decimal ExpectedQuantity { get; set; }
    public decimal ReceivedQuantity { get; set; }
    public string CartonsJson { get; set; } = "[]";
    public int Version { get; set; }
    public Guid CreatedByUserId { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset? CollectionRetryAt { get; set; }
    public DateTimeOffset? PostedAt { get; set; }
    public Guid? PostedByUserId { get; set; }
    public DateTimeOffset? SettlementAt { get; set; }
    public decimal DebtOffsetAmount { get; set; }
    public decimal RefundAmount { get; set; }
    public Guid? RefundId { get; set; }
}
