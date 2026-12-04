using System.Text.Json;
using FSCM.Application.Features.Picking;
using FSCM.Application.Features.QrLabels;
using FSCM.Application.Features.Shipments;
using FSCM.Domain.Authorization;
using FSCM.Domain.Entities;
using FSCM.Persistence.DbContexts;
using Microsoft.EntityFrameworkCore;

namespace FSCM.Persistence.WarehouseWork;

public sealed record ReportDeliveryLossRequest(int ExpectedVersion, string Reason, string Evidence);
public sealed record ConfirmDeliveryLossRequest(int ExpectedVersion, bool VehicleEmpty);

public sealed partial class WarehouseWorkService
{
    private const string DeliveryLoss = "DeliveryLoss";

    public Task<WarehouseReturnResult> ReportDeliveryLossAsync(Guid shipmentId, ReportDeliveryLossRequest request,
        Guid actor, string role, CancellationToken ct) => Atomic(async () =>
    {
        if (role is not (SystemRoles.Admin or SystemRoles.Operator))
            throw PickingOperationException.Forbidden("Cần quyền điều phối để lập biên bản thất lạc.");
        var shipment = await db.ShipmentRecords.SingleOrDefaultAsync(row => row.Id == shipmentId, ct)
            ?? throw PickingOperationException.NotFound("Không tìm thấy phiếu giao.");
        await Access(shipment.WarehouseId, actor, role, ct);
        var existing = await ReturnReceipts.SingleOrDefaultAsync(row => row.ShipmentId == shipmentId &&
            row.SourceKind == DeliveryLoss, ct);
        if (existing is not null) return ReturnResult(existing);
        if (shipment.Status != ShipmentStatuses.Exception || shipment.Version != request.ExpectedVersion ||
            shipment.DeliveryOutcomeJson is null)
            throw PickingOperationException.Conflict("Phiếu giao đã thay đổi.");
        var reason = request.Reason?.Trim();
        var evidence = request.Evidence?.Trim();
        if (string.IsNullOrWhiteSpace(reason) || reason.Length > 350 || string.IsNullOrWhiteSpace(evidence) || evidence.Length > 500)
            throw PickingOperationException.Validation("Cần lý do và bằng chứng thất lạc.");
        using var log = JsonDocument.Parse(shipment.DeliveryOutcomeJson);
        var cartons = log.RootElement.GetProperty("Attempts").EnumerateArray().Last().GetProperty("Cartons").EnumerateArray()
            .Where(row => row.GetProperty("Disposition").GetString() == "Missing")
            .Select(row => new WarehouseReturnCarton(row.GetProperty("LabelId").GetGuid(),
            row.GetProperty("BatchId").GetGuid(), row.GetProperty("QrCode").GetString()!, row.GetProperty("Quantity").GetDecimal(),
            MissingReturn, reason)).ToArray();
        if (cartons.Length == 0)
            throw PickingOperationException.Conflict("Phiếu giao chưa có tem đã ghi nhận thất lạc.");
        var now = clock.GetUtcNow();
        var record = new WarehouseReturnReceipt
        {
            Id = Guid.NewGuid(), SourceKind = DeliveryLoss, SourceId = shipmentId, ShipmentId = shipmentId,
            WarehouseId = shipment.WarehouseId, Code = await BusinessDocumentNumbers.NextCodeAsync(db, "BB-TL", now, ct), Status = "Pending",
            ExpectedQuantity = cartons.Sum(row => row.Quantity), CartonsJson = JsonSerializer.Serialize(cartons),
            CreatedAt = now, CreatedByUserId = actor
        };
        shipment.Version++;
        shipment.UpdatedAt = now;
        ReturnReceipts.Add(record);
        db.AuditLogRecords.Add(new AuditLog { Id = Guid.NewGuid(), EntityName = nameof(WarehouseReturnReceipt), EntityId = record.Id,
            UserAccountId = actor, Action = "DeliveryLossReported", Reason = reason, CreatedAt = now,
            NewValues = JsonSerializer.Serialize(new { Evidence = evidence, record.ExpectedQuantity }) });
        await db.SaveChangesAsync(ct);
        return ReturnResult(record);
    }, ct);

    public Task<WarehouseReturnResult> ConfirmDeliveryLossAsync(Guid id, ConfirmDeliveryLossRequest request,
        Guid actor, string role, CancellationToken ct) => Atomic(async () =>
    {
        if (role != SystemRoles.Admin)
            throw PickingOperationException.Forbidden("Cần quản trị viên xác nhận biên bản thất lạc.");
        var record = await FindReturnAsync(id, actor, role, ct);
        if (record.SourceKind != DeliveryLoss)
            throw PickingOperationException.Conflict("Đây không phải biên bản thất lạc.");
        if (record.Status == "Posted") return ReturnResult(record);
        if (record.Status != "Pending" || record.Version != request.ExpectedVersion || !request.VehicleEmpty)
            throw PickingOperationException.Conflict("Cần xác nhận xe đã hết hàng phải bàn giao và phiên bản biên bản hiện tại.");
        var shipment = await db.ShipmentRecords.SingleAsync(row => row.Id == record.ShipmentId, ct);
        var ids = ReadReturnCartons(record).Select(row => row.LabelId).ToArray();
        var returned = await ReturnReceipts.Where(row => row.ShipmentId == shipment.Id &&
            row.SourceKind == DeliveryReturn && row.Status == "Posted").SumAsync(row => row.ExpectedQuantity, ct);
        if (record.ExpectedQuantity + returned != shipment.TotalQuantity - shipment.ReceivedQuantity)
            throw PickingOperationException.Conflict("Kho cần ghi sổ hàng còn trên xe trước khi xác nhận xe đã trống.");
        if (shipment.Status != ShipmentStatuses.Exception ||
            await db.BatchQrLabelRecords.CountAsync(row => ids.Contains(row.Id) && row.Status == QrLabelStatuses.Missing, ct) != ids.Length)
            throw PickingOperationException.Conflict("Tem thất lạc hoặc trạng thái chuyến đã thay đổi.");
        var now = clock.GetUtcNow();
        record.Status = "Posted";
        record.PostedAt = now;
        record.PostedByUserId = actor;
        record.Version++;
        shipment.Version++;
        shipment.UpdatedAt = now;
        db.AuditLogRecords.Add(new AuditLog { Id = Guid.NewGuid(), EntityName = nameof(WarehouseReturnReceipt), EntityId = id,
            UserAccountId = actor, Action = "DeliveryLossConfirmed", Reason = "Đã xác nhận xe hết hàng phải bàn giao.", CreatedAt = now });
        await db.SaveChangesAsync(ct);
        return ReturnResult(record);
    }, ct);
}
