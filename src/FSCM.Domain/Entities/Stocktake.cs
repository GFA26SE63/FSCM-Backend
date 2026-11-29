namespace FSCM.Domain.Entities;

public sealed class Stocktake
{
    public Guid Id { get; set; }
    public Guid OperationId { get; set; }
    public string RequestHash { get; set; } = "";
    public string Code { get; set; } = "";
    public Guid WarehouseId { get; set; }
    public Guid CreatedByUserId { get; set; }
    public Guid? ReviewedByUserId { get; set; }
    public string Status { get; set; } = "Draft";
    public string? Note { get; set; }
    public string? ReviewNote { get; set; }
    public int Version { get; set; } = 1;
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset SnapshotAt { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }
    public DateTimeOffset? SubmittedAt { get; set; }
    public DateTimeOffset? ReviewedAt { get; set; }
    public List<StocktakeLine> Lines { get; set; } = [];
}

public sealed class StocktakeLine
{
    public Guid Id { get; set; }
    public Guid StocktakeId { get; set; }
    public Guid BatchId { get; set; }
    public string BatchCode { get; set; } = "";
    public string Sku { get; set; } = "";
    public string ProductName { get; set; } = "";
    public DateOnly ExpirationDate { get; set; }
    public int BalanceVersion { get; set; }
    public int BatchVersion { get; set; }
    public decimal SystemQuantity { get; set; }
    public decimal ReservedQuantity { get; set; }
    public decimal LockedQuantity { get; set; }
    public string LockFingerprint { get; set; } = "";
    public decimal? ActualQuantity { get; set; }
    public string? Reason { get; set; }
    public bool QrTracked { get; set; }
    public List<StocktakeLabel> Labels { get; set; } = [];
}

public sealed class StocktakeLabel
{
    public Guid Id { get; set; }
    public Guid StocktakeLineId { get; set; }
    public Guid LabelId { get; set; }
    public string QrCode { get; set; } = "";
    public decimal Quantity { get; set; }
    public string Status { get; set; } = "";
    public int LabelVersion { get; set; }
    public bool Counted { get; set; }
    public bool Recoverable { get; set; }
}
