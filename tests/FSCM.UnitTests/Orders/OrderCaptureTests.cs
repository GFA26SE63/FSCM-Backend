using FSCM.Application.Features.Orders;
using FSCM.Domain.Authorization;
using static FSCM.UnitTests.Orders.OrderCaptureFixture;

namespace FSCM.UnitTests.Orders;

[Trait("ProductionMethod", "OrderService.CreateAsync(CreateAssistedOrderData data, Guid salesUserId, CancellationToken cancellationToken, string actorRole = SystemRoles.Sales)")]
public sealed class OrderCreateTests
{
    [Fact, Trait("CaseId", "ORDER-CREATE-01"), Trait("Classification", "N")]
    public async Task Sales_capture_normalizes_input_persists_snapshots_and_invokes_demand_planning()
    {
        using var f = new OrderCaptureFixture(); var result = await f.Create(); f.Captured(result); Assert.Equal("1DE5B3AF64169E54DBA84F1E3171381BBE2511193206C326DDA345AA4EFF79E8", Assert.Single(f.Store.AddedOrders).RequestHash);
        Assert.Equal((Actor, RetailerId), f.Store.Calls.Single(c => c.Method == "FindRetailerContextAsync").Argument); Assert.DoesNotContain(f.Store.Calls, c => c.Method == "FindAnyRetailerContextAsync");
    }

    [Fact, Trait("CaseId", "ORDER-CREATE-02"), Trait("Classification", "N")]
    public async Task Duplicate_product_lines_are_merged_before_batch_pricing_and_persistence()
    {
        using var f = new OrderCaptureFixture(); f.Price(500, 0, 500); var request = f.Request with { Lines = [new(ProductId, 2), new(ProductId, 3)] };
        f.Captured(await f.Create(request), 5, 500, 0, 500); Assert.Single(f.Store.Lines);
    }

    [Fact, Trait("CaseId", "ORDER-CREATE-03"), Trait("Classification", "N")]
    public async Task Retailer_capture_credits_the_responsible_salesperson_and_masks_internal_MLOR()
    {
        using var f = new OrderCaptureFixture(); var result = await f.Create(role: SystemRoles.Retailer); f.Captured(result, role: SystemRoles.Retailer);
        var mlor = Assert.Single(result.Lines).Mlor; Assert.Equal("", mlor.SourceScope); Assert.Null(mlor.SourceRuleId); Assert.Equal(0, mlor.SourceVersion); Assert.Equal(0m, mlor.MinimumLifeRatio); Assert.Equal(default, mlor.ResolvedAt);
        Assert.Equal((Actor, RetailerId), f.Store.Calls.Single(c => c.Method == "FindLinkedRetailerContextAsync").Argument);
    }

    [Fact, Trait("CaseId", "ORDER-CREATE-04"), Trait("Classification", "N")]
    public async Task Identical_client_key_replay_resumes_planning_without_duplicate_capture()
    {
        using var f = new OrderCaptureFixture(); var row = f.Replay("1DE5B3AF64169E54DBA84F1E3171381BBE2511193206C326DDA345AA4EFF79E8"); var result = await f.Create(); f.Replayed(result, OrderSources.Assisted); Assert.Equal("1DE5B3AF64169E54DBA84F1E3171381BBE2511193206C326DDA345AA4EFF79E8", row.RequestHash); Assert.Empty(f.Delivery.CapturedHeaders);
    }

    [Fact, Trait("CaseId", "ORDER-CREATE-05"), Trait("Classification", "A")]
    public async Task Client_key_owned_by_another_creator_is_rejected_before_territory_or_pricing()
    {
        using var f = new OrderCaptureFixture(); var row = f.Replay("1DE5B3AF64169E54DBA84F1E3171381BBE2511193206C326DDA345AA4EFF79E8"); row.CreatedByUserId = Responsible;
        await f.Error(() => f.Create(), "conflict", "Client order key was already used for a different request."); Assert.Single(f.Store.Calls); Assert.Empty(f.Pricing.Calls); Assert.Single(f.Store.Orders);
    }

    [Fact, Trait("CaseId", "ORDER-CREATE-06"), Trait("Classification", "A")]
    public async Task Sales_outside_the_retailer_territory_is_rejected_without_capture()
    {
        using var f = new OrderCaptureFixture(); f.Store.TerritoryAllowed = false;
        await f.Error(() => f.Create(), "forbidden", "Sales can only create orders for an active retailer in the assigned territory."); Assert.Empty(f.Pricing.Calls); Assert.Equal("FindRetailerContextAsync", f.Store.Calls.Last().Method);
    }

    [Fact, Trait("CaseId", "ORDER-CREATE-07"), Trait("Classification", "A")]
    public async Task Product_that_is_not_published_is_rejected_after_pricing_but_before_persistence()
    {
        using var f = new OrderCaptureFixture(); f.Store.Product.Status = "Draft";
        await f.Error(() => f.Create(), "not_found", "Published product was not found."); Assert.Single(f.Pricing.Calls); Assert.DoesNotContain(f.Store.Calls, c => c.Method == "ResolveMlorAsync");
    }

    [Fact, Trait("CaseId", "ORDER-CREATE-08"), Trait("Classification", "B")]
    public async Task Exactly_100_raw_lines_on_the_current_Vietnam_date_are_accepted_and_merged()
    {
        using var f = new OrderCaptureFixture(); f.Price(10000, 0, 10000); var request = f.Request with { Lines = Enumerable.Repeat(new CreateOrderLineData(ProductId, 1), 100).ToArray() };
        f.Captured(await f.Create(request), 100, 10000, 0, 10000); Assert.Equal(Today, Assert.Single(f.Store.AddedOrders).RequestedDeliveryDate);
    }

    [Fact, Trait("CaseId", "ORDER-CREATE-09"), Trait("Classification", "B")]
    public async Task Date_one_day_before_the_Vietnam_clock_boundary_is_rejected_before_pricing()
    {
        using var f = new OrderCaptureFixture(); await f.Error(() => f.Create(f.Request with { RequestedDeliveryDate = Today.AddDays(-1) }), "validation_error", "Requested delivery date cannot be in the past."); Assert.Empty(f.Pricing.Calls); Assert.DoesNotContain(f.Store.Calls, c => c.Method == "NextOrderCodeAsync");
    }

    [Fact, Trait("CaseId", "ORDER-CREATE-10"), Trait("Classification", "B")]
    public async Task Raw_line_count_101_is_rejected_even_when_all_lines_would_merge_to_one()
    {
        using var f = new OrderCaptureFixture(); await f.Error(() => f.Create(f.Request with { Lines = Enumerable.Repeat(new CreateOrderLineData(ProductId, 1), 101).ToArray() }), "validation_error", "Order must contain between 1 and 100 lines."); Assert.Empty(f.Store.Calls); Assert.Empty(f.Pricing.Calls);
    }

}

[Trait("ProductionMethod", "OrderService.SubmitOfflineAsync(SubmitOfflineOrderData data, Guid salesUserId, CancellationToken cancellationToken, string actorRole = SystemRoles.Sales)")]
public sealed class OrderSubmitOfflineTests
{
    [Fact, Trait("CaseId", "ORDER-SUBMITOFFLINE-01"), Trait("Classification", "N")]
    public async Task Admin_offline_capture_uses_any_active_retailer_context_and_keeps_matching_conditions()
    {
        using var f = new OrderCaptureFixture(); var result = await f.Submit(role: SystemRoles.Admin); f.Captured(result, role: SystemRoles.Admin, offline: true, estimate: 200);
        Assert.Equal(RetailerId, f.Store.Calls.Single(c => c.Method == "FindAnyRetailerContextAsync").Argument); Assert.DoesNotContain(f.Store.Calls, c => c.Method == "FindRetailerContextAsync");
    }

    [Fact, Trait("CaseId", "ORDER-SUBMITOFFLINE-02"), Trait("Classification", "N")]
    public async Task Explicit_confirmation_accepts_changed_price_and_retains_the_original_offline_estimate()
    {
        using var f = new OrderCaptureFixture(); var request = f.Offline with { OfflineEstimatedAmount = 160, ConfirmConditionChanges = true, ExpectedConditions = [new(ProductId, 80, 1, .20m)] };
        f.Captured(await f.Submit(request), offline: true, estimate: 160, difference: true);
    }

    [Fact, Trait("CaseId", "ORDER-SUBMITOFFLINE-03"), Trait("Classification", "N")]
    public async Task Legacy_offline_hash_replay_is_accepted_without_repricing_or_new_rows()
    {
        using var f = new OrderCaptureFixture(); var row = f.Replay("1DE5B3AF64169E54DBA84F1E3171381BBE2511193206C326DDA345AA4EFF79E8", OrderSources.Offline); row.OfflineEstimatedAmount = 200;
        f.Replayed(await f.Submit(), OrderSources.Offline); Assert.Equal(200m, row.OfflineEstimatedAmount); Assert.False(row.HasOfflineDifference);
    }

    [Fact, Trait("CaseId", "ORDER-SUBMITOFFLINE-04"), Trait("Classification", "A")]
    public async Task Negative_offline_estimate_is_rejected_before_normalization_or_store_access()
    {
        using var f = new OrderCaptureFixture(); await f.Error(() => f.Submit(f.Offline with { OfflineEstimatedAmount = -.01m }), "validation_error", "Offline estimated amount cannot be negative."); Assert.Empty(f.Store.Calls); Assert.Empty(f.Pricing.Calls);
    }

    [Fact, Trait("CaseId", "ORDER-SUBMITOFFLINE-05"), Trait("Classification", "A")]
    public async Task Duplicate_product_condition_entries_are_rejected_before_comparison()
    {
        using var f = new OrderCaptureFixture(); await f.Error(() => f.Submit(f.Offline with { ExpectedConditions = [new(ProductId, 100, 2, .25m), new(ProductId, 100, 2, .25m)] }), "validation_error", "Expected offline price and MLOR conditions are invalid."); Assert.Single(f.Pricing.Calls);
    }

    [Fact, Trait("CaseId", "ORDER-SUBMITOFFLINE-06"), Trait("Classification", "A")]
    public async Task Unconfirmed_price_and_MLOR_changes_return_concrete_conflict_details()
    {
        using var f = new OrderCaptureFixture(); var error = await f.Error(() => f.Submit(f.Offline with { OfflineEstimatedAmount = 160, ExpectedConditions = [new(ProductId, 80, 1, .20m)] }), "conflict", "Base-price or MLOR conditions changed. Sales must explicitly confirm before the draft is accepted.");
        var conflict = Assert.IsType<OfflineConditionConflictResult>(error.Details); Assert.Equal(ClientKey, conflict.ClientOrderKey); Assert.Equal(" snapshot-1 ", conflict.SnapshotVersion); Assert.Equal(160m, conflict.OfflineEstimatedAmount); Assert.Equal(200m, conflict.CurrentIndicativeAmount); Assert.True(conflict.RequiresExplicitConfirmation);
        var line = Assert.Single(conflict.ChangedLines); Assert.Equal(ProductId, line.ProductId); Assert.Equal("SKU01", line.Sku); Assert.Equal(80m, line.ExpectedBaseUnitPrice); Assert.Equal(100m, line.CurrentBaseUnitPrice); Assert.Equal(1, line.ExpectedMlorVersion); Assert.Equal(2, line.CurrentMlorVersion); Assert.Equal(.20m, line.ExpectedMlorRatio); Assert.Equal(.25m, line.CurrentMlorRatio);
    }

    [Fact, Trait("CaseId", "ORDER-SUBMITOFFLINE-07"), Trait("Classification", "A")]
    public async Task Missing_conditions_do_not_satisfy_the_one_entry_per_product_requirement()
    {
        using var f = new OrderCaptureFixture(); await f.Error(() => f.Submit(f.Offline with { ExpectedConditions = null }), "validation_error", "Expected conditions must contain exactly one entry for every submitted product."); Assert.Single(f.Pricing.Calls);
    }

    [Fact, Trait("CaseId", "ORDER-SUBMITOFFLINE-08"), Trait("Classification", "B")]
    public async Task MLOR_ratio_at_zero_is_rejected_by_the_open_interval_guard()
    {
        using var f = new OrderCaptureFixture(); await f.Error(() => f.Submit(f.Offline with { ExpectedConditions = [new(ProductId, 100, 2, 0)] }), "validation_error", "Expected offline price and MLOR conditions are invalid."); Assert.Single(f.Pricing.Calls);
    }

    [Fact, Trait("CaseId", "ORDER-SUBMITOFFLINE-09"), Trait("Classification", "B")]
    public async Task MLOR_ratio_at_one_is_rejected_by_the_open_interval_guard()
    {
        using var f = new OrderCaptureFixture(); await f.Error(() => f.Submit(f.Offline with { ExpectedConditions = [new(ProductId, 100, 2, 1)] }), "validation_error", "Expected offline price and MLOR conditions are invalid."); Assert.Single(f.Pricing.Calls);
    }

    [Fact, Trait("CaseId", "ORDER-SUBMITOFFLINE-10"), Trait("Classification", "B")]
    public async Task Zero_offline_estimate_can_be_accepted_with_explicit_confirmation()
    {
        using var f = new OrderCaptureFixture(); f.Captured(await f.Submit(f.Offline with { OfflineEstimatedAmount = 0, ConfirmConditionChanges = true }), offline: true, estimate: 0, difference: true);
    }

}
