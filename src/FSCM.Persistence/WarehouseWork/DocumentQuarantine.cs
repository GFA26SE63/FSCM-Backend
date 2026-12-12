using FSCM.Application.Features.Inventory;
using FSCM.Application.Features.InventoryLocks;
using FSCM.Application.Features.Picking;
using FSCM.Application.Features.QrLabels;
using FSCM.Domain.Authorization;
using FSCM.Domain.Entities;
using Microsoft.EntityFrameworkCore;

namespace FSCM.Persistence.WarehouseWork;

public sealed record DocumentQuarantineCarton(Guid Id, string CartonCode, string? Reason, string? Location, string Status,
    string? ResolutionReason, DateTimeOffset? ResolvedAt);
public sealed record ResolveDocumentQuarantineRequest(int ExpectedVersion, Guid CartonId, bool ReleaseToStock, string Reason);

public sealed partial class WarehouseWorkService
{
    private const string QuarantineReleased = "QuarantineReleased";
    private const string QuarantineDisposed = "QuarantineDisposed";
    private const string QuarantineAuditEntity = "WarehouseDocumentQuarantine";

    public async Task<DocumentQuarantineCarton[]> ListDocumentQuarantineAsync(
        Guid id, Guid actor, string role, CancellationToken ct)
    {
        var document = await Find(id, ct);
        await Access(document.WarehouseId, actor, role, ct);
        var sources = await QuarantineSourcesAsync(document, ct);
        var ids = sources.Select(row => row.Id).ToArray();
        var outcomes = await db.AuditLogRecords.AsNoTracking()
            .Where(row => row.EntityName == QuarantineAuditEntity && ids.Contains(row.EntityId))
            .ToDictionaryAsync(row => row.EntityId, ct);
        return sources.Select(row =>
        {
            var outcome = outcomes.GetValueOrDefault(row.Id);
            return new DocumentQuarantineCarton(row.Id, row.Code, row.Reason, row.Location,
                outcome?.Action ?? QrLabelStatuses.Quarantined, outcome?.Reason, outcome?.CreatedAt);
        }).ToArray();
    }

    public Task<Guid> ResolveDocumentQuarantineAsync(Guid id, ResolveDocumentQuarantineRequest request,
        Guid actor, string role, CancellationToken ct) => Atomic(async () =>
    {
        if (role != SystemRoles.Admin)
            throw PickingOperationException.Forbidden("Cần quyền quản trị viên để xử lý hàng cách ly.");
        var document = await Find(id, ct);
        await Access(document.WarehouseId, actor, role, ct);
        var reason = request.Reason?.Trim();
        if (string.IsNullOrWhiteSpace(reason) || reason.Length > 500)
            throw PickingOperationException.Validation("Nhập kết quả kiểm định hoặc lý do tiêu hủy, tối đa 500 ký tự.");
        var source = (await QuarantineSourcesAsync(document, ct)).SingleOrDefault(row => row.Id == request.CartonId)
            ?? throw PickingOperationException.NotFound("Tem cách ly không thuộc chứng từ này.");
        var action = request.ReleaseToStock ? QuarantineReleased : QuarantineDisposed;
        var prior = await db.AuditLogRecords.AsNoTracking().SingleOrDefaultAsync(row =>
            row.EntityName == QuarantineAuditEntity && row.EntityId == source.Id, ct);
        if (prior is not null)
        {
            if (prior.Action == action && prior.Reason == reason) return id;
            throw PickingOperationException.Conflict("Tem đã được xử lý theo kết quả khác.");
        }
        Version(document, request.ExpectedVersion);
        var now = clock.GetUtcNow();
        var label = source.LabelId.HasValue
            ? await db.BatchQrLabelRecords.SingleAsync(row => row.Id == source.LabelId, ct) : null;
        if (label is not null && (label.Status != QrLabelStatuses.Quarantined || label.CurrentWarehouseId != document.WarehouseId))
            throw PickingOperationException.Conflict("Tem không còn ở vị trí cách ly của chứng từ.");
        var batch = await db.BatchRecords.SingleAsync(row => row.Id == source.BatchId, ct);
        var delta = request.ReleaseToStock ? 1m : 0m;
        if (source.CountedInStock)
        {
            var hold = await db.InventoryLockRecords.SingleAsync(row => row.Id == source.Id, ct);
            if (hold.Status != InventoryLockStatuses.Active)
                throw PickingOperationException.Conflict("Khóa của tem đã được xử lý.");
            hold.Status = request.ReleaseToStock ? InventoryLockStatuses.Released : InventoryLockStatuses.WrittenOff;
            hold.RequiresResolution = false;
            hold.ReleasedAt = now;
            hold.ReleasedByUserId = actor;
            hold.UpdatedAt = now;
            hold.Version++;
            await db.SaveChangesAsync(ct);
            delta = request.ReleaseToStock ? 0m : -1m;
        }
        if (request.ReleaseToStock)
            await ValidBatch(batch, document.WarehouseId, ct, allowPickingQuarantine: true);
        if (delta != 0)
        {
            var balance = await db.InventoryBalanceRecords.SingleOrDefaultAsync(row => row.BatchId == batch.Id, ct);
            if (balance is null)
            {
                if (delta < 0) throw PickingOperationException.Conflict("Lô không có sổ tồn kho.");
                balance = new InventoryBalance { Id = Guid.NewGuid(), BatchId = batch.Id };
                db.InventoryBalanceRecords.Add(balance);
            }
            if (balance.PhysicalQuantity + delta < balance.ReservedQuantity)
                throw PickingOperationException.Conflict("Cần xử lý tồn đã dành cho đơn trước khi ghi tiêu hủy.");
            balance.PhysicalQuantity += delta;
            balance.AvailableQuantity = balance.PhysicalQuantity - balance.ReservedQuantity;
            balance.UpdatedAt = now;
            balance.Version++;
            batch.Quantity = balance.PhysicalQuantity;
            batch.StockStatus = batch.Quantity == 0 ? BatchStockStatuses.Depleted : BatchStockStatuses.InStock;
            batch.UpdatedAt = now;
            batch.Version++;
            Ledger(document, batch, balance, actor, delta, 0,
                request.ReleaseToStock ? InventoryTransactionTypes.AdjustmentIncrease : InventoryTransactionTypes.WriteOff);
        }
        if (label is null)
        {
            if (await db.BatchQrLabelRecords.AnyAsync(row => row.QrCode == source.Code, ct))
                throw PickingOperationException.Conflict("Tem nhà máy đã được ghi nhận trên chứng từ khác.");
            label = new BatchQrLabel { Id = Guid.NewGuid(), BatchId = batch.Id, CurrentWarehouseId = document.WarehouseId,
                QrCode = source.Code, Quantity = 1, GeneratedAt = now };
            label.RootLabelId = label.Id;
            db.BatchQrLabelRecords.Add(label);
        }
        label.Status = request.ReleaseToStock ? QrLabelStatuses.Available : QrLabelStatuses.Invalidated;
        if (!request.ReleaseToStock) label.InvalidatedAt = now;
        label.UpdatedAt = now;
        label.Version++;
        db.QrLabelEventRecords.Add(new QrLabelEvent
        {
            Id = Guid.NewGuid(), BatchQrLabelId = label.Id, WarehouseId = document.WarehouseId,
            PerformedByUserId = actor, OperationKey = $"doc-quarantine:{source.Id:N}", EventType = action,
            FromStatus = QrLabelStatuses.Quarantined, ToStatus = label.Status, Quantity = label.Quantity,
            ReferenceCode = document.Code, Note = reason, OccurredAt = now
        });
        db.AuditLogRecords.Add(new AuditLog
        {
            Id = Guid.NewGuid(), EntityId = source.Id, EntityName = QuarantineAuditEntity, Action = action,
            UserAccountId = actor, CreatedAt = now, Reason = reason, NewValues = System.Text.Json.JsonSerializer.Serialize(new
                { DocumentId = document.Id, document.Code, CartonCode = source.Code, source.Location })
        });
        document.Version++;
        await db.SaveChangesAsync(ct);
        return id;
    }, ct);

    private async Task HoldPickedCartonAsync(Guid eventId, BatchQrLabel label, Guid actor, string location, CancellationToken ct)
    {
        var batch = await db.BatchRecords.SingleAsync(row => row.Id == label.BatchId, ct);
        var balance = await db.InventoryBalanceRecords.SingleAsync(row => row.BatchId == batch.Id, ct);
        if (label.Quantity != 1 || balance.PhysicalQuantity < label.Quantity)
            throw PickingOperationException.Conflict("Thùng không khớp tồn đã ghi sổ.");
        // The carton remains in physical stock until disposal. Its hold can overlap an order reservation.
        balance.Version++;
        batch.Version++;
        var now = clock.GetUtcNow();
        db.InventoryLockRecords.Add(new InventoryLock
        {
            Id = eventId, BatchId = batch.Id, WarehouseId = batch.WarehouseId, ProductId = batch.ProductId,
            LockedQuantity = label.Quantity, Status = InventoryLockStatuses.Active, Reason = InventoryLockReasons.PickingQuarantine,
            RequiresResolution = true, LockedByUserId = actor, Note = location, CreatedAt = now, UpdatedAt = now
        });
    }

    private async Task<QuarantineSource[]> QuarantineSourcesAsync(WarehouseDocument document, CancellationToken ct)
    {
        if (document.Kind is "Picking" or "Issue")
            return await (from move in db.QrLabelEventRecords.AsNoTracking()
                join label in db.BatchQrLabelRecords.AsNoTracking() on move.BatchQrLabelId equals label.Id
                join hold in db.InventoryLockRecords.AsNoTracking() on move.Id equals hold.Id
                where move.ReferenceCode == document.Code && move.WarehouseId == document.WarehouseId &&
                    hold.Reason == InventoryLockReasons.PickingQuarantine
                orderby move.OccurredAt
                select new QuarantineSource(move.Id, label.QrCode, hold.BatchId, label.Id, move.Note, hold.Note, true)).ToArrayAsync(ct);
        if (document.Kind != "Receipt") return [];
        if (document.Reason == "Transfer")
            return await (from carton in Cartons.AsNoTracking()
                join label in db.BatchQrLabelRecords.AsNoTracking() on carton.LabelId equals (Guid?)label.Id
                where carton.DocumentId == document.Id && carton.ReceiptDisposition == "Damaged"
                orderby carton.CartonId
                select new QuarantineSource(carton.Id, carton.CartonId, label.BatchId, label.Id,
                    carton.ReceiptReason, carton.QuarantineLocation, false)).ToArrayAsync(ct);
        if (document.Reason != "Factory") return [];
        var pallets = await db.Set<FactoryPallet>().AsNoTracking()
            .Where(row => row.ReceiptDocumentId == document.Id && row.ReceiptInspectionJson != null && row.ReceivedAt != null)
            .ToArrayAsync(ct);
        var supplementDamage = await (from carton in Cartons.AsNoTracking()
            join line in Lines.AsNoTracking() on carton.LineId equals line.Id
            where carton.DocumentId == document.Id && carton.ReceiptDisposition == "Damaged" && line.BatchId.HasValue
            orderby carton.CartonId
            select new QuarantineSource(carton.Id, carton.CartonId, line.BatchId!.Value, null,
                carton.ReceiptReason, carton.QuarantineLocation, false)).ToArrayAsync(ct);
        if (pallets.Length == 0) return supplementDamage;
        var palletIds = pallets.Select(row => row.Id).ToArray();
        var cartons = (await db.Set<FactoryCarton>().AsNoTracking()
            .Where(row => palletIds.Contains(row.PalletId)).ToArrayAsync(ct)).ToLookup(row => row.PalletId);
        var batches = await (from line in Lines.AsNoTracking()
            join batch in db.BatchRecords.AsNoTracking() on line.BatchId equals (Guid?)batch.Id
            where line.DocumentId == document.Id && batch.FactoryProductionBatchId != null
            select batch).Distinct().ToArrayAsync(ct);
        return (from pallet in pallets
            let date = FactoryTraceabilityService.VietnamDate(pallet.ReceivedAt!.Value)
            join batch in batches on new { ProductionId = (Guid?)pallet.ProductionBatchId, Date = (DateOnly?)date }
                equals new { ProductionId = batch.FactoryProductionBatchId, Date = batch.WarehouseReceiptDate }
            from result in ReceiptInspection.Read(pallet.ReceiptInspectionJson!).Where(row => row.Disposition == "Damaged")
            from carton in cartons[pallet.Id].Where(row => row.Code == result.CartonCode)
            orderby result.CartonCode
            select new QuarantineSource(carton.Id, carton.Code, batch.Id, null, result.Reason, result.QuarantineLocation, false))
            .Concat(supplementDamage).ToArray();
    }

    private sealed record QuarantineSource(Guid Id, string Code, Guid BatchId, Guid? LabelId,
        string? Reason, string? Location, bool CountedInStock);
}
