using FSCM.Application.Features.Complaints;
using FSCM.Application.Features.Deliveries;
using FSCM.Domain.Entities;
using FSCM.Persistence.Shipments;
using Microsoft.EntityFrameworkCore;

namespace FSCM.Persistence.Complaints;

public sealed partial class ComplaintStore
{
    private sealed record ClaimTarget(ComplaintTarget Target, Guid BatchId, decimal AllocationQuantity,
        Guid? LabelId = null);

    private async Task<ClaimTarget[]> RedeliveryTargetsAsync(Guid orderId, Guid? shipmentId, DateTimeOffset minReceivedAt, CancellationToken ct)
    {
        var receipts = await (from receipt in db.ReceiptConfirmationRecords.AsNoTracking()
                              join child in db.ShipmentRecords.AsNoTracking() on receipt.ShipmentId equals child.Id
                              join root in db.ShipmentRecords.AsNoTracking() on child.RetryOfShipmentId equals root.Id
                              where child.SalesOrderId == orderId && root.SalesOrderId == orderId &&
                                  receipt.Status == ReceiptConfirmationStatuses.Confirmed && receipt.ConfirmedAt >= minReceivedAt &&
                                  (!shipmentId.HasValue || child.Id == shipmentId)
                              select new { Receipt = receipt, child.ShipmentCode, ChildId = child.Id, Root = root }).ToArrayAsync(ct);
        if (receipts.Length == 0) return [];
        var productRows = await db.SalesOrderLineRecords.AsNoTracking().Where(line => line.SalesOrderId == orderId)
            .Select(line => new { line.ProductId, line.SkuSnapshot, line.ProductNameSnapshot }).ToDictionaryAsync(line => line.ProductId, ct);
        var targets = new List<ClaimTarget>();
        foreach (var group in receipts.GroupBy(row => row.Root.Id))
        {
            var allocations = await RedeliveryAllocations.ReadAsync(db, group.First().Root, ct);
            var rates = allocations.Rates.ToDictionary(row => row.AllocationId);
            var children = group.ToDictionary(row => row.ChildId);
            var labels = new List<RedeliveryLabelAllocation>();
            foreach (var child in children.Values)
                labels.AddRange(await allocations.ClaimableLabelsAsync(db, child.ChildId, child.Receipt.Id, ct));
            var confirmed = labels.GroupBy(row => (row.ShipmentId, row.Label.BatchId, row.Allocation.AllocationId, row.Label.Id)).ToArray();
            var batchIds = confirmed.Select(row => row.Key.BatchId).Distinct().ToArray();
            var batchCodes = await db.BatchRecords.AsNoTracking().Where(row => batchIds.Contains(row.Id))
                .ToDictionaryAsync(row => row.Id, row => row.BatchCode, ct);
            foreach (var slice in confirmed)
            {
                var child = children[slice.Key.ShipmentId];
                var rate = rates[slice.Key.AllocationId];
                var product = productRows[rate.ProductId];
                var quantity = slice.Sum(row => row.Allocation.Quantity);
                var target = new ComplaintTarget(child.ChildId, child.ShipmentCode, rate.AllocationId, product.SkuSnapshot,
                    product.ProductNameSnapshot, batchCodes[slice.Key.BatchId], slice.Min(row => row.Label.Code)!, quantity,
                    quantity, ClaimDeadline: child.Receipt.ConfirmedAt, IsRedelivery: true)
                {
                    CartonCodes = quantity == 1 && slice.First().Label.Quantity == 1 ? [slice.First().Label.Code] : [],
                    AllowsManualQuantity = slice.First().Label.Quantity > 1
                };
                targets.Add(new(target, slice.Key.BatchId, rate.AllocatedQuantity,
                    slice.Key.Id));
            }
        }
        return [.. targets];
    }

    private sealed class ClaimBudget
    {
        public Guid? AllocationId { get; init; }
        public Guid? ShipmentId { get; init; }
        public Guid? BatchId { get; init; }
        public Guid? LabelId { get; init; }
        public string[]? CartonCodes { get; init; }
        public string RequestType { get; init; } = "";
        public bool RequiresCollection { get; init; }
        public decimal Quantity { get; init; }
        public decimal AdjustmentAmount { get; init; }
    }

    private IQueryable<ClaimBudget> ClaimBudgets(Guid? excludeId = null) =>
        from d in db.ReceiptDiscrepancyRecords
        join i in ReadItems() on d.Id equals i.ReceiptDiscrepancyId
        where (!excludeId.HasValue || d.Id != excludeId) && d.Status != "Rejected" && d.Status != "Cancelled"
            && !db.AuditLogRecords.Any(a => a.EntityName == nameof(ReceiptDiscrepancy) && a.EntityId == d.Id && a.Action == PodClaimOrigin.AuditAction)
        select new ClaimBudget
        {
            AllocationId = i.AllocationId, ShipmentId = i.ShipmentId, BatchId = i.BatchId, LabelId = i.BatchQrLabelId,
            CartonCodes = i.CartonCodes, RequestType = d.RequestType, RequiresCollection = d.RequiresCollection, AdjustmentAmount = i.AdjustmentAmount,
            Quantity = d.ResolutionType == "Replacement" && (d.Status == "Approved" || d.ZeroCollectionWaived)
                ? d.ApprovedQuantity ?? d.RequestedQuantity
                : d.HandledQuantity ?? d.ApprovedQuantity ?? d.RequestedQuantity
        };
}
