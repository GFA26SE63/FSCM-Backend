using System.Text.Json;
using FSCM.Application.Features.Inventory;
using FSCM.Application.Features.InventoryLocks;
using FSCM.Application.Features.QrLabels;
using FSCM.Domain.Entities;
using FSCM.Persistence.DbContexts;
using Microsoft.EntityFrameworkCore;

namespace FSCM.Persistence.Inventory;

public sealed record LockedDisposalTarget(Guid Id, string Kind, string Code, string WarehouseCode,
    string WarehouseName, string[] BatchCodes, decimal Qty);

public sealed partial class DisposalService
{
    private sealed record LockedStock(InventoryLock Hold, Batch Batch, InventoryBalance Balance, Warehouse Warehouse, bool QrTracked);
    private sealed record LockedChoice(LockedDisposalTarget Target, LockedStock[] Stock);

    public async Task<LockedDisposalTarget[]> LockedTargetsAsync(Guid actor, string role, CancellationToken ct) =>
        (await LockedChoicesAsync(actor, role, ct)).Select(choice => choice.Target).ToArray();

    private async Task<LockedChoice[]> LockedChoicesAsync(Guid actor, string role, CancellationToken ct)
    {
        var rows = await (from hold in db.InventoryLockRecords.AsNoTracking()
            join batch in db.BatchRecords.AsNoTracking() on hold.BatchId equals batch.Id
            join balance in db.InventoryBalanceRecords.AsNoTracking() on batch.Id equals balance.BatchId
            join warehouse in Warehouses(actor, role) on hold.WarehouseId equals warehouse.Id
            where warehouse.IsActive && hold.Status == InventoryLockStatuses.Active
                && hold.WarehouseId == batch.WarehouseId
            select new LockedStock(hold, batch, balance, warehouse, batch.FactoryProductionBatchId.HasValue ||
                db.BatchQrLabelRecords.Any(label => label.BatchId == batch.Id))).ToArrayAsync(ct);

        var choices = new List<LockedChoice>();
        foreach (var group in rows.GroupBy(row => (
            row.Hold.WarehouseId,
            Kind: row.Hold.PalletLockGroupId.HasValue ? "Pallet" : row.Hold.TargetCode is not null ? "Carton" : "Batch",
            Id: row.Hold.PalletLockGroupId ?? (row.Hold.TargetCode is not null ? row.Hold.Id : row.Batch.Id))))
        {
            var stock = group.OrderBy(row => row.Hold.Id).ToArray();
            if (stock.Any(row => row.Hold.RequiresResolution || row.Hold.Reason == InventoryLockReasons.PickingQuarantine))
                continue;
            if (stock.GroupBy(row => row.Batch.Id).Any(lot =>
                lot.Sum(row => row.Hold.LockedQuantity) > lot.First().Balance.PhysicalQuantity - lot.First().Balance.ReservedQuantity))
                continue;
            var first = stock[0];
            var quantity = stock.Sum(row => row.Hold.LockedQuantity);
            if (group.Key.Kind == "Batch" && first.QrTracked && quantity != first.Balance.PhysicalQuantity)
                continue;
            choices.Add(new(new(group.Key.Id, group.Key.Kind, first.Hold.TargetCode ?? first.Batch.BatchCode,
                first.Warehouse.Code, first.Warehouse.Name, stock.Select(row => row.Batch.BatchCode).Distinct().Order().ToArray(),
                quantity), stock));
        }
        return choices.OrderBy(choice => choice.Target.WarehouseCode).ThenBy(choice => choice.Target.Code).ToArray();
    }

    private async Task DisposeLockedStockAsync(WriteOff document, Guid batchId,
        (LockedDisposalTarget Target, LockedStock Row)[] selection, string method, Guid actor, DateTimeOffset now, CancellationToken ct)
    {
        var batch = await db.BatchRecords.SingleAsync(row => row.Id == batchId, ct);
        var balance = await db.InventoryBalanceRecords.SingleAsync(row => row.BatchId == batchId, ct);
        var lockIds = selection.Select(item => item.Row.Hold.Id).Distinct().ToArray();
        var holds = await db.InventoryLockRecords.Where(hold => lockIds.Contains(hold.Id)).ToArrayAsync(ct);
        var quantity = holds.Sum(hold => hold.LockedQuantity);
        EnsureBatchQuantityMatchesBalance(batch, balance);
        if (holds.Length != lockIds.Length || holds.Any(hold => hold.Status != InventoryLockStatuses.Active || hold.RequiresResolution) ||
            quantity > balance.PhysicalQuantity - balance.ReservedQuantity)
            throw InventoryOperationException.Conflict("Tồn, giữ chỗ hoặc khóa hàng đã thay đổi. Tải lại danh sách trước khi hủy.");

        foreach (var portion in selection.GroupBy(item => item.Target))
        {
            var target = portion.Key;
            var portionIds = portion.Select(item => item.Row.Hold.Id).ToArray();
            var portionQty = holds.Where(hold => portionIds.Contains(hold.Id)).Sum(hold => hold.LockedQuantity);
            BatchQrLabel[] labels;
            if (target.Kind == "Batch")
            {
                labels = await db.BatchQrLabelRecords.Where(label => label.BatchId == batchId &&
                    label.CurrentWarehouseId == document.WarehouseId &&
                    (label.Status == QrLabelStatuses.Available || label.Status == QrLabelStatuses.Picked)).ToArrayAsync(ct);
                var qrTracked = batch.FactoryProductionBatchId.HasValue ||
                    await db.BatchQrLabelRecords.AnyAsync(label => label.BatchId == batchId, ct);
                if (labels.Any(label => label.Status == QrLabelStatuses.Picked) ||
                    qrTracked && labels.Sum(label => label.Quantity) != portionQty)
                    throw InventoryOperationException.Conflict("Lô còn thùng đang soạn hoặc tem QR không khớp với tồn cần hủy.");
            }
            else
            {
                labels = await db.BatchQrLabelRecords.Where(label => label.InventoryLockId.HasValue &&
                    portionIds.Contains(label.InventoryLockId.Value)).ToArrayAsync(ct);
                if (labels.Sum(label => label.Quantity) != portionQty || labels.Any(label =>
                    label.Status != QrLabelStatuses.Quarantined || label.BatchId != batchId ||
                    label.CurrentWarehouseId != document.WarehouseId))
                    throw InventoryOperationException.Conflict("Danh sách thùng bị khóa đã thay đổi. Tải lại trước khi hủy.");
            }

            db.WriteOffItemRecords.Add(new WriteOffItem
            {
                Id = Guid.NewGuid(), WriteOffId = document.Id, BatchId = batchId, Quantity = portionQty, CreatedAt = now,
                Reason = JsonSerializer.Serialize(new LineMetadata(target.Kind, target.Code, labels.Select(label => label.QrCode).Order().ToArray()))
            });
            foreach (var label in labels)
            {
                var previous = label.Status;
                label.Status = QrLabelStatuses.Invalidated; label.InvalidatedAt = now;
                label.CurrentPalletId = null; label.InventoryLockId = null; label.Version++; label.UpdatedAt = now;
                db.QrLabelEventRecords.Add(new QrLabelEvent
                {
                    Id = Guid.NewGuid(), BatchQrLabelId = label.Id, WarehouseId = document.WarehouseId,
                    PerformedByUserId = actor, OperationKey = $"writeoff:{document.Id:N}:{label.Id:N}",
                    EventType = QrLabelEventTypes.Invalidated, FromStatus = previous, ToStatus = label.Status,
                    Quantity = label.Quantity, ReferenceCode = document.WriteOffCode, Note = method, OccurredAt = now
                });
            }
        }

        foreach (var hold in holds)
        {
            hold.Status = InventoryLockStatuses.WrittenOff; hold.ReleasedByUserId = actor;
            hold.ReleasedAt = now; hold.UpdatedAt = now; hold.Version++;
        }
        balance.PhysicalQuantity -= quantity;
        balance.AvailableQuantity = balance.PhysicalQuantity - balance.ReservedQuantity;
        balance.Version++; balance.UpdatedAt = now;
        batch.Quantity -= quantity;
        if (batch.Quantity == 0) batch.StockStatus = BatchStockStatuses.Depleted;
        batch.Version++; batch.UpdatedAt = now;
        db.InventoryTransactionRecords.Add(new InventoryTransaction
        {
            Id = Guid.NewGuid(), BatchId = batchId, WarehouseId = document.WarehouseId,
            ProductId = batch.ProductId, CreatedByUserId = actor, TransactionType = InventoryTransactionTypes.WriteOff,
            SourceType = "WriteOff", SourceId = document.Id, ReferenceCode = document.WriteOffCode,
            PhysicalQuantityDelta = -quantity, PhysicalQuantityAfter = balance.PhysicalQuantity,
            ReservedQuantityAfter = balance.ReservedQuantity, AvailableQuantityAfter = balance.AvailableQuantity,
            Note = method, OccurredAt = now
        });
    }
}
