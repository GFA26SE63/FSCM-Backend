using FSCM.Application.Features.Promotions;
using FSCM.Domain.Entities;

namespace FSCM.UnitTests.Promotions;

internal sealed class PricingFixture : IDisposable
{
    internal static readonly DateTimeOffset Now = new(2027, 1, 11, 3, 0, 0, TimeSpan.Zero);
    internal static readonly Guid ProductId = Guid.Parse("c1000000-0000-0000-0000-000000000001");
    internal static readonly Guid Product2 = Guid.Parse("c1000000-0000-0000-0000-000000000002");
    internal static readonly Guid CategoryId = Guid.Parse("c2000000-0000-0000-0000-000000000001");
    internal static readonly Guid RetailerId = Guid.Parse("c3000000-0000-0000-0000-000000000001");
    internal static readonly Guid BatchId = Guid.Parse("c4000000-0000-0000-0000-000000000001");
    internal static readonly Guid PriceId = Guid.Parse("c5000000-0000-0000-0000-000000000001");
    internal static readonly Guid Price2Id = Guid.Parse("c5000000-0000-0000-0000-000000000002");
    private readonly CancellationTokenSource cancellation = new();
    internal CancellationToken Token => cancellation.Token;
    internal PricingStore Store { get; } = new();
    internal PromotionService Service => new(Store, new Clock());
    internal PricingFixture()
    {
        Store.Products[ProductId] = Product(); Store.Products[Product2] = Product(Product2);
        Store.Batch = new Batch { Id = BatchId, ProductId = ProductId, BatchCode = "B-01",
            WarehouseId = Guid.Parse("c7000000-0000-0000-0000-000000000001"),
            ProductionDate = new(2027, 1, 2), ExpirationDate = new(2027, 1, 12) };
    }
    internal static PriceProductView Product(Guid? id = null, decimal unitPrice = 100m) => new(
        new Product { Id = id ?? ProductId, Sku = id == Product2 ? "SKU-02" : "SKU-01", Name = "Sữa",
            ProductCategoryId = CategoryId, Status = "Published", PublishedAt = Now.AddDays(-3),
            Unit = "Carton", ShelfLifeHours = 240, NearDateThresholdHours = 48 },
        new ProductPrice { Id = id == Product2 ? Price2Id : PriceId, ProductId = id ?? ProductId, UnitPrice = unitPrice,
            EffectiveFrom = Now.AddDays(-2), EffectiveTo = Now.AddDays(2), IsActive = true });
    internal static PromotionView Offer(string code, decimal percent, decimal minimum = 1m,
        IReadOnlyCollection<CampaignProductRuleData>? rules = null) => new(new Promotion {
            Id = Guid.NewGuid(), Code = code, Name = "Chương trình " + code, PromotionType = "Campaign",
            MinimumQuantity = minimum, DiscountPercent = percent, IsActive = true,
            StartAt = Now.AddDays(-1), EndAt = Now.AddDays(1) }, [ProductId, Product2], [], [], rules);
    internal BatchDiscountView BatchOffer(string code, decimal percent)
    {
        var promotion = new Promotion { Id = Guid.NewGuid(), Code = code, Name = "Ưu đãi lô", PromotionType = "BatchDiscount",
            MinimumQuantity = 1m, DiscountPercent = percent, IsActive = true, StartAt = Now.AddDays(-1), EndAt = Now.AddDays(1) };
        var assignment = new BatchPromotion { Id = Guid.NewGuid(), BatchId = BatchId, PromotionId = promotion.Id, IsActive = true };
        return new(assignment, promotion, Store.Batch!, new Warehouse { Id = Store.Batch!.WarehouseId, Code = "WH-01" },
            Store.Products[ProductId].Product, 10m);
    }
    internal Task<PriceSnapshotResult> Price(decimal quantity = 3m, Guid? batch = null, DateTimeOffset? at = null) =>
        Service.CalculatePriceAsync(ProductId, quantity, batch, RetailerId, at, Token);
    internal Task<IReadOnlyDictionary<Guid, PriceSnapshotResult>> Cart(params PromotionPriceLineInput[] lines) =>
        Service.CalculateIndicativePricesAsync(lines, RetailerId, Now.ToOffset(TimeSpan.FromHours(7)), Token);
    internal async Task Error(Func<Task> act, string code, string message)
    {
        var error = await Assert.ThrowsAsync<PromotionOperationException>(act);
        Assert.Equal(code, error.Code); Assert.Equal(message, error.Message); Tokens();
    }
    internal void Tokens() => Assert.All(Store.Tokens, token => Assert.Equal(Token, token));
    internal static void Price(PriceSnapshotResult result, decimal quantity, decimal gross, decimal percent,
        decimal discount, decimal net, decimal netUnit, Guid? batch = null, Guid? product = null,
        decimal unitPrice = 100m)
    {
        Assert.Equal(product ?? ProductId, result.ProductId); Assert.Equal(product == Product2 ? "SKU-02" : "SKU-01", result.Sku);
        Assert.Equal("Sữa", result.ProductName); Assert.Equal(RetailerId, result.RetailerId);
        Assert.Equal(quantity, result.Quantity); Assert.Equal(unitPrice, result.UnitPrice); Assert.Equal(gross, result.GrossAmount);
        Assert.Equal(percent, result.DiscountPercent); Assert.Equal(discount, result.DiscountAmount);
        Assert.Equal(net, result.NetAmount); Assert.Equal(netUnit, result.NetUnitPrice);
        Assert.Equal(batch, result.BatchId); Assert.Equal(batch is null ? null : "B-01", result.BatchCode);
        Assert.Equal(batch is null, result.FinalPricePendingAllocation); Assert.Equal(Now, result.PricedAt);
        Assert.Equal(TimeSpan.Zero, result.PricedAt.Offset); Assert.Equal(product == Product2 ? Price2Id : PriceId, result.ProductPriceId);
        Assert.Equal(Now.AddDays(-2), result.ProductPriceEffectiveFrom); Assert.Equal(Now.AddDays(2), result.ProductPriceEffectiveTo);
    }
    internal static void Applied(PriceSnapshotResult result, Promotion offer, decimal? minimum = null, decimal? percent = null)
    {
        Assert.Equal(new AppliedPromotionSnapshot(offer.Id, offer.Code, offer.Name, offer.PromotionType,
            percent ?? offer.DiscountPercent, minimum ?? offer.MinimumQuantity, offer.StartAt, offer.EndAt), result.AppliedPromotion);
    }
    public void Dispose() => cancellation.Dispose();
    private sealed class Clock : TimeProvider { public override DateTimeOffset GetUtcNow() => Now; }
}

internal sealed partial class PricingStore : IPromotionStore
{
    internal Dictionary<Guid, PriceProductView> Products { get; } = [];
    internal Dictionary<Guid, IReadOnlyCollection<PromotionView>> Campaigns { get; } = [];
    internal Batch? Batch { get; set; }
    internal IReadOnlyCollection<BatchDiscountView> Discounts { get; set; } = [];
    internal Exception? ProductFailure { get; set; }
    internal List<CancellationToken> Tokens { get; } = [];
    internal List<(Guid, DateTimeOffset)> ProductQueries { get; } = [];
    internal List<(Guid Product, Guid Category, Guid? Retailer, decimal Quantity, DateTimeOffset At)> CampaignQueries { get; } = [];
    internal List<Guid> BatchQueries { get; } = [];
    internal List<(Guid, decimal, DateTimeOffset)> DiscountQueries { get; } = [];
    public Task<PriceProductView?> FindPriceProductAsync(Guid id, DateTimeOffset at, CancellationToken ct)
    { Tokens.Add(ct); ProductQueries.Add((id, at)); if (ProductFailure is not null) throw ProductFailure; return Task.FromResult(Products.GetValueOrDefault(id)); }
    public Task<Batch?> FindPriceBatchAsync(Guid id, CancellationToken ct)
    { Tokens.Add(ct); BatchQueries.Add(id); return Task.FromResult(Batch?.Id == id ? Batch : null); }
    public Task<IReadOnlyCollection<PromotionView>> ListEligibleCampaignsAsync(Guid product, Guid category, Guid? retailer,
        decimal quantity, DateTimeOffset at, CancellationToken ct)
    { Tokens.Add(ct); CampaignQueries.Add((product, category, retailer, quantity, at)); return Task.FromResult(Campaigns.GetValueOrDefault(product) ?? (IReadOnlyCollection<PromotionView>)[]); }
    public Task<IReadOnlyCollection<BatchDiscountView>> ListEligibleBatchDiscountsAsync(Guid id, decimal quantity, DateTimeOffset at, CancellationToken ct)
    { Tokens.Add(ct); DiscountQueries.Add((id, quantity, at)); return Task.FromResult(Discounts); }
}
