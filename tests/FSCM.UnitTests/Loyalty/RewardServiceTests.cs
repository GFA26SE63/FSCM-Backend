using FSCM.Application.Features.Loyalty;
using FSCM.Application.Features.Storage;
using static FSCM.UnitTests.Loyalty.RewardFixture;

namespace FSCM.UnitTests.Loyalty;

[Trait("ProductionMethod", "RewardService.CreateAsync(CreateRewardData data, CancellationToken cancellationToken)")]
public sealed class RewardCreateTests
{
    [Fact, Trait("CaseId", "REWARD-CREATE-01"), Trait("Classification", "N")]
    public async Task Gift_fields_are_trimmed_and_generated_reward_starts_inactive()
    {
        using var f = new RewardFixture(); f.Created(await f.Create());
    }

    [Fact, Trait("CaseId", "REWARD-CREATE-02"), Trait("Classification", "N")]
    public async Task Blank_optional_values_become_null_and_unlimited_quantity_is_preserved()
    {
        using var f = new RewardFixture(); var input = Input() with { Description = "  ", ImageUrl = " ", AvailableQuantity = null };
        f.Created(await f.Create(input), quantity: null, description: null, image: null);
    }

    [Fact, Trait("CaseId", "REWARD-CREATE-03"), Trait("Classification", "A")]
    public async Task Missing_program_is_rejected_before_code_allocation()
    {
        using var f = new RewardFixture(); f.Store.HasProgram = false;
        await f.Error(() => f.Create(), "not_found", "Loyalty program was not found."); Assert.Equal("FindProgramAsync", Assert.Single(f.Store.Calls).Method);
    }

    [Fact, Trait("CaseId", "REWARD-CREATE-04"), Trait("Classification", "A")]
    public async Task Whitespace_reward_type_is_rejected()
    {
        using var f = new RewardFixture(); await f.Error(() => f.Create(Input() with { RewardType = "  " }), "validation_error", "Reward type is required.");
    }

    [Fact, Trait("CaseId", "REWARD-CREATE-05"), Trait("Classification", "B")]
    public async Task Two_character_name_and_one_required_point_are_accepted()
    {
        using var f = new RewardFixture(); f.Created(await f.Create(Input() with { Name = "  AB  ", RequiredPoints = 1 }), name: "AB", points: 1);
    }

    [Fact, Trait("CaseId", "REWARD-CREATE-06"), Trait("Classification", "B")]
    public async Task Two_hundred_character_name_and_one_hundred_percent_discount_are_accepted()
    {
        using var f = new RewardFixture(); var name = new string('n', 200);
        f.Created(await f.Create(Input() with { Name = name, RewardType = "Discount", DiscountPercent = 100m }), name: name, type: "Discount", percent: 100m);
    }

    [Fact, Trait("CaseId", "REWARD-CREATE-07"), Trait("Classification", "B")]
    public async Task Two_hundred_and_one_character_name_is_rejected()
    {
        using var f = new RewardFixture(); await f.Error(() => f.Create(Input() with { Name = new string('n', 201) }), "validation_error", "Reward name must contain between 2 and 200 characters.");
    }

    [Fact, Trait("CaseId", "REWARD-CREATE-08"), Trait("Classification", "B")]
    public async Task Zero_required_points_is_rejected()
    {
        using var f = new RewardFixture(); await f.Error(() => f.Create(Input() with { RequiredPoints = 0 }), "validation_error", "Required points must be greater than zero.");
    }

    [Fact, Trait("CaseId", "REWARD-CREATE-09"), Trait("Classification", "B")]
    public async Task Discount_percentage_above_one_hundred_is_rejected()
    {
        using var f = new RewardFixture(); await f.Error(() => f.Create(Input() with { DiscountPercent = 100.01m }), "validation_error", "Discount values are invalid.");
    }

    [Fact, Trait("CaseId", "REWARD-CREATE-10"), Trait("Classification", "B")]
    public async Task Negative_available_quantity_is_rejected()
    {
        using var f = new RewardFixture(); await f.Error(() => f.Create(Input() with { AvailableQuantity = -1 }), "validation_error", "Available quantity cannot be negative.");
    }

}

[Trait("ProductionMethod", "RewardService.UpdateAsync(Guid id, UpdateRewardData data, CancellationToken cancellationToken)")]
public sealed class RewardUpdateTests
{
    [Fact, Trait("CaseId", "REWARD-UPDATE-01"), Trait("Classification", "N")]
    public async Task Updating_reward_preserves_identity_creation_date_and_active_state()
    {
        using var f = new RewardFixture(); var reward = f.Seed(active: true); f.Updated(await f.Update(), reward);
        Assert.Equal(new[] { "FindAsync", "FindProgramAsync", "SaveChangesAsync" }, f.Store.Calls.Select(c => c.Method));
    }

    [Fact, Trait("CaseId", "REWARD-UPDATE-02"), Trait("Classification", "N")]
    public async Task Clearing_optional_fields_removes_previous_values_and_quantity_limit()
    {
        using var f = new RewardFixture(); var reward = f.Seed(active: true);
        var input = UpdateInput() with { Description = " ", ImageUrl = null, DiscountAmount = null, DiscountPercent = null, AvailableQuantity = null };
        f.Updated(await f.Update(input), reward, amount: null, percent: null, quantity: null, description: null, image: null);
    }

    [Fact, Trait("CaseId", "REWARD-UPDATE-03"), Trait("Classification", "A")]
    public async Task Unknown_reward_is_rejected_without_loading_a_program()
    {
        using var f = new RewardFixture(); await f.Error(() => f.Update(), "not_found", "Loyalty reward was not found."); Assert.Equal("FindAsync", Assert.Single(f.Store.Calls).Method);
    }

    [Fact, Trait("CaseId", "REWARD-UPDATE-04"), Trait("Classification", "A")]
    public async Task Missing_owning_program_prevents_mutation()
    {
        using var f = new RewardFixture(); var reward = f.Seed(); f.Store.HasProgram = false;
        await f.Error(() => f.Update(), "not_found", "Loyalty program was not found."); f.Unchanged(reward);
    }

    [Fact, Trait("CaseId", "REWARD-UPDATE-05"), Trait("Classification", "A")]
    public async Task Save_failure_propagates_after_in_memory_assignment_without_claiming_rollback()
    {
        using var f = new RewardFixture(); var reward = f.Seed(active: true); var error = new IOException("save failed"); f.Store.SaveFailure = error;
        Assert.Same(error, await Assert.ThrowsAsync<IOException>(() => f.Update())); Assert.Equal("Discount", reward.Name); Assert.Equal(200, reward.RequiredPoints);
        Assert.Equal(Now, reward.UpdatedAt); Assert.True(reward.IsActive); Assert.Equal(1, f.Store.Saves); Assert.Empty(f.Store.Added); f.Tokens();
    }

    [Fact, Trait("CaseId", "REWARD-UPDATE-06"), Trait("Classification", "B")]
    public async Task One_character_trimmed_name_does_not_change_existing_reward()
    {
        using var f = new RewardFixture(); var reward = f.Seed(); await f.Error(() => f.Update(UpdateInput() with { Name = " A " }), "validation_error", "Reward name must contain between 2 and 200 characters."); f.Unchanged(reward);
    }

    [Fact, Trait("CaseId", "REWARD-UPDATE-07"), Trait("Classification", "B")]
    public async Task Zero_discount_values_and_zero_stock_are_valid_on_update()
    {
        using var f = new RewardFixture(); var reward = f.Seed(active: true);
        f.Updated(await f.Update(UpdateInput() with { DiscountAmount = 0m, DiscountPercent = 0m, AvailableQuantity = 0 }), reward, amount: 0m, percent: 0m, quantity: 0);
    }

    [Fact, Trait("CaseId", "REWARD-UPDATE-08"), Trait("Classification", "B")]
    public async Task Negative_discount_amount_is_rejected_before_assignment()
    {
        using var f = new RewardFixture(); var reward = f.Seed(); await f.Error(() => f.Update(UpdateInput() with { DiscountAmount = -0.01m }), "validation_error", "Discount values are invalid."); f.Unchanged(reward);
    }

    [Fact, Trait("CaseId", "REWARD-UPDATE-09"), Trait("Classification", "B")]
    public async Task Negative_discount_percentage_is_rejected_before_assignment()
    {
        using var f = new RewardFixture(); var reward = f.Seed(); await f.Error(() => f.Update(UpdateInput() with { DiscountPercent = -0.01m }), "validation_error", "Discount values are invalid."); f.Unchanged(reward);
    }

    [Fact, Trait("CaseId", "REWARD-UPDATE-10"), Trait("Classification", "B")]
    public async Task Maximum_length_trimmed_name_and_minimum_required_points_are_preserved()
    {
        using var f = new RewardFixture(); var reward = f.Seed(active: true); var name = new string('n', 200);
        f.Updated(await f.Update(UpdateInput() with { Name = " " + name + " ", RequiredPoints = 1 }), reward, name: name, points: 1);
    }

}

[Trait("ProductionMethod", "RewardService.ActivateAsync(Guid id, CancellationToken cancellationToken)")]
public sealed class RewardActivateTests
{
    [Fact, Trait("CaseId", "REWARD-ACTIVATE-01"), Trait("Classification", "N")]
    public async Task Inactive_reward_with_stock_becomes_active_without_changing_business_fields()
    {
        using var f = new RewardFixture(); var reward = f.Seed(); var result = await f.Service.ActivateAsync(RewardId, f.Token);
        Assert.True(reward.IsActive); Assert.Equal(Now, reward.UpdatedAt); Assert.Equal(1, f.Store.Saves); Assert.Equal("Original gift", result.Name); Assert.Equal(100, result.RequiredPoints); f.Projection(result, reward); f.Tokens();
    }

    [Fact, Trait("CaseId", "REWARD-ACTIVATE-02"), Trait("Classification", "N")]
    public async Task Already_active_reward_is_returned_without_saving_or_refreshing_timestamp()
    {
        using var f = new RewardFixture(); var reward = f.Seed(active: true); var result = await f.Service.ActivateAsync(RewardId, f.Token);
        f.Unchanged(reward, active: true); f.Projection(result, reward); f.NoWrites();
    }

    [Fact, Trait("CaseId", "REWARD-ACTIVATE-03"), Trait("Classification", "N")]
    public async Task Unlimited_stock_allows_activation()
    {
        using var f = new RewardFixture(); var reward = f.Seed(quantity: null); var result = await f.Service.ActivateAsync(RewardId, f.Token);
        Assert.True(result.IsActive); Assert.Null(result.AvailableQuantity); Assert.Equal(Now, result.UpdatedAt); Assert.Equal(1, f.Store.Saves); f.Projection(result, reward); f.Tokens();
    }

    [Fact, Trait("CaseId", "REWARD-ACTIVATE-04"), Trait("Classification", "A")]
    public async Task Missing_reward_returns_not_found()
    {
        using var f = new RewardFixture(); await f.Error(() => f.Service.ActivateAsync(RewardId, f.Token), "not_found", "Loyalty reward was not found.");
    }

    [Fact, Trait("CaseId", "REWARD-ACTIVATE-05"), Trait("Classification", "A")]
    public async Task Read_failure_does_not_attempt_to_save()
    {
        using var f = new RewardFixture(); var error = new IOException("read failed"); f.Store.ReadFailure = error;
        Assert.Same(error, await Assert.ThrowsAsync<IOException>(() => f.Service.ActivateAsync(RewardId, f.Token))); f.NoWrites();
    }

    [Fact, Trait("CaseId", "REWARD-ACTIVATE-06"), Trait("Classification", "A")]
    public async Task Save_failure_propagates_with_assigned_active_state_in_the_spy()
    {
        using var f = new RewardFixture(); var reward = f.Seed(); var error = new IOException("save failed"); f.Store.SaveFailure = error;
        Assert.Same(error, await Assert.ThrowsAsync<IOException>(() => f.Service.ActivateAsync(RewardId, f.Token))); Assert.True(reward.IsActive); Assert.Equal(Now, reward.UpdatedAt); Assert.Equal(1, f.Store.Saves); f.Tokens();
    }

    [Fact, Trait("CaseId", "REWARD-ACTIVATE-07"), Trait("Classification", "B")]
    public async Task Last_available_item_allows_activation()
    {
        using var f = new RewardFixture(); var reward = f.Seed(quantity: 1); var result = await f.Service.ActivateAsync(RewardId, f.Token);
        Assert.True(result.IsActive); Assert.Equal(1, result.AvailableQuantity); Assert.Equal(1, f.Store.Saves); Assert.Equal(Now, result.UpdatedAt); f.Projection(result, reward); f.Tokens();
    }

    [Fact, Trait("CaseId", "REWARD-ACTIVATE-08"), Trait("Classification", "B")]
    public async Task Zero_stock_blocks_activation_before_mutation()
    {
        using var f = new RewardFixture(); var reward = f.Seed(quantity: 0);
        await f.Error(() => f.Service.ActivateAsync(RewardId, f.Token), "conflict", "An out-of-stock reward cannot be activated."); f.Unchanged(reward, quantity: 0);
    }

    [Fact, Trait("CaseId", "REWARD-ACTIVATE-09"), Trait("Classification", "B")]
    public async Task Already_active_but_depleted_reward_still_hits_stock_guard()
    {
        using var f = new RewardFixture(); var reward = f.Seed(active: true, quantity: 0);
        await f.Error(() => f.Service.ActivateAsync(RewardId, f.Token), "conflict", "An out-of-stock reward cannot be activated."); f.Unchanged(reward, active: true, quantity: 0);
    }

    [Fact, Trait("CaseId", "REWARD-ACTIVATE-10"), Trait("Classification", "A")]
    public async Task Read_cancellation_is_propagated_with_the_same_token()
    {
        using var f = new RewardFixture(); f.Cancel(); var error = new OperationCanceledException(f.Token); f.Store.ReadFailure = error;
        Assert.Same(error, await Assert.ThrowsAsync<OperationCanceledException>(() => f.Service.ActivateAsync(RewardId, f.Token))); f.NoWrites();
    }

}

[Trait("ProductionMethod", "RewardService.DeactivateAsync(Guid id, CancellationToken cancellationToken)")]
public sealed class RewardDeactivateTests
{
    [Fact, Trait("CaseId", "REWARD-DEACTIVATE-01"), Trait("Classification", "N")]
    public async Task Active_reward_becomes_inactive_and_preserves_reward_configuration()
    {
        using var f = new RewardFixture(); var reward = f.Seed(active: true); var result = await f.Service.DeactivateAsync(RewardId, f.Token);
        Assert.False(result.IsActive); Assert.Equal(Now, reward.UpdatedAt); Assert.Equal(1, f.Store.Saves); Assert.Equal("Original gift", result.Name); Assert.Equal(100, result.RequiredPoints); f.Projection(result, reward); f.Tokens();
    }

    [Fact, Trait("CaseId", "REWARD-DEACTIVATE-02"), Trait("Classification", "N")]
    public async Task Already_inactive_reward_does_not_save_or_change_timestamp()
    {
        using var f = new RewardFixture(); var reward = f.Seed(); var result = await f.Service.DeactivateAsync(RewardId, f.Token); f.Unchanged(reward); f.Projection(result, reward); f.NoWrites();
    }

    [Fact, Trait("CaseId", "REWARD-DEACTIVATE-03"), Trait("Classification", "A")]
    public async Task Missing_reward_returns_not_found()
    {
        using var f = new RewardFixture(); await f.Error(() => f.Service.DeactivateAsync(RewardId, f.Token), "not_found", "Loyalty reward was not found.");
    }

    [Fact, Trait("CaseId", "REWARD-DEACTIVATE-04"), Trait("Classification", "A")]
    public async Task Read_failure_prevents_mutation()
    {
        using var f = new RewardFixture(); var reward = f.Seed(active: true); var error = new IOException("read failed"); f.Store.ReadFailure = error;
        Assert.Same(error, await Assert.ThrowsAsync<IOException>(() => f.Service.DeactivateAsync(RewardId, f.Token))); f.Unchanged(reward, active: true); f.NoWrites();
    }

    [Fact, Trait("CaseId", "REWARD-DEACTIVATE-05"), Trait("Classification", "A")]
    public async Task Save_failure_propagates_without_inventing_a_database_rollback()
    {
        using var f = new RewardFixture(); var reward = f.Seed(active: true); var error = new IOException("save failed"); f.Store.SaveFailure = error;
        Assert.Same(error, await Assert.ThrowsAsync<IOException>(() => f.Service.DeactivateAsync(RewardId, f.Token))); Assert.False(reward.IsActive); Assert.Equal(Now, reward.UpdatedAt); Assert.Equal(1, f.Store.Saves); f.Tokens();
    }

    [Fact, Trait("CaseId", "REWARD-DEACTIVATE-06"), Trait("Classification", "B")]
    public async Task Zero_stock_does_not_prevent_deactivation()
    {
        using var f = new RewardFixture(); var reward = f.Seed(active: true, quantity: 0); var result = await f.Service.DeactivateAsync(RewardId, f.Token);
        Assert.False(result.IsActive); Assert.Equal(0, result.AvailableQuantity); Assert.Equal(Now, reward.UpdatedAt); Assert.Equal(1, f.Store.Saves); f.Projection(result, reward); f.Tokens();
    }

    [Fact, Trait("CaseId", "REWARD-DEACTIVATE-07"), Trait("Classification", "B")]
    public async Task Unlimited_stock_does_not_prevent_deactivation()
    {
        using var f = new RewardFixture(); var reward = f.Seed(active: true, quantity: null); var result = await f.Service.DeactivateAsync(RewardId, f.Token);
        Assert.False(result.IsActive); Assert.Null(result.AvailableQuantity); Assert.Equal(1, f.Store.Saves); f.Projection(result, reward); f.Tokens();
    }

    [Fact, Trait("CaseId", "REWARD-DEACTIVATE-08"), Trait("Classification", "N")]
    public async Task Deactivation_returns_a_read_url_for_the_existing_owned_image_without_deleting_it()
    {
        using var f = new RewardFixture(); var reward = f.Seed(active: true); reward.ImageUrl = "reward/existing";
        var result = await f.ImageService.DeactivateAsync(RewardId, f.Token);
        Assert.Equal(RewardId, result.Id); Assert.False(result.IsActive); Assert.False(reward.IsActive);
        Assert.Equal("reward/existing", result.ImageReference);
        Assert.Equal("https://fake.blob/LoyaltyRewardImage/reward/existing?sig=test", result.ImageUrl);
        Assert.Equal((ImageCategory.LoyaltyRewardImage, "reward/existing"), Assert.Single(f.Images.Reads));
        Assert.Empty(f.Images.Deleted); Assert.Equal(1, f.Store.Saves); Assert.Equal(Now, reward.UpdatedAt); f.Tokens();
    }

    [Fact, Trait("CaseId", "REWARD-DEACTIVATE-09"), Trait("Classification", "A")]
    public async Task Missing_image_service_is_reported_after_deactivation_has_been_saved()
    {
        using var f = new RewardFixture(); var reward = f.Seed(active: true); reward.ImageUrl = "reward/existing";
        var error = await Assert.ThrowsAsync<ImageStorageException>(() => f.Service.DeactivateAsync(RewardId, f.Token));
        Assert.Equal("service_unavailable", error.Code); Assert.Equal("Image storage is unavailable.", error.Message);
        Assert.False(reward.IsActive); Assert.Equal(Now, reward.UpdatedAt); Assert.Equal("reward/existing", reward.ImageUrl);
        Assert.Equal(new[] { "FindAsync", "SaveChangesAsync" }, f.Store.Calls.Select(c => c.Method));
        Assert.Equal(1, f.Store.Saves); f.Tokens();
    }

    [Fact, Trait("CaseId", "REWARD-DEACTIVATE-10"), Trait("Classification", "A")]
    public async Task Read_url_provider_failure_does_not_restore_the_already_saved_active_flag()
    {
        using var f = new RewardFixture(); var reward = f.Seed(active: true); reward.ImageUrl = "reward/existing";
        var failure = new IOException("image URL provider unavailable"); f.Images.ReadFailure = failure;
        Assert.Same(failure, await Assert.ThrowsAsync<IOException>(() => f.ImageService.DeactivateAsync(RewardId, f.Token)));
        Assert.False(reward.IsActive); Assert.Equal(Now, reward.UpdatedAt); Assert.Equal("reward/existing", reward.ImageUrl);
        Assert.Equal((ImageCategory.LoyaltyRewardImage, "reward/existing"), Assert.Single(f.Images.Reads));
        Assert.Empty(f.Images.Deleted); Assert.Equal(1, f.Store.Saves); f.Tokens();
    }

}

[Trait("ProductionMethod", "RewardService.SetImageAsync(Guid id, ImageUpload upload, CancellationToken cancellationToken)")]
public sealed class RewardSetImageTests
{
    [Fact, Trait("CaseId", "REWARD-SETIMAGE-01"), Trait("Classification", "A")]
    public async Task Unknown_reward_is_rejected_without_reading_upload_content()
    {
        using var f = new RewardFixture(); using var content = new MemoryStream(new byte[] { 1, 2, 3 });
        await f.Error(() => f.Service.SetImageAsync(RewardId, new(content, "photo.png", "image/png", 3), f.Token), "not_found", "Loyalty reward was not found."); Assert.Equal(0, content.Position);
    }

    [Fact, Trait("CaseId", "REWARD-SETIMAGE-02"), Trait("Classification", "A")]
    public async Task Missing_image_service_leaves_existing_reference_and_timestamp_unchanged()
    {
        using var f = new RewardFixture(); var reward = f.Seed(); using var content = new MemoryStream(new byte[] { 1, 2, 3 });
        var error = await Assert.ThrowsAsync<ImageStorageException>(() => f.Service.SetImageAsync(RewardId, new(content, "photo.png", "image/png", 3), f.Token));
        Assert.Equal("service_unavailable", error.Code); Assert.Equal("Image storage is unavailable.", error.Message); Assert.Equal(0, content.Position); f.Unchanged(reward); f.NoWrites();
    }

    [Fact, Trait("CaseId", "REWARD-SETIMAGE-03"), Trait("Classification", "A")]
    public async Task Store_read_failure_precedes_image_dependency_and_upload_access()
    {
        using var f = new RewardFixture(); var error = new IOException("read failed"); f.Store.ReadFailure = error; using var content = new MemoryStream();
        Assert.Same(error, await Assert.ThrowsAsync<IOException>(() => f.Service.SetImageAsync(RewardId, new(content, "photo.png", "image/png", 0), f.Token))); f.NoWrites(); Assert.Equal(0, content.Position);
    }

}
