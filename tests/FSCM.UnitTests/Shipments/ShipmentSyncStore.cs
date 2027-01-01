using FSCM.Application.Features.Shipments;
using FSCM.Domain.Entities;
namespace FSCM.UnitTests.Shipments;
internal sealed partial class ShipmentCaseStore
{
    internal List<PendingShipmentSource> Sources { get; } = [];
    internal List<Shipment> AddedShipments { get; } = [];
    private int nextCode = 100;
    public Task<IReadOnlyCollection<PendingShipmentSource>> ListPendingSourcesAsync(Guid? orderId, CancellationToken ct)
    {
        Call(nameof(ListPendingSourcesAsync), orderId, ct);
        var existing = OtherViews.Select(v => v.Shipment).Concat(View is null ? [] : new[] { View.Shipment });
        return Task.FromResult<IReadOnlyCollection<PendingShipmentSource>>(Sources.Where(s => (!orderId.HasValue || s.SalesOrderId == orderId) && !existing.Any(e => e.SalesOrderId == s.SalesOrderId && e.WarehouseId == s.WarehouseId && e.ReplacementCaseId is null && e.RetryOfShipmentId is null)).ToArray());
    }
    public Task<string> NextShipmentCodeAsync(CancellationToken ct)
    { Call(nameof(NextShipmentCodeAsync), null, ct); return Task.FromResult($"SHIP-{nextCode++:000000}"); }
    public void AddShipment(Shipment shipment)
    {
        AddedShipments.Add(shipment);
        OtherViews.Add(new(shipment, ParentOrder!, new() { Id = shipment.WarehouseId, Code = shipment.WarehouseId == ShipmentFixture.WarehouseId ? "WH01" : "WH02", Name = "Warehouse", IsActive = true }, "PICK01",
            [new(ShipmentFixture.LineId, 1, ShipmentFixture.ProductId, "SKU01", "Milk", ShipmentFixture.BatchId, "B01", shipment.TotalQuantity, 100, shipment.TotalQuantity * 100)]));
    }
}
