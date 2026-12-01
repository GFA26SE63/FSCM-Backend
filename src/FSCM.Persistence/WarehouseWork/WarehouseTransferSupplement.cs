using FSCM.Application.Features.Picking;
using FSCM.Application.Features.QrLabels;
using FSCM.Domain.Entities;
using Microsoft.EntityFrameworkCore;

namespace FSCM.Persistence.WarehouseWork;

public sealed record TransferReceiptSupplementRequest(
    string CartonCode, string Reason, string? QuarantineLocation = null);

public sealed record TransferReceiptSupplement(
    Guid ReceiptId, string ReceiptCode, string CartonCode, string Disposition, DateTimeOffset PostedAt);

public sealed partial class WarehouseWorkService
{
    private const string TransferSupplementPrefix = "transfer-supplement:";

    public Task<Guid> ReceiveTransferSupplementAsync(Guid id, int version, TransferReceiptSupplementRequest request,
        Guid actor, string role, CancellationToken ct) => Atomic(async () =>
    {
        var original = await Find(id, ct);
        await Access(original.WarehouseId, actor, role, ct);
        if (original is not { Kind: "Receipt", Reason: "Transfer", SourceDocumentId: { } issueId, Status: "Open" or "Posted" })
            throw PickingOperationException.Conflict("Chọn phiếu nhập luân chuyển ban đầu.");
        var code = request.CartonCode?.Trim();
        var reason = request.Reason?.Trim();
        var quarantine = request.QuarantineLocation?.Trim();
        if (string.IsNullOrWhiteSpace(code) || code.Length > 120 || string.IsNullOrWhiteSpace(reason) ||
            reason.Length > 300 || quarantine?.Length > 100)
            throw PickingOperationException.Validation("Nhập đúng mã thùng, lý do nhận bổ sung và vị trí cách ly nếu cần.");
        var accepted = string.IsNullOrEmpty(quarantine);
        var normalized = new TransferReceiptSupplementRequest(code, reason, accepted ? null : quarantine);
        var key = $"{TransferSupplementPrefix}{id:N}:{version}";
        if (await Replay(key, normalized, actor, ct) is { } replay) return replay;
        Version(original, version);

        var transfer = await db.Set<WarehouseTransfer>().SingleOrDefaultAsync(row => row.SourceIssueDocumentId == issueId, ct);
        if (transfer is null || transfer.Status is not ("InTransit" or "Received") ||
            transfer.DestinationWarehouseId != original.WarehouseId)
            throw PickingOperationException.Conflict("Phiếu nhập không khớp chuyến luân chuyển.");
        var originCarton = await Cartons.AsNoTracking().SingleOrDefaultAsync(row =>
            row.DocumentId == id && row.CartonId == code && row.ReceiptDisposition == "Missing" && row.ResolvedAt != null, ct);
        if (originCarton?.LabelId is not { } labelId)
            throw PickingOperationException.Conflict("Chỉ nhận bổ sung đúng tem đã xác nhận thiếu trên phiếu này.");
        var label = await db.BatchQrLabelRecords.SingleAsync(row => row.Id == labelId, ct);
        var binding = await (from link in db.Set<WarehouseTransferLabel>()
            join item in db.Set<WarehouseTransferItem>() on link.WarehouseTransferItemId equals item.Id
            where item.WarehouseTransferId == transfer.Id && link.BatchQrLabelId == labelId
            select new { Link = link, Item = item }).SingleOrDefaultAsync(ct);
        if (binding is null || binding.Link.ReceivedAt.HasValue || label.Status != QrLabelStatuses.Missing ||
            label.CurrentWarehouseId != transfer.SourceWarehouseId || label.QrCode != code ||
            label.Quantity != 1 || binding.Link.Quantity != 1)
            throw PickingOperationException.Conflict("Tem đã được xử lý hoặc không còn thuộc chuyến luân chuyển.");

        var now = clock.GetUtcNow();
        var sourceBatch = await db.BatchRecords.SingleAsync(row => row.Id == label.BatchId, ct);
        if (accepted)
            await ValidBatch(sourceBatch, transfer.SourceWarehouseId, ct);
        var supplement = await New("Receipt", "Transfer", original.WarehouseId, key, normalized, actor,
            $"Nhận bổ sung cho {original.Code} · {reason}", ct);
        supplement.Status = "Posted";
        supplement.PostedAt = now;
        Documents.Add(supplement);
        var line = await NewLine(supplement.Id, sourceBatch, binding.Link.Quantity, ct);
        var destination = await TransferDestinationBatchAsync(supplement, line, now, ct);
        Lines.Add(line);
        if (accepted)
        {
            await ValidBatch(destination, original.WarehouseId, ct);
            await CreditTransferStockAsync(supplement, destination, 1, actor, now, ct);
            binding.Item.ReceivedQuantity += binding.Link.Quantity;
        }
        var disposition = accepted ? "Accepted" : "Damaged";
        Cartons.Add(new WarehouseDocumentCarton
        {
            Id = Guid.NewGuid(), DocumentId = supplement.Id, LineId = line.Id, CartonId = code, LabelId = label.Id,
            ScannedByUserId = actor, ScannedAt = now, ResolvedAt = now, ReceiptDisposition = disposition,
            ReceiptReason = reason, QuarantineLocation = normalized.QuarantineLocation
        });
        binding.Link.ReceivedAt = now;
        binding.Item.DestinationBatchId = destination.Id;
        binding.Item.UpdatedAt = now;
        label.BatchId = destination.Id;
        label.CurrentWarehouseId = original.WarehouseId;
        label.Status = accepted ? QrLabelStatuses.Available : QrLabelStatuses.Quarantined;
        label.Version++;
        label.UpdatedAt = now;
        Event(label, supplement, actor, accepted ? QrLabelEventTypes.Received : QrLabelEventTypes.Inspected,
            QrLabelStatuses.Missing, label.Status, reason);
        original.Version++;
        transfer.Version++;
        transfer.UpdatedAt = now;
        db.Set<WarehouseTransferEvent>().Add(new WarehouseTransferEvent
        {
            Id = Guid.NewGuid(), WarehouseTransferId = transfer.Id, PerformedByUserId = actor, OperationKey = key,
            Action = "SupplementReceived", FromStatus = transfer.Status, ToStatus = transfer.Status,
            Note = $"{supplement.Code} · {code} · {disposition}", OccurredAt = now
        });
        await db.SaveChangesAsync(ct);
        return supplement.Id;
    }, ct);

    private async Task<TransferReceiptSupplement[]?> ReadTransferSupplementsAsync(WarehouseDocument document, CancellationToken ct)
    {
        if (document is not { Kind: "Receipt", Reason: "Transfer", SourceDocumentId: not null }) return null;
        var prefix = $"{TransferSupplementPrefix}{document.Id:N}:";
        return await (from supplement in Documents.AsNoTracking()
            join carton in Cartons.AsNoTracking() on supplement.Id equals carton.DocumentId
            where supplement.OperationKey.StartsWith(prefix) && supplement.PostedAt != null
            orderby supplement.PostedAt, supplement.Id
            select new TransferReceiptSupplement(supplement.Id, supplement.Code, carton.CartonId,
                carton.ReceiptDisposition!, supplement.PostedAt!.Value)).ToArrayAsync(ct);
    }

    private static Guid? TransferSupplementSource(WarehouseDocument document)
    {
        var key = document.OperationKey;
        if (key.Length <= TransferSupplementPrefix.Length + 32 ||
            !key.StartsWith(TransferSupplementPrefix, StringComparison.Ordinal))
            return null;
        return Guid.TryParseExact(key.AsSpan(TransferSupplementPrefix.Length, 32), "N", out var id) ? id : null;
    }
}
