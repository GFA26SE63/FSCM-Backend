using FSCM.Application.Features.DeliveryWaves;
using FSCM.Application.Features.Orders;
using FSCM.Persistence.DbContexts;
using FSCM.Persistence.ShelfLifeDiscounts;
using FSCM.Persistence.WarehouseWork;
using Microsoft.EntityFrameworkCore;

namespace FSCM.Persistence.DeliveryWaves;

public sealed class DeliveryQuotePricing(AppDbContext db, IFactoryGateway factory)
{
    public async Task<DeliveryPriceProjection[]> ProjectAsync(Guid rootId, DateTimeOffset pricedAt, CancellationToken ct)
    {
        var rows = await (from plan in db.DeliveryPlans.AsNoTracking()
            join wave in db.DeliveryWaves on plan.Id equals wave.DeliveryPlanId
            join source in db.DeliveryWaveLines on wave.Id equals source.DeliveryWaveId
            join product in db.ProductRecords on source.ProductId equals product.Id
            where plan.SalesOrderId == rootId && wave.ExecutionOrderId == null && wave.Status != "Cancelled"
            orderby wave.Sequence, source.ProductId, source.SourceKey, source.Id
            select new { Wave = wave, Source = source, Product = product }).ToArrayAsync(ct);
        if (rows.Length == 0) return [];

        var lines = await db.SalesOrderLineRecords.AsNoTracking().Where(x => x.SalesOrderId == rootId)
            .ToDictionaryAsync(x => x.ProductId, ct);
        var table = await new ShelfLifeDiscountStore(db).FindEffectiveAtAsync(pricedAt, ct);
        var batchIds = rows.Where(x => x.Source.SourceKind == "Inventory")
            .Select(x => SourceId(x.Source.SourceKey, "Inventory")).Distinct().ToArray();
        var batches = await db.BatchRecords.AsNoTracking().Where(b => batchIds.Contains(b.Id))
            .ToDictionaryAsync(x => x.Id, ct);
        var productionIds = rows.Where(x => x.Source.SourceKind == "Production")
            .Select(x => SourceId(x.Source.SourceKey, "Production")).ToHashSet();
        // This is the versioned, incremental supply cache used by delivery planning. No route
        // estimation or per-line factory requests are necessary to quote the agreed arrival.
        var today = DateOnly.FromDateTime(pricedAt.ToOffset(TimeSpan.FromHours(7)).DateTime);
        var supplies = productionIds.Count == 0 ? [] : (await factory.ProductionSupplyAsync(today, ct))
            .Where(x => productionIds.Contains(x.Id)).ToDictionary(x => x.Id);

        var result = new List<DeliveryPriceProjection>();
        foreach (var row in rows)
        {
            var source = row.Source;
            var wave = row.Wave;
            if (!lines.TryGetValue(source.ProductId, out var line))
                throw OrderOperationException.Conflict("Sản phẩm trên đợt giao không khớp với đơn đặt hàng.");
            DateOnly? made = null, expires = null;
            if (source.SourceKind == "Inventory")
            {
                if (!batches.TryGetValue(SourceId(source.SourceKey, "Inventory"), out var batch) ||
                    batch.ProductId != source.ProductId || batch.WarehouseId != wave.WarehouseId)
                    throw OrderOperationException.Conflict($"Cần xác nhận lại lô tồn kho cho {line.SkuSnapshot}.");
                made = batch.ProductionDate;
                expires = batch.ExpirationDate;
            }
            else if (source.SourceKind == "Production")
            {
                if (!supplies.TryGetValue(SourceId(source.SourceKey, "Production"), out var supply) ||
                    supply.Status != "Published" || supply.ProductId != source.ProductId ||
                    supply.DestinationWarehouseId != wave.WarehouseId ||
                    source.SourceVersion > 0 && source.SourceVersion != supply.Version ||
                    supply.ReadyAtWarehouseDate > wave.DeliveryDate || supply.ProductionDate is not { } date ||
                    date > supply.ReadyAtWarehouseDate || row.Product.ShelfLifeHours % 24 != 0)
                    throw OrderOperationException.Conflict($"Cần đồng bộ ngày sản xuất và lịch giao cho {line.SkuSnapshot}.");
                made = date;
                // Traceability derives the printed HSD from the manufacturing date in whole days.
                expires = date.AddDays(row.Product.ShelfLifeHours / 24);
            }
            var price = DeliveryPriceRules.Project(wave, source, line, row.Product, made, expires, table);
            if (source.SourceKind != "Unscheduled" && !price.MlorEligible)
                throw OrderOperationException.Conflict($"Lô {line.SkuSnapshot} không đủ hạn dùng tối thiểu tại ngày giao dự kiến.");
            result.Add(price);
        }
        return result.ToArray();
    }

    private static Guid SourceId(string? key, string kind) =>
        key is not null && key.StartsWith(kind + ":", StringComparison.Ordinal) &&
        Guid.TryParse(key.AsSpan(kind.Length + 1), out var id) ? id :
            throw OrderOperationException.Conflict("Cần điều phối lại nguồn giao hàng trước khi báo giá.");
}
