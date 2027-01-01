using FSCM.Application.Features.Promotions;
using FSCM.Domain.Entities;
using static FSCM.UnitTests.Promotions.PricingFixture;

namespace FSCM.UnitTests.Promotions;

[Trait("ProductionMethod", "PromotionService.CalculatePriceAsync(Guid productId, decimal quantity, Guid? batchId, Guid? retailerId, DateTimeOffset? at, CancellationToken cancellationToken)")]
public sealed class PromotionSingleTests
{
    [Fact, Trait("CaseId", "PROMO-PRICE-SINGLE-01"), Trait("Classification", "N")]
    public async Task No_eligible_offer_keeps_the_list_price_and_marks_allocation_pending()
    {
        using var f = new PricingFixture();
        var result = await f.Price(); Price(result, 3m, 300m, 0m, 0m, 300m, 100m);
        Assert.Null(result.AppliedPromotion); Assert.Empty(result.EligiblePromotions);
        Assert.Equal((ProductId, Now), Assert.Single(f.Store.ProductQueries));
        Assert.Equal((ProductId, CategoryId, (Guid?)RetailerId, 3m, Now), Assert.Single(f.Store.CampaignQueries));
        Assert.Empty(f.Store.BatchQueries); Assert.Empty(f.Store.DiscountQueries); f.Tokens();
    }

    [Fact, Trait("CaseId", "PROMO-PRICE-SINGLE-02"), Trait("Classification", "N")]
    public async Task Highest_offer_wins_without_compounding_and_discount_midpoint_rounds_away_from_zero()
    {
        using var f = new PricingFixture(); f.Store.Products[ProductId] = Product(unitPrice: 105m);
        var lower = Offer("KM-02", 10m); var best = Offer("KM-01", 50m); f.Store.Campaigns[ProductId] = [lower, best];
        var result = await f.Price(1m); Price(result, 1m, 105m, 50m, 53m, 52m, 52m, unitPrice: 105m);
        Applied(result, best.Promotion); Assert.Equal(new[] { best.Promotion.Id, lower.Promotion.Id }, result.EligiblePromotions.Select(p => p.PromotionId)); f.Tokens();
    }

    [Fact, Trait("CaseId", "PROMO-PRICE-SINGLE-03"), Trait("Classification", "N")]
    public async Task Equal_discount_prefers_the_batch_offer_over_a_campaign_regardless_of_code()
    {
        using var f = new PricingFixture(); var campaign = Offer("A-CAMPAIGN", 20m); var batch = f.BatchOffer("Z-BATCH", 20m);
        f.Store.Campaigns[ProductId] = [campaign]; f.Store.Discounts = [batch];
        var result = await f.Price(batch: BatchId); Price(result, 3m, 300m, 20m, 60m, 240m, 80m, batch: BatchId);
        Applied(result, batch.Promotion); Assert.Equal(new[] { batch.Promotion.Id, campaign.Promotion.Id }, result.EligiblePromotions.Select(p => p.PromotionId));
        Assert.Equal(BatchId, Assert.Single(f.Store.BatchQueries)); Assert.Equal((BatchId, 3m, Now), Assert.Single(f.Store.DiscountQueries)); f.Tokens();
    }

    [Fact, Trait("CaseId", "PROMO-PRICE-SINGLE-04"), Trait("Classification", "N")]
    public async Task Equal_campaign_discounts_use_ordinal_code_as_stable_tie_breaker()
    {
        using var f = new PricingFixture(); var z = Offer("Z", 15m); var a = Offer("A", 15m); f.Store.Campaigns[ProductId] = [z, a];
        var result = await f.Price(at: Now.ToOffset(TimeSpan.FromHours(7)));
        Price(result, 3m, 300m, 15m, 45m, 255m, 85m); Applied(result, a.Promotion);
        Assert.Equal(new[] { a.Promotion.Id, z.Promotion.Id }, result.EligiblePromotions.Select(p => p.PromotionId));
        Assert.Equal((ProductId, Now), Assert.Single(f.Store.ProductQueries)); f.Tokens();
    }

    [Fact, Trait("CaseId", "PROMO-PRICE-SINGLE-05"), Trait("Classification", "A")]
    public async Task Missing_effective_product_price_stops_before_campaign_lookup()
    {
        using var f = new PricingFixture(); f.Store.Products.Remove(ProductId);
        await f.Error(() => f.Price(), "not_found", "Published product or effective price was not found.");
        Assert.Single(f.Store.ProductQueries); Assert.Empty(f.Store.CampaignQueries); Assert.Empty(f.Store.BatchQueries);
    }

    [Fact, Trait("CaseId", "PROMO-PRICE-SINGLE-06"), Trait("Classification", "A")]
    public async Task Batch_from_another_product_is_rejected_before_promotion_lookup()
    {
        using var f = new PricingFixture(); f.Store.Batch!.ProductId = Product2;
        await f.Error(() => f.Price(batch: BatchId), "validation_error", "Batch does not belong to the requested product.");
        Assert.Equal(BatchId, Assert.Single(f.Store.BatchQueries)); Assert.Empty(f.Store.CampaignQueries); Assert.Empty(f.Store.DiscountQueries);
    }

    [Fact, Trait("CaseId", "PROMO-PRICE-SINGLE-07"), Trait("Classification", "A")]
    public async Task Batch_expired_before_the_Vietnam_pricing_day_cannot_be_priced()
    {
        using var f = new PricingFixture(); f.Store.Batch!.ExpirationDate = new(2027, 1, 10);
        await f.Error(() => f.Price(batch: BatchId), "conflict", "Expired batches cannot be priced for sale.");
        Assert.Empty(f.Store.CampaignQueries); Assert.Empty(f.Store.DiscountQueries);
    }

    [Fact, Trait("CaseId", "PROMO-PRICE-SINGLE-08"), Trait("Classification", "B")]
    public async Task Zero_quantity_is_rejected_before_any_store_query()
    {
        using var f = new PricingFixture();
        await f.Error(() => f.Price(0m), "validation_error", "Quantity must be a positive whole number of cartons."); Assert.Empty(f.Store.Tokens);
    }

    [Fact, Trait("CaseId", "PROMO-PRICE-SINGLE-09"), Trait("Classification", "B")]
    public async Task Half_a_carton_is_rejected_instead_of_being_rounded_to_one()
    {
        using var f = new PricingFixture();
        await f.Error(() => f.Price(0.5m), "validation_error", "Quantity must be a positive whole number of cartons."); Assert.Empty(f.Store.Tokens);
    }

    [Fact, Trait("CaseId", "PROMO-PRICE-SINGLE-10"), Trait("Classification", "B")]
    public async Task Gross_half_VND_rounds_away_from_zero_before_price_projection()
    {
        using var f = new PricingFixture(); f.Store.Products[ProductId] = Product(unitPrice: 100.5m);
        var result = await f.Price(1m); Price(result, 1m, 101m, 0m, 0m, 101m, 101m, unitPrice: 100.5m);
        Assert.Null(result.AppliedPromotion); Assert.Empty(result.EligiblePromotions); f.Tokens();
    }

}

[Trait("ProductionMethod", "PromotionService.CalculateIndicativePricesAsync(IReadOnlyCollection<PromotionPriceLineInput> lines, Guid retailerId, DateTimeOffset at, CancellationToken cancellationToken)")]
public sealed class PromotionCartTests
{
    [Fact, Trait("CaseId", "PROMO-PRICE-CART-01"), Trait("Classification", "N")]
    public async Task Shared_campaign_quantity_aggregates_only_eligible_lines_of_this_cart()
    {
        using var f = new PricingFixture(); var group = Offer("GROUP", 10m, 5m);
        f.Store.Campaigns[ProductId] = [group]; f.Store.Campaigns[Product2] = [group];
        var result = await f.Cart(new PromotionPriceLineInput(ProductId, 2m), new(Product2, 3m)); Assert.Equal(2, result.Count);
        Price(result[ProductId], 2m, 200m, 10m, 20m, 180m, 90m); Applied(result[ProductId], group.Promotion);
        Price(result[Product2], 3m, 300m, 10m, 30m, 270m, 90m, product: Product2); Applied(result[Product2], group.Promotion);
        Assert.Equal(2, f.Store.CampaignQueries.Count); Assert.All(f.Store.CampaignQueries, q => {
            Assert.Equal(decimal.MaxValue, q.Quantity); Assert.Equal(RetailerId, q.Retailer); Assert.Equal(CategoryId, q.Category); Assert.Equal(Now, q.At); });
        Assert.Empty(f.Store.DiscountQueries); Assert.Empty(f.Store.BatchQueries); f.Tokens();
    }

    [Fact, Trait("CaseId", "PROMO-PRICE-CART-02"), Trait("Classification", "N")]
    public async Task Per_SKU_rules_use_each_SKU_quantity_and_override_shared_discount_values()
    {
        using var f = new PricingFixture(); var group = Offer("PER-SKU", 40m, 1m,
            [new(ProductId, 2m, 5m), new(Product2, 4m, 20m)]);
        f.Store.Campaigns[ProductId] = [group]; f.Store.Campaigns[Product2] = [group];
        var result = await f.Cart(new PromotionPriceLineInput(ProductId, 2m), new(Product2, 3m));
        Price(result[ProductId], 2m, 200m, 5m, 10m, 190m, 95m); Applied(result[ProductId], group.Promotion, 2m, 5m);
        Price(result[Product2], 3m, 300m, 0m, 0m, 300m, 100m, product: Product2); Assert.Null(result[Product2].AppliedPromotion);
        Assert.Empty(result[Product2].EligiblePromotions); Assert.Equal(2, result.Count); f.Tokens();
    }

    [Fact, Trait("CaseId", "PROMO-PRICE-CART-03"), Trait("Classification", "N")]
    public async Task Unmatched_SKU_quantity_cannot_unlock_another_SKUs_shared_campaign()
    {
        using var f = new PricingFixture(); var group = Offer("GROUP", 10m, 5m) with { ProductIds = [ProductId] }; f.Store.Campaigns[ProductId] = [group];
        var result = await f.Cart(new PromotionPriceLineInput(ProductId, 2m), new(Product2, 100m));
        Price(result[ProductId], 2m, 200m, 0m, 0m, 200m, 100m); Assert.Null(result[ProductId].AppliedPromotion);
        Price(result[Product2], 100m, 10000m, 0m, 0m, 10000m, 100m, product: Product2);
        Assert.Empty(result[ProductId].EligiblePromotions); Assert.Empty(result[Product2].EligiblePromotions); f.Tokens();
    }

    [Fact, Trait("CaseId", "PROMO-PRICE-CART-04"), Trait("Classification", "N")]
    public async Task Highest_campaign_then_ordinal_code_wins_without_compounding_cart_discounts()
    {
        using var f = new PricingFixture(); var z = Offer("Z", 20m); var a = Offer("A", 20m); var low = Offer("LOW", 10m);
        f.Store.Campaigns[ProductId] = [z, low, a];
        var result = Assert.Single(await f.Cart(new PromotionPriceLineInput(ProductId, 3m))).Value;
        Price(result, 3m, 300m, 20m, 60m, 240m, 80m); Applied(result, a.Promotion);
        Assert.Equal(new[] { a.Promotion.Id, low.Promotion.Id, z.Promotion.Id }.Order(), result.EligiblePromotions.Select(p => p.PromotionId).Order()); f.Tokens();
    }

    [Fact, Trait("CaseId", "PROMO-PRICE-CART-05"), Trait("Classification", "A")]
    public async Task Fractional_line_is_rejected_before_product_queries()
    {
        using var f = new PricingFixture();
        await f.Error(() => f.Cart(new PromotionPriceLineInput(ProductId, 1.5m)), "validation_error", "Quantity must be a positive whole number of cartons."); Assert.Empty(f.Store.Tokens);
    }

    [Fact, Trait("CaseId", "PROMO-PRICE-CART-06"), Trait("Classification", "A")]
    public async Task Missing_product_price_stops_without_returning_a_partial_cart()
    {
        using var f = new PricingFixture(); f.Store.Products.Remove(Product2);
        await f.Error(() => f.Cart(new PromotionPriceLineInput(ProductId, 1m), new(Product2, 1m)), "not_found", "Published product or effective price was not found.");
        Assert.Equal(2, f.Store.ProductQueries.Count); Assert.Single(f.Store.CampaignQueries); f.Tokens();
    }

    [Fact, Trait("CaseId", "PROMO-PRICE-CART-07"), Trait("Classification", "A")]
    public async Task Product_store_failure_propagates_without_promotion_reads()
    {
        using var f = new PricingFixture(); var failure = new IOException("price store failed"); f.Store.ProductFailure = failure;
        Assert.Same(failure, await Assert.ThrowsAsync<IOException>(() => f.Cart(new PromotionPriceLineInput(ProductId, 1m))));
        Assert.Single(f.Store.ProductQueries); Assert.Empty(f.Store.CampaignQueries); f.Tokens();
    }

    [Fact, Trait("CaseId", "PROMO-PRICE-CART-08"), Trait("Classification", "B")]
    public async Task Empty_cart_returns_an_empty_dictionary_without_store_queries()
    {
        using var f = new PricingFixture(); Assert.Empty(await f.Cart()); Assert.Empty(f.Store.Tokens);
    }

    [Fact, Trait("CaseId", "PROMO-PRICE-CART-09"), Trait("Classification", "B")]
    public async Task A_shared_campaign_is_eligible_at_its_exact_quantity_threshold()
    {
        using var f = new PricingFixture(); var offer = Offer("MIN", 15m, 3m); f.Store.Campaigns[ProductId] = [offer];
        var result = Assert.Single(await f.Cart(new PromotionPriceLineInput(ProductId, 3m))).Value;
        Price(result, 3m, 300m, 15m, 45m, 255m, 85m); Applied(result, offer.Promotion); Assert.Single(result.EligiblePromotions); f.Tokens();
    }

    [Fact, Trait("CaseId", "PROMO-PRICE-CART-10"), Trait("Classification", "B")]
    public async Task One_carton_below_campaign_threshold_keeps_the_undiscounted_price()
    {
        using var f = new PricingFixture(); var offer = Offer("MIN", 15m, 3m); f.Store.Campaigns[ProductId] = [offer];
        var result = Assert.Single(await f.Cart(new PromotionPriceLineInput(ProductId, 2m))).Value;
        Price(result, 2m, 200m, 0m, 0m, 200m, 100m); Assert.Null(result.AppliedPromotion); Assert.Empty(result.EligiblePromotions); f.Tokens();
    }

}
