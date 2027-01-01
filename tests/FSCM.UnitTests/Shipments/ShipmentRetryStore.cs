namespace FSCM.UnitTests.Shipments;
internal sealed partial class ShipmentCaseStore
{
    internal bool WarehouseReturn;
    public Task<bool> HasWarehouseReturnAsync(Guid shipmentId, CancellationToken ct)
    { Call(nameof(HasWarehouseReturnAsync), shipmentId, ct); return Task.FromResult(WarehouseReturn); }
}
