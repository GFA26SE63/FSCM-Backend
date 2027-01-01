using FSCM.Application.Features.Loyalty;
using FSCM.Application.Features.Storage;
namespace FSCM.UnitTests.Loyalty;

// Eight distinct read/image/error cases; no additional quantity or lifecycle guard exists here.
[Trait("ProductionMethod", "RewardService.GetAsync(Guid id, CancellationToken cancellationToken)")]
public sealed class RewardSingleReadTests
{
    [Fact, Trait("CaseId", "REWARD-GET-01"), Trait("Classification", "N")]
    public async Task Existing_inactive_reward_is_read_with_its_concrete_point_and_image_values()
    { using var f = new RewardFixture(); var row = f.Seed(); var result = await f.Service.GetAsync(RewardFixture.RewardId, f.Token); f.Projection(result, row); Assert.Equal(100, result.RequiredPoints); Assert.Equal(5, result.AvailableQuantity); Assert.False(result.IsActive); Assert.Equal("https://images/original.png", result.ImageUrl); Assert.Equal("FindAsync", Assert.Single(f.Store.Calls).Method); Assert.Equal(0, f.Store.Saves); f.Tokens(); }
    [Fact, Trait("CaseId", "REWARD-GET-02"), Trait("Classification", "A")]
    public async Task Unknown_reward_is_reported_with_the_current_not_found_contract()
    { using var f = new RewardFixture(); await f.Error(() => f.Service.GetAsync(RewardFixture.RewardId, f.Token), "not_found", "Loyalty reward was not found."); Assert.Equal("FindAsync", Assert.Single(f.Store.Calls).Method); }
    [Fact, Trait("CaseId", "REWARD-GET-03"), Trait("Classification", "A")]
    public async Task Reward_provider_failure_is_propagated_without_saving()
    { using var f = new RewardFixture(); var error = new IOException("reward unavailable"); f.Store.ReadFailure = error; Assert.Same(error, await Assert.ThrowsAsync<IOException>(() => f.Service.GetAsync(RewardFixture.RewardId, f.Token))); Assert.Equal("FindAsync", Assert.Single(f.Store.Calls).Method); Assert.Equal(0, f.Store.Saves); f.Tokens(); }

    [Fact, Trait("CaseId", "REWARD-GET-04"), Trait("Classification", "N")]
    public async Task Owned_image_key_is_resolved_without_changing_the_stored_reference()
    {
        using var f = new RewardFixture(); var row = f.Seed(); row.ImageUrl = "reward/existing";
        var result = await f.ImageService.GetAsync(RewardFixture.RewardId, f.Token);
        Assert.Equal(RewardFixture.RewardId, result.Id); Assert.Equal("reward/existing", result.ImageReference);
        Assert.Equal("https://fake.blob/LoyaltyRewardImage/reward/existing?sig=test", result.ImageUrl);
        Assert.Equal((ImageCategory.LoyaltyRewardImage, "reward/existing"), Assert.Single(f.Images.Reads));
        Assert.Equal("reward/existing", row.ImageUrl); Assert.Equal(RewardFixture.Now.AddDays(-1), row.UpdatedAt); f.NoWrites();
    }

    [Fact, Trait("CaseId", "REWARD-GET-05"), Trait("Classification", "A")]
    public async Task Owned_key_requires_an_image_service_instead_of_exposing_the_key_as_a_url()
    {
        using var f = new RewardFixture(); var row = f.Seed(); row.ImageUrl = "reward/existing";
        var error = await Assert.ThrowsAsync<ImageStorageException>(() => f.Service.GetAsync(RewardFixture.RewardId, f.Token));
        Assert.Equal("service_unavailable", error.Code); Assert.Equal("Image storage is unavailable.", error.Message);
        Assert.Equal("reward/existing", row.ImageUrl); f.NoWrites();
    }

    [Fact, Trait("CaseId", "REWARD-GET-06"), Trait("Classification", "A")]
    public async Task Image_provider_failure_is_preserved_without_saving_the_reward()
    {
        using var f = new RewardFixture(); var row = f.Seed(); row.ImageUrl = "reward/existing";
        var failure = new IOException("image URL unavailable"); f.Images.ReadFailure = failure;
        Assert.Same(failure, await Assert.ThrowsAsync<IOException>(() => f.ImageService.GetAsync(RewardFixture.RewardId, f.Token)));
        Assert.Single(f.Images.Reads); Assert.Equal("reward/existing", row.ImageUrl); f.NoWrites();
    }

    [Fact, Trait("CaseId", "REWARD-GET-07"), Trait("Classification", "B")]
    public async Task Reward_without_an_image_does_not_require_an_image_service()
    {
        using var f = new RewardFixture(); var row = f.Seed(); row.ImageUrl = null;
        var result = await f.Service.GetAsync(RewardFixture.RewardId, f.Token);
        Assert.Equal(RewardFixture.RewardId, result.Id); Assert.Null(result.ImageUrl); Assert.Null(result.ImageReference);
        Assert.Equal(100, result.RequiredPoints); Assert.Empty(f.Images.Reads); f.NoWrites();
    }

    [Fact, Trait("CaseId", "REWARD-GET-08"), Trait("Classification", "A")]
    public async Task Cancelled_lookup_stops_before_image_resolution()
    {
        using var f = new RewardFixture(); f.Seed().ImageUrl = "reward/existing"; f.Cancel();
        var error = await Assert.ThrowsAnyAsync<OperationCanceledException>(() => f.ImageService.GetAsync(RewardFixture.RewardId, f.Token));
        Assert.Equal(f.Token, error.CancellationToken); Assert.Empty(f.Images.Reads);
        Assert.Equal("FindAsync", Assert.Single(f.Store.Calls).Method); f.NoWrites();
    }
}
