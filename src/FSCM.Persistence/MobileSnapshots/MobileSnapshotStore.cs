using FSCM.Application.Features.MobileSnapshots;
using FSCM.Application.Features.Inventory;
using FSCM.Application.Features.Promotions;
using FSCM.Domain.Entities;
using FSCM.Persistence.DbContexts;
using Microsoft.EntityFrameworkCore;
using System.Text.Json;

namespace FSCM.Persistence.MobileSnapshots;

public sealed class MobileSnapshotStore(AppDbContext dbContext) : IMobileSnapshotStore
{
    public async Task<MobileSnapshotData> LoadAsync(
        Guid salesUserId, DateTimeOffset effectiveAt, CancellationToken cancellationToken)
    {
        var retailerIds = await (
            from assignment in dbContext.RetailerSalesAssignmentRecords.AsNoTracking()
            join member in dbContext.SalesGroupMemberRecords.AsNoTracking()
                on assignment.SalesGroupId equals member.SalesGroupId
            where assignment.IsActive && member.IsActive && member.UserAccountId == salesUserId
            select assignment.RetailerId).Distinct().ToArrayAsync(cancellationToken);

        var ownRetailerIds = await dbContext.RetailerRecords.AsNoTracking()
            .Where(item => item.UserAccountId == salesUserId && item.Status == "Active")
            .Select(item => item.Id).ToArrayAsync(cancellationToken);
        var isRetailer = await dbContext.UserAccountRecords.AsNoTracking()
            .AnyAsync(item => item.Id == salesUserId && item.Role == "Retailer", cancellationToken);
        if (isRetailer) retailerIds = ownRetailerIds;

        var retailerQuery = dbContext.RetailerRecords.AsNoTracking().Where(x => retailerIds.Contains(x.Id));
        var categoryQuery = dbContext.ProductCategoryRecords.AsNoTracking().Where(x => x.IsActive);
        var productQuery = dbContext.ProductRecords.AsNoTracking()
            .Where(x => x.Status == ProductStatuses.Published);
        var priceQuery = dbContext.ProductPriceRecords.AsNoTracking().Where(x =>
            x.IsActive && x.EffectiveFrom <= effectiveAt &&
            (!x.EffectiveTo.HasValue || x.EffectiveTo.Value > effectiveAt));
        var promotionQuery = dbContext.PromotionRecords.AsNoTracking().Where(x =>
            x.PromotionType == PromotionTypes.Campaign && x.IsActive &&
            x.StartAt <= effectiveAt && x.EndAt >= effectiveAt);
        var mlorQuery = dbContext.RetailerProductMlorRecords.AsNoTracking()
            .Where(x => retailerIds.Contains(x.RetailerId) && x.IsActive &&
                x.EffectiveFrom <= effectiveAt &&
                (!x.EffectiveTo.HasValue || x.EffectiveTo.Value > effectiveAt));

        var retailers = await retailerQuery.OrderBy(x => x.Code).Select(x => new MobileSnapshotRetailer(
            x.Id, x.Code, x.Name, x.Address, x.Status, x.CreditTermDays, x.UpdatedAt, x.CreditLimit)).ToArrayAsync(cancellationToken);
        var categories = await categoryQuery.OrderBy(x => x.Code).Select(x => new MobileSnapshotCategory(
            x.Id, x.ParentCategoryId, x.Code, x.Name, x.IsActive, x.UpdatedAt,
            x.DefaultMlorRatio, x.DefaultMlorVersion)).ToArrayAsync(cancellationToken);
        var products = await productQuery.OrderBy(x => x.Sku).Select(x => new MobileSnapshotProduct(
            x.Id, x.ProductCategoryId, x.Sku, x.Name, x.Unit, x.ShelfLifeHours, x.Status, x.UpdatedAt))
            .ToArrayAsync(cancellationToken);
        var prices = await priceQuery.OrderBy(x => x.ProductId).ThenBy(x => x.EffectiveFrom)
            .Select(x => new MobileSnapshotPrice(x.Id, x.ProductId, x.UnitPrice, x.EffectiveFrom,
                x.EffectiveTo, x.IsActive, x.CreatedAt)).ToArrayAsync(cancellationToken);
        var promotionEntities = await promotionQuery.OrderBy(x => x.Code).ToArrayAsync(cancellationToken);
        var promotionIds = promotionEntities.Select(x => x.Id).ToArray();
        var promotionProducts = await dbContext.PromotionProductRecords.AsNoTracking()
            .Where(x => promotionIds.Contains(x.PromotionId)).OrderBy(x => x.ProductId)
            .ToArrayAsync(cancellationToken);
        var promotionCategories = await dbContext.PromotionCategoryRecords.AsNoTracking()
            .Where(x => promotionIds.Contains(x.PromotionId)).OrderBy(x => x.ProductCategoryId)
            .ToArrayAsync(cancellationToken);
        var promotionRetailers = await dbContext.PromotionRetailerRecords.AsNoTracking()
            .Where(x => promotionIds.Contains(x.PromotionId))
            .OrderBy(x => x.RetailerId).ToArrayAsync(cancellationToken);
        var promotions = promotionEntities.Where(x =>
            !promotionRetailers.Any(link => link.PromotionId == x.Id) ||
            promotionRetailers.Any(link => link.PromotionId == x.Id && retailerIds.Contains(link.RetailerId)))
            .Select(promotion =>
            {
                var links = promotionProducts.Where(link => link.PromotionId == promotion.Id).ToArray();
                var rules = links.Where(link => link.MinimumQuantity.HasValue && link.DiscountPercent.HasValue)
                    .Select(link => new CampaignProductRuleData(link.ProductId, link.MinimumQuantity!.Value, link.DiscountPercent!.Value))
                    .ToArray();
                return new MobileSnapshotPromotion(promotion.Id, promotion.Code, promotion.Name, promotion.PromotionType,
                    promotion.MinimumQuantity, promotion.DiscountPercent, promotion.StartAt, promotion.EndAt, promotion.IsActive,
                    links.Select(link => link.ProductId).ToArray(),
                    promotionCategories.Where(link => link.PromotionId == promotion.Id).Select(link => link.ProductCategoryId).ToArray(),
                    promotionRetailers.Where(link => link.PromotionId == promotion.Id && retailerIds.Contains(link.RetailerId))
                        .Select(link => link.RetailerId).ToArray(),
                    promotion.UpdatedAt, rules.Length > 0 ? "PerSku" : null, rules);
            }).ToArray();
        var mlors = await mlorQuery.OrderBy(x => x.RetailerId).ThenBy(x => x.Version)
            .Select(x => new MobileSnapshotMlor(x.Id, x.RetailerId, x.ProductCategoryId, x.ProductId,
                x.MinimumLifeRatio, x.MinimumLifeHours, x.Version, x.EffectiveFrom, x.EffectiveTo,
                x.IsActive, x.EffectiveTo ?? x.EffectiveFrom)).ToArrayAsync(cancellationToken);

        var stockQuery = from balance in dbContext.InventoryBalanceRecords.AsNoTracking()
                         join batch in dbContext.BatchRecords.AsNoTracking() on balance.BatchId equals batch.Id
                         join warehouse in dbContext.WarehouseRecords.AsNoTracking() on batch.WarehouseId equals warehouse.Id
                         join product in dbContext.ProductRecords.AsNoTracking() on batch.ProductId equals product.Id
                         where warehouse.IsActive && product.Status == ProductStatuses.Published &&
                               batch.ExpiryStatus != BatchExpiryStatuses.Expired
                         select new { batch.ProductId, balance.AvailableQuantity, balance.UpdatedAt };
        var stockTotals = await stockQuery.GroupBy(x => x.ProductId)
            .Select(group => new {
                ProductId = group.Key,
                AvailableQuantity = group.Sum(x => x.AvailableQuantity),
                UpdatedAt = group.Max(x => x.UpdatedAt)
            })
            .OrderBy(x => x.ProductId).ToArrayAsync(cancellationToken);
        var stocks = stockTotals.Select(item => new MobileSnapshotStock(
            item.ProductId, item.AvailableQuantity, item.UpdatedAt)).ToArray();

        var defaultMlorEntity = await dbContext.SystemConfigurationRecords.AsNoTracking()
            .Where(x => x.ConfigKey == "mlor.default_ratio" && x.IsActive && x.EffectiveFrom <= effectiveAt)
            .OrderByDescending(x => x.Version).FirstOrDefaultAsync(cancellationToken);
        MobileSnapshotDefaultMlor? defaultMlor = null;
        if (defaultMlorEntity is not null)
        {
            using var document = JsonDocument.Parse(defaultMlorEntity.ConfigValue);
            if (document.RootElement.TryGetDecimal(out var ratio))
                defaultMlor = new(ratio, defaultMlorEntity.Version, defaultMlorEntity.EffectiveFrom,
                    defaultMlorEntity.UpdatedAt);
        }

        return new(retailers, categories, products, prices, promotions, mlors, stocks, defaultMlor);
    }
}
