using FSCM.Application.Features.Retailers;
using FSCM.Domain.Authorization;
using FSCM.UnitTests.Storage;
using static FSCM.UnitTests.Retailers.RetailerFixture;

namespace FSCM.UnitTests.Retailers;

[Trait("ProductionMethod", "RetailerService.SetStorefrontImageAsync(Guid retailerId, Guid actorUserId, string actorRole, Storage.ImageUpload upload, CancellationToken cancellationToken)")]
public sealed class RetailerImageGuardTests
{
    [Fact, Trait("CaseId", "RETAILER-SERVICE-IMAGE-01"), Trait("Classification", "A")]
    public async Task Unknown_retailer_is_rejected_before_image_validation_or_storage()
    {
        using var f = new RetailerFixture(); f.Store.Row = null; var upload = FakeImageFactory.Png(); using var content = upload.Content;
        await f.Error(() => f.Service.SetStorefrontImageAsync(Id, Actor, SystemRoles.Admin, upload, f.Token), "not_found", "Retailer was not found."); Assert.Single(f.Store.Calls);
    }
    [Fact, Trait("CaseId", "RETAILER-SERVICE-IMAGE-02"), Trait("Classification", "A")]
    public async Task Sales_cannot_replace_another_declarers_image()
    {
        using var f = new RetailerFixture(); f.Row.DeclaredByUserId = AccountId; var upload = FakeImageFactory.Png(); using var content = upload.Content;
        await f.Error(() => f.Service.SetStorefrontImageAsync(Id, Actor, SystemRoles.Sales, upload, f.Token), "forbidden", "You can only update images for your own declarations.");
        Assert.Null(f.Row.StorefrontImageBlobKey); Assert.Equal(Now.AddDays(-3), f.Row.UpdatedAt);
    }
    [Fact, Trait("CaseId", "RETAILER-SERVICE-IMAGE-03"), Trait("Classification", "A")]
    public async Task Retailer_cannot_replace_a_storefront_linked_to_another_account()
    {
        using var f = new RetailerFixture(RetailerStatuses.Active); var upload = FakeImageFactory.Png(); using var content = upload.Content;
        await f.Error(() => f.Service.SetStorefrontImageAsync(Id, Actor, SystemRoles.Retailer, upload, f.Token), "forbidden", "You can only update your own storefront image.");
        Assert.Equal(AccountId, f.Row.UserAccountId); Assert.Null(f.Row.StorefrontImageBlobKey); Assert.Equal(Now.AddDays(-3), f.Row.UpdatedAt);
    }
}
