using System.Text.Json;
using FSCM.Application.Features.Inventory;
using FSCM.Application.Features.InventoryLocks;
using FSCM.Application.Features.QrLabels;
using FSCM.Application.Features.Stocktakes;
using FSCM.Domain.Entities;
using Microsoft.EntityFrameworkCore;

namespace FSCM.Persistence.Stocktakes;

public sealed partial class StocktakeService
{
    private sealed record StockState(Batch Batch, InventoryBalance Balance, BatchQrLabel[] Labels,
        HashSet<Guid> RecoverableIds, InventoryLock[] Locks);

    private async Task<StockState> StockAsync(Guid batchId, Guid warehouseId, CancellationToken ct, bool tracking = false)
    {
        var batches = tracking ? db.BatchRecords.AsTracking() : db.BatchRecords.AsNoTracking();
        var balances = tracking ? db.InventoryBalanceRecords.AsTracking() : db.InventoryBalanceRecords.AsNoTracking();
        var labels = tracking ? db.BatchQrLabelRecords.AsTracking() : db.BatchQrLabelRecords.AsNoTracking();
        var batch = await batches.SingleOrDefaultAsync(b => b.Id == batchId && b.WarehouseId == warehouseId, ct)
            ?? throw InventoryOperationException.Conflict("Lô hàng không còn thuộc kho kiểm kê.");
        var balance = await balances.SingleOrDefaultAsync(b => b.BatchId == batchId, ct)
            ?? throw InventoryOperationException.Conflict("Lô chưa có sổ tồn kho.");
        var recoverableIds = await labels.Where(l => l.BatchId == batchId && l.CurrentWarehouseId == warehouseId
            && l.Status == QrLabelStatuses.Missing
            && db.QrLabelEventRecords.Where(e => e.BatchQrLabelId == l.Id && e.FromStatus != e.ToStatus).OrderByDescending(e => e.OccurredAt)
                .ThenByDescending(e => e.Id).Select(e => e.EventType).FirstOrDefault() == "StocktakeMissing")
            .Select(l => l.Id).ToArrayAsync(ct);
        // An issued shipment already deducted physical stock; its QR may remain Picked until dispatch.
        var issuedLabels = from picked in db.QrLabelEventRecords
            join list in db.PickingListRecords on picked.ReferenceCode equals list.PickingCode
            join shipment in db.ShipmentRecords on list.Id equals shipment.PickingListId
            where picked.EventType == QrLabelEventTypes.Picked && shipment.IssuedAt != null && picked.WarehouseId == shipment.WarehouseId
            select picked.BatchQrLabelId;
        var heldPickingLabels = from inspection in db.QrLabelEventRecords
            join hold in db.InventoryLockRecords on inspection.Id equals hold.Id
            where hold.BatchId == batchId && hold.Reason == InventoryLockReasons.PickingQuarantine &&
                hold.Status == InventoryLockStatuses.Active
            select inspection.BatchQrLabelId;
        var current = await labels.Where(l => l.BatchId == batchId && l.CurrentWarehouseId == warehouseId
            && (l.Status == QrLabelStatuses.Available || l.Status == QrLabelStatuses.Picked && !issuedLabels.Contains(l.Id) ||
                l.Status == QrLabelStatuses.Quarantined && (l.InventoryLockId.HasValue || heldPickingLabels.Contains(l.Id)) ||
                recoverableIds.Contains(l.Id)))
            .ToArrayAsync(ct);
        var locks = await db.InventoryLockRecords.AsNoTracking().Where(l => l.BatchId == batchId
            && l.Status == InventoryLockStatuses.Active).ToArrayAsync(ct);
        return new(batch, balance, current, recoverableIds.ToHashSet(), locks);
    }

    private async Task<StocktakeLine> SnapshotAsync(Guid batchId, Guid warehouseId, CancellationToken ct)
    {
        var stock = await StockAsync(batchId, warehouseId, ct);
        var product = await db.ProductRecords.AsNoTracking().SingleAsync(p => p.Id == stock.Batch.ProductId, ct);
        if (stock.Batch.Quantity != stock.Balance.PhysicalQuantity)
            throw InventoryOperationException.Conflict($"Lô {stock.Batch.BatchCode}: số lượng lô và sổ tồn không khớp. Cần xử lý dữ liệu trước khi kiểm kê.");
        // Tracking is persistent: a batch with historical QR cannot fall back to identity-free numeric stock.
        var qrTracked = stock.Batch.FactoryProductionBatchId is not null
            || await db.BatchQrLabelRecords.AnyAsync(l => l.BatchId == batchId, ct);
        if (qrTracked && stock.Labels.Where(l => !stock.RecoverableIds.Contains(l.Id)).Sum(l => l.Quantity) != stock.Balance.PhysicalQuantity)
            throw InventoryOperationException.Conflict($"Lô {stock.Batch.BatchCode}: tổng số thùng QR và sổ tồn không khớp. Cần xử lý dữ liệu trước khi kiểm kê.");
        return new StocktakeLine {
            Id = Guid.NewGuid(), BatchId = batchId, BatchCode = stock.Batch.BatchCode, Sku = product.Sku,
            ProductName = product.Name, ExpirationDate = stock.Batch.ExpirationDate,
            BalanceVersion = stock.Balance.Version, BatchVersion = stock.Batch.Version,
            SystemQuantity = stock.Balance.PhysicalQuantity, ReservedQuantity = stock.Balance.ReservedQuantity,
            LockedQuantity = stock.Locks.Sum(l => l.LockedQuantity), LockFingerprint = LockFingerprint(stock.Locks),
            QrTracked = qrTracked,
            Labels = stock.Labels.Select(l => new StocktakeLabel {
                Id = Guid.NewGuid(), LabelId = l.Id, QrCode = l.QrCode, Quantity = l.Quantity,
                Status = l.Status, LabelVersion = l.Version, Recoverable = stock.RecoverableIds.Contains(l.Id)
            }).ToList()
        };
    }

    private static string LockFingerprint(InventoryLock[] locks) => Hash(JsonSerializer.Serialize(locks.OrderBy(l => l.Id)
        .Select(l => new { l.Id, l.Version, l.LockedQuantity, l.RequiresResolution, l.WarehouseId })));

    private static void EnsureFresh(StocktakeLine line, StockState stock)
    {
        StocktakeRules.ValidateSnapshot(line.BalanceVersion, stock.Balance.Version,
            line.BatchVersion, stock.Batch.Version, line.SystemQuantity, stock.Balance.PhysicalQuantity);
        if (stock.Batch.Quantity != line.SystemQuantity || stock.Balance.ReservedQuantity != line.ReservedQuantity
            || LockFingerprint(stock.Locks) != line.LockFingerprint || stock.Labels.Length != line.Labels.Count)
            throw InventoryOperationException.Conflict("Tồn, giữ chỗ, khóa hàng hoặc mã QR đã thay đổi. Chốt lại số hệ thống và kiểm đếm lại.");
        foreach (var saved in line.Labels)
        {
            var current = stock.Labels.SingleOrDefault(l => l.Id == saved.LabelId);
            if (current is null || current.Version != saved.LabelVersion || current.Status != saved.Status
                || current.Quantity != saved.Quantity || current.QrCode != saved.QrCode
                || stock.RecoverableIds.Contains(current.Id) != saved.Recoverable)
                throw InventoryOperationException.Conflict("Mã QR đã thay đổi sau mốc kiểm kê. Chốt lại số hệ thống và kiểm đếm lại.");
        }
    }

    private async Task EnsureFreshAsync(StocktakeLine line, Guid warehouseId, CancellationToken ct) =>
        EnsureFresh(line, await StockAsync(line.BatchId, warehouseId, ct));

    private async Task<bool> IsStaleAsync(StocktakeLine line, Guid warehouseId, CancellationToken ct)
    {
        try { await EnsureFreshAsync(line, warehouseId, ct); return false; }
        catch (InventoryOperationException error) when (error.Code == "conflict") { return true; }
    }

    private async Task ApproveAsync(Stocktake document, Guid actor, CancellationToken ct)
    {
        var now = clock.GetUtcNow();
        foreach (var line in document.Lines)
        {
            StocktakeRules.ValidateSubmission(line.ActualQuantity, line.SystemQuantity, line.Reason);
            var stock = await StockAsync(line.BatchId, document.WarehouseId, ct, true);
            EnsureFresh(line, stock);
            var actual = line.ActualQuantity!.Value;
            var difference = actual - line.SystemQuantity;
            // A lock may already overlap a reservation. Equal counts do not consume either.
            if (difference < 0)
                StocktakeRules.ValidateProtectedStock(actual, stock.Balance.ReservedQuantity, stock.Locks.Sum(l => l.LockedQuantity));
            var identityChanged = false;
            foreach (var saved in line.Labels)
            {
                var label = stock.Labels.Single(l => l.Id == saved.LabelId);
                if (label.Status == QrLabelStatuses.Picked && !saved.Counted)
                    throw InventoryOperationException.Conflict("Có thùng thiếu đang được soạn cho đơn. Xử lý phiếu soạn và kiểm đếm lại trước khi duyệt.");
                if (label.Status == QrLabelStatuses.Quarantined && !saved.Counted)
                    throw InventoryOperationException.Conflict("Có thùng cách ly chưa được kiểm đếm. Xử lý trên chứng từ cách ly trước khi duyệt.");
                var missing = !saved.Counted && label.Status == QrLabelStatuses.Available;
                var found = saved.Counted && saved.Recoverable;
                if (!missing && !found) continue;
                var from = label.Status;
                label.Status = missing ? QrLabelStatuses.Missing : QrLabelStatuses.Available;
                label.CurrentPalletId = null;
                label.Version++; label.UpdatedAt = now;
                db.QrLabelEventRecords.Add(new QrLabelEvent {
                    Id = Guid.NewGuid(), BatchQrLabelId = label.Id, WarehouseId = document.WarehouseId,
                    PerformedByUserId = actor, OperationKey = $"stocktake:{document.Id:N}:{label.Id:N}",
                    EventType = missing ? "StocktakeMissing" : "StocktakeFound", FromStatus = from, ToStatus = label.Status,
                    Quantity = label.Quantity, ReferenceCode = document.Code,
                    // QR events predate stocktakes and limit notes to 500; the full reason remains on the document/ledger.
                    Note = line.Reason?.Length > 500 ? line.Reason[..500] : line.Reason, OccurredAt = now
                });
                identityChanged = true;
            }
            if (difference == 0 && !identityChanged) continue;
            stock.Balance.PhysicalQuantity = actual;
            stock.Balance.AvailableQuantity = actual - stock.Balance.ReservedQuantity;
            stock.Balance.Version++; stock.Balance.UpdatedAt = now;
            stock.Batch.Quantity = actual;
            stock.Batch.StockStatus = actual == 0 ? BatchStockStatuses.Depleted : BatchStockStatuses.InStock;
            stock.Batch.Version++; stock.Batch.UpdatedAt = now;
            db.InventoryTransactionRecords.Add(new InventoryTransaction {
                Id = Guid.NewGuid(), BatchId = line.BatchId, WarehouseId = document.WarehouseId,
                ProductId = stock.Batch.ProductId, CreatedByUserId = actor,
                TransactionType = difference >= 0 ? InventoryTransactionTypes.AdjustmentIncrease : InventoryTransactionTypes.AdjustmentDecrease,
                SourceType = "Stocktake", SourceId = document.Id, ReferenceCode = document.Code,
                PhysicalQuantityDelta = difference, ReservedQuantityDelta = 0,
                PhysicalQuantityAfter = actual, ReservedQuantityAfter = stock.Balance.ReservedQuantity,
                AvailableQuantityAfter = stock.Balance.AvailableQuantity, Note = line.Reason, OccurredAt = now
            });
        }
    }
}
