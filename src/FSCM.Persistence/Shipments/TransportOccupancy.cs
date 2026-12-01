using FSCM.Application.Features.InternalTransfers;
using FSCM.Application.Features.Shipments;
using FSCM.Domain.Entities;
using FSCM.Persistence.DbContexts;
using Microsoft.EntityFrameworkCore;

namespace FSCM.Persistence.Shipments;

internal static class TransportOccupancy
{
    internal static IQueryable<Shipment> Shipments(AppDbContext db) =>
        db.ShipmentRecords.Where(item =>
            item.Status == ShipmentStatuses.Delivering ||
            ((item.Status == ShipmentStatuses.Ready || item.Status == ShipmentStatuses.Issued) &&
             item.DriverId.HasValue && item.VehicleId.HasValue) ||
            (item.Status == ShipmentStatuses.Exception && !item.ReceivedAt.HasValue &&
             (item.DispatchedAt.HasValue || item.DeliveryOutcomeJson != null) &&
             !(db.Set<WarehouseReturnReceipt>().Any(row => (row.SourceKind == "Delivery" || row.SourceKind == "DeliveryLoss") &&
                row.SourceId == item.Id && row.Status == "Posted") &&
               db.Set<WarehouseReturnReceipt>().Where(row => (row.SourceKind == "Delivery" || row.SourceKind == "DeliveryLoss") &&
                row.SourceId == item.Id && row.Status == "Posted").Sum(row => row.ExpectedQuantity) >=
                item.TotalQuantity - item.ReceivedQuantity)));

    internal static Task LockAsync(AppDbContext db, CancellationToken cancellationToken) =>
        db.Database.IsNpgsql()
            ? db.Database.ExecuteSqlRawAsync("SELECT pg_advisory_xact_lock(61811420261130)", cancellationToken)
            : Task.CompletedTask;

    internal static async Task<bool> IsBusyAsync(AppDbContext db, Guid driverId, Guid vehicleId,
        Guid? excludedShipment, Guid? excludedTransfer, CancellationToken cancellationToken)
    {
        await LockAsync(db, cancellationToken);
        return await Shipments(db).AnyAsync(item => item.Id != excludedShipment &&
                (item.DriverId == driverId || item.VehicleId == vehicleId), cancellationToken)
            || await db.WarehouseTransferRecords.AnyAsync(item => item.Id != excludedTransfer &&
                item.Status == InternalTransferStatuses.InTransit &&
                (item.DriverId == driverId || item.VehicleId == vehicleId), cancellationToken);
    }
}
