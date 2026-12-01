namespace FSCM.Domain.Entities;

/// <summary>Current storage grouping; factory pallet/carton identities remain immutable.</summary>
public sealed class WarehousePallet
{
    public Guid Id { get; set; }
    public Guid WarehouseId { get; set; }
    public string Code { get; set; } = "";
    public int Version { get; set; } = 1;
    public DateTimeOffset CreatedAt { get; set; }
}
