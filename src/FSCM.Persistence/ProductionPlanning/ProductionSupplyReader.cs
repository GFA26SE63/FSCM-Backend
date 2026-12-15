using System.Text.Json;
using FSCM.Application.Features.Catalog;
using FSCM.Application.Features.InternalTransfers;
using FSCM.Application.Features.Inventory;
using FSCM.Application.Features.InventoryLocks;
using FSCM.Application.Features.Picking;
using FSCM.Application.Features.ProductionPlanning;
using FSCM.Application.Features.QrLabels;
using FSCM.Application.Features.WarehouseConfiguration;
using FSCM.Domain.Entities;
using FSCM.Persistence.DbContexts;
using FSCM.Persistence.DeliveryWaves;
using FSCM.Persistence.WarehouseWork;
using Microsoft.EntityFrameworkCore;

namespace FSCM.Persistence.ProductionPlanning;

public sealed class ProductionSupplyReader(AppDbContext db, IFactoryGateway? factory = null, TimeProvider? clock = null)
{
    public async Task<ProductionSupplySnapshot> ReadAsync(DateOnly today, DateOnly end, CancellationToken ct)
    {
        var now = (clock ?? TimeProvider.System).GetUtcNow();
        var warnings = new List<string>();
        var warehouses = await db.WarehouseRecords.Where(w => w.IsActive).Select(w => w.Id).ToArrayAsync(ct);
        var products = await db.ProductRecords.Where(p => p.Status == ProductStatuses.Published)
            .Select(p => new { p.Id, p.Sku, p.ShelfLifeHours, p.ProductCategoryId }).ToArrayAsync(ct);
        var ids = products.Select(p => p.Id).ToArray();
        var categories = await db.ProductCategoryRecords.AsNoTracking().ToDictionaryAsync(c => c.Id, ct);
        var fallback = await SystemMlorAsync(now, ct);
        // A production forecast is not yet a retailer allocation. Use the catalog minimum.
        // Specific retailer rules continue to be enforced separately when allocating a real order.
        var life = products.ToDictionary(p => p.Id, p =>
        {
            var ratio = CategoryDefaultMlor.Resolve(p.ProductCategoryId, categories)?.DefaultMlorRatio ?? fallback;
            return new ProductionShelfLife(p.ShelfLifeHours > 0 ? p.ShelfLifeHours / 24 : null,
                (int)decimal.Ceiling(p.ShelfLifeHours * ratio / 24));
        });

        var lots = new List<ProductionSupplyLot>();
        var holds = (await DeliveryInventoryHolds.ReadAsync(db, null, ct, now, includeTentatives: true))
            .GroupBy(x => x.BatchId).ToDictionary(g => g.Key, g => g.Sum(x => x.Quantity));
        var balances = await (
            from batch in db.BatchRecords
            join balance in db.InventoryBalanceRecords on batch.Id equals balance.BatchId
            where ids.Contains(batch.ProductId) && warehouses.Contains(batch.WarehouseId)
                && batch.StockStatus == BatchStockStatuses.InStock && batch.ExpiryStatus != BatchExpiryStatuses.Expired
                && batch.ProductionDate <= today && batch.ExpirationDate >= today
                && balance.PhysicalQuantity > balance.ReservedQuantity
                && !db.RecallHeldBatches.Any(held => held.Id == batch.Id)
            select new
            {
                batch.Id, batch.ProductId, batch.WarehouseId, batch.ExpirationDate,
                Free = balance.PhysicalQuantity - balance.ReservedQuantity,
                Locked = db.InventoryLockRecords.Where(x => x.BatchId == batch.Id &&
                    x.Status == InventoryLockStatuses.Active).Sum(x => (decimal?)x.LockedQuantity) ?? 0m
            }).ToArrayAsync(ct);
        foreach (var batch in balances)
        {
            var free = batch.Free - batch.Locked - holds.GetValueOrDefault(batch.Id);
            if (free > 0) lots.Add(new(batch.ProductId, batch.WarehouseId, free, batch.ExpirationDate));
        }

        // A partly received transfer can stay InTransit after a carton was marked missing or damaged.
        // In those cases DispatchedQuantity - ReceivedQuantity alone would overstate inbound stock.
        var transfers = await (
            from transfer in db.WarehouseTransferRecords
            join item in db.WarehouseTransferItemRecords on transfer.Id equals item.WarehouseTransferId
            join lot in db.BatchRecords on item.SourceBatchId equals lot.Id
            where transfer.Status == InternalTransferStatuses.InTransit && transfer.DispatchedAt.HasValue
                && transfer.ReceivedAt == null && item.DispatchedQuantity > item.ReceivedQuantity
                && warehouses.Contains(transfer.DestinationWarehouseId) && ids.Contains(lot.ProductId)
                && lot.ExpiryStatus != BatchExpiryStatuses.Expired && lot.ExpirationDate >= today
                && !db.RecallHeldBatches.Any(held => held.Id == lot.Id)
            select new
            {
                lot.ProductId, lot.ExpirationDate, transfer.DestinationWarehouseId,
                Sent = transfer.DispatchedAt!.Value, Quantity = item.DispatchedQuantity - item.ReceivedQuantity,
                Tracked = db.WarehouseTransferLabelRecords.Any(x => x.WarehouseTransferItemId == item.Id),
                InTransit = (from link in db.WarehouseTransferLabelRecords
                             join label in db.BatchQrLabelRecords on link.BatchQrLabelId equals label.Id
                             where link.WarehouseTransferItemId == item.Id && link.ReceivedAt == null &&
                                   label.Status == QrLabelStatuses.InTransit && label.InventoryLockId == null &&
                                   label.CurrentWarehouseId == transfer.SourceWarehouseId
                             select (decimal?)link.Quantity).Sum() ?? 0m
            }).ToArrayAsync(ct);
        foreach (var row in transfers)
        {
            var sent = LocalDate(row.Sent);
            var open = row.Tracked ? Math.Min(row.Quantity, row.InTransit) : row.Quantity;
            if (open > 0 && sent <= today && sent <= end)
                lots.Add(new(row.ProductId, row.DestinationWarehouseId, open, row.ExpirationDate, sent));
        }

        var skus = products.ToDictionary(p => p.Sku, p => p.Id, StringComparer.Ordinal);
        await ReadFactoryAsync(lots, warehouses, skus, today, end, warnings, ct);
        return new(today, lots.ToArray(), life, warnings.ToArray());
    }

    private static DateOnly LocalDate(DateTimeOffset at) =>
        DateOnly.FromDateTime(at.ToOffset(TimeSpan.FromHours(7)).DateTime);

    private async Task<decimal> SystemMlorAsync(DateTimeOffset now, CancellationToken ct)
    {
        var raw = await db.SystemConfigurationRecords
            .Where(x => x.ConfigKey == BusinessConfigurationKeys.DefaultMlorRatio && x.IsActive && x.EffectiveFrom <= now)
            .OrderByDescending(x => x.Version).Select(x => x.ConfigValue).FirstOrDefaultAsync(ct);
        if (raw is null) return 0;
        using var json = JsonDocument.Parse(raw);
        return json.RootElement.ValueKind == JsonValueKind.Number && json.RootElement.TryGetDecimal(out var ratio)
            && ratio is > 0 and < 1 ? ratio : 0;
    }

    private async Task ReadFactoryAsync(List<ProductionSupplyLot> lots, Guid[] warehouses,
        Dictionary<string, Guid> skus, DateOnly today, DateOnly end, List<string> warnings, CancellationToken ct)
    {
        const string missing = "Chưa lấy được dữ liệu hàng đang chuyển từ nhà máy. Chưa trừ nguồn hàng này.";
        if (factory is null) { warnings.Add(missing); return; }
        var dispatched = new List<FactoryInboundPallet>();
        try
        {
            // Bound URL size as the gateway sends warehouse IDs as query parameters.
            foreach (var group in warehouses.Chunk(32))
                dispatched.AddRange(await factory.DispatchedAsync(group, ct));
        }
        catch (Exception ex) when (!ct.IsCancellationRequested &&
            ex is PickingOperationException or HttpRequestException or OperationCanceledException or TimeoutException
                or NotSupportedException)
        {
            warnings.Add(missing);
            return;
        }
        if (dispatched.Count == 0) return;

        // Warehouse receipt and factory acknowledgement are asynchronous. The WMS receipt
        // wins if a dispatched pallet still appears on the factory side during this window.
        var ids = dispatched.Select(x => x.PalletId).Distinct().ToArray();
        var received = await db.Set<FactoryPallet>().Where(x => ids.Contains(x.Id) &&
                (x.Status == "Received" || x.ReceivedAt != null || x.ReceiptDocumentId != null))
            .Select(x => x.Id).ToHashSetAsync(ct);
        var batchCodes = dispatched.Select(x => x.BatchCode).Distinct().ToArray();
        var recalled = await (from lot in db.Set<FactoryProductionBatch>()
                              join recall in db.Set<ProductionRecall>() on lot.Id equals recall.ProductionBatchId
                              where batchCodes.Contains(lot.Code)
                              select lot.Code).ToHashSetAsync(ct);
        foreach (var row in dispatched.DistinctBy(x => x.PalletId))
        {
            if (received.Contains(row.PalletId) || recalled.Contains(row.BatchCode) ||
                row.ReceiptDocumentId != null || row.ExpirationDate < today || row.CartonCount <= 0 ||
                row.DispatchedAt is not { } at || !warehouses.Contains(row.DestinationWarehouseId) ||
                !skus.TryGetValue(row.Sku, out var product)) continue;
            var sent = LocalDate(at);
            if (sent <= today && sent <= end)
                lots.Add(new(product, row.DestinationWarehouseId, row.CartonCount, row.ExpirationDate, sent));
        }
    }
}
