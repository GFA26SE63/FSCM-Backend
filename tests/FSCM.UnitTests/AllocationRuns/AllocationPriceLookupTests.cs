using FSCM.Application.Features.AllocationRuns;
using static FSCM.UnitTests.AllocationRuns.AllocationLookupFixture;
namespace FSCM.UnitTests.AllocationRuns;

[Trait("ProductionMethod", "AllocationPriceLookupService.GetByOrderAsync(Guid salesOrderId, CancellationToken cancellationToken)")]
public sealed class AllocationOrderPriceLookupTests
{
    [Fact, Trait("CaseId", "RUN-ORDER-PRICE-01"), Trait("Classification", "N")]
    public async Task Stored_components_and_snapshot_metadata_are_returned_without_repricing()
    {
        using var f = new AllocationLookupFixture(); var r = await f.Prices();
        Assert.Equal(OrderId, r.SalesOrderId); Assert.Equal("DH-01", r.OrderCode); Assert.Equal(f.Run.Id, r.AllocationRunId);
        Assert.Equal("ALT-01", r.RunCode); Assert.Equal(f.Version.Id, r.AllocationPlanVersionId); Assert.Equal(2, r.PlanVersionNumber);
        Assert.Equal("Approved", r.PlanVersionStatus); Assert.True(r.IsApproved); Assert.Equal(At, r.PricedAt);
        Assert.Equal(180m, r.BaseAmount); Assert.Equal(20m, r.ShelfLifeDiscountAmount); Assert.Equal(160m, r.FinalAmount);
        var line = Assert.Single(r.Lines); Assert.Equal(LineId, line.AllocationRunLineId); Assert.Equal(f.Lines[0].SalesOrderLineId, line.SalesOrderLineId);
        Assert.Equal(ProductId, line.ProductId); Assert.Equal("SKU-1", line.Sku); Assert.Equal(1, line.LineNumber);
        Assert.Equal(2m, line.OrderedQuantity); Assert.Equal(2m, line.AllocatedQuantity);
        Assert.Equal(new OrderPricePartResult(BatchId, "B-01", WarehouseId, 2, 100, 90, At, At.AddDays(9), 240, 90,
            Guid.Parse("db100000-0000-0000-0000-000000000008"), "FixedPerUnit", 10, 10, 80, 160, 3, "Stored price"), Assert.Single(line.Parts));
        f.ReadOnly("FindOrderPriceAsync"); Assert.Equal(OrderId, Assert.Single(f.Store.LookupIds).Id);
    }
    [Fact, Trait("CaseId", "RUN-ORDER-PRICE-02"), Trait("Classification", "N")]
    public async Task Lines_are_sorted_and_round_to_whole_dong_before_the_order_totals_are_added()
    {
        using var f = new AllocationLookupFixture(); f.Lines[0].BaseNetUnitPrice = 90.25m; var first = f.Parts[0].Price; first.BaseNetUnitPrice = 90.25m; first.ShelfLifeDiscountPerUnit = 10.25m; first.DiscountValue = 10.25m;
        f.AddLine(2, 3, 50.5m, 5.5m); f.Lines.Reverse(); f.Publish();
        var r = await f.Prices(); Assert.Equal(new[] { 1, 2 }, r.Lines.Select(l => l.LineNumber));
        Assert.Equal(new[] { 160m, 135m }, r.Lines.Select(l => l.FinalAmount));
        Assert.Equal(new[] { 181m, 152m }, r.Lines.Select(l => l.BaseAmount)); Assert.Equal(new[] { 21m, 17m }, r.Lines.Select(l => l.ShelfLifeDiscountAmount));
        Assert.Equal(333m, r.BaseAmount); Assert.Equal(38m, r.ShelfLifeDiscountAmount); Assert.Equal(295m, r.FinalAmount); f.ReadOnly("FindOrderPriceAsync");
    }
    [Fact, Trait("CaseId", "RUN-ORDER-PRICE-03"), Trait("Classification", "N")]
    public async Task Split_parts_are_sorted_by_ordinal_batch_code_and_reconcile_the_line()
    {
        using var f = new AllocationLookupFixture(); f.Parts.Clear(); var lower = f.Price(f.Lines[0], 1); lower.BatchId = Guid.NewGuid(); f.Parts.Add(new(lower, "a")); f.Parts.Add(new(f.Price(f.Lines[0], 1), "Z")); f.Publish();
        var r = Assert.Single((await f.Prices()).Lines); Assert.Equal(new[] { "Z", "a" }, r.Parts.Select(p => p.BatchCode));
        Assert.Equal(180m, r.BaseAmount); Assert.Equal(20m, r.ShelfLifeDiscountAmount); Assert.Equal(160m, r.FinalAmount); f.ReadOnly("FindOrderPriceAsync");
    }
    [Fact, Trait("CaseId", "RUN-ORDER-PRICE-04"), Trait("Classification", "N")]
    public async Task Awaiting_approval_price_remains_visible_but_is_not_marked_approved()
    {
        using var f = new AllocationLookupFixture(); f.Version.Status = "AwaitingApproval"; f.Version.ApprovedAt = null;
        var r = await f.Prices(); Assert.False(r.IsApproved); Assert.Equal("AwaitingApproval", r.PlanVersionStatus); Assert.Equal(160m, r.FinalAmount); f.ReadOnly("FindOrderPriceAsync");
    }
    [Fact, Trait("CaseId", "RUN-ORDER-PRICE-05"), Trait("Classification", "A")]
    public async Task Missing_priced_order_has_the_current_not_found_error()
    { using var f = new AllocationLookupFixture(); f.Store.PriceView = null; await Error(() => f.Prices(), "not_found", "This order has no priced allocation; it was never allocated by a run."); f.ReadOnly("FindOrderPriceAsync"); }
    [Fact, Trait("CaseId", "RUN-ORDER-PRICE-06"), Trait("Classification", "A")]
    public async Task Price_parts_covering_less_than_the_allocated_quantity_are_refused()
    { using var f = new AllocationLookupFixture(); f.Parts[0].Price.Quantity = 1; f.Parts[0].Price.Amount = 80; await Error(() => f.Prices(), "conflict", "Order DH-01 line 1: priced parts cover 1 but the run allocated 2."); f.ReadOnly("FindOrderPriceAsync"); }
    [Fact, Trait("CaseId", "RUN-ORDER-PRICE-07"), Trait("Classification", "A")]
    public async Task Stored_unit_price_disagreeing_with_base_less_discount_is_refused()
    { using var f = new AllocationLookupFixture(); f.Parts[0].Price.FinalNetUnitPrice = 79; await Error(() => f.Prices(), "conflict", "Order DH-01 line 1, batch B-01: unit price 79 does not match base less reduction 80."); f.ReadOnly("FindOrderPriceAsync"); }
    [Fact, Trait("CaseId", "RUN-ORDER-PRICE-08"), Trait("Classification", "A")]
    public async Task Stored_amount_disagreeing_with_quantity_times_unit_price_is_refused()
    { using var f = new AllocationLookupFixture(); f.Parts[0].Price.Amount = 159; await Error(() => f.Prices(), "conflict", "Order DH-01 line 1, batch B-01: amount 159 does not match 160 for its unit price and quantity."); f.ReadOnly("FindOrderPriceAsync"); }
    [Fact, Trait("CaseId", "RUN-ORDER-PRICE-09"), Trait("Classification", "A")]
    public async Task Store_failure_is_preserved_without_a_partial_price_result()
    { using var f = new AllocationLookupFixture(); f.Store.FailOn = "FindOrderPriceAsync"; Assert.Same(f.Store.Failure, await Assert.ThrowsAsync<IOException>(() => f.Prices())); f.ReadOnly("FindOrderPriceAsync"); }
    [Fact, Trait("CaseId", "RUN-ORDER-PRICE-10"), Trait("Classification", "B")]
    public async Task Zero_allocated_short_line_with_no_parts_reconciles_to_zero_totals()
    {
        using var f = new AllocationLookupFixture(); f.Lines[0].AllocatedQuantity = 0; f.Parts.Clear(); f.Publish();
        var r = await f.Prices(); var line = Assert.Single(r.Lines); Assert.Equal(2m, line.OrderedQuantity); Assert.Equal(0m, line.AllocatedQuantity);
        Assert.Empty(line.Parts); Assert.Equal(0m, r.BaseAmount); Assert.Equal(0m, r.ShelfLifeDiscountAmount); Assert.Equal(0m, r.FinalAmount); f.ReadOnly("FindOrderPriceAsync");
    }
}

[Trait("ProductionMethod", "AllocationPriceLookupService.GetByOrderLineAsync(Guid salesOrderLineId, CancellationToken cancellationToken)")]
public sealed class AllocationLinePriceLookupTests
{
    [Fact, Trait("CaseId", "RUN-LINE-PRICE-01"), Trait("Classification", "N")]
    public async Task Line_lookup_forwards_line_then_order_identity_and_returns_the_stored_price()
    {
        using var f = new AllocationLookupFixture(); var r = await f.Line(); Assert.Equal(f.Lines[0].SalesOrderLineId, r.SalesOrderLineId);
        Assert.Equal(LineId, r.AllocationRunLineId); Assert.Equal(180m, r.BaseAmount); Assert.Equal(20m, r.ShelfLifeDiscountAmount); Assert.Equal(160m, r.FinalAmount);
        Assert.Equal(("FindOrderIdForLineAsync", r.SalesOrderLineId), f.Store.LookupIds[0]); Assert.Equal(("FindOrderPriceAsync", OrderId), f.Store.LookupIds[1]); f.ReadOnly("FindOrderIdForLineAsync", "FindOrderPriceAsync");
    }
    [Fact, Trait("CaseId", "RUN-LINE-PRICE-02"), Trait("Classification", "N")]
    public async Task Requested_second_line_keeps_only_its_split_parts_not_the_other_lines_prices()
    {
        using var f = new AllocationLookupFixture(); var line = f.AddLine(2, 2, 50, 5); f.Parts.RemoveAt(1);
        var secondBatch = f.Price(line, 1, 50, 5); secondBatch.BatchId = Guid.NewGuid(); f.Parts.Add(new(secondBatch, "B-02")); f.Parts.Add(new(f.Price(line, 1, 50, 5), "B-01")); f.Lines.Reverse(); f.Publish();
        var r = await f.Line(line.SalesOrderLineId); Assert.Equal(2, r.LineNumber); Assert.Equal(line.Id, r.AllocationRunLineId);
        Assert.Equal(100m, r.BaseAmount); Assert.Equal(10m, r.ShelfLifeDiscountAmount); Assert.Equal(90m, r.FinalAmount); Assert.Equal(new[] { "B-01", "B-02" }, r.Parts.Select(p => p.BatchCode)); f.ReadOnly("FindOrderIdForLineAsync", "FindOrderPriceAsync");
    }
    [Fact, Trait("CaseId", "RUN-LINE-PRICE-03"), Trait("Classification", "A")]
    public async Task Line_without_an_order_mapping_stops_before_order_price_lookup()
    { using var f = new AllocationLookupFixture(); f.Store.LineOrderId = null; await Error(() => f.Line(), "not_found", "This order line has no priced allocation."); f.ReadOnly("FindOrderIdForLineAsync"); }
    [Fact, Trait("CaseId", "RUN-LINE-PRICE-04"), Trait("Classification", "A")]
    public async Task Mapped_order_without_a_priced_run_preserves_the_order_level_not_found()
    { using var f = new AllocationLookupFixture(); f.Store.PriceView = null; await Error(() => f.Line(), "not_found", "This order has no priced allocation; it was never allocated by a run."); f.ReadOnly("FindOrderIdForLineAsync", "FindOrderPriceAsync"); }
    [Fact, Trait("CaseId", "RUN-LINE-PRICE-05"), Trait("Classification", "A")]
    public async Task Mapped_line_absent_from_the_priced_snapshot_is_not_found()
    {
        using var f = new AllocationLookupFixture(); var unpriced = f.AddLine(2, 1);
        // The line-to-order query may find an older run; price lookup selects the newest run.
        unpriced.AllocationRunOrderId = Guid.NewGuid(); f.Lines.RemoveAt(1); f.Parts.RemoveAt(1); f.Publish();
        await Error(() => f.Line(unpriced.SalesOrderLineId), "not_found", "This order line has no priced allocation.");
        f.ReadOnly("FindOrderIdForLineAsync", "FindOrderPriceAsync");
    }
    [Theory, InlineData("RUN-LINE-PRICE-06", "FindOrderIdForLineAsync", 1), InlineData("RUN-LINE-PRICE-07", "FindOrderPriceAsync", 2), Trait("Classification", "A")]
    public async Task Dependency_failure_stops_at_the_failing_lookup(string caseId, string method, int calls)
    { using var f = new AllocationLookupFixture(); f.Store.FailOn = method; Assert.Same(f.Store.Failure, await Assert.ThrowsAsync<IOException>(() => f.Line())); Assert.Equal(calls, f.Store.Calls.Count); Assert.Equal(method, f.Store.Calls.Last()); Assert.Equal(0, f.Store.Saves); Assert.All(f.Store.Tokens, ct => Assert.Equal(f.Token, ct)); }
    [Fact, Trait("CaseId", "RUN-LINE-PRICE-08"), Trait("Classification", "A")]
    public async Task Corrupt_sibling_price_prevents_serving_an_otherwise_valid_requested_line()
    { using var f = new AllocationLookupFixture(); f.AddLine(2, 1); f.Parts[1].Price.Amount = 79; f.Publish(); await Error(() => f.Line(), "conflict", "Order DH-01 line 2, batch B-01: amount 79 does not match 80 for its unit price and quantity."); f.ReadOnly("FindOrderIdForLineAsync", "FindOrderPriceAsync"); }
    [Fact, Trait("CaseId", "RUN-LINE-PRICE-09"), Trait("Classification", "B")]
    public async Task Unallocated_line_returns_an_empty_breakdown_with_zero_amount()
    { using var f = new AllocationLookupFixture(); f.Lines[0].AllocatedQuantity = 0; f.Parts.Clear(); f.Publish(); var r = await f.Line(); Assert.Empty(r.Parts); Assert.Equal(0m, r.AllocatedQuantity); Assert.Equal(0m, r.FinalAmount); Assert.Equal(2m, r.OrderedQuantity); f.ReadOnly("FindOrderIdForLineAsync", "FindOrderPriceAsync"); }
    [Fact, Trait("CaseId", "RUN-LINE-PRICE-10"), Trait("Classification", "B")]
    public async Task Fully_discounted_allocated_line_keeps_its_quantity_and_zero_final_amount()
    {
        using var f = new AllocationLookupFixture(); var p = f.Parts[0].Price; p.ShelfLifeDiscountPerUnit = 90; p.DiscountValue = 90; p.FinalNetUnitPrice = 0; p.Amount = 0;
        var r = await f.Line(); Assert.Equal(2m, r.AllocatedQuantity); Assert.Equal(180m, r.BaseAmount); Assert.Equal(180m, r.ShelfLifeDiscountAmount); Assert.Equal(0m, r.FinalAmount); Assert.Equal(0m, Assert.Single(r.Parts).FinalNetUnitPrice); f.ReadOnly("FindOrderIdForLineAsync", "FindOrderPriceAsync");
    }
}
