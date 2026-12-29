using FSCM.Application.Features.Inventory;
using FSCM.Application.Features.Orders;
using FSCM.Application.Features.ProductionPlanning;
using FSCM.Domain.Entities;
using FSCM.Persistence.DbContexts;
using Microsoft.EntityFrameworkCore;

namespace FSCM.Persistence.ProductionPlanning;

public sealed class ProductionDemandReader(AppDbContext db) : IProductionDemandReader
{
    private const int VietnamHours = 7;

    private static DateTimeOffset MidnightUtc(DateOnly date) =>
        new DateTimeOffset(date.ToDateTime(TimeOnly.MinValue), TimeSpan.FromHours(VietnamHours)).ToUniversalTime();

    public async Task<ProductionDemand[]> ReadAsync(DateOnly start, DateOnly endExclusive, CancellationToken ct,
        Guid? productId = null, Guid? warehouseId = null, DateTimeOffset? lockedAt = null)
    {
        var since = MidnightUtc(start);
        var until = MidnightUtc(endExclusive);
        var lockUtc = lockedAt?.ToUniversalTime();

        // Quantities are already in cartons. A line can span warehouses and batches, so
        // counting the full ordered quantity for each allocation would inflate demand.
        var current = from a in db.AllocationRecords
                      where a.AllocatedQuantity > 0 &&
                            (a.Status == AllocationInventoryStatuses.Reserved || a.Status == AllocationInventoryStatuses.Issued)
                      where !lockUtc.HasValue || a.CreatedAt < lockUtc.Value
                      // Stopping a backorder can release its hold without updating the allocation.
                      where !db.ReservationRecords.Any(r => r.AllocationId == a.Id &&
                          (r.Status == ReservationStatuses.Released || r.Status == ReservationStatuses.Expired))
                      select new { a.SalesOrderLineId, a.WarehouseId, Cartons = a.AllocatedQuantity };

        // Older orders placed holds against wave allocations. Ignore simulations and
        // prefer the current ledger when a line is present in both.
        var legacy = from a in db.AllocationRunAllocationRecords
                     join l in db.AllocationRunLineRecords on a.AllocationRunLineId equals l.Id
                     join r in db.ReservationRecords on a.Id equals r.AllocationRunAllocationId
                     where a.Quantity > 0 && (r.Status == ReservationStatuses.Active || r.Status == ReservationStatuses.Consumed)
                     where !lockUtc.HasValue || (a.CreatedAt < lockUtc.Value && r.ReservedAt < lockUtc.Value)
                     where !current.Any(c => c.SalesOrderLineId == l.SalesOrderLineId)
                     select new { l.SalesOrderLineId, a.WarehouseId, Cartons = a.Quantity };

        var demand =
            from o in db.SalesOrderRecords
            // A demand SO can stay open while its DOs ship. Count it once per SKU and warehouse
            // at the time the customer ordered, even if later DOs were created in other months.
            join root in db.SalesOrderRecords on (o.ParentSalesOrderId ?? o.Id) equals root.Id
            where !o.IsDemandOrder && root.ParentSalesOrderId == null && root.Status != OrderStatuses.Withdrawn
            where root.AcceptedAt >= since && root.AcceptedAt < until
            where !lockUtc.HasValue || (root.AcceptedAt < lockUtc.Value && o.AcceptedAt < lockUtc.Value)
            where o.Status == OrderStatuses.ConvertedToPo || o.Status == OrderStatuses.Picking ||
                  o.Status == OrderStatuses.Issued || o.Status == OrderStatuses.Delivering ||
                  o.Status == OrderStatuses.Delivered || o.Status == OrderStatuses.Completed
            join line in db.SalesOrderLineRecords on o.Id equals line.SalesOrderId
            join a in current.Concat(legacy) on line.Id equals a.SalesOrderLineId
            where (!productId.HasValue || line.ProductId == productId) &&
                  (!warehouseId.HasValue || a.WarehouseId == warehouseId)
            group a.Cartons by new { RootId = root.Id, line.ProductId, a.WarehouseId } into g
            select new { g.Key.RootId, g.Key.ProductId, g.Key.WarehouseId, Cartons = g.Sum() };

        // Aggregate before joining metadata. The row count and quantity come from
        // exactly the same per-SO contributions exposed to planners.
        var entries =
            from d in demand
            join root in db.SalesOrderRecords on d.RootId equals root.Id
            join p in db.ProductRecords on d.ProductId equals p.Id
            join w in db.WarehouseRecords on d.WarehouseId equals w.Id
            // A historical pair may have been deactivated after the run.
            where (productId.HasValue || p.Status == ProductStatuses.Published) && (warehouseId.HasValue || w.IsActive)
            join retailer in db.RetailerRecords on root.RetailerId equals retailer.Id into retailers
            from retailer in retailers.DefaultIfEmpty()
            join area in db.RegionRecords on retailer.RegionId equals area.Id into areas
            from area in areas.DefaultIfEmpty()
            orderby root.AcceptedAt descending, root.OrderCode, root.Id
            select new
            {
                d.ProductId, p.Sku, ProductName = p.Name, d.WarehouseId, w.Code, WarehouseName = w.Name,
                root.Id, root.OrderCode, root.AcceptedAt, root.RetailerCodeSnapshot, root.RetailerNameSnapshot,
                RetailerCode = retailer.Code, RetailerName = retailer.Name, Region = area.Name, d.Cartons
            };

        var rows = await entries.ToArrayAsync(ct);
        return rows.GroupBy(row =>
        {
            var local = row.AcceptedAt.UtcDateTime.AddHours(VietnamHours);
            return new { Month = new DateOnly(local.Year, local.Month, 1), row.ProductId, row.Sku, row.ProductName,
                row.WarehouseId, row.Code, row.WarehouseName };
        }).OrderBy(g => g.Key.Month).ThenBy(g => g.Key.Sku).ThenBy(g => g.Key.Code)
            .Select(g => new ProductionDemand(g.Key.Month, g.Key.ProductId, g.Key.Sku, g.Key.ProductName,
                g.Key.WarehouseId, g.Key.Code, g.Key.WarehouseName, g.Count(), g.Sum(x => x.Cartons),
                g.Select(x => new ProductionSourceOrder(x.Id, x.OrderCode, x.AcceptedAt,
                    string.IsNullOrWhiteSpace(x.RetailerCodeSnapshot) ? x.RetailerCode : x.RetailerCodeSnapshot,
                    string.IsNullOrWhiteSpace(x.RetailerNameSnapshot) ? x.RetailerName : x.RetailerNameSnapshot,
                    x.Region, x.Cartons)).ToArray()))
            .ToArray();
    }
}
