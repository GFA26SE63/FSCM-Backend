using FSCM.Application.Features.Retailers;
using FSCM.Application.Features.Storage;
using FSCM.Domain.Authorization;
using FSCM.UnitTests.Storage;
using static FSCM.UnitTests.Retailers.RetailerFixture;
namespace FSCM.UnitTests.Retailers;
[Trait("ProductionMethod", "RetailerService.SetStorefrontImageAsync(Guid retailerId, Guid actorUserId, string actorRole, Storage.ImageUpload upload, CancellationToken cancellationToken)")]
public sealed class RetailerImageSuccessTests
{
    private static void Stored(RetailerFixture f, RetailerDetails result)
    {
        var blob = Assert.Single(f.Images.Blobs); Assert.Equal(ImageCategory.RetailerStorefront, blob.Value.Category);
        Assert.Equal("image/png", blob.Value.ContentType); Assert.Equal(12, blob.Value.Content.Length);
        Assert.Equal(blob.Key, f.Row.StorefrontImageBlobKey); Assert.Equal(Now, f.Row.UpdatedAt);
        Assert.Equal(Id, result.Id); Assert.Equal("Corner store", result.Name);
        Assert.Equal($"https://fake.blob/RetailerStorefront/{blob.Key}?sig=test", result.StorefrontImageUrl);
        Assert.Equal(1, f.Store.Saves); f.Tokens();
    }
    private static async Task Invalid(RetailerFixture f, ImageUpload upload, string message)
    {
        var error = await Assert.ThrowsAsync<ImageStorageException>(() => f.Service.SetStorefrontImageAsync(Id, Actor, SystemRoles.Admin, upload, f.Token));
        Assert.Equal("validation_error", error.Code); Assert.Equal(message, error.Message);
        Assert.Null(f.Row.StorefrontImageBlobKey); Assert.Equal(Now.AddDays(-3), f.Row.UpdatedAt);
        Assert.Empty(f.Images.Blobs); Assert.Empty(f.Images.Deleted); Assert.Equal(0, f.Store.Saves); f.Tokens();
    }
    [Fact, Trait("CaseId", "RETAILER-SERVICE-IMAGE-04"), Trait("Classification", "N")]
    public async Task Admin_can_upload_the_first_storefront_image()
    {
        using var f = new RetailerFixture(); var upload = FakeImageFactory.Png(); using var content = upload.Content;
        Stored(f, await f.Service.SetStorefrontImageAsync(Id, Actor, SystemRoles.Admin, upload, f.Token)); Assert.Empty(f.Images.Deleted);
    }
    [Fact, Trait("CaseId", "RETAILER-SERVICE-IMAGE-05"), Trait("Classification", "N")]
    public async Task Declaring_sales_user_can_replace_the_image_and_the_old_blob_is_deleted()
    {
        using var f = new RetailerFixture(); f.Row.StorefrontImageBlobKey = "RetailerStorefront/old";
        f.Images.Blobs["RetailerStorefront/old"] = (ImageCategory.RetailerStorefront, [1], "image/png");
        var upload = FakeImageFactory.Png(); using var content = upload.Content;
        Stored(f, await f.Service.SetStorefrontImageAsync(Id, Actor, SystemRoles.Sales, upload, f.Token));
        Assert.Equal("RetailerStorefront/old", Assert.Single(f.Images.Deleted));
    }
    [Fact, Trait("CaseId", "RETAILER-SERVICE-IMAGE-06"), Trait("Classification", "N")]
    public async Task Linked_retailer_account_can_update_its_own_storefront()
    {
        using var f = new RetailerFixture(RetailerStatuses.Active); var upload = FakeImageFactory.Png(); using var content = upload.Content;
        Stored(f, await f.Service.SetStorefrontImageAsync(Id, AccountId, SystemRoles.Retailer, upload, f.Token));
        Assert.Equal(AccountId, f.Row.UserAccountId); Assert.Equal(RetailerStatuses.Active, f.Row.Status);
    }
    [Fact, Trait("CaseId", "RETAILER-SERVICE-IMAGE-07"), Trait("Classification", "A")]
    public async Task Invalid_image_content_does_not_change_storefront_state()
    {
        using var f = new RetailerFixture(); var upload = FakeImageFactory.Fake("image/png"); using var content = upload.Content;
        await Invalid(f, upload, "Nội dung tệp không khớp với định dạng ảnh khai báo.");
    }
    [Fact, Trait("CaseId", "RETAILER-SERVICE-IMAGE-08"), Trait("Classification", "B")]
    public async Task Empty_declared_image_is_rejected_without_upload()
    {
        using var f = new RetailerFixture(); var upload = FakeImageFactory.Png(); using var content = upload.Content;
        await Invalid(f, upload with { SizeBytes = 0 }, "Ảnh rỗng."); Assert.Equal(0, content.Position);
    }
    [Fact, Trait("CaseId", "RETAILER-SERVICE-IMAGE-09"), Trait("Classification", "B")]
    public async Task Exactly_ten_declared_MiB_accepts_the_valid_buffer()
    {
        using var f = new RetailerFixture(); var upload = FakeImageFactory.Png(); using var content = upload.Content;
        Stored(f, await f.Service.SetStorefrontImageAsync(Id, Actor, SystemRoles.Admin, upload with { SizeBytes = 10 * 1024 * 1024 }, f.Token));
    }
    [Fact, Trait("CaseId", "RETAILER-SERVICE-IMAGE-10"), Trait("Classification", "B")]
    public async Task One_byte_over_the_declared_limit_is_rejected_before_content_is_read()
    {
        using var f = new RetailerFixture(); var upload = FakeImageFactory.Png(); using var content = upload.Content;
        await Invalid(f, upload with { SizeBytes = 10 * 1024 * 1024 + 1 }, "Ảnh vượt quá 10 MB."); Assert.Equal(0, content.Position);
    }
}
