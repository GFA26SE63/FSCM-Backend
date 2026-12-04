using System.Data;
using FSCM.Application.Features.InternalTransfers;
using FSCM.Persistence.DbContexts;
using FSCM.Application.Features.Picking;
using FSCM.Domain.Entities;
using FSCM.Persistence.Shipments;
using Microsoft.EntityFrameworkCore;

namespace FSCM.Persistence.WarehouseWork;

public sealed partial class WarehouseWorkService
{
    public Task<bool> AssignTransferTransportAsync(Guid id, Guid driverId, Guid vehicleId, int expectedVersion,
        Guid actor, string role, CancellationToken ct) => Atomic(async () =>
    {
        var transfer = await db.Set<WarehouseTransfer>().SingleOrDefaultAsync(x => x.Id == id, ct)
            ?? throw PickingOperationException.NotFound("Không tìm thấy điều phối luân chuyển.");
        await Access(transfer.SourceWarehouseId, actor, role, ct);
        var previousStatus = transfer.Status;
        if (!transfer.SourceIssueDocumentId.HasValue || previousStatus is not (InternalTransferStatuses.Approved or InternalTransferStatuses.DeliveryFailed))
            throw PickingOperationException.Conflict("Chỉ gán xe cho chuyến đang chờ điều phối hoặc giao thất bại.");
        if (transfer.Version != expectedVersion)
            throw PickingOperationException.Conflict("Điều phối đã thay đổi; tải lại và thử lại.");
        if (await db.Set<WarehouseTransferItem>().AnyAsync(item => item.WarehouseTransferId == id &&
            db.RecallHeldBatches.Any(batch => batch.Id == item.SourceBatchId), ct))
            throw PickingOperationException.Conflict("Chuyến có lô sản xuất đang bị giữ để thu hồi.");
        var driver = await db.Set<Driver>().SingleOrDefaultAsync(x => x.Id == driverId, ct)
            ?? throw PickingOperationException.NotFound("Không tìm thấy tài xế.");
        var vehicle = await db.Set<Vehicle>().SingleOrDefaultAsync(x => x.Id == vehicleId, ct)
            ?? throw PickingOperationException.NotFound("Không tìm thấy xe.");
        if (!driver.IsActive || !vehicle.IsActive || driver.WarehouseId != transfer.SourceWarehouseId || vehicle.WarehouseId != transfer.SourceWarehouseId)
            throw PickingOperationException.Conflict("Xe và tài xế phải đang hoạt động tại kho xuất.");
        var quantity = await db.Set<WarehouseTransferItem>().Where(x => x.WarehouseTransferId == id).SumAsync(x => x.DispatchedQuantity, ct);
        if (vehicle.Capacity < quantity)
            throw PickingOperationException.Conflict("Sức chứa xe không đủ cho số carton cần luân chuyển.");
        var busy = await TransportOccupancy.IsBusyAsync(db, driverId, vehicleId, null, id, ct);
        if (busy) throw PickingOperationException.Conflict("Xe hoặc tài xế đang thực hiện chuyến khác.");
        var now = clock.GetUtcNow();
        transfer.DriverId = driver.Id; transfer.VehicleId = vehicle.Id;
        transfer.DriverCodeSnapshot = driver.Code; transfer.DriverNameSnapshot = driver.FullName;
        transfer.PlateNumberSnapshot = vehicle.PlateNumber; transfer.AssignedAt = now;
        transfer.DispatchedAt = now; transfer.Status = "InTransit"; transfer.Version++; transfer.UpdatedAt = now;
        db.Set<WarehouseTransferEvent>().Add(new() { Id = Guid.NewGuid(), WarehouseTransferId = id,
            PerformedByUserId = actor, OperationKey = $"wd-assign:{id:N}:{expectedVersion}",
            Action = previousStatus == InternalTransferStatuses.DeliveryFailed ? "Reassigned" : "Assigned",
            FromStatus = previousStatus, ToStatus = InternalTransferStatuses.InTransit,
            Note = $"Tài xế: {driver.FullName} · Xe: {vehicle.PlateNumber}", OccurredAt = now });
        await db.SaveChangesAsync(ct);
        return true;
    }, ct, IsolationLevel.ReadCommitted);

    public Task<bool> FailTransferTransportAsync(Guid id, int expectedVersion, string? reason,
        Guid actor, string role, CancellationToken ct) => Atomic(async () =>
    {
        var transfer = await db.Set<WarehouseTransfer>().SingleOrDefaultAsync(x => x.Id == id, ct)
            ?? throw PickingOperationException.NotFound("Không tìm thấy điều phối luân chuyển.");
        await Access(transfer.SourceWarehouseId, actor, role, ct);
        if (transfer.Version != expectedVersion)
            throw PickingOperationException.Conflict("Điều phối đã thay đổi; tải lại và thử lại.");
        if (transfer.SourceIssueDocumentId is not Guid issueId || transfer.Status != InternalTransferStatuses.InTransit)
            throw PickingOperationException.Conflict("Chỉ ghi nhận giao thất bại cho chuyến đang luân chuyển.");
        var note = reason?.Trim();
        if (string.IsNullOrEmpty(note) || note.Length > 250)
            throw PickingOperationException.Validation("Nhập lý do giao thất bại từ 1 đến 250 ký tự.");
        var receipts = Documents.Where(d => d.SourceDocumentId == issueId && d.Kind == "Receipt" && d.Status != "Cancelled");
        if (await receipts.AnyAsync(d => d.Status == "Posted" || Cartons.Any(c => c.DocumentId == d.Id &&
                (c.ScannedAt != null || c.ResolvedAt != null)), ct))
            throw PickingOperationException.Conflict("Kho nhận đã kiểm đếm. Hãy xử lý phần hàng thiếu hoặc hỏng trên phiếu nhập.");

        var now = clock.GetUtcNow();
        transfer.Status = InternalTransferStatuses.DeliveryFailed;
        transfer.Version++;
        transfer.UpdatedAt = now;
        db.Set<WarehouseTransferEvent>().Add(new()
        {
            Id = Guid.NewGuid(), WarehouseTransferId = id, PerformedByUserId = actor,
            OperationKey = $"wd-fail:{id:N}:{expectedVersion}", Action = InternalTransferStatuses.DeliveryFailed,
            FromStatus = InternalTransferStatuses.InTransit, ToStatus = InternalTransferStatuses.DeliveryFailed,
            Note = $"Tài xế: {transfer.DriverNameSnapshot ?? "—"} · Xe: {transfer.PlateNumberSnapshot ?? "—"} · Lý do: {note}",
            OccurredAt = now
        });
        await db.SaveChangesAsync(ct);
        return true;
    }, ct);

    private async Task EnsureTransferMayReceiveAsync(Guid issueId, CancellationToken ct)
    {
        var transfer = await db.Set<WarehouseTransfer>().SingleOrDefaultAsync(x => x.SourceIssueDocumentId == issueId, ct)
            ?? throw PickingOperationException.Conflict("PXK chưa tạo điều phối luân chuyển.");
        if (transfer.Status != InternalTransferStatuses.InTransit)
            throw PickingOperationException.Conflict("Chỉ nhận hàng khi chuyến đang luân chuyển.");
    }

    private async Task CreateTransferDispatchAsync(WarehouseDocument issue, WarehouseDocumentLine[] lines,
        WarehouseDocumentCarton[] cartons, Guid actor, CancellationToken ct)
    {
        if (await db.Set<WarehouseTransfer>().AnyAsync(x => x.SourceIssueDocumentId == issue.Id, ct)) return;
        var now = clock.GetUtcNow();
        var businessDate = FactoryTraceabilityService.VietnamDate(now);
        var number = await BusinessDocumentNumbers.NextAsync(db, "DPL", businessDate, ct);
        var code = FormattableString.Invariant($"DPL-{businessDate:yyyyMMdd}-{number:D4}");
        var transfer = new WarehouseTransfer { Id = Guid.NewGuid(), SourceIssueDocumentId = issue.Id,
            TransferCode = code, SourceWarehouseId = issue.WarehouseId,
            DestinationWarehouseId = issue.DestinationWarehouseId!.Value, CreatedByUserId = actor,
            ApprovedByUserId = actor, Status = "Approved", Note = issue.Note, Version = 1,
            RequestedAt = now, ApprovedAt = now, CreatedAt = now, UpdatedAt = now };
        db.Set<WarehouseTransfer>().Add(transfer);
        foreach (var line in lines)
        {
            var item = new WarehouseTransferItem { Id = Guid.NewGuid(), WarehouseTransferId = transfer.Id,
                SourceBatchId = line.BatchId!.Value, RequestedQuantity = line.Quantity,
                DispatchedQuantity = line.Quantity, Status = "Approved", Note = issue.Note,
                CreatedAt = now, UpdatedAt = now };
            db.Set<WarehouseTransferItem>().Add(item);
            foreach (var carton in cartons.Where(x => x.LineId == line.Id))
                db.Set<WarehouseTransferLabel>().Add(new() { Id = Guid.NewGuid(), WarehouseTransferItemId = item.Id,
                    BatchQrLabelId = carton.LabelId!.Value, Quantity = 1, DispatchedAt = now });
        }
        db.Set<WarehouseTransferEvent>().Add(new() { Id = Guid.NewGuid(), WarehouseTransferId = transfer.Id,
            PerformedByUserId = actor, OperationKey = $"wd-post:{issue.Id:N}", Action = "Created",
            FromStatus = "", ToStatus = "Approved", Note = "PXK đã ghi sổ; chờ gán xe và tài xế.", OccurredAt = now });
    }

}
