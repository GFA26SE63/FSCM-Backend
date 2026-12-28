using System.Text.Json;
using FSCM.Application.Features.Picking;
using FSCM.Application.Features.QrLabels;
using FSCM.Domain.Entities;
using FSCM.Persistence.QrLabels;
using FSCM.Persistence.Shipments;
using Microsoft.EntityFrameworkCore;

namespace FSCM.Persistence.WarehouseWork;

public sealed partial class WarehouseWorkService
{
    private async Task<HashSet<Guid>> FindReturnLabelIdsAsync(Guid? selected, Guid[] candidates, CancellationToken ct)
    {
        if (selected is null) return candidates.ToHashSet();
        var reachable = new HashSet<Guid> { selected.Value };
        var frontier = new[] { selected.Value };
        while (frontier.Length != 0)
        {
            frontier = (await db.BatchQrLabelRecords.AsNoTracking().Where(row => row.ParentLabelId.HasValue &&
                frontier.Contains(row.ParentLabelId.Value)).Select(row => row.Id).ToArrayAsync(ct)).Where(reachable.Add).ToArray();
        }
        reachable.IntersectWith(candidates);
        return reachable;
    }

    private async Task<WarehouseReturnCarton[]> ApplyClaimReturnCartonAsync(WarehouseReturnReceipt receipt,
        WarehouseReturnCarton carton, BatchQrLabel label, string orderCode, Guid actor, DateTimeOffset now, CancellationToken ct)
    {
        var claimId = await ReturnClaimIdAsync(receipt, ct);
        var claim = await db.ReceiptDiscrepancyRecords.AsNoTracking().SingleAsync(row => row.Id == claimId, ct);
        var item = await db.ReceiptDiscrepancyItemRecords.AsNoTracking().SingleAsync(row => row.ReceiptDiscrepancyId == claim.Id, ct);
        var shipment = await db.ShipmentRecords.AsNoTracking().SingleAsync(row => row.Id == receipt.ShipmentId, ct);
        var quantity = carton.InspectedQuantity ?? carton.Quantity;
        var quarantine = carton.Disposition == QuarantinedReturn ? quantity : carton.QuarantineQuantity ?? 0;
        RedeliveryAllocation[]? slices = null;
        if (shipment.RetryOfShipmentId is { } rootId)
        {
            var root = await db.ShipmentRecords.AsNoTracking().SingleAsync(row => row.Id == rootId, ct);
            var trace = await RedeliveryAllocations.ReadAsync(db, root, ct);
            slices = (await trace.ClaimableLabelsAsync(db, shipment.Id, claim.ReceiptConfirmationId, ct))
                .Where(row => row.Label.Id == label.Id).Select(row => row.Allocation).ToArray();
            if (slices.Where(row => row.AllocationId == item.AllocationId).Sum(row => row.Quantity) < quantity)
                throw PickingOperationException.Conflict("Số nhận vượt phần tem thuộc phân bổ giá đã duyệt.");
        }
        var result = new List<WarehouseReturnCarton>();
        var source = label;
        var scanner = new QrLabelStore(db);
        foreach (var (count, disposition) in new[] { (quantity - quarantine, AcceptedReturn), (quarantine, QuarantinedReturn) })
        {
            if (count == 0) continue;
            var returned = source;
            if (count < source.Quantity)
            {
                var original = source;
                var split = QrLabelSplit.Create(original, count, await scanner.NextQrCodeAsync(ct),
                    await scanner.NextQrCodeAsync(ct), QrLabelStatuses.Delivered, now, QrLabelStatuses.Delivered);
                returned = split.Taken;
                source = split.Replacement;
                db.BatchQrLabelRecords.AddRange(returned, source);
                RecordReturnEvent(receipt, original, actor, now, QrLabelEventTypes.Split, QrLabelStatuses.Delivered,
                    QrLabelStatuses.Split, orderCode, $"Tách {returned.QrCode} và {source.QrCode}");
            }
            var next = disposition == AcceptedReturn ? QrLabelStatuses.Available : QuarantinedReturn;
            RecordReturnEvent(receipt, returned, actor, now, QrLabelEventTypes.Received, QrLabelStatuses.Delivered, next,
                receipt.Code, carton.Note);
            returned.Status = next;
            returned.Version++;
            returned.UpdatedAt = now;
            result.Add(new(returned.Id, returned.BatchId, returned.QrCode, returned.Quantity, disposition, carton.Note,
                disposition == QuarantinedReturn ? carton.Location : null, Posted: true, SourceQrCode: label.QrCode));
        }
        if (quantity < label.Quantity)
        {
            db.ReceiptConfirmationQrLabelRecords.Add(new ReceiptConfirmationQrLabel
            {
                Id = Guid.NewGuid(), ReceiptConfirmationId = claim.ReceiptConfirmationId, BatchQrLabelId = source.Id, ScannedAt = now
            });
            var evt = RecordReturnEvent(receipt, source, actor, now, QrLabelEventTypes.RetailerReceived, QrLabelStatuses.Delivered,
                QrLabelStatuses.Delivered, orderCode, $"Phần còn tại retailer sau khi tách {label.QrCode}");
            if (slices is not null)
            {
                var remaining = slices.Select(slice => slice.AllocationId == item.AllocationId
                    ? slice with { Quantity = slice.Quantity - quantity } : slice).Where(slice => slice.Quantity > 0).ToArray();
                evt.RedeliveryTraceJson = JsonSerializer.Serialize(new RedeliveryIssueTrace(source.BatchId, remaining));
            }
            var remainder = new WarehouseReturnCarton(source.Id, source.BatchId, source.QrCode, source.Quantity, SourceQrCode: label.QrCode);
            result.Add(remainder);
            var pending = await ReturnReceipts.Where(row => row.ShipmentId == shipment.Id && row.Id != receipt.Id &&
                (row.SourceKind == ClaimReturn || row.SourceKind == ClaimSupplement) &&
                (row.Status == "Open" || row.Status == "Collected" || row.Status == AwaitingSupplement) &&
                // Posting a supplement rewrites its own original separately.
                !ReturnSupplements.Any(link => link.OriginalReceiptId == row.Id && link.SupplementReceiptId == receipt.Id)).ToArrayAsync(ct);
            foreach (var other in pending)
            {
                var rows = ReadReturnCartons(other);
                if (!rows.Any(row => row.LabelId == label.Id && !row.Posted)) continue;
                other.CartonsJson = JsonSerializer.Serialize(rows.Select(row => row.LabelId == label.Id && !row.Posted ? remainder : row));
                other.Version++;
            }
        }
        return [.. result];
    }

    private QrLabelEvent RecordReturnEvent(WarehouseReturnReceipt receipt, BatchQrLabel label, Guid actor, DateTimeOffset now,
        string eventType, string from, string to, string reference, string? note)
    {
        var evt = new QrLabelEvent
        {
            Id = Guid.NewGuid(), BatchQrLabelId = label.Id, WarehouseId = receipt.WarehouseId, PerformedByUserId = actor,
            OperationKey = $"whret:{receipt.Id:N}:{label.Id:N}:{eventType}", EventType = eventType,
            FromStatus = from, ToStatus = to, Quantity = label.Quantity, ReferenceCode = reference, Note = note, OccurredAt = now
        };
        db.QrLabelEventRecords.Add(evt);
        return evt;
    }
}
