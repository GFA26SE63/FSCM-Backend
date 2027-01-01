using FSCM.Domain.Entities;
using FSCM.Application.Features.Shipments;
namespace FSCM.UnitTests.Shipments;

internal sealed partial class ShipmentCaseStore
{
    internal List<ShipmentLabelView> Labels { get; } = [];
    internal List<QrLabelEvent> LabelEvents { get; } = [];
    public Task<IReadOnlyCollection<ShipmentLabelView>> ListLabelsAsync(Guid shipmentId, bool forUpdate, CancellationToken ct)
    { Call(nameof(ListLabelsAsync), (shipmentId, forUpdate), ct); return Task.FromResult<IReadOnlyCollection<ShipmentLabelView>>(View?.Shipment.Id == shipmentId ? Labels.ToArray() : []); }
    public void AddLabelEvent(QrLabelEvent item) => LabelEvents.Add(item);
    internal Driver? Driver;
    internal Vehicle? Vehicle;
    internal bool TransportBusy;
    public Task<Driver?> FindDriverAsync(Guid id, CancellationToken ct)
    { Call(nameof(FindDriverAsync), id, ct); return Task.FromResult(Driver?.Id == id ? Driver : null); }
    public Task<Vehicle?> FindVehicleAsync(Guid id, CancellationToken ct)
    { Call(nameof(FindVehicleAsync), id, ct); return Task.FromResult(Vehicle?.Id == id ? Vehicle : null); }
    public Task<bool> IsTransportResourceBusyAsync(Guid driverId, Guid vehicleId, Guid? excludedShipmentId, CancellationToken ct)
    { Call(nameof(IsTransportResourceBusyAsync), (driverId, vehicleId, excludedShipmentId), ct); return Task.FromResult(TransportBusy); }
}
