using FSCM.Application.Features.Loyalty;
using FSCM.Application.Features.Storage;
using FSCM.Domain.Entities;
using FSCM.UnitTests.Storage;
using static FSCM.UnitTests.Loyalty.RewardFixture;
namespace FSCM.UnitTests.Loyalty;
[Trait("ProductionMethod", "RewardService.SetImageAsync(Guid id, ImageUpload upload, CancellationToken cancellationToken)")]
public sealed class RewardImageSuccessTests
{
    private static void Stored(RewardFixture f, LoyaltyReward reward, RewardResult result)
    {
        var blob = Assert.Single(f.Images.Blobs); Assert.StartsWith("reward/", blob.Key);
        Assert.Equal(ImageCategory.LoyaltyRewardImage, blob.Value.Category); Assert.Equal("image/png", blob.Value.ContentType);
        Assert.Equal(12, blob.Value.Content.Length); Assert.Equal(blob.Key, reward.ImageUrl); Assert.Equal(Now, reward.UpdatedAt);
        Assert.Equal(RewardId, result.Id); Assert.Equal("QUA-001", result.Code); Assert.Equal("Original gift", result.Name);
        Assert.Equal(blob.Key, result.ImageReference); Assert.Equal($"https://fake.blob/LoyaltyRewardImage/{blob.Key}?sig=test", result.ImageUrl);
        Assert.Equal(100, result.RequiredPoints); Assert.Equal(5, result.AvailableQuantity); Assert.Equal(1, f.Store.Saves); f.Tokens();
    }
    private static async Task Invalid(RewardFixture f, ImageUpload upload, string message)
    {
        var error = await Assert.ThrowsAsync<ImageStorageException>(() => f.ImageService.SetImageAsync(RewardId, upload, f.Token));
        Assert.Equal("validation_error", error.Code); Assert.Equal(message, error.Message);
        var reward = Assert.Single(f.Store.Rows); f.Unchanged(reward); Assert.Equal("https://images/original.png", reward.ImageUrl);
        Assert.Empty(f.Images.Blobs); Assert.Empty(f.Images.Deleted); Assert.Equal(0, f.Store.Saves); f.Tokens();
    }
    [Fact, Trait("CaseId", "REWARD-SETIMAGE-04"), Trait("Classification", "N")]
    public async Task Replacing_an_external_URL_saves_a_blob_key_without_trying_to_delete_that_URL()
    {
        using var f = new RewardFixture(); var reward = f.Seed(); var upload = FakeImageFactory.Png(); using var content = upload.Content;
        Stored(f, reward, await f.ImageService.SetImageAsync(RewardId, upload, f.Token)); Assert.Empty(f.Images.Deleted);
    }
    [Fact, Trait("CaseId", "REWARD-SETIMAGE-05"), Trait("Classification", "N")]
    public async Task Replacing_a_reward_blob_deletes_the_previous_owned_key()
    {
        using var f = new RewardFixture(); var reward = f.Seed(); reward.ImageUrl = "reward/old";
        f.Images.Blobs["reward/old"] = (ImageCategory.LoyaltyRewardImage, [1], "image/png");
        var upload = FakeImageFactory.Png(); using var content = upload.Content;
        Stored(f, reward, await f.ImageService.SetImageAsync(RewardId, upload, f.Token)); Assert.Equal("reward/old", Assert.Single(f.Images.Deleted));
    }
    [Fact, Trait("CaseId", "REWARD-SETIMAGE-06"), Trait("Classification", "A")]
    public async Task Invalid_signature_leaves_reward_reference_and_timestamp_unchanged()
    {
        using var f = new RewardFixture(); f.Seed(); var upload = FakeImageFactory.Fake("image/png"); using var content = upload.Content;
        await Invalid(f, upload, "Nội dung tệp không khớp với định dạng ảnh khai báo.");
    }
    [Fact, Trait("CaseId", "REWARD-SETIMAGE-07"), Trait("Classification", "A")]
    public async Task Save_failure_restores_the_previous_reference_and_removes_the_new_blob()
    {
        using var f = new RewardFixture(); var reward = f.Seed(); reward.ImageUrl = "reward/old";
        f.Images.Blobs["reward/old"] = (ImageCategory.LoyaltyRewardImage, [1], "image/png");
        var error = new IOException("save failed"); f.Store.SaveFailure = error;
        var upload = FakeImageFactory.Png(); using var content = upload.Content;
        Assert.Same(error, await Assert.ThrowsAsync<IOException>(() => f.ImageService.SetImageAsync(RewardId, upload, f.Token)));
        Assert.Equal("reward/old", reward.ImageUrl); Assert.Equal(Now.AddDays(-1), reward.UpdatedAt);
        Assert.Equal("reward/old", Assert.Single(f.Images.Blobs).Key);
        var deleted = Assert.Single(f.Images.Deleted); Assert.StartsWith("reward/", deleted); Assert.NotEqual("reward/old", deleted);
        Assert.Equal(1, f.Store.Saves); f.Tokens();
    }
    [Fact, Trait("CaseId", "REWARD-SETIMAGE-08"), Trait("Classification", "B")]
    public async Task Zero_declared_bytes_are_rejected_before_upload()
    {
        using var f = new RewardFixture(); f.Seed(); var upload = FakeImageFactory.Png(); using var content = upload.Content;
        await Invalid(f, upload with { SizeBytes = 0 }, "Ảnh rỗng."); Assert.Equal(0, content.Position);
    }
    [Fact, Trait("CaseId", "REWARD-SETIMAGE-09"), Trait("Classification", "B")]
    public async Task Exactly_ten_declared_MiB_accepts_the_actual_valid_buffer()
    {
        using var f = new RewardFixture(); var reward = f.Seed(); var upload = FakeImageFactory.Png(); using var content = upload.Content;
        Stored(f, reward, await f.ImageService.SetImageAsync(RewardId, upload with { SizeBytes = 10 * 1024 * 1024 }, f.Token));
    }
    [Fact, Trait("CaseId", "REWARD-SETIMAGE-10"), Trait("Classification", "B")]
    public async Task One_byte_above_the_declared_limit_is_rejected_before_reading_content()
    {
        using var f = new RewardFixture(); f.Seed(); var upload = FakeImageFactory.Png(); using var content = upload.Content;
        await Invalid(f, upload with { SizeBytes = 10 * 1024 * 1024 + 1 }, "Ảnh vượt quá 10 MB."); Assert.Equal(0, content.Position);
    }
}
