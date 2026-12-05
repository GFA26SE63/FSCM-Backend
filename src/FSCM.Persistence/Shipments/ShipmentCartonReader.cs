using FSCM.Application.Features.QrLabels;
using FSCM.Application.Features.Shipments;
using FSCM.Domain.Entities;
using FSCM.Persistence.DbContexts;
using Microsoft.EntityFrameworkCore;

namespace FSCM.Persistence.Shipments;

public sealed record OrderCartonShipment(Guid Id, Guid WarehouseId, string ShipmentCode);
public sealed record OrderShipmentCarton(Guid Id, Guid ShipmentId, Guid WarehouseId, string CartonId,
    decimal Quantity, string Sku, string ProductName, string DocumentCode, DateTimeOffset? ScannedAt);
public sealed record OrderShipmentCartonsResult(IReadOnlyCollection<OrderCartonShipment> Shipments,
    IReadOnlyCollection<OrderShipmentCarton> Cartons);

public static class ShipmentCartonReader
{
    public static async Task<OrderShipmentCartonsResult> ReadAsync(
        AppDbContext db, IShipmentStore store, IQueryable<Shipment> scopedShipments, Guid orderId, CancellationToken ct)
    {
        var shipments = await scopedShipments.Where(s => s.SalesOrderId == orderId).ToArrayAsync(ct);
        var rows = new List<OrderShipmentCarton>();
        foreach (var shipment in shipments)
        {
            if (!shipment.PickingListId.HasValue)
            {
                // Replacement/redelivery shipments have no picking list. Read
                // their own issue history, even after cartons are received or
                // returned; current label status/quantity is not an issue snapshot.
                var issued = await (
                    from history in db.QrLabelEventRecords.AsNoTracking()
                    join label in db.BatchQrLabelRecords.AsNoTracking() on history.BatchQrLabelId equals label.Id
                    join batch in db.BatchRecords.AsNoTracking() on label.BatchId equals batch.Id
                    join line in db.SalesOrderLineRecords.AsNoTracking() on batch.ProductId equals line.ProductId
                    where history.EventType == QrLabelEventTypes.Issued && history.ReferenceCode == shipment.ShipmentCode &&
                        history.WarehouseId == shipment.WarehouseId && line.SalesOrderId == orderId
                    select new OrderShipmentCarton(label.Id, shipment.Id, shipment.WarehouseId, label.QrCode,
                        history.Quantity, line.SkuSnapshot, line.ProductNameSnapshot, shipment.ShipmentCode, history.OccurredAt))
                    .ToArrayAsync(ct);
                rows.AddRange(issued.GroupBy(row => row.Id)
                    .Select(group => group.OrderByDescending(row => row.ScannedAt).First()));
                continue;
            }
            var pickingId = shipment.PickingListId.Value;
            var isBeforeIssue = shipment.IssuedAt is null && shipment.DispatchedAt is null;
            var documentRows = await (
                from line in db.WarehouseDocumentLines.AsNoTracking()
                join doc in db.WarehouseDocuments.AsNoTracking() on line.DocumentId equals doc.Id
                join carton in db.WarehouseDocumentCartons.AsNoTracking() on new { LineId = line.Id, DocumentId = doc.Id }
                    equals new { carton.LineId, carton.DocumentId }
                where line.SalesOrderId == orderId && line.PickingListId == pickingId && doc.WarehouseId == shipment.WarehouseId &&
                    doc.Reason == "Order" && ((doc.Kind == "Issue" && doc.Status == "Posted") ||
                        (isBeforeIssue && carton.ScannedAt.HasValue && ((doc.Kind == "Picking" && doc.Status != "Cancelled") ||
                            (doc.Kind == "Issue" && doc.Status == "Prepared"))))
                select new { Posted = doc.Kind == "Issue" && doc.Status == "Posted", Row = new OrderShipmentCarton(carton.Id, shipment.Id, shipment.WarehouseId,
                    carton.CartonId, 1m, line.Sku, line.ProductName, doc.Code, carton.ScannedAt) })
                .ToArrayAsync(ct);
            if (documentRows.Length > 0)
            {
                // Posted issue snapshots take precedence over their source picking scans.
                var hasPosted = documentRows.Any(x => x.Posted);
                rows.AddRange(documentRows.Where(x => x.Posted == hasPosted).Select(x => x.Row));
                continue;
            }

            // Older shipments use the same label history as the shipment receipt workflow.
            if (await store.IsDocumentControlledPickingAsync(pickingId, ct)) continue;
            var labels = await store.ListLabelsAsync(shipment.Id, false, ct);
            if (labels.Count == 0) continue;
            var pickingCode = await db.PickingListRecords.AsNoTracking().Where(p => p.Id == pickingId)
                .Select(p => p.PickingCode).SingleAsync(ct);
            var items = await (
                from item in db.PickingItemRecords.AsNoTracking()
                join allocation in db.AllocationRecords.AsNoTracking() on item.AllocationId equals allocation.Id
                join line in db.SalesOrderLineRecords.AsNoTracking() on allocation.SalesOrderLineId equals line.Id
                where item.PickingListId == pickingId && line.SalesOrderId == orderId
                orderby line.LineNumber
                select new { item.SourceBatchId, line.SkuSnapshot, line.ProductNameSnapshot }).ToArrayAsync(ct);
            var byBatch = items.ToLookup(x => x.SourceBatchId);
            var labelIds = labels.Select(x => x.Label.Id).ToArray();
            var scans = await db.QrLabelEventRecords.AsNoTracking()
                .Where(x => labelIds.Contains(x.BatchQrLabelId) && x.WarehouseId == shipment.WarehouseId &&
                    x.EventType == QrLabelEventTypes.Picked && x.ReferenceCode == pickingCode)
                .GroupBy(x => x.BatchQrLabelId).Select(g => new { Id = g.Key, At = g.Max(x => x.OccurredAt) })
                .ToDictionaryAsync(x => x.Id, x => (DateTimeOffset?)x.At, ct);
            foreach (var (label, batchId) in labels)
            {
                var item = byBatch[batchId].FirstOrDefault();
                if (item is null) continue;
                rows.Add(new(label.Id, shipment.Id, shipment.WarehouseId, label.QrCode, label.Quantity,
                    item.SkuSnapshot, item.ProductNameSnapshot, pickingCode, scans.GetValueOrDefault(label.Id)));
            }
        }
        return new(shipments.Select(s => new OrderCartonShipment(s.Id, s.WarehouseId, s.ShipmentCode)).ToArray(), rows);
    }
}
