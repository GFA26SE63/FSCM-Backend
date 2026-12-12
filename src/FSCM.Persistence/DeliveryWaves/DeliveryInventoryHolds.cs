using FSCM.Application.Features.Orders;
using FSCM.Domain.Entities;
using FSCM.Persistence.DbContexts;
using Microsoft.EntityFrameworkCore;

namespace FSCM.Persistence.DeliveryWaves;

internal sealed record DeliveryInventoryHold(Guid BatchId, Guid ProductId, Guid? WarehouseId, decimal Quantity);
internal static class DeliveryInventoryHolds
{
    public static async Task<DeliveryInventoryHold[]> ReadAsync(AppDbContext db, Guid? excludeWave, CancellationToken ct)
    {
        var rows = await (from line in db.DeliveryWaveLines.AsNoTracking()
            join wave in db.DeliveryWaves on line.DeliveryWaveId equals wave.Id
            join plan in db.DeliveryPlans on wave.DeliveryPlanId equals plan.Id
            join root in db.SalesOrderRecords on plan.SalesOrderId equals root.Id
            where root.Status != OrderStatuses.Withdrawn && root.Status != OrderStatuses.Completed &&
                line.SourceKind == "Inventory" && line.SourceKey != null && (!excludeWave.HasValue || wave.Id != excludeWave.Value) &&
                (wave.ExecutionOrderId == null || db.SalesOrderRecords.Any(child => child.Id == wave.ExecutionOrderId &&
                    (child.Status == OrderStatuses.Allocating || child.Status == OrderStatuses.OutOfStock ||
                        child.Status == OrderStatuses.AllocationFailed || child.Status == OrderStatuses.AllocationConflict)))
            select new { line.SourceKey, line.ProductId, wave.WarehouseId, line.Quantity }).ToArrayAsync(ct);
        return rows.Where(x => x.SourceKey!.StartsWith("Inventory:", StringComparison.Ordinal) && Guid.TryParse(x.SourceKey[10..], out _))
            .Select(x => new DeliveryInventoryHold(Guid.Parse(x.SourceKey![10..]), x.ProductId, x.WarehouseId, x.Quantity)).ToArray();
    }
}
