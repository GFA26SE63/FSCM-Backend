namespace FSCM.Domain.Entities;

/// <summary>Links one later collection to the original return receipt that was posted short.</summary>
public sealed class WarehouseReturnSupplement
{
    public Guid Id { get; set; }
    public Guid OriginalReceiptId { get; set; }
    public Guid SupplementReceiptId { get; set; }
    public int Number { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
}
