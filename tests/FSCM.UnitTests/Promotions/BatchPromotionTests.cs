using FSCM.Application.Features.Promotions;
using FSCM.Domain.Entities;
using static FSCM.UnitTests.Promotions.PricingFixture;
using static FSCM.UnitTests.Promotions.BatchPromotionFixture;

namespace FSCM.UnitTests.Promotions;

[Trait("ProductionMethod", "PromotionService.ApplyBatchDiscountAsync(Guid batchId, ApplyBatchDiscountData data, Guid actorUserId, CancellationToken cancellationToken)")]
public sealed class BatchPromotionApplyTests
{
    [Fact, Trait("CaseId", "BATCH-PROMO-APPLY-01"), Trait("Classification", "N")]
    public async Task Future_discount_persists_UTC_period_assignment_and_audit()
    {
        using var f = new BatchPromotionFixture(); var result = await f.Apply(); f.Applied(result);
        Assert.Equal(BatchId, Assert.Single(f.Store.Calls.Where(c => c.Method == "FindBatchAsync")).Argument);
    }

    [Fact, Trait("CaseId", "BATCH-PROMO-APPLY-02"), Trait("Classification", "N")]
    public async Task Starting_earlier_today_clamps_effective_start_to_now()
    {
        using var f = new BatchPromotionFixture(); var input = Input() with { StartAt = Now.AddHours(-2) };
        var result = await f.Apply(input); f.Applied(result, start: Now);
    }

    [Fact, Trait("CaseId", "BATCH-PROMO-APPLY-03"), Trait("Classification", "A")]
    public async Task Missing_batch_is_rejected_before_overlap_check_or_number_allocation()
    {
        using var f = new BatchPromotionFixture(); f.Store.Batch = null;
        await f.Error(() => f.Apply(), "not_found", "Batch was not found.");
        Assert.Equal("FindBatchAsync", Assert.Single(f.Store.Calls).Method);
    }

    [Fact, Trait("CaseId", "BATCH-PROMO-APPLY-04"), Trait("Classification", "A")]
    public async Task Overlapping_period_is_rejected_without_creating_another_assignment()
    {
        using var f = new BatchPromotionFixture(); f.Store.Overlap = true;
        await f.Error(() => f.Apply(), "conflict", "The batch already has a discount in the requested validity period.");
        Assert.Equal(2, f.Store.Calls.Count); Assert.DoesNotContain(f.Store.Calls, c => c.Method == "NextPromotionCodeAsync");
    }

    [Fact, Trait("CaseId", "BATCH-PROMO-APPLY-05"), Trait("Classification", "A")]
    public async Task Batch_expired_yesterday_cannot_receive_a_discount()
    {
        using var f = new BatchPromotionFixture(); f.Store.Batch!.ExpirationDate = new(2027, 1, 10);
        await f.Error(() => f.Apply(), "conflict", "Expired batches cannot receive a discount.");
        Assert.Equal("FindBatchAsync", Assert.Single(f.Store.Calls).Method);
    }

    [Fact, Trait("CaseId", "BATCH-PROMO-APPLY-06"), Trait("Classification", "B")]
    public async Task One_percent_is_the_minimum_accepted_batch_discount()
    {
        using var f = new BatchPromotionFixture(); var result = await f.Apply(Input(1m)); f.Applied(result, 1m);
    }

    [Fact, Trait("CaseId", "BATCH-PROMO-APPLY-07"), Trait("Classification", "B")]
    public async Task Fifty_percent_is_the_maximum_accepted_batch_discount()
    {
        using var f = new BatchPromotionFixture(); var result = await f.Apply(Input(50m)); f.Applied(result, 50m);
    }

    [Fact, Trait("CaseId", "BATCH-PROMO-APPLY-08"), Trait("Classification", "B")]
    public async Task One_hundredth_below_the_minimum_is_rejected_before_store_access()
    {
        using var f = new BatchPromotionFixture();
        await f.Error(() => f.Apply(Input(0.99m)), "validation_error", "Batch discount must be between 1% and 50%."); Assert.Empty(f.Store.Calls);
    }

    [Fact, Trait("CaseId", "BATCH-PROMO-APPLY-09"), Trait("Classification", "B")]
    public async Task One_hundredth_above_the_maximum_is_rejected_before_store_access()
    {
        using var f = new BatchPromotionFixture();
        await f.Error(() => f.Apply(Input(50.01m)), "validation_error", "Batch discount must be between 1% and 50%."); Assert.Empty(f.Store.Calls);
    }

    [Fact, Trait("CaseId", "BATCH-PROMO-APPLY-10"), Trait("Classification", "B")]
    public async Task A_zero_length_validity_period_is_rejected_before_store_access()
    {
        using var f = new BatchPromotionFixture(); var data = Input();
        await f.Error(() => f.Apply(data with { EndAt = data.StartAt }), "validation_error", "Validity end must be later than validity start."); Assert.Empty(f.Store.Calls);
    }

}

[Trait("ProductionMethod", "PromotionService.ListBatchSuggestionsAsync(Guid? warehouseId, Guid? productId, CancellationToken cancellationToken)")]
public sealed class BatchPromotionSuggestionsTests
{
    [Fact, Trait("CaseId", "BATCH-PROMO-SUGGESTIONS-01"), Trait("Classification", "N")]
    public async Task Suggestion_projects_stock_identity_current_discount_and_resource_filters()
    {
        using var f = new BatchPromotionFixture(); var item = f.Candidate(current: 7.5m); f.Store.Candidates = [item];
        Suggested(Assert.Single(await f.Suggest()), item, 5, 50m, 5m);
        Assert.Equal(((Guid?)WarehouseId, (Guid?)ProductId), Assert.IsType<(Guid?, Guid?)>(Assert.Single(f.Store.Calls).Argument)); f.NoWrites();
    }

    [Fact, Trait("CaseId", "BATCH-PROMO-SUGGESTIONS-02"), Trait("Classification", "N")]
    public async Task Suggestions_sort_by_expiry_then_ordinal_batch_code()
    {
        using var f = new BatchPromotionFixture(); var late = f.Candidate(6, code: "A");
        var earlyZ = f.Candidate(3, code: "Z"); var earlyA = f.Candidate(3, code: "A"); f.Store.Candidates = [late, earlyZ, earlyA];
        var result = (await f.Suggest()).ToArray(); Assert.Equal(3, result.Length);
        Assert.Equal(new[] { earlyA.Batch.Id, earlyZ.Batch.Id, late.Batch.Id }, result.Select(x => x.BatchId));
        Suggested(result[0], earlyA, 3, 30m, 15m); Suggested(result[1], earlyZ, 3, 30m, 15m); Suggested(result[2], late, 6, 60m, 5m); f.NoWrites();
    }

    [Fact, Trait("CaseId", "BATCH-PROMO-SUGGESTIONS-03"), Trait("Classification", "A")]
    public async Task Candidate_store_failure_propagates_without_writes()
    {
        using var f = new BatchPromotionFixture(); var failure = new IOException("stock read failed"); f.Store.CandidateFailure = failure;
        Assert.Same(failure, await Assert.ThrowsAsync<IOException>(() => f.Suggest())); Assert.Single(f.Store.Calls); f.NoWrites();
    }

    [Fact, Trait("CaseId", "BATCH-PROMO-SUGGESTIONS-04"), Trait("Classification", "B")]
    public async Task Thirty_percent_remaining_gets_the_fifteen_percent_band()
    {
        using var f = new BatchPromotionFixture(); var item = f.Candidate(3); f.Store.Candidates = [item];
        Suggested(Assert.Single(await f.Suggest()), item, 3, 30m, 15m); f.NoWrites();
    }

    [Fact, Trait("CaseId", "BATCH-PROMO-SUGGESTIONS-05"), Trait("Classification", "B")]
    public async Task Forty_percent_remaining_gets_the_ten_percent_band()
    {
        using var f = new BatchPromotionFixture(); var item = f.Candidate(4); f.Store.Candidates = [item];
        Suggested(Assert.Single(await f.Suggest()), item, 4, 40m, 10m); f.NoWrites();
    }

    [Fact, Trait("CaseId", "BATCH-PROMO-SUGGESTIONS-06"), Trait("Classification", "B")]
    public async Task Sixty_percent_remaining_gets_the_five_percent_band()
    {
        using var f = new BatchPromotionFixture(); var item = f.Candidate(6); f.Store.Candidates = [item];
        Suggested(Assert.Single(await f.Suggest()), item, 6, 60m, 5m); f.NoWrites();
    }

    [Fact, Trait("CaseId", "BATCH-PROMO-SUGGESTIONS-07"), Trait("Classification", "B")]
    public async Task Sixty_one_percent_remaining_gets_no_suggested_discount()
    {
        using var f = new BatchPromotionFixture(); var item = f.Candidate(61); item.Product.ShelfLifeHours = 2400;
        item.Batch.ProductionDate = item.Batch.ExpirationDate.AddDays(-100); f.Store.Candidates = [item];
        Suggested(Assert.Single(await f.Suggest()), item, 61, 61m, 0m); f.NoWrites();
    }

    [Fact, Trait("CaseId", "BATCH-PROMO-SUGGESTIONS-08"), Trait("Classification", "B")]
    public async Task Batch_expiring_today_is_included_with_zero_remaining_days()
    {
        using var f = new BatchPromotionFixture(); var item = f.Candidate(0); f.Store.Candidates = [item];
        Suggested(Assert.Single(await f.Suggest()), item, 0, 0m, 15m); f.NoWrites();
    }

    [Fact, Trait("CaseId", "BATCH-PROMO-SUGGESTIONS-09"), Trait("Classification", "B")]
    public async Task Batch_expired_yesterday_is_excluded_from_suggestions()
    {
        using var f = new BatchPromotionFixture(); f.Store.Candidates = [f.Candidate(-1)];
        Assert.Empty(await f.Suggest()); f.NoWrites();
    }

    [Fact, Trait("CaseId", "BATCH-PROMO-SUGGESTIONS-10"), Trait("Classification", "B")]
    public async Task Zero_available_stock_is_excluded_even_when_the_batch_is_unexpired()
    {
        using var f = new BatchPromotionFixture(); f.Store.Candidates = [f.Candidate(available: 0m)];
        Assert.Empty(await f.Suggest()); f.NoWrites();
    }

}

[Trait("ProductionMethod", "PromotionService.GetBatchDiscountAsync(Guid id, CancellationToken cancellationToken)")]
[Trait("ReviewStatus", "Partial: five meaningful projection/error scenarios; no independent business boundary or ten partitions established")]
public sealed class BatchPromotionGetTests
{
    [Fact, Trait("CaseId", "BATCH-PROMO-GET-01"), Trait("Classification", "N")]
    public async Task Active_assignment_and_promotion_project_an_active_discount()
    {
        using var f = new BatchPromotionFixture(); var view = f.SeedDiscount(); ReadResult(await f.Get(), view, true);
        Assert.Equal(AssignmentId, Assert.Single(f.Store.Calls).Argument); f.NoWrites();
    }

    [Fact, Trait("CaseId", "BATCH-PROMO-GET-02"), Trait("Classification", "N")]
    public async Task Inactive_assignment_is_never_reported_active_even_if_promotion_is_enabled()
    {
        using var f = new BatchPromotionFixture(); var view = f.SeedDiscount(); view.Assignment.IsActive = false;
        view.Assignment.RemovedAt = Now.AddMinutes(-30); ReadResult(await f.Get(), view, false); f.NoWrites();
    }

    [Fact, Trait("CaseId", "BATCH-PROMO-GET-03"), Trait("Classification", "N")]
    public async Task Disabled_promotion_is_never_reported_active_even_if_assignment_is_enabled()
    {
        using var f = new BatchPromotionFixture(); var view = f.SeedDiscount(); view.Promotion.IsActive = false;
        ReadResult(await f.Get(), view, false); f.NoWrites();
    }

    [Fact, Trait("CaseId", "BATCH-PROMO-GET-04"), Trait("Classification", "A")]
    public async Task Unknown_assignment_returns_domain_not_found()
    {
        using var f = new BatchPromotionFixture(); await f.Error(() => f.Get(), "not_found", "Batch discount was not found."); Assert.Single(f.Store.Calls);
    }

    [Fact, Trait("CaseId", "BATCH-PROMO-GET-05"), Trait("Classification", "A")]
    public async Task Discount_view_failure_propagates_without_writes()
    {
        using var f = new BatchPromotionFixture(); var failure = new IOException("discount read failed"); f.Store.ReadFailure = failure;
        Assert.Same(failure, await Assert.ThrowsAsync<IOException>(() => f.Get())); Assert.Single(f.Store.Calls); f.NoWrites();
    }

}

[Trait("ProductionMethod", "PromotionService.ListBatchDiscountsAsync(Guid? warehouseId, Guid? productId, bool includeInactive, CancellationToken cancellationToken)")]
[Trait("ReviewStatus", "Partial: four independent forwarding/projection/error/cardinality cases; six further meaningful scenarios not established")]
public sealed class BatchPromotionHistoryTests
{
    [Fact, Trait("CaseId", "BATCH-PROMO-HISTORY-01"), Trait("Classification", "N")]
    public async Task Current_discount_query_forwards_resource_filters_and_excludes_inactive_flag()
    {
        using var f = new BatchPromotionFixture(); var view = f.SeedDiscount(); ReadResult(Assert.Single(await f.History()), view, true);
        Assert.Equal(((Guid?)WarehouseId, (Guid?)ProductId, false), Assert.IsType<(Guid?, Guid?, bool)>(Assert.Single(f.Store.Calls).Argument)); f.NoWrites();
    }

    [Fact, Trait("CaseId", "BATCH-PROMO-HISTORY-02"), Trait("Classification", "N")]
    public async Task History_query_forwards_include_inactive_and_projects_the_removed_discount()
    {
        using var f = new BatchPromotionFixture(); var view = f.SeedDiscount(); view.Assignment.IsActive = false;
        view.Assignment.RemovedAt = Now.AddHours(-1); view.Promotion.IsActive = false;
        ReadResult(Assert.Single(await f.History(true)), view, false);
        Assert.Equal(((Guid?)WarehouseId, (Guid?)ProductId, true), Assert.IsType<(Guid?, Guid?, bool)>(Assert.Single(f.Store.Calls).Argument)); f.NoWrites();
    }

    [Fact, Trait("CaseId", "BATCH-PROMO-HISTORY-03"), Trait("Classification", "A")]
    public async Task Discount_list_failure_propagates_without_writes()
    {
        using var f = new BatchPromotionFixture(); var failure = new IOException("discount list failed"); f.Store.ListFailure = failure;
        Assert.Same(failure, await Assert.ThrowsAsync<IOException>(() => f.History())); Assert.Single(f.Store.Calls); f.NoWrites();
    }

    [Fact, Trait("CaseId", "BATCH-PROMO-HISTORY-04"), Trait("Classification", "B")]
    public async Task No_discounts_returns_an_empty_collection()
    {
        using var f = new BatchPromotionFixture(); Assert.Empty(await f.History()); Assert.Single(f.Store.Calls); f.NoWrites();
    }

}

[Trait("ProductionMethod", "PromotionService.RemoveBatchDiscountAsync(Guid id, Guid actorUserId, CancellationToken cancellationToken)")]
[Trait("ReviewStatus", "Partial: six independent transition/error scenarios; no business boundary or ten distinct N/A/B cases established")]
public sealed class BatchPromotionRemoveTests
{
    [Fact, Trait("CaseId", "BATCH-PROMO-REMOVE-01"), Trait("Classification", "N")]
    public async Task Removal_disables_assignment_and_promotion_and_records_removal_audit()
    {
        using var f = new BatchPromotionFixture(); var view = f.SeedDiscount(); var result = await f.Remove();
        Assert.False(view.Assignment.IsActive); Assert.Equal(Now, view.Assignment.RemovedAt);
        Assert.False(view.Promotion.IsActive); Assert.Equal(Now, view.Promotion.UpdatedAt); Assert.Equal(Now.AddDays(-1), view.Assignment.AssignedAt);
        ReadResult(result, view, false); Assert.Equal(1, f.Store.Saves); Assert.Equal(0, f.Store.PromotionAdds); Assert.Equal(0, f.Store.AssignmentAdds);
        var audit = Assert.Single(f.Store.Audits); Assert.Equal("BatchDiscountRemoved", audit.Action); Assert.Equal(AssignmentId, audit.EntityId);
        Assert.Equal("BatchPromotion", audit.EntityName); Assert.Equal(Actor, audit.UserAccountId); Assert.Equal(Now, audit.CreatedAt);
        using var old = System.Text.Json.JsonDocument.Parse(audit.OldValues!); using var current = System.Text.Json.JsonDocument.Parse(audit.NewValues!);
        Assert.True(old.RootElement.GetProperty("IsActive").GetBoolean()); Assert.False(current.RootElement.GetProperty("IsActive").GetBoolean());
        Assert.Equal(Now, current.RootElement.GetProperty("RemovedAt").GetDateTimeOffset()); f.Tokens();
    }

    [Fact, Trait("CaseId", "BATCH-PROMO-REMOVE-02"), Trait("Classification", "N")]
    public async Task Already_removed_assignment_returns_unchanged_without_another_save_or_audit()
    {
        using var f = new BatchPromotionFixture(); var view = f.SeedDiscount(); view.Assignment.IsActive = false;
        view.Assignment.RemovedAt = Now.AddHours(-1); view.Promotion.IsActive = false; var before = view.Promotion.UpdatedAt;
        ReadResult(await f.Remove(), view, false); Assert.Equal(Now.AddHours(-1), view.Assignment.RemovedAt);
        Assert.Equal(before, view.Promotion.UpdatedAt); f.NoWrites();
    }

    [Fact, Trait("CaseId", "BATCH-PROMO-REMOVE-03"), Trait("Classification", "A")]
    public async Task Unknown_assignment_cannot_be_removed()
    {
        using var f = new BatchPromotionFixture(); await f.Error(() => f.Remove(), "not_found", "Batch discount was not found."); Assert.Single(f.Store.Calls);
    }

    [Fact, Trait("CaseId", "BATCH-PROMO-REMOVE-04"), Trait("Classification", "A")]
    public async Task Initial_view_failure_prevents_any_removal()
    {
        using var f = new BatchPromotionFixture(); var view = f.SeedDiscount(); var failure = new IOException("view failed"); f.Store.ReadFailure = failure;
        Assert.Same(failure, await Assert.ThrowsAsync<IOException>(() => f.Remove())); Assert.True(view.Assignment.IsActive); Assert.True(view.Promotion.IsActive); f.NoWrites();
    }

    [Fact, Trait("CaseId", "BATCH-PROMO-REMOVE-05"), Trait("Classification", "A")]
    public async Task Save_failure_propagates_without_claiming_the_spy_mutations_were_committed()
    {
        using var f = new BatchPromotionFixture(); var view = f.SeedDiscount(); var failure = new IOException("save failed"); f.Store.SaveFailure = failure;
        Assert.Same(failure, await Assert.ThrowsAsync<IOException>(() => f.Remove())); Assert.False(view.Assignment.IsActive); Assert.False(view.Promotion.IsActive);
        Assert.Equal(1, f.Store.Saves); Assert.Single(f.Store.Audits); Assert.Single(f.Store.Calls.Where(c => c.Method == "FindBatchDiscountAsync")); f.Tokens();
    }

    [Fact, Trait("CaseId", "BATCH-PROMO-REMOVE-06"), Trait("Classification", "A")]
    public async Task Failure_reading_the_saved_result_is_propagated_after_the_save_attempt()
    {
        using var f = new BatchPromotionFixture(); var view = f.SeedDiscount(); var failure = new IOException("reload failed"); f.Store.ReadFailure = failure; f.Store.FailOnRead = 2;
        Assert.Same(failure, await Assert.ThrowsAsync<IOException>(() => f.Remove())); Assert.False(view.Assignment.IsActive); Assert.False(view.Promotion.IsActive);
        Assert.Equal(1, f.Store.Saves); Assert.Single(f.Store.Audits); Assert.Equal(2, f.Store.Calls.Count(c => c.Method == "FindBatchDiscountAsync")); f.Tokens();
    }

}
