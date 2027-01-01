using FSCM.Application.Features.Loyalty;

namespace FSCM.UnitTests.Loyalty;

// Replaces all legacy program-service facts/theory rows. Fresh cases use the current
// validation and SettingsValidation contract; no real persistence or dependent service.
// List/Get cases are separate read targets, not additional create/update scenarios.

[Trait("ProductionMethod", "LoyaltyService.CreateAsync(CreateLoyaltyProgramData data, Guid actorUserId, CancellationToken cancellationToken)")]
public sealed class LoyaltyProgramCreateTests
{
    [Fact, Trait("CaseId", "PROGRAM-CREATE-01"), Trait("Classification", "N")]
    public async Task A_new_draft_has_trimmed_fields_distinct_audience_and_frozen_creation_metadata()
    {
        using var f = new ProgramFixture();
        var data = f.CreateData() with { RetailerIds = [ProgramFixture.Retailer, ProgramFixture.OtherRetailer, ProgramFixture.Retailer] };
        var result = await f.Create(data);
        f.Created(result); Assert.Equal("Thành viên mới", result.Name); Assert.Equal("Mô tả", result.Description);
        Assert.Equal(100.25m, result.SpendAmountPerPoint); Assert.Equal(10, result.MinimumRedeemPoints);
        Assert.Equal(ProgramFixture.Now.AddDays(1), result.StartAt); Assert.Equal(ProgramFixture.Now.AddDays(30), result.EndAt);
        Assert.Equal(ProgramFixture.Now.AddDays(60), result.PointsExpireAt);
        Assert.Equal(new[] { ProgramFixture.Retailer, ProgramFixture.OtherRetailer }, Assert.Single(f.Store.ExistenceQueries));
        Assert.Equal(new[] { ProgramFixture.Retailer, ProgramFixture.OtherRetailer }, result.RetailerIds);
        f.Tokens();
    }

    [Fact, Trait("CaseId", "PROGRAM-CREATE-02"), Trait("Classification", "N")]
    public async Task A_start_earlier_today_is_clamped_to_the_save_instant()
    {
        using var f = new ProgramFixture();
        var result = await f.Create(f.CreateData() with { StartAt = ProgramFixture.Now.AddHours(-1) });
        f.Created(result); Assert.Equal(ProgramFixture.Now, result.StartAt);
        f.Tokens();
    }

    [Fact, Trait("CaseId", "PROGRAM-CREATE-03"), Trait("Classification", "N")]
    public async Task Future_dates_are_stored_as_UTC_and_blank_description_becomes_null()
    {
        using var f = new ProgramFixture();
        var data = f.CreateData() with { StartAt = ProgramFixture.Now.AddDays(1).ToOffset(TimeSpan.FromHours(7)),
            EndAt = ProgramFixture.Now.AddDays(30).ToOffset(TimeSpan.FromHours(7)),
            PointsExpireAt = ProgramFixture.Now.AddDays(60).ToOffset(TimeSpan.FromHours(7)), Description = "  " };
        var result = await f.Create(data); f.Created(result);
        Assert.Equal(ProgramFixture.Now.AddDays(1), result.StartAt); Assert.Equal(TimeSpan.Zero, result.StartAt.Offset);
        Assert.Equal(TimeSpan.Zero, result.EndAt.Offset); Assert.Equal(TimeSpan.Zero, result.PointsExpireAt!.Value.Offset);
        Assert.Null(result.Description);
        f.Tokens();
    }

    [Fact, Trait("CaseId", "PROGRAM-CREATE-04"), Trait("Classification", "A")]
    public async Task Points_cannot_expire_before_program_validity_ends()
    {
        using var f = new ProgramFixture();
        await f.Error(() => f.Create(f.CreateData() with { PointsExpireAt = ProgramFixture.Now.AddDays(29) }), "validation_error", "Point expiry must be on or after program end.");
        Assert.Empty(f.Store.ExistenceQueries);
        f.Tokens();
    }

    [Fact, Trait("CaseId", "PROGRAM-CREATE-05"), Trait("Classification", "A")]
    public async Task Unknown_audience_members_prevent_code_generation_and_creation()
    {
        using var f = new ProgramFixture();
        f.Store.ExistingIdsOverride = [];
        await f.Error(() => f.Create(), "not_found", "One or more selected retailers were not found.");
        f.Tokens();
    }

    [Fact, Trait("CaseId", "PROGRAM-CREATE-06"), Trait("Classification", "A")]
    public async Task A_rate_with_more_than_two_decimal_places_is_rejected()
    {
        using var f = new ProgramFixture();
        await f.Error(() => f.Create(f.CreateData() with { SpendAmountPerPoint = 100.251m }), "validation_error", "Spend amount per point must be greater than zero.");
        f.Tokens();
    }

    [Fact, Trait("CaseId", "PROGRAM-CREATE-07"), Trait("Classification", "A")]
    public async Task A_code_provider_failure_does_not_add_program_or_links()
    {
        using var f = new ProgramFixture();
        var failure = new InvalidOperationException("code unavailable"); f.Store.CodeFailure = failure;
        Assert.Same(failure, await Assert.ThrowsAsync<InvalidOperationException>(() => f.Create()));
        Assert.Equal(1, f.Store.Codes); Assert.Empty(f.Store.Added); Assert.Empty(f.Store.AddedLinks);
        Assert.Empty(f.Store.Removed); Assert.Equal(0, f.Store.Saves);
        f.Tokens();
    }

    [Fact, Trait("CaseId", "PROGRAM-CREATE-08"), Trait("Classification", "B")]
    public async Task Zero_minimum_redeem_points_is_allowed()
    {
        using var f = new ProgramFixture();
        var data = f.CreateData() with { MinimumRedeemPoints = 0 };
        var result = await f.Create(data); f.Created(result);
        Assert.Equal(0, result.MinimumRedeemPoints); Assert.Equal(ProgramFixture.Now.AddDays(60), result.PointsExpireAt);
        f.Tokens();
    }

    [Fact, Trait("CaseId", "PROGRAM-CREATE-09"), Trait("Classification", "B")]
    public async Task A_start_one_tick_before_Vietnam_today_is_not_clamped_forward()
    {
        using var f = new ProgramFixture();
        await f.Error(() => f.Create(f.CreateData() with { StartAt = new DateTimeOffset(2027, 1, 9, 17, 0, 0, TimeSpan.Zero).AddTicks(-1) }), "validation_error", "Validity start cannot be before today (Vietnam time).");
        f.Tokens();
    }

    [Fact, Trait("CaseId", "PROGRAM-CREATE-10"), Trait("Classification", "B")]
    public async Task An_end_at_the_effective_start_is_rejected()
    {
        using var f = new ProgramFixture();
        await f.Error(() => f.Create(f.CreateData() with { StartAt = ProgramFixture.Now.AddHours(-1), EndAt = ProgramFixture.Now }), "validation_error", "Validity end must be later than validity start and in the future.");
        f.Tokens();
    }

}

[Trait("ProductionMethod", "LoyaltyService.UpdateAsync(Guid id, UpdateLoyaltyProgramData data, CancellationToken cancellationToken)")]
public sealed class LoyaltyProgramUpdateTests
{
    [Fact, Trait("CaseId", "PROGRAM-UPDATE-01"), Trait("Classification", "N")]
    public async Task Rate_updates_preserve_an_already_begun_start_and_creation_identity()
    {
        using var f = new ProgramFixture();
        var result = await f.Update(); f.Updated(result);
        Assert.Equal(ProgramFixture.Now.AddDays(-5), result.StartAt); Assert.Equal(50m, result.SpendAmountPerPoint);
        Assert.Equal("Thành viên mới", result.Name); Assert.Equal("Mô tả", result.Description); Assert.Equal(10, result.MinimumRedeemPoints);
        Assert.Equal(ProgramFixture.Now.AddDays(30), result.EndAt); Assert.Equal(ProgramFixture.Now.AddDays(60), result.PointsExpireAt);
        f.Tokens();
    }

    [Fact, Trait("CaseId", "PROGRAM-UPDATE-02"), Trait("Classification", "N")]
    public async Task A_not_yet_begun_program_can_be_rescheduled()
    {
        using var f = new ProgramFixture();
        f.Existing.StartAt = ProgramFixture.Now.AddDays(1);
        var result = await f.Update(f.UpdateData() with { StartAt = ProgramFixture.Now.AddDays(2) }); f.Updated(result);
        Assert.Equal(ProgramFixture.Now.AddDays(2), result.StartAt);
        f.Tokens();
    }

    [Fact, Trait("CaseId", "PROGRAM-UPDATE-03"), Trait("Classification", "N")]
    public async Task The_replacement_audience_is_distinct_and_old_links_are_removed()
    {
        using var f = new ProgramFixture();
        var result = await f.Update(f.UpdateData() with { RetailerIds = [ProgramFixture.OtherRetailer, ProgramFixture.OtherRetailer] });
        f.Updated(result); Assert.Equal(new[] { ProgramFixture.OtherRetailer }, result.RetailerIds);
        Assert.Equal(ProgramFixture.OtherRetailer, Assert.Single(f.Store.AddedLinks).RetailerId);
        Assert.Equal(new[] { ProgramFixture.OtherRetailer }, Assert.Single(f.Store.ExistenceQueries));
        f.Tokens();
    }

    [Fact, Trait("CaseId", "PROGRAM-UPDATE-04"), Trait("Classification", "A")]
    public async Task The_start_of_an_already_begun_program_cannot_be_rewritten()
    {
        using var f = new ProgramFixture();
        await f.Error(() => f.Update(f.UpdateData() with { StartAt = ProgramFixture.Now }), "conflict", "The start of an already begun loyalty program cannot be changed.");
        Assert.Equal(ProgramFixture.Now.AddDays(-5), f.Existing.StartAt); Assert.Equal(100m, f.Existing.SpendAmountPerPoint);
        f.Tokens();
    }

    [Fact, Trait("CaseId", "PROGRAM-UPDATE-05"), Trait("Classification", "A")]
    public async Task An_empty_audience_is_rejected_before_loading_or_mutating_the_program()
    {
        using var f = new ProgramFixture();
        await f.Error(() => f.Update(f.UpdateData() with { RetailerIds = [] }), "validation_error", "At least one retailer must be selected.");
        Assert.Empty(f.Store.Finds); Assert.Equal(100m, f.Existing.SpendAmountPerPoint);
        f.Tokens();
    }

    [Fact, Trait("CaseId", "PROGRAM-UPDATE-06"), Trait("Classification", "A")]
    public async Task An_unknown_program_cannot_be_updated()
    {
        using var f = new ProgramFixture();
        var data = f.UpdateData(); f.Store.Programs.Clear();
        await f.Error(() => f.Update(data), "not_found", "Loyalty program was not found.");
        f.Tokens();
    }

    [Fact, Trait("CaseId", "PROGRAM-UPDATE-07"), Trait("Classification", "A")]
    public async Task A_save_failure_is_propagated_without_a_successful_result()
    {
        using var f = new ProgramFixture();
        var failure = new InvalidOperationException("save unavailable"); f.Store.SaveFailure = failure;
        Assert.Same(failure, await Assert.ThrowsAsync<InvalidOperationException>(() => f.Update()));
        Assert.Equal(1, f.Store.Saves); Assert.Empty(f.Store.Added); Assert.Equal(0, f.Store.Codes);
        Assert.Equal(ProgramFixture.Id, Assert.Single(f.Store.Removed).Program);
        Assert.Equal(ProgramFixture.Retailer, Assert.Single(f.Store.AddedLinks).RetailerId);
        // This fake records attempted writes; it does not prove relational rollback.
        f.Tokens();
    }

    [Fact, Trait("CaseId", "PROGRAM-UPDATE-08"), Trait("Classification", "B")]
    public async Task A_name_at_the_maximum_trimmed_length_is_saved()
    {
        using var f = new ProgramFixture();
        var result = await f.Update(f.UpdateData() with { Name = " " + new string('L', 200) + " " });
        f.Updated(result); Assert.Equal(new string('L', 200), result.Name);
        f.Tokens();
    }

    [Fact, Trait("CaseId", "PROGRAM-UPDATE-09"), Trait("Classification", "B")]
    public async Task A_name_one_character_over_the_maximum_is_rejected()
    {
        using var f = new ProgramFixture();
        await f.Error(() => f.Update(f.UpdateData() with { Name = new string('L', 201) }), "validation_error", "Loyalty program name must contain between 3 and 200 characters.");
        Assert.Empty(f.Store.Finds);
        f.Tokens();
    }

    [Fact, Trait("CaseId", "PROGRAM-UPDATE-10"), Trait("Classification", "B")]
    public async Task An_end_at_the_current_instant_cannot_extend_an_already_begun_program()
    {
        using var f = new ProgramFixture();
        await f.Error(() => f.Update(f.UpdateData() with { EndAt = ProgramFixture.Now }), "validation_error", "Validity end must be in the future.");
        Assert.Equal(ProgramFixture.Now.AddDays(30), f.Existing.EndAt);
        f.Tokens();
    }

}

[Trait("ProductionMethod", "LoyaltyService.ActivateAsync(Guid id, CancellationToken cancellationToken)")]
public sealed class LoyaltyProgramActivateTests
{
    [Fact, Trait("CaseId", "PROGRAM-ACTIVATE-01"), Trait("Classification", "N")]
    public async Task Activating_a_draft_with_a_past_start_uses_the_activation_instant()
    {
        using var f = new ProgramFixture();
        f.Existing.IsActive = false;
        var result = await f.Activate(); Assert.True(result.IsActive); Assert.True(f.Existing.IsActive);
        Assert.Equal(ProgramFixture.Now, result.StartAt); Assert.Equal(ProgramFixture.Now, result.UpdatedAt);
        Assert.Equal(1, f.Store.Saves); Assert.Equal(ProgramFixture.Now.AddDays(-10), result.CreatedAt);
        Assert.Equal(ProgramFixture.Id, Assert.Single(f.Store.Finds));
        Assert.Empty(f.Store.Added); Assert.Empty(f.Store.AddedLinks); Assert.Empty(f.Store.Removed);
        Assert.Equal(0, f.Store.Codes); Assert.Empty(f.Store.ExistenceQueries);
        f.Tokens();
    }

    [Fact, Trait("CaseId", "PROGRAM-ACTIVATE-02"), Trait("Classification", "N")]
    public async Task A_future_start_is_preserved_when_a_draft_is_activated()
    {
        using var f = new ProgramFixture();
        f.Existing.IsActive = false; f.Existing.StartAt = ProgramFixture.Now.AddDays(1);
        var result = await f.Activate(); Assert.True(result.IsActive);
        Assert.Equal(ProgramFixture.Now.AddDays(1), result.StartAt); Assert.Equal(1, f.Store.Saves);
        Assert.Equal(ProgramFixture.Id, Assert.Single(f.Store.Finds));
        Assert.Empty(f.Store.Added); Assert.Empty(f.Store.AddedLinks); Assert.Empty(f.Store.Removed);
        Assert.Equal(0, f.Store.Codes); Assert.Empty(f.Store.ExistenceQueries);
        f.Tokens();
    }

    [Fact, Trait("CaseId", "PROGRAM-ACTIVATE-03"), Trait("Classification", "N")]
    public async Task Activating_an_active_program_does_not_resave_or_move_its_start()
    {
        using var f = new ProgramFixture();
        var result = await f.Activate(); Assert.True(result.IsActive);
        Assert.Equal(ProgramFixture.Now.AddDays(-5), result.StartAt); Assert.Equal(ProgramFixture.Now.AddDays(-2), result.UpdatedAt);
        f.NoWrites();
        Assert.Equal(ProgramFixture.Id, Assert.Single(f.Store.Finds));
        Assert.Empty(f.Store.Added); Assert.Empty(f.Store.AddedLinks); Assert.Empty(f.Store.Removed);
        Assert.Equal(0, f.Store.Codes); Assert.Empty(f.Store.ExistenceQueries);
        f.Tokens();
    }

    [Fact, Trait("CaseId", "PROGRAM-ACTIVATE-04"), Trait("Classification", "A")]
    public async Task An_expired_program_cannot_be_reactivated()
    {
        using var f = new ProgramFixture();
        f.Existing.IsActive = false; f.Existing.EndAt = ProgramFixture.Now.AddDays(-1);
        await f.Error(() => f.Activate(), "conflict", "An expired loyalty program cannot be activated.");
        Assert.False(f.Existing.IsActive);
        Assert.Equal(ProgramFixture.Id, Assert.Single(f.Store.Finds));
        Assert.Empty(f.Store.Added); Assert.Empty(f.Store.AddedLinks); Assert.Empty(f.Store.Removed);
        Assert.Equal(0, f.Store.Codes); Assert.Empty(f.Store.ExistenceQueries);
        f.Tokens();
    }

    [Fact, Trait("CaseId", "PROGRAM-ACTIVATE-05"), Trait("Classification", "A")]
    public async Task A_missing_program_cannot_be_activated()
    {
        using var f = new ProgramFixture();
        f.Store.Programs.Clear();
        await f.Error(() => f.Activate(), "not_found", "Loyalty program was not found.");
        Assert.Equal(ProgramFixture.Id, Assert.Single(f.Store.Finds));
        Assert.Empty(f.Store.Added); Assert.Empty(f.Store.AddedLinks); Assert.Empty(f.Store.Removed);
        Assert.Equal(0, f.Store.Codes); Assert.Empty(f.Store.ExistenceQueries);
        f.Tokens();
    }

    [Fact, Trait("CaseId", "PROGRAM-ACTIVATE-06"), Trait("Classification", "A")]
    public async Task A_find_failure_prevents_state_changes_or_saves()
    {
        using var f = new ProgramFixture();
        f.Existing.IsActive = false; var failure = new InvalidOperationException("find unavailable"); f.Store.FindFailure = failure;
        Assert.Same(failure, await Assert.ThrowsAsync<InvalidOperationException>(() => f.Activate()));
        Assert.False(f.Existing.IsActive); f.NoWrites();
        Assert.Equal(ProgramFixture.Id, Assert.Single(f.Store.Finds));
        Assert.Empty(f.Store.Added); Assert.Empty(f.Store.AddedLinks); Assert.Empty(f.Store.Removed);
        Assert.Equal(0, f.Store.Codes); Assert.Empty(f.Store.ExistenceQueries);
        f.Tokens();
    }

    [Fact, Trait("CaseId", "PROGRAM-ACTIVATE-07"), Trait("Classification", "A")]
    public async Task An_activation_save_failure_is_not_reported_as_success()
    {
        using var f = new ProgramFixture();
        f.Existing.IsActive = false; var failure = new InvalidOperationException("save unavailable"); f.Store.SaveFailure = failure;
        Assert.Same(failure, await Assert.ThrowsAsync<InvalidOperationException>(() => f.Activate()));
        Assert.Equal(1, f.Store.Saves); Assert.Empty(f.Store.AudienceQueries);
        Assert.Equal(ProgramFixture.Id, Assert.Single(f.Store.Finds));
        Assert.Empty(f.Store.Added); Assert.Empty(f.Store.AddedLinks); Assert.Empty(f.Store.Removed);
        Assert.Equal(0, f.Store.Codes); Assert.Empty(f.Store.ExistenceQueries);
        f.Tokens();
    }

    [Fact, Trait("CaseId", "PROGRAM-ACTIVATE-08"), Trait("Classification", "B")]
    public async Task A_program_expiring_exactly_now_cannot_be_activated()
    {
        using var f = new ProgramFixture();
        f.Existing.IsActive = false; f.Existing.EndAt = ProgramFixture.Now;
        await f.Error(() => f.Activate(), "conflict", "An expired loyalty program cannot be activated.");
        Assert.Equal(ProgramFixture.Id, Assert.Single(f.Store.Finds));
        Assert.Empty(f.Store.Added); Assert.Empty(f.Store.AddedLinks); Assert.Empty(f.Store.Removed);
        Assert.Equal(0, f.Store.Codes); Assert.Empty(f.Store.ExistenceQueries);
        f.Tokens();
    }

    [Fact, Trait("CaseId", "PROGRAM-ACTIVATE-09"), Trait("Classification", "B")]
    public async Task A_start_exactly_at_activation_time_is_preserved()
    {
        using var f = new ProgramFixture();
        f.Existing.IsActive = false; f.Existing.StartAt = ProgramFixture.Now;
        var result = await f.Activate(); Assert.True(result.IsActive); Assert.Equal(ProgramFixture.Now, result.StartAt);
        Assert.Equal(1, f.Store.Saves);
        Assert.Equal(ProgramFixture.Id, Assert.Single(f.Store.Finds));
        Assert.Empty(f.Store.Added); Assert.Empty(f.Store.AddedLinks); Assert.Empty(f.Store.Removed);
        Assert.Equal(0, f.Store.Codes); Assert.Empty(f.Store.ExistenceQueries);
        f.Tokens();
    }

    [Fact, Trait("CaseId", "PROGRAM-ACTIVATE-10"), Trait("Classification", "B")]
    public async Task One_tick_before_expiry_still_allows_activation()
    {
        using var f = new ProgramFixture();
        f.Existing.IsActive = false; f.Existing.EndAt = ProgramFixture.Now.AddTicks(1);
        var result = await f.Activate(); Assert.True(result.IsActive);
        Assert.Equal(ProgramFixture.Now.AddTicks(1), result.EndAt); Assert.Equal(1, f.Store.Saves);
        Assert.Equal(ProgramFixture.Id, Assert.Single(f.Store.Finds));
        Assert.Empty(f.Store.Added); Assert.Empty(f.Store.AddedLinks); Assert.Empty(f.Store.Removed);
        Assert.Equal(0, f.Store.Codes); Assert.Empty(f.Store.ExistenceQueries);
        f.Tokens();
    }

}

[Trait("ProductionMethod", "LoyaltyService.DeactivateAsync(Guid id, CancellationToken cancellationToken)")]
public sealed class LoyaltyProgramDeactivateTests
{
    [Fact, Trait("CaseId", "PROGRAM-DEACTIVATE-01"), Trait("Classification", "N")]
    public async Task Deactivation_changes_only_active_state_and_update_time()
    {
        using var f = new ProgramFixture();
        var result = await f.Deactivate(); Assert.False(result.IsActive); Assert.False(f.Existing.IsActive);
        Assert.Equal(ProgramFixture.Now, result.UpdatedAt); Assert.Equal(ProgramFixture.Now.AddDays(-5), result.StartAt);
        Assert.Equal(ProgramFixture.Now.AddDays(30), result.EndAt); Assert.Equal(100m, result.SpendAmountPerPoint);
        Assert.Equal("LP-EXISTING", result.Code); Assert.Equal(ProgramFixture.Actor, result.CreatedByUserId);
        Assert.Equal(1, f.Store.Saves); Assert.Empty(f.Store.Removed); Assert.Empty(f.Store.AddedLinks);
        Assert.Equal(ProgramFixture.Id, Assert.Single(f.Store.Finds));
        Assert.Empty(f.Store.Added); Assert.Empty(f.Store.AddedLinks); Assert.Empty(f.Store.Removed);
        Assert.Equal(0, f.Store.Codes); Assert.Empty(f.Store.ExistenceQueries);
        f.Tokens();
    }

    [Fact, Trait("CaseId", "PROGRAM-DEACTIVATE-02"), Trait("Classification", "N")]
    public async Task An_already_inactive_program_is_not_saved_again()
    {
        using var f = new ProgramFixture();
        f.Existing.IsActive = false;
        var result = await f.Deactivate(); Assert.False(result.IsActive);
        Assert.Equal(ProgramFixture.Now.AddDays(-2), result.UpdatedAt); f.NoWrites();
        Assert.Equal(ProgramFixture.Id, Assert.Single(f.Store.Finds));
        Assert.Empty(f.Store.Added); Assert.Empty(f.Store.AddedLinks); Assert.Empty(f.Store.Removed);
        Assert.Equal(0, f.Store.Codes); Assert.Empty(f.Store.ExistenceQueries);
        f.Tokens();
    }

    [Fact, Trait("CaseId", "PROGRAM-DEACTIVATE-03"), Trait("Classification", "A")]
    public async Task A_missing_program_cannot_be_deactivated()
    {
        using var f = new ProgramFixture();
        f.Store.Programs.Clear();
        await f.Error(() => f.Deactivate(), "not_found", "Loyalty program was not found.");
        Assert.Equal(ProgramFixture.Id, Assert.Single(f.Store.Finds));
        Assert.Empty(f.Store.Added); Assert.Empty(f.Store.AddedLinks); Assert.Empty(f.Store.Removed);
        Assert.Equal(0, f.Store.Codes); Assert.Empty(f.Store.ExistenceQueries);
        f.Tokens();
    }

    [Fact, Trait("CaseId", "PROGRAM-DEACTIVATE-04"), Trait("Classification", "A")]
    public async Task A_find_failure_prevents_deactivation()
    {
        using var f = new ProgramFixture();
        var failure = new InvalidOperationException("find unavailable"); f.Store.FindFailure = failure;
        Assert.Same(failure, await Assert.ThrowsAsync<InvalidOperationException>(() => f.Deactivate()));
        Assert.True(f.Existing.IsActive); f.NoWrites();
        Assert.Equal(ProgramFixture.Id, Assert.Single(f.Store.Finds));
        Assert.Empty(f.Store.Added); Assert.Empty(f.Store.AddedLinks); Assert.Empty(f.Store.Removed);
        Assert.Equal(0, f.Store.Codes); Assert.Empty(f.Store.ExistenceQueries);
        f.Tokens();
    }

    [Fact, Trait("CaseId", "PROGRAM-DEACTIVATE-05"), Trait("Classification", "A")]
    public async Task A_deactivation_save_failure_is_propagated()
    {
        using var f = new ProgramFixture();
        var failure = new InvalidOperationException("save unavailable"); f.Store.SaveFailure = failure;
        Assert.Same(failure, await Assert.ThrowsAsync<InvalidOperationException>(() => f.Deactivate()));
        Assert.Equal(1, f.Store.Saves); Assert.Empty(f.Store.AudienceQueries);
        Assert.Equal(ProgramFixture.Id, Assert.Single(f.Store.Finds));
        Assert.Empty(f.Store.Added); Assert.Empty(f.Store.AddedLinks); Assert.Empty(f.Store.Removed);
        Assert.Equal(0, f.Store.Codes); Assert.Empty(f.Store.ExistenceQueries);
        f.Tokens();
    }

    [Fact, Trait("CaseId", "PROGRAM-DEACTIVATE-06"), Trait("Classification", "B")]
    public async Task Expiry_exactly_now_does_not_prevent_deactivation()
    {
        using var f = new ProgramFixture();
        f.Existing.EndAt = ProgramFixture.Now;
        var result = await f.Deactivate(); Assert.False(result.IsActive); Assert.Equal(ProgramFixture.Now, result.EndAt);
        Assert.Equal(1, f.Store.Saves);
        Assert.Equal(ProgramFixture.Id, Assert.Single(f.Store.Finds));
        Assert.Empty(f.Store.Added); Assert.Empty(f.Store.AddedLinks); Assert.Empty(f.Store.Removed);
        Assert.Equal(0, f.Store.Codes); Assert.Empty(f.Store.ExistenceQueries);
        f.Tokens();
    }

    [Fact, Trait("CaseId", "PROGRAM-DEACTIVATE-07"), Trait("Classification", "A")]
    public async Task Audience_read_failure_after_save_preserves_the_deactivated_tracked_state()
    {
        using var f = new ProgramFixture(); var failure = new IOException("audience unavailable");
        f.Store.AudienceReader = _ => Task.FromException<IReadOnlyCollection<Guid>>(failure);
        Assert.Same(failure, await Assert.ThrowsAsync<IOException>(() => f.Deactivate()));
        Assert.False(f.Existing.IsActive); Assert.Equal(ProgramFixture.Now, f.Existing.UpdatedAt);
        Assert.Equal(1, f.Store.Saves); Assert.Equal(ProgramFixture.Id, Assert.Single(f.Store.AudienceQueries));
        Assert.Empty(f.Store.AddedLinks); Assert.Empty(f.Store.Removed); f.Tokens();
    }

    [Fact, Trait("CaseId", "PROGRAM-DEACTIVATE-08"), Trait("Classification", "A")]
    public async Task Inactive_replay_still_propagates_audience_failure_without_saving_again()
    {
        using var f = new ProgramFixture(); f.Existing.IsActive = false;
        var failure = new IOException("audience unavailable");
        f.Store.AudienceReader = _ => Task.FromException<IReadOnlyCollection<Guid>>(failure);
        Assert.Same(failure, await Assert.ThrowsAsync<IOException>(() => f.Deactivate()));
        Assert.False(f.Existing.IsActive); Assert.Equal(ProgramFixture.Now.AddDays(-2), f.Existing.UpdatedAt);
        Assert.Equal(ProgramFixture.Id, Assert.Single(f.Store.AudienceQueries)); f.NoWrites(); f.Tokens();
    }

    [Fact, Trait("CaseId", "PROGRAM-DEACTIVATE-09"), Trait("Classification", "A")]
    public async Task Caller_cancellation_during_find_prevents_deactivation_and_audience_reads()
    {
        using var f = new ProgramFixture(); f.Cancel();
        var error = await Assert.ThrowsAnyAsync<OperationCanceledException>(() => f.Deactivate());
        Assert.Equal(f.Token, error.CancellationToken); Assert.True(f.Existing.IsActive);
        Assert.Equal(ProgramFixture.Now.AddDays(-2), f.Existing.UpdatedAt); Assert.Empty(f.Store.AudienceQueries);
        Assert.Equal(ProgramFixture.Id, Assert.Single(f.Store.Finds)); f.NoWrites(); f.Tokens();
    }

    [Fact, Trait("CaseId", "PROGRAM-DEACTIVATE-10"), Trait("Classification", "B")]
    public async Task Empty_audience_is_returned_without_inventing_links_during_deactivation()
    {
        using var f = new ProgramFixture(); f.Store.Audiences[ProgramFixture.Id] = [];
        var result = await f.Deactivate();
        Assert.Equal(ProgramFixture.Id, result.Id); Assert.False(result.IsActive); Assert.Empty(result.RetailerIds);
        Assert.Equal(ProgramFixture.Now, result.UpdatedAt); Assert.Equal(1, f.Store.Saves);
        Assert.Equal(ProgramFixture.Id, Assert.Single(f.Store.AudienceQueries));
        Assert.Empty(f.Store.AddedLinks); Assert.Empty(f.Store.Removed); f.Tokens();
    }

}
