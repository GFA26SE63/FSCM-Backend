using FSCM.Application.Features.Catalog;
namespace FSCM.UnitTests.Catalog;

// Three real outcomes: a mapped record, absence and provider failure; no independent boundary contract.
[Trait("ProductionMethod", "CatalogService.GetCategoryAsync(Guid categoryId, CancellationToken cancellationToken)")]
public sealed class CategorySingleReadTests
{
    [Fact, Trait("CaseId", "CATEGORY-GET-01"), Trait("Classification", "N")]
    public async Task Existing_category_maps_all_fields_and_preserves_its_MLOR_snapshot()
    {
        using var f = new CategoryFixture(); var row = f.Seed(); var result = await f.Service.GetCategoryAsync(CategoryFixture.CategoryId, f.Token);
        Assert.Equal(new CategoryResult(CategoryFixture.CategoryId, null, "CAT-01", "Original", "original description", true, CategoryFixture.Now.AddDays(-3), CategoryFixture.Now.AddDays(-1), .5m, 2, CategoryFixture.Now.AddDays(-2)), result);
        f.Unchanged(row); Assert.Equal(CategoryFixture.CategoryId, Assert.Single(f.Store.Calls).Argument); f.NoWrites();
    }
    [Fact, Trait("CaseId", "CATEGORY-GET-02"), Trait("Classification", "A")]
    public async Task Unknown_category_is_reported_with_the_current_not_found_contract()
    { using var f = new CategoryFixture(); await f.Error(() => f.Service.GetCategoryAsync(CategoryFixture.CategoryId, f.Token), "not_found", "Category was not found."); Assert.Equal("FindCategoryAsync", Assert.Single(f.Store.Calls).Method); }
    [Fact, Trait("CaseId", "CATEGORY-GET-03"), Trait("Classification", "A")]
    public async Task Category_provider_failure_is_propagated_without_writes()
    { using var f = new CategoryFixture(); var error = new IOException("category unavailable"); f.Store.ReadFailure = error; Assert.Same(error, await Assert.ThrowsAsync<IOException>(() => f.Service.GetCategoryAsync(CategoryFixture.CategoryId, f.Token))); Assert.Equal("FindCategoryAsync", Assert.Single(f.Store.Calls).Method); f.NoWrites(); }
}

// Same three reader outcomes; do not invent lifecycle validation or repeat IDs to reach ten.
[Trait("ProductionMethod", "CatalogService.GetProductAsync(Guid productId, CancellationToken cancellationToken)")]
public sealed class ProductSingleReadTests
{
    [Fact, Trait("CaseId", "PRODUCT-GET-01"), Trait("Classification", "N")]
    public async Task Existing_product_maps_current_price_and_resolved_image_without_writes()
    {
        using var f = new ProductFixture(); var product = f.Seed("Published"); product.ImageBlobKey = "catalog/key";
        var result = await f.Service.GetProductAsync(ProductFixture.ProductId, f.Token);
        Assert.Equal(new ProductResult(ProductFixture.ProductId, CategoryFixture.CategoryId, "CAT-01", "Original", null, "SKU001", "Original product", "Carton", 240, 24, "Published", 100m,
            "https://fake.blob/ProductImage/catalog/key?sig=test", CategoryFixture.Now.AddDays(-2), null, CategoryFixture.Now.AddDays(-3), CategoryFixture.Now.AddDays(-1)), result);
        f.Unchanged(product, "Published"); Assert.Equal("catalog/key", product.ImageBlobKey); Assert.Equal("FindProductViewAsync", Assert.Single(f.Store.Calls).Method); f.NoWrites();
    }
    [Fact, Trait("CaseId", "PRODUCT-GET-02"), Trait("Classification", "A")]
    public async Task Unknown_product_is_reported_before_any_image_resolution()
    { using var f = new ProductFixture(); await f.Error(() => f.Service.GetProductAsync(ProductFixture.ProductId, f.Token), "not_found", "Product was not found."); Assert.Equal("FindProductViewAsync", Assert.Single(f.Store.Calls).Method); }
    [Fact, Trait("CaseId", "PRODUCT-GET-03"), Trait("Classification", "A")]
    public async Task Product_view_provider_failure_is_propagated_without_writes()
    { using var f = new ProductFixture(); var error = new IOException("product view unavailable"); f.Store.ReadFailure = error; Assert.Same(error, await Assert.ThrowsAsync<IOException>(() => f.Service.GetProductAsync(ProductFixture.ProductId, f.Token))); Assert.Equal("FindProductViewAsync", Assert.Single(f.Store.Calls).Method); f.NoWrites(); }

    [Fact, Trait("CaseId", "PRODUCT-GET-04"), Trait("Classification", "A")]
    public async Task Image_url_failure_is_propagated_without_mutating_the_product()
    {
        using var f = new ProductFixture(); var product = f.Seed("Published"); product.ImageBlobKey = "catalog/key";
        var failure = new IOException("image URL unavailable"); f.Images.ReadFailure = failure;
        Assert.Same(failure, await Assert.ThrowsAsync<IOException>(() => f.Service.GetProductAsync(ProductFixture.ProductId, f.Token)));
        Assert.Equal("catalog/key", product.ImageBlobKey); Assert.Equal("Published", product.Status);
        Assert.Equal(CategoryFixture.Now.AddDays(-1), product.UpdatedAt); Assert.Single(f.Images.Reads); f.NoWrites();
    }

    [Fact, Trait("CaseId", "PRODUCT-GET-05"), Trait("Classification", "B")]
    public async Task Draft_without_a_price_or_image_preserves_the_absent_optional_values()
    {
        using var f = new ProductFixture(); var product = f.Seed();
        var result = await f.Service.GetProductAsync(ProductFixture.ProductId, f.Token);
        Assert.Equal(ProductFixture.ProductId, result.Id); Assert.Equal("Draft", result.Status);
        Assert.Null(result.CurrentUnitPrice); Assert.Null(result.ImageUrl); Assert.Null(result.PublishedAt);
        Assert.Empty(f.Images.Reads); Assert.Null(product.ImageBlobKey); f.NoWrites();
    }

    [Fact, Trait("CaseId", "PRODUCT-GET-06"), Trait("Classification", "A")]
    public async Task Cancelled_product_read_stops_before_image_url_resolution()
    {
        using var f = new ProductFixture(); var product = f.Seed("Published"); product.ImageBlobKey = "catalog/key";
        using var cancellation = new CancellationTokenSource(); cancellation.Cancel();
        var error = await Assert.ThrowsAnyAsync<OperationCanceledException>(() => f.Service.GetProductAsync(ProductFixture.ProductId, cancellation.Token));
        Assert.Equal(cancellation.Token, error.CancellationToken); Assert.Empty(f.Images.Reads);
        Assert.Equal("FindProductViewAsync", Assert.Single(f.Store.Calls).Method); Assert.Equal(0, f.Store.Saves);
        Assert.Equal("Published", product.Status); Assert.Equal("catalog/key", product.ImageBlobKey);
    }
}
