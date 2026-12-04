using FSCM.Application.Features.Inventory;
using FSCM.Application.Features.Picking;
using FSCM.Application.Features.QrLabels;
using FSCM.Domain.Entities;
using FSCM.Persistence.DbContexts;
using Microsoft.EntityFrameworkCore;

namespace FSCM.Persistence.WarehouseWork;

public sealed partial class WarehouseWorkService
{
    private async Task<Guid> PostTransferReceiptAsync(WarehouseDocument receipt, int version, Guid actor,
        ReceiptCartonInspection[] exceptions, CancellationToken ct)
    {
        if (exceptions.Any(row => row is null || string.IsNullOrWhiteSpace(row.CartonCode) ||
            row.Disposition is not ("Damaged" or "Missing")))
            throw PickingOperationException.Validation("Chỉ ghi ngoại lệ cho carton hỏng hoặc thiếu.");

        string inspection;
        try { inspection = ReceiptInspection.Normalize(exceptions.Select(row => row.CartonCode), exceptions); }
        catch (ArgumentException e) { throw PickingOperationException.Validation(e.Message); }
        var requestHash = Hash(inspection, actor);
        var key = $"wd-receive:{receipt.Id:N}:{version}";
        var previous = await db.Set<WarehouseTransferEvent>().AsNoTracking()
            .SingleOrDefaultAsync(x => x.OperationKey == key, ct);
        if (previous is not null)
        {
            if (previous.ReceiptRequestHash != requestHash)
                throw PickingOperationException.Conflict("Lượt ghi nhận này đã có kết quả khác.");
            return receipt.Id;
        }

        if (receipt is { Status: "Posted", SourceDocumentId: { } issueId } && exceptions.Length == 0 &&
            await db.Set<WarehouseTransferEvent>().AnyAsync(x => x.OperationKey == $"wd-receive:{issueId:N}", ct))
            return receipt.Id;
        Version(receipt, version);
        if (receipt.Status != "Open" || !receipt.SourceDocumentId.HasValue)
            throw PickingOperationException.Conflict("Phiếu không nhận thêm carton.");

        var transfer = await db.Set<WarehouseTransfer>()
            .SingleOrDefaultAsync(x => x.SourceIssueDocumentId == receipt.SourceDocumentId, ct);
        if (transfer is null || transfer.Status != "InTransit" || transfer.DestinationWarehouseId != receipt.WarehouseId)
            throw PickingOperationException.Conflict("Điều phối chưa ở trạng thái đang vận tải.");

        var cartons = await Cartons.Where(x => x.DocumentId == receipt.Id).ToArrayAsync(ct);
        var pending = cartons.Where(x => x.ResolvedAt is null).ToDictionary(x => x.CartonId, StringComparer.Ordinal);
        var byCode = ReceiptInspection.Read(inspection).ToDictionary(row => row.CartonCode, StringComparer.Ordinal);
        foreach (var row in byCode.Values)
        {
            if (!pending.TryGetValue(row.CartonCode, out var carton))
                throw PickingOperationException.Conflict("Carton không thuộc phiếu nhập hoặc đã được ghi nhận.");
            if ((row.Disposition == "Damaged") != carton.ScannedAt.HasValue)
                throw PickingOperationException.Validation("Phải quét carton hỏng; chỉ xác nhận thiếu carton chưa quét.");
        }

        var resolutions = pending.Values.Where(c => c.ScannedAt.HasValue || byCode.ContainsKey(c.CartonId)).ToArray();
        if (resolutions.Length == 0)
            throw PickingOperationException.Validation("Quét carton đã đến hoặc ghi rõ carton thiếu trước khi lưu.");

        var items = await db.Set<WarehouseTransferItem>().Where(x => x.WarehouseTransferId == transfer.Id)
            .ToDictionaryAsync(x => x.Id, ct);
        var itemIds = items.Keys.ToArray();
        var links = await db.Set<WarehouseTransferLabel>().Where(x => itemIds.Contains(x.WarehouseTransferItemId))
            .ToDictionaryAsync(x => x.BatchQrLabelId, ct);
        if (cartons.Length != links.Count || cartons.Any(c => !c.LabelId.HasValue || !links.ContainsKey(c.LabelId.Value)))
            throw PickingOperationException.Conflict("Danh sách carton trên phiếu không khớp với chuyến luân chuyển.");
        var labelIds = resolutions.Select(x => x.LabelId).ToArray();
        var labels = await db.BatchQrLabelRecords.Where(x => labelIds.Contains(x.Id)).ToDictionaryAsync(x => x.Id, ct);
        if (resolutions.Any(c => !labels.TryGetValue(c.LabelId!.Value, out var label) ||
            label.Status != QrLabelStatuses.InTransit || label.CurrentWarehouseId != transfer.SourceWarehouseId))
            throw PickingOperationException.Conflict("Trạng thái hoặc nguồn gốc carton đã thay đổi.");

        var lines = await Lines.Where(x => x.DocumentId == receipt.Id).ToDictionaryAsync(x => x.Id, ct);
        var now = clock.GetUtcNow();
        foreach (var group in resolutions.GroupBy(c => c.LineId))
        {
            var line = lines[group.Key];
            var accepted = group.Count(c => !byCode.ContainsKey(c.CartonId));
            Batch? destination = null;
            if (group.Any(c => byCode.GetValueOrDefault(c.CartonId)?.Disposition != "Missing"))
            {
                destination = await TransferDestinationBatchAsync(receipt, line, now, ct);
                if (accepted > 0)
                    await CreditTransferStockAsync(receipt, destination, accepted, actor, now, ct);
            }
            foreach (var carton in group)
            {
                var row = byCode.GetValueOrDefault(carton.CartonId);
                carton.ReceiptDisposition = row?.Disposition ?? "Accepted";
                carton.ReceiptReason = row?.Reason;
                carton.QuarantineLocation = row?.QuarantineLocation;
                carton.ResolvedAt = now;

                var label = labels[carton.LabelId!.Value];
                var link = links[label.Id];
                var item = items[link.WarehouseTransferItemId];
                if (row?.Disposition != "Missing")
                {
                    var destinationId = destination!.Id;
                    label.BatchId = destinationId;
                    label.CurrentWarehouseId = receipt.WarehouseId;
                    link.ReceivedAt = now;
                    item.DestinationBatchId = destinationId;
                }
                if (row is null) item.ReceivedQuantity += link.Quantity;

                item.UpdatedAt = now;
                label.Status = row?.Disposition switch
                {
                    "Missing" => QrLabelStatuses.Missing,
                    "Damaged" => QrLabelStatuses.Quarantined,
                    _ => QrLabelStatuses.Available
                };
                label.Version++;
                label.UpdatedAt = now;
                var note = row?.Disposition == "Damaged" ? $"{row.Reason} | Cách ly: {row.QuarantineLocation}" : row?.Reason;
                Event(label, receipt, actor, row?.Disposition switch
                {
                    "Missing" => QrLabelEventTypes.Missing,
                    "Damaged" => QrLabelEventTypes.Inspected,
                    _ => QrLabelEventTypes.Received
                }, QrLabelStatuses.InTransit, label.Status, note);
            }
        }

        var pendingItems = cartons.Where(c => c.ResolvedAt is null)
            .Select(c => links[c.LabelId!.Value].WarehouseTransferItemId).ToHashSet();
        foreach (var item in items.Values)
            item.Status = pendingItems.Contains(item.Id) ? "InTransit" : "Received";
        var closed = pendingItems.Count == 0;
        if (closed)
        {
            transfer.Status = "Received";
            transfer.ReceivedAt = now;
            receipt.Status = "Posted";
            receipt.PostedAt = now;
        }
        transfer.Version++;
        transfer.UpdatedAt = now;
        receipt.Version++;
        db.Set<WarehouseTransferEvent>().Add(new()
        {
            Id = Guid.NewGuid(), WarehouseTransferId = transfer.Id, PerformedByUserId = actor,
            OperationKey = key, ReceiptRequestHash = requestHash, Action = closed ? "Received" : "PartiallyReceived",
            FromStatus = "InTransit", ToStatus = transfer.Status, OccurredAt = now,
            Note = $"Đạt: {resolutions.Count(c => c.ReceiptDisposition == "Accepted")}; cách ly: {resolutions.Count(c => c.ReceiptDisposition == "Damaged")}; thiếu: {resolutions.Count(c => c.ReceiptDisposition == "Missing")}."
        });
        await db.SaveChangesAsync(ct);
        return receipt.Id;
    }

    private async Task<Batch> TransferDestinationBatchAsync(WarehouseDocument receipt, WarehouseDocumentLine line,
        DateTimeOffset now, CancellationToken ct)
    {
        var source = await db.BatchRecords.SingleAsync(b => b.Id == line.BatchId, ct);
        if (source.WarehouseId == receipt.WarehouseId) return source;

        var date = FactoryTraceabilityService.VietnamDate(now);
        var destination = db.BatchRecords.Local.FirstOrDefault(b => b.WarehouseId == receipt.WarehouseId &&
            b.ProductId == source.ProductId && b.FactoryProductionBatchId == source.FactoryProductionBatchId &&
            (source.FactoryProductionBatchId == null || b.WarehouseReceiptDate == date) &&
            b.ProductionDate == source.ProductionDate && b.ExpirationDate == source.ExpirationDate)
            ?? await db.BatchRecords.SingleOrDefaultAsync(b => b.WarehouseId == receipt.WarehouseId &&
                b.ProductId == source.ProductId && b.FactoryProductionBatchId == source.FactoryProductionBatchId &&
                (source.FactoryProductionBatchId == null || b.WarehouseReceiptDate == date) &&
                b.ProductionDate == source.ProductionDate && b.ExpirationDate == source.ExpirationDate, ct);
        if (destination is null)
        {
            string code;
            if (source.FactoryProductionBatchId.HasValue)
            {
                var warehouse = await db.WarehouseRecords.SingleAsync(w => w.Id == receipt.WarehouseId, ct);
                var product = await db.ProductRecords.SingleAsync(p => p.Id == source.ProductId, ct);
                var production = await db.Set<FactoryProductionBatch>().SingleAsync(b => b.Id == source.FactoryProductionBatchId, ct);
                code = FactoryTraceabilityService.StockCode(warehouse.Code, product.Sku, production.Code, date, source.ExpirationDate);
            }
            else
                code = await BusinessDocumentNumbers.NextCodeAsync(db, "TR", now, ct);
            destination = new()
            {
                Id = Guid.NewGuid(), ParentBatchId = source.Id, RootBatchId = source.RootBatchId ?? source.Id,
                WarehouseId = receipt.WarehouseId, ProductId = source.ProductId, BatchCode = code,
                FactoryProductionBatchId = source.FactoryProductionBatchId, WarehouseReceiptDate = date,
                ProductionDate = source.ProductionDate, ExpirationDate = source.ExpirationDate,
                ExpiryStatus = source.ExpiryStatus, StockStatus = BatchStockStatuses.Depleted, CreatedAt = now
            };
            db.BatchRecords.Add(destination);
        }
        line.BatchId = destination.Id;
        line.BatchCode = destination.BatchCode;
        return destination;
    }

    private async Task CreditTransferStockAsync(WarehouseDocument receipt, Batch batch, int accepted,
        Guid actor, DateTimeOffset now, CancellationToken ct)
    {
        var balance = db.InventoryBalanceRecords.Local.FirstOrDefault(b => b.BatchId == batch.Id)
            ?? await db.InventoryBalanceRecords.SingleOrDefaultAsync(b => b.BatchId == batch.Id, ct);
        if (balance is null)
        {
            balance = new() { Id = Guid.NewGuid(), BatchId = batch.Id };
            db.InventoryBalanceRecords.Add(balance);
        }
        balance.PhysicalQuantity += accepted;
        balance.AvailableQuantity = balance.PhysicalQuantity - balance.ReservedQuantity;
        if (balance.AvailableQuantity < 0) throw PickingOperationException.Conflict("Tồn khả dụng âm.");
        balance.Version++;
        balance.UpdatedAt = now;
        batch.Quantity += accepted;
        batch.StockStatus = BatchStockStatuses.InStock;
        batch.Version++;
        batch.UpdatedAt = now;
        Ledger(receipt, batch, balance, actor, accepted, 0, InventoryTransactionTypes.TransferReceipt);
    }
}
