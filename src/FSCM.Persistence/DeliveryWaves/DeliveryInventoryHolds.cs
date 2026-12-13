using FSCM.Application.Features.Orders;
using FSCM.Domain.Entities;
using FSCM.Persistence.DbContexts;
using Microsoft.EntityFrameworkCore;

namespace FSCM.Persistence.DeliveryWaves;

internal sealed record DeliveryInventoryHold(Guid BatchId, Guid ProductId, Guid? WarehouseId, decimal Quantity);
internal static class DeliveryInventoryHolds
{
    public static async Task<DeliveryInventoryHold[]> ReadAsync(AppDbContext db, Guid? excludeWave, CancellationToken ct,
        DateTimeOffset? at = null, bool includeTentatives = false, Guid? excludeOrder = null)
    {
        var now = at ?? DateTimeOffset.UtcNow;
        var rows = await (from line in db.DeliveryWaveLines.AsNoTracking()
            join wave in db.DeliveryWaves on line.DeliveryWaveId equals wave.Id
            join plan in db.DeliveryPlans on wave.DeliveryPlanId equals plan.Id
            join root in db.SalesOrderRecords on plan.SalesOrderId equals root.Id
            where root.Status != OrderStatuses.Withdrawn && root.Status != OrderStatuses.Completed &&
                wave.Status != "Cancelled" && line.SourceKind == "Inventory" && line.SourceKey != null && (!excludeWave.HasValue || wave.Id != excludeWave.Value) &&
                ((wave.ExecutionOrderId == null && (plan.HoldStatus == "Active" || plan.HoldStatus == "None") &&
                    (!plan.HoldExpiresAt.HasValue || plan.HoldExpiresAt > now)) || db.SalesOrderRecords.Any(child => child.Id == wave.ExecutionOrderId &&
                    (child.Status == OrderStatuses.Allocating || child.Status == OrderStatuses.OutOfStock ||
                        child.Status == OrderStatuses.AllocationFailed || child.Status == OrderStatuses.AllocationConflict)))
            select new { line.SourceKey, line.ProductId, wave.WarehouseId, line.Quantity }).ToArrayAsync(ct);
        var result = rows.Where(x => x.SourceKey!.StartsWith("Inventory:", StringComparison.Ordinal) && Guid.TryParse(x.SourceKey[10..], out _))
            .Select(x => new DeliveryInventoryHold(Guid.Parse(x.SourceKey![10..]), x.ProductId, x.WarehouseId, x.Quantity)).ToList();
        if (includeTentatives)
            result.AddRange(await (from allocation in db.AllocationRecords
                join line in db.SalesOrderLineRecords on allocation.SalesOrderLineId equals line.Id
                join order in db.SalesOrderRecords on line.SalesOrderId equals order.Id
                where allocation.Status == "Tentative" && (!excludeOrder.HasValue || order.Id != excludeOrder) &&
                    (order.Status == OrderStatuses.AwaitingAllocationApproval || order.Status == OrderStatuses.Quoted)
                select new DeliveryInventoryHold(allocation.BatchId, line.ProductId, allocation.WarehouseId, allocation.AllocatedQuantity)).ToArrayAsync(ct));
        return result.ToArray();
    }
}
