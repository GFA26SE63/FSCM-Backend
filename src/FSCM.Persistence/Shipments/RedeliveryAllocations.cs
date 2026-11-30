using System.Text.Json;
using FSCM.Application.Features.QrLabels;
using FSCM.Domain.Entities;
using FSCM.Persistence.DbContexts;
using Microsoft.EntityFrameworkCore;

namespace FSCM.Persistence.Shipments;

internal sealed record RedeliveryRate(Guid AllocationId, Guid ProductId, Guid SourceBatchId,
    decimal AllocatedQuantity, decimal PendingQuantity);

internal sealed record RedeliveryAllocation(Guid AllocationId, decimal Quantity);
internal sealed record RedeliveryIssueTrace(Guid BatchId, RedeliveryAllocation[] Allocations);
internal sealed record RedeliveryLabel(Guid Id, Guid ProductId, Guid BatchId, string Code, decimal Quantity);
internal sealed record RedeliveryLabelAllocation(Guid ShipmentId, RedeliveryLabel Label, RedeliveryAllocation Allocation, bool Received);

internal sealed class RedeliveryAllocations(RedeliveryRate[] rates, List<RedeliveryLabelAllocation> labels)
{
    internal RedeliveryRate[] Rates { get; } = rates;
    internal List<RedeliveryLabelAllocation> Labels { get; } = labels;

    internal static async Task<RedeliveryAllocations> ReadAsync(AppDbContext db, Shipment root, CancellationToken ct)
    {
        var accepted = AcceptedOutcome(root).ToLookup(row => row.BatchId);
        var original = await (from pick in db.PickingItemRecords.AsNoTracking()
                              join allocation in db.AllocationRecords.AsNoTracking() on pick.AllocationId equals allocation.Id
                              join line in db.SalesOrderLineRecords.AsNoTracking() on allocation.SalesOrderLineId equals line.Id
                              where pick.PickingListId == root.PickingListId && line.SalesOrderId == root.SalesOrderId
                              orderby line.LineNumber, pick.SourceBatchId, allocation.AllocationSequence, allocation.Id
                              select new { allocation.Id, line.ProductId, pick.SourceBatchId, allocation.AllocatedQuantity,
                                  pick.PickedQuantity }).ToArrayAsync(ct);
        var rates = original.Select(row => new RedeliveryRate(row.Id, row.ProductId, row.SourceBatchId,
            row.AllocatedQuantity, row.PickedQuantity - accepted[row.SourceBatchId].Sum(label => label.Quantity))).ToArray();

        var retries = await db.ShipmentRecords.AsNoTracking().Where(row => row.RetryOfShipmentId == root.Id)
            .OrderBy(row => row.CreatedAt).ThenBy(row => row.Id).ToArrayAsync(ct);
        var result = new RedeliveryAllocations(rates, []);
        if (retries.Length == 0) return result;

        var codes = retries.Select(row => row.ShipmentCode).ToArray();
        var ids = retries.Select(row => row.Id).ToArray();
        var issues = (await (from evt in db.QrLabelEventRecords.AsNoTracking()
                             join label in db.BatchQrLabelRecords.AsNoTracking() on evt.BatchQrLabelId equals label.Id
                             join batch in db.BatchRecords.AsNoTracking() on label.BatchId equals batch.Id
                             where evt.EventType == QrLabelEventTypes.Issued && codes.Contains(evt.ReferenceCode!)
                             select new { evt.ReferenceCode, evt.RedeliveryTraceJson, Label = new RedeliveryLabel(label.Id, batch.ProductId,
                                 label.BatchId, label.QrCode, evt.Quantity) }).ToArrayAsync(ct)).ToLookup(row => row.ReferenceCode);
        var receipts = (await (from receipt in db.ReceiptConfirmationRecords.AsNoTracking()
                               join link in db.ReceiptConfirmationQrLabelRecords.AsNoTracking() on receipt.Id equals link.ReceiptConfirmationId
                               where receipt.ShipmentId.HasValue && ids.Contains(receipt.ShipmentId.Value)
                               select new { receipt.ShipmentId, link.BatchQrLabelId }).ToArrayAsync(ct)).ToLookup(row => row.ShipmentId);

        foreach (var retry in retries)
        {
            var delivered = receipts[retry.Id].Select(row => row.BatchQrLabelId).ToHashSet();
            var outcomes = AcceptedOutcome(retry).ToDictionary(row => row.LabelId);
            delivered.UnionWith(outcomes.Keys);
            var allocated = issues[retry.ShipmentCode].OrderBy(row => row.Label.Code, StringComparer.Ordinal).ToArray();
            var plan = result.Plan(allocated.Select(row => row.Label));
            foreach (var row in allocated)
            {
                var trace = row.RedeliveryTraceJson is null ? null : JsonSerializer.Deserialize<RedeliveryIssueTrace>(row.RedeliveryTraceJson);
                var batchId = trace?.BatchId ?? (outcomes.TryGetValue(row.Label.Id, out var acceptedLabel)
                    ? acceptedLabel.BatchId : row.Label.BatchId);
                foreach (var slice in trace?.Allocations ?? plan.GetValueOrDefault(row.Label.Id) ?? [])
                    result.Labels.Add(new(retry.Id, row.Label with { BatchId = batchId }, slice, delivered.Contains(row.Label.Id)));
            }
        }
        return result;
    }

    internal async Task<RedeliveryLabelAllocation[]> ClaimableLabelsAsync(AppDbContext db, Guid shipmentId, Guid receiptId, CancellationToken ct)
    {
        var originals = Labels.Where(row => row.ShipmentId == shipmentId && row.Received).ToArray();
        var originalIds = originals.Select(row => row.Label.Id).Distinct().ToArray();
        var retired = (await db.BatchQrLabelRecords.AsNoTracking()
            .Where(row => originalIds.Contains(row.Id) && row.Status == QrLabelStatuses.Split)
            .Select(row => row.Id).ToArrayAsync(ct)).ToHashSet();
        var derived = await (from link in db.ReceiptConfirmationQrLabelRecords.AsNoTracking()
                             join label in db.BatchQrLabelRecords.AsNoTracking() on link.BatchQrLabelId equals label.Id
                             join evt in db.QrLabelEventRecords.AsNoTracking() on label.Id equals evt.BatchQrLabelId
                             join batch in db.BatchRecords.AsNoTracking() on label.BatchId equals batch.Id
                             where link.ReceiptConfirmationId == receiptId && label.Status == QrLabelStatuses.Delivered &&
                                 evt.EventType == QrLabelEventTypes.RetailerReceived && evt.RedeliveryTraceJson != null
                             select new { label.Id, label.QrCode, label.Quantity, batch.ProductId, evt.RedeliveryTraceJson }).ToArrayAsync(ct);
        return originals.Where(row => !retired.Contains(row.Label.Id)).Concat(derived.SelectMany(row =>
        {
            var trace = JsonSerializer.Deserialize<RedeliveryIssueTrace>(row.RedeliveryTraceJson!)!;
            var label = new RedeliveryLabel(row.Id, row.ProductId, trace.BatchId, row.QrCode, row.Quantity);
            return trace.Allocations.Select(slice => new RedeliveryLabelAllocation(shipmentId, label, slice, true));
        })).ToArray();
    }

    internal Dictionary<Guid, RedeliveryAllocation[]> Plan(IEnumerable<RedeliveryLabel> labels)
    {
        var delivered = Labels.Where(row => row.Received).GroupBy(row => row.Allocation.AllocationId)
            .ToDictionary(group => group.Key, group => group.Sum(row => row.Allocation.Quantity));
        var remaining = Rates.ToDictionary(row => row.AllocationId, row => row.PendingQuantity - delivered.GetValueOrDefault(row.AllocationId));
        var plan = new Dictionary<Guid, RedeliveryAllocation[]>();
        foreach (var label in labels.OrderBy(row => row.Code, StringComparer.Ordinal))
        {
            var outstanding = label.Quantity;
            var slices = new List<RedeliveryAllocation>();
            foreach (var rate in Rates.Where(row => row.ProductId == label.ProductId && remaining[row.AllocationId] > 0))
            {
                var quantity = Math.Min(remaining[rate.AllocationId], outstanding);
                slices.Add(new(rate.AllocationId, quantity));
                remaining[rate.AllocationId] -= quantity;
                outstanding -= quantity;
                if (outstanding == 0) break;
            }
            if (outstanding != 0) return [];
            plan.Add(label.Id, slices.ToArray());
        }
        return plan;
    }

    private sealed record AcceptedCarton(Guid LabelId, Guid BatchId, decimal Quantity);

    private static AcceptedCarton[] AcceptedOutcome(Shipment part)
    {
        if (part.DeliveryOutcomeJson is null) return [];
        using var log = JsonDocument.Parse(part.DeliveryOutcomeJson);
        return log.RootElement.GetProperty("Attempts").EnumerateArray().SelectMany(attempt => attempt.GetProperty("Cartons").EnumerateArray())
            .Where(carton => carton.GetProperty("Disposition").GetString() == "Accepted")
            .Select(carton => new AcceptedCarton(carton.GetProperty("LabelId").GetGuid(), carton.GetProperty("BatchId").GetGuid(),
                carton.GetProperty("Quantity").GetDecimal()))
            .DistinctBy(carton => carton.LabelId).ToArray();
    }
}
