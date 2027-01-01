using FSCM.Application.Features.Promotions;
using FSCM.Domain.Entities;
using static FSCM.UnitTests.Promotions.PricingFixture;
using static FSCM.UnitTests.Promotions.CampaignFixture;

namespace FSCM.UnitTests.Promotions;

[Trait("ProductionMethod", "PromotionService.CreateAsync(CreatePromotionData data, Guid actorUserId, CancellationToken cancellationToken)")]
public sealed class CampaignCreateTests
{
    [Fact, Trait("CaseId", "CAMPAIGN-CREATE-01"), Trait("Classification", "N")]
    public async Task Draft_creation_deduplicates_all_scopes_and_records_audited_UTC_snapshot()
    {
        using var f = new CampaignFixture(); var data = Input() with { ProductIds = [ProductId, ProductId], CategoryIds = [CategoryId, CategoryId], RetailerIds = [RetailerId, RetailerId] };
        var result = await f.Create(data); f.Created(result);
        Assert.Equal(ProductId, Assert.Single(Assert.IsType<Guid[]>(f.Store.Calls.Single(c => c.Method == "FindProductsAsync").Argument)));
        Assert.Equal(CategoryId, Assert.Single(Assert.IsType<Guid[]>(f.Store.Calls.Single(c => c.Method == "FindCategoriesAsync").Argument)));
        Assert.Equal(RetailerId, Assert.Single(Assert.IsType<Guid[]>(f.Store.Calls.Single(c => c.Method == "FindRetailersAsync").Argument)));
    }

    [Fact, Trait("CaseId", "CAMPAIGN-CREATE-02"), Trait("Classification", "N")]
    public async Task Creating_a_campaign_starting_earlier_today_clamps_its_period_to_now()
    {
        using var f = new CampaignFixture(); var data = Input() with { StartAt = Now.AddHours(-2) };
        var result = await f.Create(data); f.Created(result, start: Now);
        Assert.Equal(3, f.Store.ScopeWrites);
    }

    [Fact, Trait("CaseId", "CAMPAIGN-CREATE-03"), Trait("Classification", "A")]
    public async Task Unknown_product_prevents_number_allocation_and_all_scope_writes()
    {
        using var f = new CampaignFixture(); f.Store.MissingProduct = true;
        await f.Error(() => f.Create(), "not_found", "One or more campaign products were not found.");
        Assert.Equal("FindProductsAsync", Assert.Single(f.Store.Calls).Method);
    }

    [Fact, Trait("CaseId", "CAMPAIGN-CREATE-04"), Trait("Classification", "A")]
    public async Task Campaign_without_product_or_category_scope_is_rejected_before_store_access()
    {
        using var f = new CampaignFixture();
        await f.Error(() => f.Create(Input() with { ProductIds = [], CategoryIds = [] }), "validation_error", "A campaign must target at least one SKU or product category.");
        Assert.Empty(f.Store.Calls);
    }

    [Fact, Trait("CaseId", "CAMPAIGN-CREATE-05"), Trait("Classification", "B")]
    public async Task Three_character_name_is_accepted_at_the_lower_length_limit()
    {
        using var f = new CampaignFixture(); var result = await f.Create(Input() with { Name = "abc" }); f.Created(result, "abc");
    }

    [Fact, Trait("CaseId", "CAMPAIGN-CREATE-06"), Trait("Classification", "B")]
    public async Task Two_hundred_character_name_is_accepted_at_the_upper_length_limit()
    {
        using var f = new CampaignFixture(); var name = new string('n', 200);
        var result = await f.Create(Input() with { Name = name }); f.Created(result, name);
    }

    [Fact, Trait("CaseId", "CAMPAIGN-CREATE-07"), Trait("Classification", "B")]
    public async Task Two_hundred_and_one_name_characters_are_rejected_before_store_access()
    {
        using var f = new CampaignFixture();
        await f.Error(() => f.Create(Input() with { Name = new string('n', 201) }), "validation_error", "Promotion name must contain between 3 and 200 characters."); Assert.Empty(f.Store.Calls);
    }

    [Fact, Trait("CaseId", "CAMPAIGN-CREATE-08"), Trait("Classification", "B")]
    public async Task Zero_minimum_carton_quantity_is_rejected_before_store_access()
    {
        using var f = new CampaignFixture();
        await f.Error(() => f.Create(Input() with { MinimumQuantity = 0m }), "validation_error", "Minimum quantity must be a positive whole number of cartons."); Assert.Empty(f.Store.Calls);
    }

    [Fact, Trait("CaseId", "CAMPAIGN-CREATE-09"), Trait("Classification", "B")]
    public async Task One_hundred_percent_campaign_discount_is_accepted()
    {
        using var f = new CampaignFixture(); var result = await f.Create(Input() with { DiscountPercent = 100m }); f.Created(result, discount: 100m);
    }

    [Fact, Trait("CaseId", "CAMPAIGN-CREATE-10"), Trait("Classification", "B")]
    public async Task Start_on_the_previous_Vietnam_date_is_rejected_before_number_allocation()
    {
        using var f = new CampaignFixture();
        await f.Error(() => f.Create(Input() with { StartAt = Now.AddDays(-1) }), "validation_error", "Validity start cannot be before today (Vietnam time).");
        Assert.DoesNotContain(f.Store.Calls, c => c.Method == "NextPromotionCodeAsync");
    }

}

[Trait("ProductionMethod", "PromotionService.ActivateAsync(Guid id, Guid actorUserId, CancellationToken cancellationToken)")]
public sealed class CampaignActivateTests
{
    [Fact, Trait("CaseId", "CAMPAIGN-ACTIVATE-01"), Trait("Classification", "N")]
    public async Task Reactivating_a_started_campaign_clamps_start_to_now_and_audits_the_old_start()
    {
        using var f = new CampaignFixture(); var p = f.Seed(); var oldStart = p.StartAt;
        var result = await f.Activate(); f.Changed(result, p, true, oldStart, Now, false); Assert.False(p.IsDraft);
    }

    [Fact, Trait("CaseId", "CAMPAIGN-ACTIVATE-02"), Trait("Classification", "N")]
    public async Task Activating_a_scheduled_draft_keeps_its_future_start_and_clears_draft_flag()
    {
        using var f = new CampaignFixture(); var p = f.Seed(); p.IsDraft = true; p.StartAt = Now.AddHours(1); var start = p.StartAt;
        var result = await f.Activate(); f.Changed(result, p, true, start, start, false); Assert.False(p.IsDraft);
    }

    [Fact, Trait("CaseId", "CAMPAIGN-ACTIVATE-03"), Trait("Classification", "N")]
    public async Task Already_active_campaign_returns_unchanged_without_another_audit_or_save()
    {
        using var f = new CampaignFixture(); var p = f.Seed(true); var oldStart = p.StartAt; var oldUpdated = p.UpdatedAt;
        var result = await f.Activate(); f.Projected(result, p); Assert.Equal(oldStart, p.StartAt); Assert.Equal(oldUpdated, p.UpdatedAt); f.NoWrites();
    }

    [Fact, Trait("CaseId", "CAMPAIGN-ACTIVATE-04"), Trait("Classification", "A")]
    public async Task Unknown_campaign_returns_not_found_before_writes()
    {
        using var f = new CampaignFixture();
        await f.Error(() => f.Activate(), "not_found", "Promotion was not found."); Assert.Equal("FindPromotionAsync", Assert.Single(f.Store.Calls).Method);
    }

    [Fact, Trait("CaseId", "CAMPAIGN-ACTIVATE-05"), Trait("Classification", "A")]
    public async Task Batch_discount_cannot_be_activated_through_campaign_API()
    {
        using var f = new CampaignFixture(); var p = f.Seed(); p.PromotionType = "BatchDiscount";
        await f.Error(() => f.Activate(), "validation_error", "Batch discounts must be managed through the batch discount API."); Assert.False(p.IsActive);
    }

    [Fact, Trait("CaseId", "CAMPAIGN-ACTIVATE-06"), Trait("Classification", "A")]
    public async Task Campaign_lookup_failure_propagates_without_mutating_state()
    {
        using var f = new CampaignFixture(); var p = f.Seed(); var failure = new IOException("lookup unavailable"); f.Store.FindFailure = failure;
        Assert.Same(failure, await Assert.ThrowsAsync<IOException>(() => f.Activate())); Assert.False(p.IsActive); f.NoWrites();
    }

    [Fact, Trait("CaseId", "CAMPAIGN-ACTIVATE-07"), Trait("Classification", "A")]
    public async Task Save_failure_propagates_and_exposes_only_attempted_mutations_in_the_spy()
    {
        using var f = new CampaignFixture(); var p = f.Seed(); var failure = new IOException("save failed"); f.Store.SaveFailure = failure;
        Assert.Same(failure, await Assert.ThrowsAsync<IOException>(() => f.Activate()));
        Assert.True(p.IsActive); Assert.Equal(Now, p.StartAt); Assert.Equal(1, f.Store.Saves); Assert.Equal("Activated", Assert.Single(f.Store.Audits).Action);
        Assert.DoesNotContain(f.Store.Calls, c => c.Method == "FindPromotionViewAsync"); f.Tokens();
    }

    [Fact, Trait("CaseId", "CAMPAIGN-ACTIVATE-08"), Trait("Classification", "B")]
    public async Task Campaign_cannot_be_activated_at_its_exact_expiry_instant()
    {
        using var f = new CampaignFixture(); var p = f.Seed(); p.EndAt = Now;
        await f.Error(() => f.Activate(), "conflict", "An expired promotion cannot be activated."); Assert.False(p.IsActive);
    }

    [Fact, Trait("CaseId", "CAMPAIGN-ACTIVATE-09"), Trait("Classification", "B")]
    public async Task One_tick_before_expiry_the_campaign_can_still_be_activated()
    {
        using var f = new CampaignFixture(); var p = f.Seed(); var start = p.StartAt; p.EndAt = Now.AddTicks(1);
        var result = await f.Activate(); f.Changed(result, p, true, start, Now, false); Assert.Equal(Now.AddTicks(1), result.EndAt);
    }

    [Fact, Trait("CaseId", "CAMPAIGN-ACTIVATE-10"), Trait("Classification", "B")]
    public async Task A_campaign_starting_exactly_now_keeps_that_boundary_when_activated()
    {
        using var f = new CampaignFixture(); var p = f.Seed(); p.StartAt = Now;
        var result = await f.Activate(); f.Changed(result, p, true, Now, Now, false);
    }

}

[Trait("ProductionMethod", "PromotionService.DeactivateAsync(Guid id, Guid actorUserId, CancellationToken cancellationToken)")]
public sealed class CampaignDeactivateTests
{
    [Fact, Trait("CaseId", "CAMPAIGN-DEACTIVATE-01"), Trait("Classification", "N")]
    public async Task Active_campaign_deactivation_keeps_the_original_start_and_records_audit()
    {
        using var f = new CampaignFixture(); var p = f.Seed(true); var start = p.StartAt;
        var result = await f.Deactivate(); f.Changed(result, p, false, start, start, true);
    }

    [Fact, Trait("CaseId", "CAMPAIGN-DEACTIVATE-02"), Trait("Classification", "N")]
    public async Task Already_inactive_campaign_replays_without_another_audit_or_save()
    {
        using var f = new CampaignFixture(); var p = f.Seed(); var oldUpdated = p.UpdatedAt;
        var result = await f.Deactivate(); f.Projected(result, p); Assert.Equal(oldUpdated, result.UpdatedAt); f.NoWrites();
    }

    [Fact, Trait("CaseId", "CAMPAIGN-DEACTIVATE-03"), Trait("Classification", "A")]
    public async Task Unknown_campaign_returns_not_found_without_writes()
    {
        using var f = new CampaignFixture(); await f.Error(() => f.Deactivate(), "not_found", "Promotion was not found.");
        Assert.Equal("FindPromotionAsync", Assert.Single(f.Store.Calls).Method);
    }

    [Fact, Trait("CaseId", "CAMPAIGN-DEACTIVATE-04"), Trait("Classification", "A")]
    public async Task Batch_discount_cannot_be_deactivated_through_campaign_API()
    {
        using var f = new CampaignFixture(); var p = f.Seed(true); p.PromotionType = "BatchDiscount";
        await f.Error(() => f.Deactivate(), "validation_error", "Batch discounts must be managed through the batch discount API."); Assert.True(p.IsActive);
    }

    [Fact, Trait("CaseId", "CAMPAIGN-DEACTIVATE-05"), Trait("Classification", "A")]
    public async Task Lookup_failure_propagates_without_deactivation()
    {
        using var f = new CampaignFixture(); var p = f.Seed(true); var failure = new IOException("lookup failed"); f.Store.FindFailure = failure;
        Assert.Same(failure, await Assert.ThrowsAsync<IOException>(() => f.Deactivate())); Assert.True(p.IsActive); f.NoWrites();
    }

    [Fact, Trait("CaseId", "CAMPAIGN-DEACTIVATE-06"), Trait("Classification", "A")]
    public async Task Save_failure_is_not_swallowed_after_attempted_deactivation()
    {
        using var f = new CampaignFixture(); var p = f.Seed(true); var start = p.StartAt; var failure = new IOException("save failed"); f.Store.SaveFailure = failure;
        Assert.Same(failure, await Assert.ThrowsAsync<IOException>(() => f.Deactivate())); Assert.False(p.IsActive); Assert.Equal(start, p.StartAt);
        Assert.Equal(1, f.Store.Saves); Assert.Equal("Deactivated", Assert.Single(f.Store.Audits).Action); f.Tokens();
    }

    [Fact, Trait("CaseId", "CAMPAIGN-DEACTIVATE-07"), Trait("Classification", "N")]
    public async Task Legacy_per_SKU_campaign_keeps_its_rules_when_deactivated()
    {
        using var f = new CampaignFixture(); var p = f.Seed(true);
        var link = Assert.Single(f.Store.Products); link.MinimumQuantity = 3; link.DiscountPercent = 20;
        var result = await f.Deactivate();
        Assert.Equal(CampaignId, result.Id); Assert.False(result.IsActive); Assert.Equal("PerSku", result.CampaignMode);
        Assert.Equal(new CampaignProductRuleData(ProductId, 3, 20), Assert.Single(result.ProductRules!));
        Assert.Same(link, Assert.Single(f.Store.Products)); Assert.Equal(0, f.Store.ScopeWrites);
        Assert.Equal(1, f.Store.Saves); Assert.Equal("Deactivated", Assert.Single(f.Store.Audits).Action); f.Tokens();
    }

    [Fact, Trait("CaseId", "CAMPAIGN-DEACTIVATE-08"), Trait("Classification", "A")]
    public async Task Saved_deactivation_is_not_undone_when_result_enrichment_fails()
    {
        using var f = new CampaignFixture(); var p = f.Seed(true); var failure = new IOException("campaign view unavailable");
        f.Store.ViewFailure = failure;
        Assert.Same(failure, await Assert.ThrowsAsync<IOException>(() => f.Deactivate()));
        Assert.False(p.IsActive); Assert.Equal(Now, p.UpdatedAt); Assert.Equal(1, f.Store.Saves);
        Assert.Equal("Deactivated", Assert.Single(f.Store.Audits).Action);
        Assert.Equal(new[] { "FindPromotionAsync", "SaveChangesAsync", "FindPromotionViewAsync" }, f.Store.Calls.Select(c => c.Method)); f.Tokens();
    }

    [Fact, Trait("CaseId", "CAMPAIGN-DEACTIVATE-09"), Trait("Classification", "A")]
    public async Task Caller_cancellation_stops_before_mutation_audit_and_save()
    {
        using var f = new CampaignFixture(); var p = f.Seed(true); f.Cancel();
        var error = await Assert.ThrowsAnyAsync<OperationCanceledException>(() => f.Deactivate());
        Assert.Equal(f.Token, error.CancellationToken); Assert.True(p.IsActive); Assert.Equal(Now.AddHours(-2), p.UpdatedAt);
        Assert.Equal("FindPromotionAsync", Assert.Single(f.Store.Calls).Method); f.NoWrites();
    }

    [Fact, Trait("CaseId", "CAMPAIGN-DEACTIVATE-10"), Trait("Classification", "B")]
    public async Task Expiry_exactly_now_does_not_apply_the_activation_guard_to_deactivation()
    {
        using var f = new CampaignFixture(); var p = f.Seed(true); p.EndAt = Now;
        var result = await f.Deactivate();
        Assert.Equal(CampaignId, result.Id); Assert.False(result.IsActive); Assert.Equal(Now, result.EndAt);
        Assert.Equal(Now.AddHours(-1), result.StartAt); Assert.Equal(1, f.Store.Saves);
        Assert.Equal("Deactivated", Assert.Single(f.Store.Audits).Action); f.Tokens();
    }

}

[Trait("ProductionMethod", "PromotionService.UpdateAsync(Guid id, UpdatePromotionData data, Guid actorUserId, CancellationToken cancellationToken)")]
public sealed class CampaignUpdateTests
{
    [Fact, Trait("CaseId", "CAMPAIGN-UPDATE-01"), Trait("Classification", "N")]
    public async Task Shared_campaign_update_replaces_scopes_and_keeps_audited_before_values()
    {
        using var f = new CampaignFixture(); var p = f.Seed(); var oldLink = Assert.Single(f.Store.Products);
        var result = await f.Update(); f.Updated(result, p); Assert.False(p.IsActive);
        Assert.Equal(Product2, Assert.Single(f.Store.Products).ProductId); Assert.DoesNotContain(oldLink, f.Store.Products);
        Assert.Equal(CategoryId, Assert.Single(f.Store.Categories).ProductCategoryId); Assert.Equal(RetailerId, Assert.Single(f.Store.Retailers).RetailerId);
        Assert.Equal(4, f.Store.ScopeWrites); var audit = f.Audit(CampaignId, "Updated");
        using var old = System.Text.Json.JsonDocument.Parse(audit.OldValues!); using var current = System.Text.Json.JsonDocument.Parse(audit.NewValues!);
        Assert.Equal("Existing campaign", old.RootElement.GetProperty("Name").GetString()); Assert.Equal(10m, old.RootElement.GetProperty("MinimumQuantity").GetDecimal());
        Assert.Equal(15m, old.RootElement.GetProperty("DiscountPercent").GetDecimal());
        Assert.Equal(ProductId, Assert.Single(old.RootElement.GetProperty("ProductIds").EnumerateArray()).GetGuid());
        Assert.Equal("Updated campaign", current.RootElement.GetProperty("Name").GetString()); Assert.Equal(25m, current.RootElement.GetProperty("DiscountPercent").GetDecimal());
        Assert.Equal(Product2, Assert.Single(current.RootElement.GetProperty("ProductIds").EnumerateArray()).GetGuid());
    }

    [Fact, Trait("CaseId", "CAMPAIGN-UPDATE-02"), Trait("Classification", "N")]
    public async Task Update_starting_earlier_today_clamps_start_to_now()
    {
        using var f = new CampaignFixture(); var p = f.Seed();
        var result = await f.Update(UpdateInput() with { StartAt = Now.AddHours(-1) }); f.Updated(result, p, start: Now);
        Assert.Equal("Updated", Assert.Single(f.Store.Audits).Action);
    }

    [Fact, Trait("CaseId", "CAMPAIGN-UPDATE-03"), Trait("Classification", "A")]
    public async Task Missing_campaign_cannot_be_updated()
    {
        using var f = new CampaignFixture(); await f.Error(() => f.Update(), "not_found", "Promotion was not found.");
        Assert.Equal("FindPromotionAsync", Assert.Single(f.Store.Calls).Method);
    }

    [Fact, Trait("CaseId", "CAMPAIGN-UPDATE-04"), Trait("Classification", "A")]
    public async Task Batch_discount_cannot_be_edited_through_the_shared_campaign_API()
    {
        using var f = new CampaignFixture(); var p = f.Seed(); p.PromotionType = "BatchDiscount";
        await f.Error(() => f.Update(), "validation_error", "Batch discounts must be managed through the batch discount API."); Assert.Equal("Existing campaign", p.Name);
    }

    [Fact, Trait("CaseId", "CAMPAIGN-UPDATE-05"), Trait("Classification", "A")]
    public async Task Active_campaign_requires_deactivation_before_editing()
    {
        using var f = new CampaignFixture(); var p = f.Seed(true);
        await f.Error(() => f.Update(), "conflict", "Deactivate a campaign before editing it."); Assert.True(p.IsActive); Assert.Equal("Existing campaign", p.Name);
    }

    [Fact, Trait("CaseId", "CAMPAIGN-UPDATE-06"), Trait("Classification", "A")]
    public async Task Existing_per_SKU_rules_cannot_be_overwritten_by_shared_settings()
    {
        using var f = new CampaignFixture(); var p = f.Seed(); var link = Assert.Single(f.Store.Products); link.MinimumQuantity = 5m; link.DiscountPercent = 10m;
        await f.Error(() => f.Update(), "validation_error", "Per-SKU campaigns require SKU-specific rules and cannot be edited with shared campaign settings.");
        Assert.Equal(5m, link.MinimumQuantity); Assert.Equal(10m, link.DiscountPercent); Assert.Equal("Existing campaign", p.Name);
    }

    [Fact, Trait("CaseId", "CAMPAIGN-UPDATE-07"), Trait("Classification", "B")]
    public async Task Overlong_name_is_rejected_without_mutating_campaign_or_scopes()
    {
        using var f = new CampaignFixture(); var p = f.Seed();
        await f.Error(() => f.Update(UpdateInput() with { Name = new string('n', 201) }), "validation_error", "Promotion name must contain between 3 and 200 characters.");
        Assert.Equal("Existing campaign", p.Name); Assert.Equal(ProductId, Assert.Single(f.Store.Products).ProductId);
    }

    [Fact, Trait("CaseId", "CAMPAIGN-UPDATE-08"), Trait("Classification", "B")]
    public async Task End_equal_to_start_is_rejected_without_scope_replacement()
    {
        using var f = new CampaignFixture(); var p = f.Seed(); var data = UpdateInput();
        await f.Error(() => f.Update(data with { EndAt = data.StartAt }), "validation_error", "Validity end must be later than validity start."); Assert.Equal("Existing campaign", p.Name);
    }

    [Fact, Trait("CaseId", "CAMPAIGN-UPDATE-09"), Trait("Classification", "B")]
    public async Task One_hundred_percent_is_accepted_for_an_updated_campaign()
    {
        using var f = new CampaignFixture(); var p = f.Seed();
        var result = await f.Update(UpdateInput() with { DiscountPercent = 100m }); f.Updated(result, p, discount: 100m);
        Assert.Equal(100m, result.DiscountPercent);
    }

    [Fact, Trait("CaseId", "CAMPAIGN-UPDATE-10"), Trait("Classification", "B")]
    public async Task Maximum_supported_whole_carton_threshold_is_preserved_without_rounding()
    {
        using var f = new CampaignFixture(); var p = f.Seed();
        var result = await f.Update(UpdateInput() with { MinimumQuantity = 999999999999999m }); f.Updated(result, p, minimum: 999999999999999m);
        Assert.Equal(999999999999999m, result.MinimumQuantity);
    }

}

[Trait("ProductionMethod", "PromotionService.CreateCampaignGroupAsync(CreateCampaignGroupData data, Guid actorUserId, CancellationToken cancellationToken)")]
public sealed class CampaignGroupTests
{
    [Fact, Trait("CaseId", "CAMPAIGN-GROUP-01"), Trait("Classification", "N")]
    public async Task Shared_group_persists_one_draft_and_the_request_snapshot_with_one_save()
    {
        using var f = new CampaignFixture(); var data = GroupInput();
        var result = await f.Group(data); f.Created(result);
        Assert.Equal("ProductGroup", result.CampaignMode); var submission = Assert.Single(f.Store.AddedSubmissions);
        Assert.Equal(data.RequestId, submission.Item1); Assert.Equal(Actor, submission.Item2.ActorUserId); Assert.Equal(Now, submission.Item3);
        Assert.Equal(Saved(data).RequestHash, submission.Item2.RequestHash);
        Assert.Equal(System.Text.Json.JsonSerializer.Serialize(result), System.Text.Json.JsonSerializer.Serialize(Assert.Single(submission.Item2.Promotions)));
    }

    [Fact, Trait("CaseId", "CAMPAIGN-GROUP-02"), Trait("Classification", "N")]
    public async Task Per_SKU_group_keeps_distinct_rules_and_activates_with_two_audits_and_one_save()
    {
        using var f = new CampaignFixture(); var rules = new CampaignProductRuleData[] { new(ProductId, 5m, 10m), new(Product2, 20m, 20m) };
        var data = GroupInput() with { CampaignMode = "PerSku", ProductIds = [ProductId, Product2], CategoryIds = [], ProductRules = rules, ActivateOnSave = true };
        var result = await f.Group(data); var p = Assert.Single(f.Store.Added); Assert.NotEqual(Guid.Empty, p.Id);
        Assert.True(p.IsActive); Assert.False(p.IsDraft); Assert.Equal(5m, p.MinimumQuantity); Assert.Equal(20m, p.DiscountPercent);
        Assert.Equal("PerSku", p.CampaignMode); Assert.Equal(Now.AddDays(1), p.StartAt); Assert.Equal(Now.AddDays(3), p.EndAt);
        Assert.Equal(Now, p.CreatedAt); Assert.Equal(Now, p.UpdatedAt); Assert.Equal(Actor, p.CreatedByUserId);
        Assert.Equal(rules, f.Store.Products.Select(x => new CampaignProductRuleData(x.ProductId, x.MinimumQuantity!.Value, x.DiscountPercent!.Value)));
        Assert.All(f.Store.Products, x => { Assert.NotEqual(Guid.Empty, x.Id); Assert.Equal(p.Id, x.PromotionId); });
        Assert.Empty(f.Store.Categories); Assert.Equal(RetailerId, Assert.Single(f.Store.Retailers).RetailerId);
        Assert.Equal(new[] { "Created", "Activated" }, f.Store.Audits.Select(a => a.Action)); Assert.All(f.Store.Audits, a => { Assert.Equal(p.Id, a.EntityId); Assert.Equal(Actor, a.UserAccountId); Assert.Equal(Now, a.CreatedAt); });
        Assert.Equal(1, f.Store.Saves); Assert.Single(f.Store.AddedSubmissions); f.Projected(result, p); f.Tokens();
    }

    [Fact, Trait("CaseId", "CAMPAIGN-GROUP-03"), Trait("Classification", "N")]
    public async Task Matching_request_replays_the_persisted_snapshot_without_new_number_or_writes()
    {
        using var f = new CampaignFixture(); var data = GroupInput(); var saved = Saved(data); f.Store.Submissions[data.RequestId] = saved;
        var result = await f.Group(data);
        Assert.Equal(System.Text.Json.JsonSerializer.Serialize(Assert.Single(saved.Promotions)), System.Text.Json.JsonSerializer.Serialize(result));
        Assert.Equal("FindCampaignSubmissionAsync", Assert.Single(f.Store.Calls).Method); f.NoWrites();
    }

    [Fact, Trait("CaseId", "CAMPAIGN-GROUP-04"), Trait("Classification", "A")]
    public async Task Another_actor_cannot_replay_an_existing_request_snapshot()
    {
        using var f = new CampaignFixture(); var data = GroupInput(); f.Store.Submissions[data.RequestId] = Saved(data, Guid.Parse("c6000000-0000-0000-0000-000000000002"));
        await f.Error(() => f.Group(data), "conflict", "This request identifier was already used for a different campaign submission."); Assert.Single(f.Store.Calls);
    }

    [Fact, Trait("CaseId", "CAMPAIGN-GROUP-05"), Trait("Classification", "A")]
    public async Task Changed_request_content_cannot_reuse_a_persisted_request_identifier()
    {
        using var f = new CampaignFixture(); var data = GroupInput(); f.Store.Submissions[data.RequestId] = Saved(data with { Name = "Different campaign" });
        await f.Error(() => f.Group(data), "conflict", "This request identifier was already used for a different campaign submission."); Assert.Single(f.Store.Calls);
    }

    [Fact, Trait("CaseId", "CAMPAIGN-GROUP-06"), Trait("Classification", "A")]
    public async Task Unknown_campaign_mode_is_rejected_before_scope_lookup()
    {
        using var f = new CampaignFixture(); await f.Error(() => f.Group(GroupInput() with { CampaignMode = "Unknown" }), "validation_error", "Campaign mode or product rules are invalid.");
        Assert.Equal("FindCampaignSubmissionAsync", Assert.Single(f.Store.Calls).Method);
    }

    [Fact, Trait("CaseId", "CAMPAIGN-GROUP-07"), Trait("Classification", "A")]
    public async Task Invalid_last_SKU_rule_cannot_leave_a_first_promotion_or_scope_write()
    {
        using var f = new CampaignFixture(); var data = GroupInput() with { CampaignMode = "PerSku", ProductIds = [ProductId, Product2], CategoryIds = [],
            ProductRules = [new(ProductId, 5m, 10m), new(Product2, 20m, 101m)] };
        await f.Error(() => f.Group(data), "validation_error", "Campaign must be between 1% and 100%."); Assert.Empty(f.Store.Products);
        Assert.DoesNotContain(f.Store.Calls, c => c.Method == "NextPromotionCodeAsync");
    }

    [Fact, Trait("CaseId", "CAMPAIGN-GROUP-08"), Trait("Classification", "B")]
    public async Task Empty_request_identifier_is_rejected_before_store_access()
    {
        using var f = new CampaignFixture(); await f.Error(() => f.Group(GroupInput() with { RequestId = Guid.Empty }), "validation_error", "A campaign request identifier is required."); Assert.Empty(f.Store.Calls);
    }

    [Fact, Trait("CaseId", "CAMPAIGN-GROUP-09"), Trait("Classification", "B")]
    public async Task Per_SKU_group_requires_at_least_one_rule()
    {
        using var f = new CampaignFixture(); await f.Error(() => f.Group(GroupInput() with { CampaignMode = "PerSku", CategoryIds = [], ProductRules = [] }),
            "validation_error", "Per-SKU campaigns need distinct product rules matching the selected products and no category scope."); Assert.Empty(f.Store.Products);
    }

    [Fact, Trait("CaseId", "CAMPAIGN-GROUP-10"), Trait("Classification", "B")]
    public async Task A_second_rule_for_the_same_SKU_is_rejected_instead_of_overwriting_the_first()
    {
        using var f = new CampaignFixture(); var data = GroupInput() with { CampaignMode = "PerSku", CategoryIds = [], ProductRules = [new(ProductId, 5m, 10m), new(ProductId, 20m, 20m)] };
        await f.Error(() => f.Group(data), "validation_error", "Per-SKU campaigns need distinct product rules matching the selected products and no category scope."); Assert.Empty(f.Store.Products);
    }

}

[Trait("ProductionMethod", "PromotionService.UpdateDraftAsync(Guid id, UpdateCampaignDraftData data, Guid actorUserId, CancellationToken cancellationToken)")]
public sealed class CampaignDraftTests
{
    [Fact, Trait("CaseId", "CAMPAIGN-DRAFT-01"), Trait("Classification", "N")]
    public async Task Per_SKU_draft_update_preserves_existing_link_identity_and_adds_new_rules()
    {
        using var f = new CampaignFixture(); var p = f.Seed(); p.IsDraft = true; var oldLink = Assert.Single(f.Store.Products); var id = oldLink.Id;
        var rules = new CampaignProductRuleData[] { new(ProductId, 5m, 10m), new(Product2, 10m, 25m) };
        var data = DraftInput() with { CampaignMode = "PerSku", ProductIds = [ProductId, Product2], CategoryIds = [], ProductRules = rules };
        var result = await f.Draft(data); f.Updated(result, p, minimum: 5m); Assert.True(p.IsDraft); Assert.False(p.IsActive); Assert.Equal("PerSku", p.CampaignMode);
        Assert.Equal(id, f.Store.Products.Single(x => x.ProductId == ProductId).Id);
        Assert.Equal(rules, f.Store.Products.Select(x => new CampaignProductRuleData(x.ProductId, x.MinimumQuantity!.Value, x.DiscountPercent!.Value)));
        Assert.Empty(f.Store.Categories); Assert.Equal(RetailerId, Assert.Single(f.Store.Retailers).RetailerId);
        var audit = f.Audit(CampaignId, "Updated"); using var old = System.Text.Json.JsonDocument.Parse(audit.OldValues!);
        Assert.Equal("Existing campaign", old.RootElement.GetProperty("Name").GetString()); Assert.True(old.RootElement.GetProperty("IsDraft").GetBoolean());
    }

    [Fact, Trait("CaseId", "CAMPAIGN-DRAFT-02"), Trait("Classification", "N")]
    public async Task Converting_to_shared_group_clears_existing_SKU_overrides_without_replacing_the_link()
    {
        using var f = new CampaignFixture(); var p = f.Seed(); p.IsDraft = true; p.CampaignMode = "PerSku";
        var link = Assert.Single(f.Store.Products); var id = link.Id; link.MinimumQuantity = 5m; link.DiscountPercent = 10m;
        var result = await f.Draft(DraftInput() with { ProductIds = [ProductId] }); f.Updated(result, p);
        Assert.Equal(id, Assert.Single(f.Store.Products).Id); Assert.Null(link.MinimumQuantity); Assert.Null(link.DiscountPercent);
        Assert.Equal("ProductGroup", result.CampaignMode); Assert.Empty(result.ProductRules!); Assert.True(result.IsDraft); Assert.False(result.IsActive);
        Assert.Equal("Updated", Assert.Single(f.Store.Audits).Action);
    }

    [Fact, Trait("CaseId", "CAMPAIGN-DRAFT-03"), Trait("Classification", "N")]
    public async Task Activate_on_save_clamps_a_started_draft_and_records_update_and_activation()
    {
        using var f = new CampaignFixture(); var p = f.Seed(); p.IsDraft = true;
        var result = await f.Draft(DraftInput() with { StartAt = Now.AddHours(-1), ActivateOnSave = true });
        f.Updated(result, p, start: Now); Assert.False(result.IsDraft); Assert.True(result.IsActive);
        Assert.Equal(new[] { "Updated", "Activated" }, f.Store.Audits.Select(a => a.Action));
        var activated = f.Store.Audits[1]; Assert.Equal(CampaignId, activated.EntityId); Assert.Equal(Actor, activated.UserAccountId); Assert.Equal(Now, activated.CreatedAt);
        using var current = System.Text.Json.JsonDocument.Parse(activated.NewValues!); Assert.True(current.RootElement.GetProperty("IsActive").GetBoolean()); Assert.False(current.RootElement.GetProperty("IsDraft").GetBoolean());
    }

    [Fact, Trait("CaseId", "CAMPAIGN-DRAFT-04"), Trait("Classification", "A")]
    public async Task Unknown_draft_is_rejected_before_scope_queries()
    {
        using var f = new CampaignFixture(); await f.Error(() => f.Draft(), "not_found", "Promotion was not found."); Assert.Single(f.Store.Calls);
    }

    [Fact, Trait("CaseId", "CAMPAIGN-DRAFT-05"), Trait("Classification", "A")]
    public async Task Non_draft_campaign_cannot_be_edited_through_draft_API()
    {
        using var f = new CampaignFixture(); var p = f.Seed(); await f.Error(() => f.Draft(), "conflict", "Only draft campaigns can be edited here.");
        Assert.Equal("Existing campaign", p.Name); Assert.Equal(ProductId, Assert.Single(f.Store.Products).ProductId);
    }

    [Fact, Trait("CaseId", "CAMPAIGN-DRAFT-06"), Trait("Classification", "A")]
    public async Task Missing_new_product_leaves_existing_draft_and_links_untouched()
    {
        using var f = new CampaignFixture(); var p = f.Seed(); p.IsDraft = true; f.Store.MissingProduct = true;
        await f.Error(() => f.Draft(), "not_found", "One or more campaign products were not found.");
        Assert.Equal("Existing campaign", p.Name); Assert.Equal(ProductId, Assert.Single(f.Store.Products).ProductId); Assert.True(p.IsDraft);
    }

    [Fact, Trait("CaseId", "CAMPAIGN-DRAFT-07"), Trait("Classification", "B")]
    public async Task One_tick_difference_in_expected_update_time_is_a_stale_draft_conflict()
    {
        using var f = new CampaignFixture(); var p = f.Seed(); p.IsDraft = true;
        await f.Error(() => f.Draft(DraftInput() with { ExpectedUpdatedAt = p.UpdatedAt.AddTicks(1) }), "conflict", "This draft changed. Reload it before saving.");
        Assert.Single(f.Store.Calls); Assert.Equal("Existing campaign", p.Name);
    }

    [Fact, Trait("CaseId", "CAMPAIGN-DRAFT-08"), Trait("Classification", "B")]
    public async Task Activation_cannot_save_a_draft_whose_effective_end_is_exactly_now()
    {
        using var f = new CampaignFixture(); var p = f.Seed(); p.IsDraft = true;
        await f.Error(() => f.Draft(DraftInput() with { ActivateOnSave = true, StartAt = Now.AddHours(-1), EndAt = Now }),
            "validation_error", "Validity end must be later than validity start."); Assert.True(p.IsDraft); Assert.False(p.IsActive);
    }

    [Fact, Trait("CaseId", "CAMPAIGN-DRAFT-09"), Trait("Classification", "B")]
    public async Task Per_SKU_draft_cannot_be_updated_with_an_empty_rule_collection()
    {
        using var f = new CampaignFixture(); var p = f.Seed(); p.IsDraft = true;
        await f.Error(() => f.Draft(DraftInput() with { CampaignMode = "PerSku", CategoryIds = [], ProductRules = [] }),
            "validation_error", "Per-SKU campaigns need distinct product rules matching the selected products and no category scope."); Assert.Equal("Existing campaign", p.Name);
    }

    [Fact, Trait("CaseId", "CAMPAIGN-DRAFT-10"), Trait("Classification", "B")]
    public async Task Duplicate_SKU_rules_cannot_overwrite_each_other_during_draft_update()
    {
        using var f = new CampaignFixture(); var p = f.Seed(); p.IsDraft = true;
        await f.Error(() => f.Draft(DraftInput() with { CampaignMode = "PerSku", CategoryIds = [], ProductRules = [new(Product2, 5m, 10m), new(Product2, 20m, 20m)] }),
            "validation_error", "Per-SKU campaigns need distinct product rules matching the selected products and no category scope."); Assert.Equal(ProductId, Assert.Single(f.Store.Products).ProductId);
    }

}

[Trait("ProductionMethod", "PromotionService.GetAsync(Guid id, CancellationToken cancellationToken)")]
[Trait("ReviewStatus", "Partial: five meaningful projection/error scenarios; no independent business boundary or ten partitions established")]
public sealed class CampaignGetTests
{
    [Fact, Trait("CaseId", "CAMPAIGN-GET-01"), Trait("Classification", "N")]
    public async Task Shared_campaign_projects_all_identity_scope_and_period_fields()
    {
        using var f = new CampaignFixture(); var p = f.Seed(); var result = await f.Get(); f.Projected(result, p);
        Assert.Null(result.CampaignMode); Assert.Empty(result.ProductRules!);
        Assert.Equal(CampaignId, Assert.Single(f.Store.Calls).Argument); f.NoWrites();
    }

    [Fact, Trait("CaseId", "CAMPAIGN-GET-02"), Trait("Classification", "N")]
    public async Task Legacy_SKU_rules_without_mode_metadata_infer_PerSku_mode()
    {
        using var f = new CampaignFixture(); var p = f.Seed(); var link = Assert.Single(f.Store.Products);
        link.MinimumQuantity = 5m; link.DiscountPercent = 10m; p.MinimumQuantity = 5m; p.DiscountPercent = 10m;
        var result = await f.Get(); f.Projected(result, p); Assert.Equal("PerSku", result.CampaignMode);
        Assert.Equal(new CampaignProductRuleData(ProductId, 5m, 10m), Assert.Single(result.ProductRules!)); f.NoWrites();
    }

    [Fact, Trait("CaseId", "CAMPAIGN-GET-03"), Trait("Classification", "N")]
    public async Task Explicit_ProductGroup_mode_is_preserved_when_there_are_no_SKU_overrides()
    {
        using var f = new CampaignFixture(); var p = f.Seed(); p.CampaignMode = "ProductGroup";
        var result = await f.Get(); f.Projected(result, p); Assert.Equal("ProductGroup", result.CampaignMode); f.NoWrites();
    }

    [Fact, Trait("CaseId", "CAMPAIGN-GET-04"), Trait("Classification", "A")]
    public async Task Unknown_campaign_returns_domain_not_found()
    {
        using var f = new CampaignFixture(); await f.Error(() => f.Get(), "not_found", "Promotion was not found.");
        Assert.Equal("FindPromotionViewAsync", Assert.Single(f.Store.Calls).Method);
    }

    [Fact, Trait("CaseId", "CAMPAIGN-GET-05"), Trait("Classification", "A")]
    public async Task View_store_failure_propagates_without_writes()
    {
        using var f = new CampaignFixture(); var failure = new IOException("view failed"); f.Store.ViewFailure = failure;
        Assert.Same(failure, await Assert.ThrowsAsync<IOException>(() => f.Get())); Assert.Single(f.Store.Calls); f.NoWrites();
    }

}

[Trait("ProductionMethod", "PromotionService.ListAsync(bool includeInactive, CancellationToken cancellationToken)")]
[Trait("ReviewStatus", "Partial: four independent forwarding/projection/error/cardinality cases; six further meaningful scenarios not established")]
public sealed class CampaignListTests
{
    [Fact, Trait("CaseId", "CAMPAIGN-LIST-01"), Trait("Classification", "N")]
    public async Task Active_list_forwards_false_and_projects_the_returned_campaign()
    {
        using var f = new CampaignFixture(); var p = f.Seed(true);
        f.Projected(Assert.Single(await f.List()), p); Assert.Equal(false, Assert.Single(f.Store.Calls).Argument); f.NoWrites();
    }

    [Fact, Trait("CaseId", "CAMPAIGN-LIST-02"), Trait("Classification", "N")]
    public async Task History_list_forwards_true_and_projects_each_campaign_without_crossing_scopes()
    {
        using var f = new CampaignFixture(); var first = f.Seed(true); var second = f.Seed();
        second.Id = Guid.Parse("c8000000-0000-0000-0000-000000000002"); second.Code = "KM-SECOND";
        f.Store.Products[1].PromotionId = second.Id; f.Store.Products[1].ProductId = Product2;
        var result = (await f.List(true)).ToArray(); Assert.Equal(2, result.Length);
        f.Projected(result[0], first); f.Projected(result[1], second); Assert.Equal(true, Assert.Single(f.Store.Calls).Argument); f.NoWrites();
    }

    [Fact, Trait("CaseId", "CAMPAIGN-LIST-03"), Trait("Classification", "A")]
    public async Task List_store_failure_propagates_without_writes()
    {
        using var f = new CampaignFixture(); var failure = new IOException("list failed"); f.Store.ListFailure = failure;
        Assert.Same(failure, await Assert.ThrowsAsync<IOException>(() => f.List())); Assert.Single(f.Store.Calls); f.NoWrites();
    }

    [Fact, Trait("CaseId", "CAMPAIGN-LIST-04"), Trait("Classification", "B")]
    public async Task No_returned_campaigns_produces_an_empty_collection()
    {
        using var f = new CampaignFixture(); Assert.Empty(await f.List()); Assert.Single(f.Store.Calls); f.NoWrites();
    }

}
