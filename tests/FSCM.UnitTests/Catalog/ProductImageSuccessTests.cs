using FSCM.Application.Features.Catalog;
using FSCM.Application.Features.Storage;
using FSCM.Domain.Entities;
using FSCM.UnitTests.Storage;
using static FSCM.UnitTests.Catalog.CategoryFixture;
using static FSCM.UnitTests.Catalog.ProductFixture;
namespace FSCM.UnitTests.Catalog;

[Trait("ProductionMethod", "CatalogService.SetProductImageAsync(Guid productId, ImageUpload upload, CancellationToken cancellationToken)")]
public sealed class ProductImageSuccessTests
{
    private static void Stored(ProductFixture f, Product product, ProductResult result, string type)
    {
        var blob = Assert.Single(f.Images.Blobs); Assert.Equal(blob.Key, product.ImageBlobKey);
        Assert.StartsWith("ProductImage/", blob.Key); Assert.Equal(ImageCategory.ProductImage, blob.Value.Category);
        Assert.Equal(type, blob.Value.ContentType); Assert.Equal(12, blob.Value.Content.Length);
        Assert.Equal(Now, product.UpdatedAt); Assert.Equal(1, f.Store.Saves);
        Assert.Equal(ProductId, result.Id); Assert.Equal("SKU001", result.Sku); Assert.Equal("Original product", result.Name);
        Assert.Equal("Draft", result.Status); Assert.Equal(Now, result.UpdatedAt);
        Assert.Equal($"https://fake.blob/ProductImage/{blob.Key}?sig=test", result.ImageUrl); f.Tokens();
    }
    private static async Task Rejected(ProductFixture f, ImageUpload upload, string code, string message)
    {
        var error = await Assert.ThrowsAsync<ImageStorageException>(() => f.Service.SetProductImageAsync(ProductId, upload, f.Token));
        Assert.Equal(code, error.Code); Assert.Equal(message, error.Message);
        var product = Assert.Single(f.Store.Products); Assert.Null(product.ImageBlobKey);
        Assert.Equal(Now.AddDays(-1), product.UpdatedAt); Assert.Equal(0, f.Store.Saves);
        Assert.Empty(f.Images.Blobs); Assert.Empty(f.Images.Deleted); f.Tokens();
    }
    [Fact, Trait("CaseId", "PRODUCT-IMAGE-03"), Trait("Classification", "N")]
    public async Task First_upload_saves_the_returned_key_and_returns_its_read_URL()
    {
        using var f = new ProductFixture(); var product = f.Seed(); var upload = FakeImageFactory.Png(); using var content = upload.Content;
        Stored(f, product, await f.Service.SetProductImageAsync(ProductId, upload, f.Token), "image/png"); Assert.Empty(f.Images.Deleted);
    }
    [Fact, Trait("CaseId", "PRODUCT-IMAGE-04"), Trait("Classification", "N")]
    public async Task Replacing_an_image_saves_the_new_key_and_deletes_the_previous_blob()
    {
        using var f = new ProductFixture(); var product = f.Seed(); product.ImageBlobKey = "product/old";
        f.Images.Blobs["product/old"] = (ImageCategory.ProductImage, [1], "image/png");
        var upload = FakeImageFactory.Jpeg(); using var content = upload.Content;
        Stored(f, product, await f.Service.SetProductImageAsync(ProductId, upload, f.Token), "image/jpeg");
        Assert.Equal("product/old", Assert.Single(f.Images.Deleted)); Assert.False(f.Images.Blobs.ContainsKey("product/old"));
    }
    [Fact, Trait("CaseId", "PRODUCT-IMAGE-05"), Trait("Classification", "A")]
    public async Task Invalid_signature_prevents_product_mutation_and_save()
    {
        using var f = new ProductFixture(); f.Seed(); var upload = FakeImageFactory.Fake("image/png"); using var content = upload.Content;
        await Rejected(f, upload, "validation_error", "Nội dung tệp không khớp với định dạng ảnh khai báo.");
    }
    [Fact, Trait("CaseId", "PRODUCT-IMAGE-06"), Trait("Classification", "A")]
    public async Task Unconfigured_storage_prevents_content_consumption_and_product_mutation()
    {
        using var f = new ProductFixture(); f.Seed(); f.Images.Configured = false;
        var upload = FakeImageFactory.Png(); using var content = upload.Content;
        await Rejected(f, upload, "service_unavailable", "Image storage is not configured on the server."); Assert.Equal(0, content.Position);
    }
    [Fact, Trait("CaseId", "PRODUCT-IMAGE-07"), Trait("Classification", "A")]
    public async Task Save_failure_leaves_the_uploaded_blob_and_does_not_delete_the_old_image()
    {
        using var f = new ProductFixture(); var product = f.Seed(); product.ImageBlobKey = "product/old";
        f.Images.Blobs["product/old"] = (ImageCategory.ProductImage, [1], "image/png");
        var error = new IOException("save failed"); f.Store.SaveFailure = error;
        var upload = FakeImageFactory.Png(); using var content = upload.Content;
        Assert.Same(error, await Assert.ThrowsAsync<IOException>(() => f.Service.SetProductImageAsync(ProductId, upload, f.Token)));
        Assert.Equal(2, f.Images.Blobs.Count); Assert.NotEqual("product/old", product.ImageBlobKey);
        Assert.True(f.Images.Blobs.ContainsKey(product.ImageBlobKey!)); Assert.Empty(f.Images.Deleted);
        Assert.Equal(Now, product.UpdatedAt); Assert.Equal(1, f.Store.Saves); f.Tokens();
    }
    [Fact, Trait("CaseId", "PRODUCT-IMAGE-08"), Trait("Classification", "B")]
    public async Task Zero_declared_bytes_are_rejected_before_upload()
    {
        using var f = new ProductFixture(); f.Seed(); var upload = FakeImageFactory.Png(); using var content = upload.Content;
        await Rejected(f, upload with { SizeBytes = 0 }, "validation_error", "Ảnh rỗng."); Assert.Equal(0, content.Position);
    }
    [Fact, Trait("CaseId", "PRODUCT-IMAGE-09"), Trait("Classification", "B")]
    public async Task Exactly_ten_declared_MiB_is_accepted_and_actual_content_is_stored()
    {
        using var f = new ProductFixture(); var product = f.Seed(); var upload = FakeImageFactory.Png(); using var content = upload.Content;
        Stored(f, product, await f.Service.SetProductImageAsync(ProductId, upload with { SizeBytes = 10 * 1024 * 1024 }, f.Token), "image/png");
    }
    [Fact, Trait("CaseId", "PRODUCT-IMAGE-10"), Trait("Classification", "B")]
    public async Task One_byte_above_the_declared_limit_is_rejected_before_upload()
    {
        using var f = new ProductFixture(); f.Seed(); var upload = FakeImageFactory.Png(); using var content = upload.Content;
        await Rejected(f, upload with { SizeBytes = 10 * 1024 * 1024 + 1 }, "validation_error", "Ảnh vượt quá 10 MB."); Assert.Equal(0, content.Position);
    }
}
