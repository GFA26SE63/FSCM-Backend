using FSCM.Application.Features.Shipments;
using FSCM.Application.Features.Orders;
using FSCM.Application.Features.Payments;
using FSCM.Domain.Authorization;
using FSCM.Domain.Entities;
using FSCM.Persistence.DbContexts;
using Microsoft.EntityFrameworkCore;

namespace FSCM.Persistence.Shipments;

public sealed class ShipmentDispatchReadStore(AppDbContext db) : IShipmentDispatchReadStore
{
    public async Task<IReadOnlyCollection<DispatchPickingRead>> ListPickingAsync(Guid actor, string role, CancellationToken ct, Guid? orderId = null)
    {
        var lists = db.PickingListRecords.AsNoTracking().AsQueryable();
        if (role is not (SystemRoles.Admin or SystemRoles.Operator))
            lists = lists.Where(l => ReportingScopeQueries.ManagedWarehouses(db, actor).Any(w => w.Id == l.WarehouseId));
        var headers = await (from list in lists
            join po in db.PurchaseOrderRecords on list.PurchaseOrderId equals po.Id
            where !orderId.HasValue || (list.ExecutionOrderId ?? po.SalesOrderId) == orderId.Value
            orderby list.CreatedAt descending, list.Id
            select new { list.Id, OrderId = list.ExecutionOrderId ?? po.SalesOrderId, list.WarehouseId }).ToArrayAsync(ct);
        var ids = headers.Select(h => h.Id).ToArray();
        var items = await (from item in db.PickingItemRecords.AsNoTracking()
            join allocation in db.AllocationRecords on item.AllocationId equals allocation.Id
            join line in db.SalesOrderLineRecords on allocation.SalesOrderLineId equals line.Id
            where ids.Contains(item.PickingListId)
            select new { item.PickingListId, Sku = line.SkuSnapshot, ProductName = line.ProductNameSnapshot, item.RequestedQuantity }).ToArrayAsync(ct);
        var byList = items.ToLookup(i => i.PickingListId);
        return headers.Select(h => new DispatchPickingRead(h.Id, h.OrderId, h.WarehouseId,
            byList[h.Id].Select(i => new DispatchPickingItem(i.Sku, i.ProductName, i.RequestedQuantity)).ToArray())).ToArray();
    }

    public async Task<DeliveryDispatchPage> PageAsync(DeliveryDispatchPageInput input, Guid actor, string role, CancellationToken ct)
    {
        var managed = ReportingScopeQueries.ManagedWarehouses(db, actor).Select(w => w.Id);
        var parts = db.ShipmentRecords.AsNoTracking()
            .Where(s => s.ReplacementCaseId == null && s.RetryOfShipmentId == null);
        var picking = from list in db.PickingListRecords.AsNoTracking()
                      join purchase in db.PurchaseOrderRecords on list.PurchaseOrderId equals purchase.Id
                      select new { SalesOrderId = list.ExecutionOrderId ?? purchase.SalesOrderId, list.WarehouseId };
        var candidatePicking = role is SystemRoles.Admin or SystemRoles.Operator
            ? picking : picking.Where(p => managed.Contains(p.WarehouseId));
        if (role == SystemRoles.WarehouseKeeper)
        {
            parts = parts.Where(s => managed.Contains(s.WarehouseId));
            picking = candidatePicking;
        }

        var orders = from order in ReportingScopeQueries.ShipmentOrders(db, actor, role)
                     where candidatePicking.Any(p => p.SalesOrderId == order.Id)
                     let uncovered = picking.Any(p => p.SalesOrderId == order.Id &&
                         !parts.Any(s => s.SalesOrderId == order.Id && s.WarehouseId == p.WarehouseId))
                     // Same order-wide history rule as OrderShipmentReadinessResult.IsHistory.
                     let history = !uncovered && !parts.Any(s => s.SalesOrderId == order.Id &&
                         s.Status != ShipmentStatuses.Received && s.Status != ShipmentStatuses.ClosedUndelivered &&
                         !(s.Status == ShipmentStatuses.Exception && (!s.DispatchedAt.HasValue || s.ReceivedAt.HasValue)))
                     select new { Order = order, Uncovered = uncovered, History = history };

        var query = from order in orders
                    join part in parts on order.Order.Id equals part.SalesOrderId
                    join warehouse in db.WarehouseRecords on part.WarehouseId equals warehouse.Id
                    where (order.History || part.Status == ShipmentStatuses.Received) == input.History
                    select new { order.Order, order.Uncovered, Part = part, Warehouse = warehouse };

        if (input.WarehouseId is { } warehouseId)
            query = query.Where(r => r.Warehouse.Id == warehouseId);
        if (input.RegionId is { } regionId)
            query = query.Where(r => r.Warehouse.RegionId == regionId);
        if (input.Search?.Trim() is { Length: > 0 } search)
        {
            var pattern = "%" + search.Replace(@"\", @"\\").Replace("%", @"\%").Replace("_", @"\_") + "%";
            query = query.Where(r => EF.Functions.ILike(
                r.Order.OrderCode + " " + r.Part.ShipmentCode + " " + r.Warehouse.Code + " " + r.Warehouse.Name,
                pattern, @"\"));
        }

        if (input.Status is DeliveryDispatchFilter.Ready or DeliveryDispatchFilter.Held)
        {
            // Only Ready parts need the order-wide readiness rule from ComposeReadiness.
            var ready = query.Where(r => r.Part.Status == ShipmentStatuses.Ready && !r.Uncovered &&
                !parts.Any(s => s.SalesOrderId == r.Order.Id &&
                    (s.Status == ShipmentStatuses.WaitingToPick || s.Status == ShipmentStatuses.Exception)) &&
                (r.Order.PaymentMethod != OrderPaymentMethods.Prepaid ||
                 db.PaymentRecords.Any(p => p.SalesOrderId == r.Order.Id && p.Status == PaymentStatuses.Paid)));
            query = input.Status == DeliveryDispatchFilter.Ready ? ready : query.Where(r =>
                r.Part.Status == ShipmentStatuses.WaitingToPick || r.Part.Status == ShipmentStatuses.Exception ||
                (r.Part.Status == ShipmentStatuses.Ready && !ready.Any(readyRow => readyRow.Part.Id == r.Part.Id)));
        }
        else if (input.Status == DeliveryDispatchFilter.Left)
        {
            query = query.Where(r => r.Part.Status == ShipmentStatuses.Issued ||
                r.Part.Status == ShipmentStatuses.Delivering || r.Part.Status == ShipmentStatuses.Received);
        }
        else if (input.Status is { } exactStatus)
        {
            var status = exactStatus.ToString();
            query = query.Where(r => r.Part.Status == status);
        }

        var total = await query.CountAsync(ct);
        var page = Math.Min(input.Page, Math.Max(1, (int)Math.Ceiling((double)total / input.Size)));
        var ordered = input.Oldest ? query.OrderBy(r => r.Order.CreatedAt) : query.OrderByDescending(r => r.Order.CreatedAt);
        var rows = await ordered.ThenBy(r => r.Order.OrderCode).ThenBy(r => r.Order.Id)
            .ThenBy(r => r.Warehouse.Code).ThenBy(r => r.Part.Id)
            .Skip((page - 1) * input.Size).Take(input.Size)
            .Select(r => new DeliveryDispatchRow(r.Part.Id, r.Part.ShipmentCode, r.Order.Id, r.Order.OrderCode,
                r.Order.CreatedAt, r.Warehouse.Name, r.Part.Status, r.Part.AssignedAt)).ToArrayAsync(ct);
        return new DeliveryDispatchPage(rows, total, page);
    }

    public async Task<TransferDispatchPage> TransferPageAsync(TransferDispatchPageInput input,
        IQueryable<WarehouseTransfer> transfers, CancellationToken ct)
    {
        var query = transfers.Where(t => (t.Status == "Received" || t.Status == "Rejected") == input.History);
        if (input.SourceWarehouseId is { } sourceId)
            query = query.Where(t => t.SourceWarehouseId == sourceId);
        if (input.DestinationWarehouseId is { } destinationId)
            query = query.Where(t => t.DestinationWarehouseId == destinationId);
        if (input.SourceRegionId is { } sourceRegion)
            query = query.Where(t => db.WarehouseRecords.Any(w => w.Id == t.SourceWarehouseId && w.RegionId == sourceRegion));
        if (input.DestinationRegionId is { } destinationRegion)
            query = query.Where(t => db.WarehouseRecords.Any(w => w.Id == t.DestinationWarehouseId && w.RegionId == destinationRegion));

        if (input.Status is { } status)
        {
            query = status switch
            {
                TransferDispatchFilter.Approved => query.Where(t => t.Status == "Approved" && t.AssignedAt == null),
                TransferDispatchFilter.Assigned => query.Where(t => t.Status == "Assigned" || (t.Status == "Approved" && t.AssignedAt != null)),
                _ => query.Where(t => t.Status == status.ToString())
            };
        }

        if (input.Search?.Trim() is { Length: > 0 } search)
        {
            var pattern = "%" + search.Replace(@"\", @"\\").Replace("%", @"\%").Replace("_", @"\_") + "%";
            query = query.Where(t => EF.Functions.ILike(t.TransferCode, pattern, @"\") ||
                EF.Functions.ILike((t.DriverNameSnapshot ?? "") + " · " + (t.PlateNumberSnapshot ?? ""), pattern, @"\") ||
                db.WarehouseRecords.Any(w => (w.Id == t.SourceWarehouseId || w.Id == t.DestinationWarehouseId) &&
                    EF.Functions.ILike(w.Name, pattern, @"\")));
        }

        var total = await query.CountAsync(ct);
        var page = Math.Min(input.Page, Math.Max(1, (int)Math.Ceiling((double)total / input.Size)));
        var ordered = input.Oldest ? query.OrderBy(t => t.RequestedAt) : query.OrderByDescending(t => t.RequestedAt);
        var rows = await ordered.ThenByDescending(t => t.Id).Skip((page - 1) * input.Size).Take(input.Size)
            .Select(t => new TransferDispatchRow(t.Id, t.SourceIssueDocumentId, t.TransferCode,
                t.SourceWarehouseId, t.DestinationWarehouseId, t.Status, t.Version, t.RequestedAt,
                t.AssignedAt, t.ReceivedAt, t.DriverNameSnapshot, t.PlateNumberSnapshot)).ToArrayAsync(ct);
        return new TransferDispatchPage(rows, total, page);
    }

    public async Task<IReadOnlyCollection<ShipmentReadinessSnapshot>> ReadAsync(Guid[] orderIds, Guid actor, string role, CancellationToken ct)
    {
        var orders = await ReportingScopeQueries.ShipmentOrders(db, actor, role).Where(o => orderIds.Contains(o.Id)).ToArrayAsync(ct);
        var ids = orders.Select(o => o.Id).ToArray();
        if (ids.Length == 0) return [];
        var managed = ReportingScopeQueries.ManagedWarehouses(db, actor).Select(w => w.Id);
        var parts = await (from part in db.ShipmentRecords.AsNoTracking()
            join warehouse in db.WarehouseRecords on part.WarehouseId equals warehouse.Id
            where part.ReplacementCaseId == null && part.RetryOfShipmentId == null && ids.Contains(part.SalesOrderId) && (role != SystemRoles.WarehouseKeeper || managed.Contains(part.WarehouseId))
            select new { part.SalesOrderId, Part = new ShipmentReadinessPartResult(part.Id, part.ShipmentCode,
                warehouse.Id, warehouse.Code, part.Status, part.ExceptionReason,
                part.DispatchedAt.HasValue && !part.ReceivedAt.HasValue, part.PickingListId, part.BackorderPart) }).ToArrayAsync(ct);
        var expected = await (from list in db.PickingListRecords.AsNoTracking()
            join po in db.PurchaseOrderRecords on list.PurchaseOrderId equals po.Id
            join warehouse in db.WarehouseRecords on list.WarehouseId equals warehouse.Id
            where ids.Contains(list.ExecutionOrderId ?? po.SalesOrderId) && (role != SystemRoles.WarehouseKeeper || managed.Contains(list.WarehouseId))
            select new { SalesOrderId = list.ExecutionOrderId ?? po.SalesOrderId, list.WarehouseId, WarehouseCode = warehouse.Code, list.PickingCode, list.Status })
            .Distinct().ToArrayAsync(ct);
        var payments = await db.PaymentRecords.AsNoTracking().Where(p => ids.Contains(p.SalesOrderId))
            .Select(p => new { p.SalesOrderId, p.Status }).ToDictionaryAsync(p => p.SalesOrderId, p => p.Status, ct);
        var partsByOrder = parts.ToLookup(p => p.SalesOrderId, p => p.Part);
        var expectedByOrder = expected.ToLookup(p => p.SalesOrderId,
            p => new ExpectedWarehousePart(p.WarehouseId, p.WarehouseCode, p.PickingCode, p.Status));
        return orders.Select(o => new ShipmentReadinessSnapshot(o, partsByOrder[o.Id].ToArray(),
            expectedByOrder[o.Id].ToArray(), payments.GetValueOrDefault(o.Id))).ToArray();
    }
}
