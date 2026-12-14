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

    public Task<ProductionDemand[]> ReadAsync(DateOnly start, DateOnly endExclusive, CancellationToken ct)
    {
        var since = MidnightUtc(start);
        var until = MidnightUtc(endExclusive);

        // Quantities are already in cartons. A line can span warehouses and batches, so
        // counting the full ordered quantity for each allocation would inflate demand.
        var current = from a in db.AllocationRecords
                      where a.AllocatedQuantity > 0 &&
                            (a.Status == AllocationInventoryStatuses.Reserved || a.Status == AllocationInventoryStatuses.Issued)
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
                     where !current.Any(c => c.SalesOrderLineId == l.SalesOrderLineId)
                     select new { l.SalesOrderLineId, a.WarehouseId, Cartons = a.Quantity };

        var demand =
            from o in db.SalesOrderRecords
            // A demand SO can stay open while its DOs ship. Count it once per SKU and warehouse
            // at the time the customer ordered, even if later DOs were created in other months.
            join root in db.SalesOrderRecords on (o.ParentSalesOrderId ?? o.Id) equals root.Id
            where !o.IsDemandOrder && root.ParentSalesOrderId == null && root.Status != OrderStatuses.Withdrawn
            where root.AcceptedAt >= since && root.AcceptedAt < until
            where o.Status == OrderStatuses.ConvertedToPo || o.Status == OrderStatuses.Picking ||
                  o.Status == OrderStatuses.Issued || o.Status == OrderStatuses.Delivering ||
                  o.Status == OrderStatuses.Delivered || o.Status == OrderStatuses.Completed
            join line in db.SalesOrderLineRecords on o.Id equals line.SalesOrderId
            join p in db.ProductRecords on line.ProductId equals p.Id
            join a in current.Concat(legacy) on line.Id equals a.SalesOrderLineId
            join w in db.WarehouseRecords on a.WarehouseId equals w.Id
            where p.Status == ProductStatuses.Published && w.IsActive
            let local = root.AcceptedAt.UtcDateTime.AddHours(VietnamHours)
            group new { root.Id, a.Cartons } by new
            {
                local.Year, local.Month, line.ProductId, p.Sku, ProductName = p.Name,
                a.WarehouseId, w.Code, WarehouseName = w.Name
            } into g
            orderby g.Key.Year, g.Key.Month, g.Key.Sku, g.Key.Code
            select new ProductionDemand(new DateOnly(g.Key.Year, g.Key.Month, 1),
                g.Key.ProductId, g.Key.Sku, g.Key.ProductName, g.Key.WarehouseId, g.Key.Code, g.Key.WarehouseName,
                g.Select(x => x.Id).Distinct().Count(), g.Sum(x => x.Cartons));

        return demand.ToArrayAsync(ct);
    }
}
