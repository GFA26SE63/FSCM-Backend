using FSCM.Application.Features.Catalog;
using FSCM.Domain.Entities;
namespace FSCM.UnitTests.Catalog;

// Five meaningful history paths; service adds no pagination or date-filter rule.
[Trait("ProductionMethod", "CatalogService.ListPriceHistoryAsync(Guid productId, CancellationToken cancellationToken)")]
public sealed class ProductPriceHistoryReadTests
{
    [Fact, Trait("CaseId", "PRICE-HISTORY-01"), Trait("Classification", "N")]
    public async Task Current_and_inactive_history_are_mapped_in_provider_order()
    {
        using var f = new ProductFixture(); f.Seed(); var old = f.Price(); old.IsActive = false; old.EffectiveTo = CategoryFixture.Now.AddDays(-1);
        var current = new ProductPrice { Id = Guid.Parse("ce200000-0000-0000-0000-000000000001"), ProductId = ProductFixture.ProductId, UnitPrice = 120, IsActive = true, EffectiveFrom = CategoryFixture.Now.AddDays(-1), CreatedAt = CategoryFixture.Now.AddDays(-1) }; f.Store.Prices.Add(current);
        Assert.Equal(new[] { new ProductPriceResult(current.Id, ProductFixture.ProductId, 120, CategoryFixture.Now.AddDays(-1), null, true, CategoryFixture.Now.AddDays(-1)),
            new ProductPriceResult(old.Id, ProductFixture.ProductId, 100, CategoryFixture.Now.AddDays(-2), CategoryFixture.Now.AddDays(-1), false, CategoryFixture.Now.AddDays(-2)) }, await f.Service.ListPriceHistoryAsync(ProductFixture.ProductId, f.Token));
        Assert.Equal(new[] { "FindProductAsync", "ListPricesAsync" }, f.Store.Calls.Select(c => c.Method)); Assert.Equal(2, f.Store.Prices.Count); f.NoWrites();
    }
    [Fact, Trait("CaseId", "PRICE-HISTORY-02"), Trait("Classification", "A")]
    public async Task Unknown_product_prevents_history_reads()
    { using var f = new ProductFixture(); await f.Error(() => f.Service.ListPriceHistoryAsync(ProductFixture.ProductId, f.Token), "not_found", "Product was not found."); Assert.Equal("FindProductAsync", Assert.Single(f.Store.Calls).Method); }
    [Fact, Trait("CaseId", "PRICE-HISTORY-03"), Trait("Classification", "A")]
    public async Task Product_lookup_failure_prevents_history_reads()
    { using var f = new ProductFixture(); var error = new IOException("product unavailable"); f.Store.ReadFailure = error; Assert.Same(error, await Assert.ThrowsAsync<IOException>(() => f.Service.ListPriceHistoryAsync(ProductFixture.ProductId, f.Token))); Assert.Equal("FindProductAsync", Assert.Single(f.Store.Calls).Method); f.NoWrites(); }
    [Fact, Trait("CaseId", "PRICE-HISTORY-04"), Trait("Classification", "A")]
    public async Task Price_history_failure_is_propagated_after_product_lookup()
    { using var f = new ProductFixture(); f.Seed(); var error = new IOException("history unavailable"); f.Store.PriceReadFailure = error; Assert.Same(error, await Assert.ThrowsAsync<IOException>(() => f.Service.ListPriceHistoryAsync(ProductFixture.ProductId, f.Token))); Assert.Equal(new[] { "FindProductAsync", "ListPricesAsync" }, f.Store.Calls.Select(c => c.Method)); f.NoWrites(); }
    [Fact, Trait("CaseId", "PRICE-HISTORY-05"), Trait("Classification", "B")]
    public async Task Existing_product_without_prices_has_empty_history()
    { using var f = new ProductFixture(); f.Seed(); Assert.Empty(await f.Service.ListPriceHistoryAsync(ProductFixture.ProductId, f.Token)); Assert.Equal(new[] { "FindProductAsync", "ListPricesAsync" }, f.Store.Calls.Select(c => c.Method)); f.NoWrites(); }
}

// Six grouping/deduplication outcomes; no synthetic missing-key defaults are introduced.
[Trait("ProductionMethod", "CatalogService.ListPriceHistoryByProductIdsAsync(IReadOnlyCollection<Guid> productIds, CancellationToken cancellationToken)")]
public sealed class ProductPriceBatchReadTests
{
    [Fact, Trait("CaseId", "PRICE-HISTORY-BATCH-01"), Trait("Classification", "N")]
    public async Task Repeated_requested_product_ids_are_deduplicated_before_grouping_prices()
    {
        using var f = new ProductFixture(); f.Seed(); f.Price(); var result = await f.Service.ListPriceHistoryByProductIdsAsync([ProductFixture.ProductId, ProductFixture.ProductId], f.Token);
        Assert.Equal(ProductFixture.ProductId, Assert.Single(result.Keys)); Assert.Equal(100m, Assert.Single(result[ProductFixture.ProductId]).UnitPrice); Assert.Equal(new[] { ProductFixture.ProductId }, Assert.IsType<Guid[]>(Assert.Single(f.Store.Calls).Argument)); f.NoWrites();
    }
    [Fact, Trait("CaseId", "PRICE-HISTORY-BATCH-02"), Trait("Classification", "N")]
    public async Task Prices_for_different_products_remain_in_separate_dictionary_entries()
    {
        using var f = new ProductFixture(); f.Seed(); f.Seed(id: ProductFixture.OtherProductId, sku: "SKU002"); var one = f.Price(); var two = f.Price(ProductFixture.OtherProductId, 200);
        var result = await f.Service.ListPriceHistoryByProductIdsAsync([ProductFixture.ProductId, ProductFixture.OtherProductId], f.Token); Assert.Equal(2, result.Count);
        Assert.Equal(new ProductPriceResult(one.Id, ProductFixture.ProductId, 100, CategoryFixture.Now.AddDays(-2), null, true, CategoryFixture.Now.AddDays(-2)), Assert.Single(result[ProductFixture.ProductId])); Assert.Equal(new ProductPriceResult(two.Id, ProductFixture.OtherProductId, 200, CategoryFixture.Now.AddDays(-2), null, true, CategoryFixture.Now.AddDays(-2)), Assert.Single(result[ProductFixture.OtherProductId])); f.NoWrites();
    }
    [Fact, Trait("CaseId", "PRICE-HISTORY-BATCH-03"), Trait("Classification", "A")]
    public async Task Provider_failure_propagates_without_partial_dictionary_results()
    { using var f = new ProductFixture(); var error = new IOException("batch prices unavailable"); f.Store.PriceReadFailure = error; Assert.Same(error, await Assert.ThrowsAsync<IOException>(() => f.Service.ListPriceHistoryByProductIdsAsync([ProductFixture.ProductId], f.Token))); Assert.Equal("ListPricesAsync", Assert.Single(f.Store.Calls).Method); f.NoWrites(); }
    [Fact, Trait("CaseId", "PRICE-HISTORY-BATCH-04"), Trait("Classification", "A")]
    public async Task Null_id_collection_is_rejected_by_deduplication_before_store_access()
    { using var f = new ProductFixture(); var error = await Assert.ThrowsAsync<ArgumentNullException>(() => f.Service.ListPriceHistoryByProductIdsAsync(null!, f.Token)); Assert.Equal("source", error.ParamName); Assert.Empty(f.Store.Calls); f.NoWrites(); }
    [Fact, Trait("CaseId", "PRICE-HISTORY-BATCH-05"), Trait("Classification", "B")]
    public async Task Empty_id_collection_returns_an_empty_dictionary_after_one_batch_read()
    { using var f = new ProductFixture(); Assert.Empty(await f.Service.ListPriceHistoryByProductIdsAsync([], f.Token)); Assert.Empty(Assert.IsType<Guid[]>(Assert.Single(f.Store.Calls).Argument)); f.NoWrites(); }
    [Fact, Trait("CaseId", "PRICE-HISTORY-BATCH-06"), Trait("Classification", "B")]
    public async Task Product_without_prices_has_no_synthetic_dictionary_entry()
    { using var f = new ProductFixture(); f.Seed(); Assert.Empty(await f.Service.ListPriceHistoryByProductIdsAsync([ProductFixture.ProductId], f.Token)); Assert.Equal(new[] { ProductFixture.ProductId }, Assert.IsType<Guid[]>(Assert.Single(f.Store.Calls).Argument)); f.NoWrites(); }
}

internal sealed partial class CategoryStoreSpy
{
    public Task<IReadOnlyCollection<ProductPrice>> ListPricesAsync(IReadOnlyCollection<Guid> ids, CancellationToken ct)
    { Calls.Add((nameof(ListPricesAsync), ids, ct)); if (PriceReadFailure is not null) throw PriceReadFailure; return Task.FromResult<IReadOnlyCollection<ProductPrice>>(Prices.Where(p => ids.Contains(p.ProductId)).OrderBy(p => p.ProductId).ThenByDescending(p => p.EffectiveFrom).ToArray()); }
}
