using FSCM.Application.Features.Catalog;
using static FSCM.UnitTests.Catalog.CategoryFixture;
using static FSCM.UnitTests.Catalog.ProductFixture;

namespace FSCM.UnitTests.Catalog;

[Trait("ProductionMethod", "CatalogService.SetProductImageAsync(Guid productId, ImageUpload upload, CancellationToken cancellationToken)")]
public sealed class ProductImageTests
{
    [Fact, Trait("CaseId", "PRODUCT-IMAGE-01"), Trait("Classification", "A")]
    public async Task Missing_product_prevents_upload_and_content_access()
    {
        using var f = new ProductFixture(); using var content = new MemoryStream(new byte[] { 1, 2, 3 });
        await f.Error(() => f.Service.SetProductImageAsync(ProductId, new(content, "photo.png", "image/png", 3), f.Token), "not_found", "Product was not found."); Assert.Equal(0, content.Position);
    }

    [Fact, Trait("CaseId", "PRODUCT-IMAGE-02"), Trait("Classification", "A")]
    public async Task Product_read_failure_propagates_without_accessing_image_content()
    {
        using var f = new ProductFixture(); var product = f.Seed(); product.ImageBlobKey = "product/original.png"; var error = new IOException("read failed"); f.Store.ReadFailure = error; using var content = new MemoryStream();
        Assert.Same(error, await Assert.ThrowsAsync<IOException>(() => f.Service.SetProductImageAsync(ProductId, new(content, "photo.png", "image/png", 0), f.Token)));
        Assert.Equal("product/original.png", product.ImageBlobKey); f.Unchanged(product); f.NoWrites(); Assert.Equal(0, content.Position);
    }

}

[Trait("ProductionMethod", "CatalogService.InactivateProductAsync(Guid productId, CancellationToken cancellationToken)")]
[Trait("ReviewStatus", "Partial: six distinct transition and dependency-failure scenarios; no independent quantitative boundary or ten scenarios established")]
public sealed class ProductInactivateTests
{
    [Fact, Trait("CaseId", "PRODUCT-INACTIVATE-01"), Trait("Classification", "N")]
    public async Task Published_product_becomes_inactive_while_preserving_master_fields_price_and_image_reference()
    {
        using var f = new ProductFixture(); var product = f.Seed("Published"); product.ImageBlobKey = "product/original.png"; var price = f.Price();
        await f.Service.InactivateProductAsync(ProductId, f.Token); Assert.Equal("Inactive", product.Status); Assert.Equal(Now, product.InactivatedAt); Assert.Equal(Now, product.UpdatedAt);
        Assert.Equal(Now.AddDays(-2), product.PublishedAt); Assert.Equal(Now.AddDays(-3), product.CreatedAt); Assert.Equal("SKU001", product.Sku); Assert.Equal("Original product", product.Name);
        Assert.Equal("Carton", product.Unit); Assert.Equal(240, product.ShelfLifeHours); Assert.Equal(24, product.NearDateThresholdHours); Assert.Equal("product/original.png", product.ImageBlobKey);
        Assert.True(price.IsActive); Assert.Null(price.EffectiveTo); Assert.Equal(100m, price.UnitPrice); Assert.Equal(1, f.Store.Saves); Assert.Empty(f.Store.AddedProducts); Assert.Empty(f.Store.RemovedProducts); f.Tokens();
    }

    [Fact, Trait("CaseId", "PRODUCT-INACTIVATE-02"), Trait("Classification", "A")]
    public async Task Unknown_product_returns_not_found()
    {
        using var f = new ProductFixture(); await f.Error(() => f.Service.InactivateProductAsync(ProductId, f.Token), "not_found", "Product was not found.");
    }

    [Fact, Trait("CaseId", "PRODUCT-INACTIVATE-03"), Trait("Classification", "A")]
    public async Task Draft_product_cannot_be_inactivated()
    {
        using var f = new ProductFixture(); var product = f.Seed(); await f.Error(() => f.Service.InactivateProductAsync(ProductId, f.Token), "invalid_transition", "Only Published products can be inactivated."); f.Unchanged(product);
    }

    [Fact, Trait("CaseId", "PRODUCT-INACTIVATE-04"), Trait("Classification", "A")]
    public async Task Already_inactive_product_is_rejected_instead_of_treated_as_a_replay()
    {
        using var f = new ProductFixture(); var product = f.Seed("Inactive"); await f.Error(() => f.Service.InactivateProductAsync(ProductId, f.Token), "invalid_transition", "Only Published products can be inactivated."); f.Unchanged(product, "Inactive");
    }

    [Fact, Trait("CaseId", "PRODUCT-INACTIVATE-05"), Trait("Classification", "A")]
    public async Task Read_failure_propagates_without_saving()
    {
        using var f = new ProductFixture(); var error = new IOException("read failed"); f.Store.ReadFailure = error;
        Assert.Same(error, await Assert.ThrowsAsync<IOException>(() => f.Service.InactivateProductAsync(ProductId, f.Token))); f.NoWrites();
    }

    [Fact, Trait("CaseId", "PRODUCT-INACTIVATE-06"), Trait("Classification", "A")]
    public async Task Save_failure_propagates_after_the_in_memory_state_is_assigned()
    {
        using var f = new ProductFixture(); var product = f.Seed("Published"); var error = new IOException("save failed"); f.Store.SaveFailure = error;
        Assert.Same(error, await Assert.ThrowsAsync<IOException>(() => f.Service.InactivateProductAsync(ProductId, f.Token))); Assert.Equal("Inactive", product.Status); Assert.Equal(Now, product.InactivatedAt); Assert.Equal(Now, product.UpdatedAt); Assert.Equal(1, f.Store.Saves); f.Tokens();
    }

}
