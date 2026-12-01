using System.Text.Json;
using FSCM.Application.Features.Picking;
using FSCM.Domain.Authorization;
using FSCM.Domain.Entities;
using Microsoft.EntityFrameworkCore;

namespace FSCM.Persistence.WarehouseWork;

public sealed record PickingShortage(
    Guid Id, Guid LineId, decimal MissingQuantity, decimal PickedAtReport, string Reason,
    Guid? ReportedBy, DateTimeOffset ReportedAt, Guid? AcknowledgedBy,
    DateTimeOffset? AcknowledgedAt, string? RecoveryNote, bool IsRecovered, string? RecoveryDecision = null,
    bool MovedToBackorder = false);

public sealed record ReportPickingShortageRequest(Guid LineId, decimal Quantity, string Reason, int ExpectedVersion);
public sealed record AcknowledgePickingShortageRequest(string RecoveryNote, int ExpectedVersion, string? RecoveryDecision = null);
public sealed record PickingShortageQueueRow(Guid DocumentId, string DocumentCode, int DocumentVersion,
    string WarehouseCode, string? OrderCode, string Sku, string? BatchCode, PickingShortage Shortage,
    Guid? BackorderShipmentId = null, bool WaitingForRetailer = false);

public sealed partial class WarehouseWorkService
{
    private const string ShortageReported = "PickingShortageReported";
    private const string ShortageAcknowledged = "PickingShortageAcknowledged";
    private sealed record ShortageDetails(Guid LineId, decimal Quantity, decimal PickedAtReport);
    private sealed record ShortageAcknowledgment(Guid ReportId, string? Decision = null, int DocumentVersion = 0);

    public async Task<PickingShortageQueueRow[]> ListOpenPickingShortagesAsync(string role, CancellationToken ct)
    {
        if (role is not (SystemRoles.Admin or SystemRoles.Operator))
            throw PickingOperationException.Forbidden("Chỉ điều phối được xem báo thiếu của các kho.");
        var reportedDocuments = db.AuditLogRecords.Where(row =>
            row.EntityName == nameof(WarehouseDocument) && row.Action == ShortageReported).Select(row => row.EntityId);
        var documents = await (from d in Documents.AsNoTracking()
                               join w in db.WarehouseRecords.AsNoTracking() on d.WarehouseId equals w.Id
                               where (d.Kind == "Picking" || d.Kind == "Issue") && d.Reason == "Order" && d.Status == "Open" &&
                                   reportedDocuments.Contains(d.Id)
                               select new { Document = d, WarehouseCode = w.Code }).ToArrayAsync(ct);
        var ids = documents.Select(row => row.Document.Id).ToArray();
        if (ids.Length == 0) return [];
        var lines = await Lines.AsNoTracking().Where(row => ids.Contains(row.DocumentId)).ToDictionaryAsync(row => row.Id, ct);
        var cartons = await Cartons.AsNoTracking().Where(row => ids.Contains(row.DocumentId) && row.ScannedAt.HasValue).ToArrayAsync(ct);
        var shortages = await ReadPickingShortagesAsync(ids, cartons, ct);
        var listIds = lines.Values.Select(row => row.PickingListId).Distinct().ToArray();
        var backorders = await db.ShipmentRecords.AsNoTracking().Where(row =>
                row.BackorderPart > 0 && listIds.Contains(row.PickingListId))
            .ToDictionaryAsync(row => row.PickingListId!.Value, ct);
        var orderIds = backorders.Values.Select(row => row.SalesOrderId).Distinct().ToArray();
        var openVersions = documents.ToDictionary(row => row.Document.Id, row => row.Document.Version);
        var offers = orderIds.Length == 0 ? [] : (await db.AuditLogRecords.AsNoTracking().Where(row =>
                row.EntityName == nameof(SalesOrder) && orderIds.Contains(row.EntityId) && row.Action == BackorderStopProposed)
            .Select(row => row.NewValues!).ToArrayAsync(ct)).Select(row => JsonSerializer.Deserialize<BackorderStopOffer>(row)!)
            .Where(row => openVersions.TryGetValue(row.DocumentId, out var version) && version == row.DocumentVersion)
            .Select(row => row.DocumentId).ToHashSet();
        return documents.SelectMany(row => shortages[row.Document.Id].Where(shortage => !shortage.IsRecovered).Select(shortage =>
        {
            var line = lines[shortage.LineId];
            return new PickingShortageQueueRow(row.Document.Id, row.Document.Code, row.Document.Version,
                row.WarehouseCode, line.OrderCode, line.Sku, line.BatchCode, shortage,
                backorders.GetValueOrDefault(line.PickingListId!.Value)?.Id, offers.Contains(row.Document.Id));
        })).OrderByDescending(row => row.Shortage.ReportedAt).ToArray();
    }

    public Task<Guid> ReportPickingShortageAsync(Guid id, ReportPickingShortageRequest request,
        Guid actor, string role, CancellationToken ct) => Atomic(async () =>
    {
        var document = await Find(id, ct);
        await Access(document.WarehouseId, actor, role, ct);
        Version(document, request.ExpectedVersion);
        EnsureOpenOrderPicking(document);
        WholeCartons(request.Quantity);
        var reason = ShortageReason(request.Reason);
        var line = await Lines.SingleOrDefaultAsync(row => row.DocumentId == id && row.Id == request.LineId, ct)
            ?? throw PickingOperationException.NotFound("Không tìm thấy dòng soạn hàng.");
        var cartons = await Cartons.AsNoTracking().Where(row => row.DocumentId == id && row.ScannedAt.HasValue).ToArrayAsync(ct);
        var picked = cartons.Count(row => row.LineId == line.Id);
        if (request.Quantity > line.Quantity - picked)
            throw PickingOperationException.Validation("Số thùng thiếu vượt quá số thùng còn phải soạn.");
        var shortages = await ReadPickingShortagesAsync([id], cartons, ct);
        if (shortages[id].Any(row => row.LineId == line.Id && !row.IsRecovered))
            throw PickingOperationException.Conflict("Dòng này đã có báo thiếu đang xử lý.");

        AddPickingShortageEvent(document, actor, ShortageReported, reason,
            new ShortageDetails(line.Id, request.Quantity, picked));
        await db.SaveChangesAsync(ct);
        return id;
    }, ct);

    public Task<Guid> AcknowledgePickingShortageAsync(Guid id, Guid shortageId, AcknowledgePickingShortageRequest request,
        Guid actor, string role, CancellationToken ct) => Atomic(async () =>
    {
        if (role is not (SystemRoles.Admin or SystemRoles.Operator))
            throw PickingOperationException.Forbidden("Chỉ điều phối được tiếp nhận báo thiếu.");
        var document = await Find(id, ct);
        await Access(document.WarehouseId, actor, role, ct);
        Version(document, request.ExpectedVersion);
        EnsureOpenOrderPicking(document);
        var cartons = await Cartons.AsNoTracking().Where(row => row.DocumentId == id && row.ScannedAt.HasValue).ToArrayAsync(ct);
        var shortages = await ReadPickingShortagesAsync([id], cartons, ct);
        var shortage = shortages[id].SingleOrDefault(row => row.Id == shortageId)
            ?? throw PickingOperationException.NotFound("Không tìm thấy báo thiếu.");
        if (shortage.IsRecovered)
            throw PickingOperationException.Conflict("Đã soạn đủ số thùng báo thiếu.");

        var decision = request.RecoveryDecision ?? "WaitForOriginalLot";
        if (decision is not ("WaitForOriginalLot" or "ProposePartialDispatch" or "ProposeCloseShort"))
            throw PickingOperationException.Validation("Hướng xử lý báo thiếu không hợp lệ.");
        var note = ShortageReason(request.RecoveryNote);
        if (shortage.RecoveryDecision == decision && shortage.RecoveryNote == note) return id;
        await WithdrawLotOfferAsync(shortage.LineId, actor, note, ct);
        AddPickingShortageEvent(document, actor, ShortageAcknowledged, note,
            new ShortageAcknowledgment(shortageId, decision, document.Version));
        await db.SaveChangesAsync(ct);
        return id;
    }, ct);

    private async Task<ILookup<Guid, PickingShortage>> ReadPickingShortagesAsync(Guid[] documentIds,
        WarehouseDocumentCarton[] cartons, CancellationToken ct)
    {
        if (documentIds.Length == 0) return Array.Empty<PickingShortage>().ToLookup(row => row.Id);
        var events = await db.AuditLogRecords.AsNoTracking().Where(row =>
            row.EntityName == nameof(WarehouseDocument) && documentIds.Contains(row.EntityId) &&
            (row.Action == ShortageReported || row.Action == ShortageAcknowledged || row.Action == ShortageMoved))
            .OrderByDescending(row => row.CreatedAt).ToArrayAsync(ct);
        var moved = events.Where(row => row.Action == ShortageMoved)
            .Select(row => JsonSerializer.Deserialize<Guid>(row.NewValues!)).ToHashSet();
        var acknowledgments = events.Where(row => row.Action == ShortageAcknowledged)
            .Select(row => (Event: row, Details: JsonSerializer.Deserialize<ShortageAcknowledgment>(row.NewValues!)!))
            .GroupBy(row => row.Details.ReportId)
            .ToDictionary(group => group.Key, group => group.OrderByDescending(row => row.Details.DocumentVersion).First());
        var picked = cartons.Where(row => row.ScannedAt.HasValue).ToLookup(row => row.LineId);
        return events.Where(row => row.Action == ShortageReported).ToLookup(row => row.EntityId, row =>
        {
            var details = JsonSerializer.Deserialize<ShortageDetails>(row.NewValues!)!;
            acknowledgments.TryGetValue(row.Id, out var acknowledgment);
            return new PickingShortage(row.Id, details.LineId, details.Quantity, details.PickedAtReport, row.Reason!,
                row.UserAccountId, row.CreatedAt, acknowledgment.Event?.UserAccountId, acknowledgment.Event?.CreatedAt,
                acknowledgment.Event?.Reason, moved.Contains(row.Id) ||
                    picked[details.LineId].Count() >= details.PickedAtReport + details.Quantity,
                acknowledgment.Details?.Decision, moved.Contains(row.Id));
        });
    }

    private static void EnsureOpenOrderPicking(WarehouseDocument document)
    {
        if (document.Reason != "Order" || document.Kind is not ("Picking" or "Issue") || document.Status != "Open")
            throw PickingOperationException.Conflict("Chỉ xử lý báo thiếu trên phiếu soạn đơn hàng đang mở.");
    }

    private static string ShortageReason(string? reason)
    {
        if (string.IsNullOrWhiteSpace(reason) || reason.Trim().Length > 300)
            throw PickingOperationException.Validation("Nhập nội dung tối đa 300 ký tự.");
        return reason.Trim();
    }

    private void AddPickingShortageEvent<T>(WarehouseDocument document, Guid actor, string action, string reason, T details)
    {
        db.AuditLogRecords.Add(new AuditLog
        {
            Id = Guid.NewGuid(), EntityName = nameof(WarehouseDocument), EntityId = document.Id,
            Action = action, Reason = reason, NewValues = JsonSerializer.Serialize(details),
            UserAccountId = actor, CreatedAt = clock.GetUtcNow()
        });
        document.Version++;
    }
}
