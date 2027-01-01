using static FSCM.UnitTests.AllocationRuns.AllocationLookupFixture;
namespace FSCM.UnitTests.AllocationRuns;

[Trait("ProductionMethod", "AllocationRunResultService.GetByOrderAsync(Guid salesOrderId, CancellationToken cancellationToken)")]
public sealed class AllocationRunResultLookupTests
{
    [Fact, Trait("CaseId", "RUN-RESULT-01"), Trait("Classification", "N")]
    public async Task Fulfilled_order_totals_split_prices_and_exposes_reserved_stock_without_priority_replay()
    {
        using var f = new AllocationLookupFixture(); f.Parts.Clear(); f.Parts.Add(new(f.Price(f.Lines[0], 1), "B-01"));
        var other = f.Price(f.Lines[0], 1, 90, 25); other.BatchId = Guid.NewGuid(); other.BatchExpiresAt = At.AddDays(5); other.RemainingShelfLifePercent = 50; other.ShelfLifeDiscountTierId = Guid.NewGuid(); f.Parts.Add(new(other, "B-02")); f.Publish();
        var r = await f.Result(); Assert.Equal(OrderId, r.SalesOrderId); Assert.Equal("DH-01", r.OrderCode);
        Assert.Equal(f.Run.Id, r.AllocationRunId); Assert.Equal("ALT-01", r.RunCode); Assert.Equal(new DateOnly(2027, 1, 11), r.BusinessDate);
        Assert.Equal(At.AddHours(-1), r.CutoffAt); Assert.Equal(At.AddMinutes(1), r.ApprovedAt); Assert.Equal(2, r.PlanVersionNumber);
        Assert.True(r.IsFulfilled); Assert.True(r.HasReservedStock); Assert.False(r.CanResubmitKeepingPriority); Assert.Null(r.ShortageReason);
        Assert.Equal(145m, r.FinalAmount); var line = Assert.Single(r.Lines); Assert.Equal(145m, line.FinalAmount);
        Assert.Equal(0m, line.ShortageQuantity); Assert.Equal("Allocated", line.Outcome); f.ReadOnly("FindOrderRunResultAsync");
    }
    [Fact, Trait("CaseId", "RUN-RESULT-02"), Trait("Classification", "N")]
    public async Task Short_order_preserves_trace_outcome_and_reason_without_claiming_a_reservation()
    {
        using var f = new AllocationLookupFixture(); f.Order.Status = "Short"; f.Order.ShortageReason = "Cannot fill order";
        var shortLine = f.AddLine(2, 1); shortLine.AllocatedQuantity = 0;
        f.Traces[1].Outcome = "Short"; f.Traces[1].DrawnQuantity = 0; f.Traces[1].ShortageQuantity = 1;
        f.Lines[0].AllocatedQuantity = 0; f.Parts.Clear(); f.Traces[0].Outcome = "Released"; f.Traces[0].Note = "Released after another line was short";
        f.Traces[0].DrawnQuantity = 2; f.Publish();
        var r = await f.Result(); Assert.False(r.IsFulfilled); Assert.False(r.HasReservedStock); Assert.False(r.CanResubmitKeepingPriority);
        Assert.Equal("Cannot fill order", r.ShortageReason); Assert.Equal(0m, r.FinalAmount);
        Assert.Equal(2, r.Lines.Count); var line = r.Lines.First(); Assert.Equal("Released", line.Outcome); Assert.Equal("Released after another line was short", line.Reason);
        Assert.Equal(2m, line.ShortageQuantity); f.ReadOnly("FindOrderRunResultAsync");
    }
    [Fact, Trait("CaseId", "RUN-RESULT-03"), Trait("Classification", "N")]
    public async Task Line_number_sorting_keeps_prices_and_traces_correlated_by_line_identity()
    {
        using var f = new AllocationLookupFixture(); var second = f.AddLine(2, 3, 50, 5); f.Traces[1].Note = "Second line";
        f.Lines.Reverse(); f.Traces.Reverse(); f.Parts.Reverse(); f.Publish();
        var r = await f.Result(); Assert.Equal(new[] { 1, 2 }, r.Lines.Select(l => l.LineNumber));
        Assert.Equal(new[] { 160m, 135m }, r.Lines.Select(l => l.FinalAmount)); Assert.Equal(295m, r.FinalAmount);
        Assert.Equal(second.SalesOrderLineId, r.Lines.Last().SalesOrderLineId); Assert.Equal("Second line", r.Lines.Last().Reason); f.ReadOnly("FindOrderRunResultAsync");
    }
    [Fact, Trait("CaseId", "RUN-RESULT-04"), Trait("Classification", "N")]
    public async Task Legacy_fully_allocated_line_without_trace_uses_the_allocated_fallback()
    {
        using var f = new AllocationLookupFixture(); f.Traces.Clear(); f.Publish(); var line = Assert.Single((await f.Result()).Lines);
        Assert.Equal("Allocated", line.Outcome); Assert.Null(line.Reason); Assert.Equal(2m, line.AllocatedQuantity); Assert.Equal(0m, line.ShortageQuantity); Assert.Equal(160m, line.FinalAmount); f.ReadOnly("FindOrderRunResultAsync");
    }
    [Fact, Trait("CaseId", "RUN-RESULT-05"), Trait("Classification", "A")]
    public async Task Order_without_a_result_has_the_current_not_found_contract()
    { using var f = new AllocationLookupFixture(); f.Store.RunResultView = null; await Error(() => f.Result(), "not_found", "This order has no approved allocation result yet."); f.ReadOnly("FindOrderRunResultAsync"); }
    [Fact, Trait("CaseId", "RUN-RESULT-06"), Trait("Classification", "A")]
    public async Task Result_store_failure_is_preserved()
    { using var f = new AllocationLookupFixture(); f.Store.FailOn = "FindOrderRunResultAsync"; Assert.Same(f.Store.Failure, await Assert.ThrowsAsync<IOException>(() => f.Result())); f.ReadOnly("FindOrderRunResultAsync"); }
    [Fact, Trait("CaseId", "RUN-RESULT-07"), Trait("Classification", "A")]
    public async Task Cancelled_result_query_keeps_the_callers_token_and_does_not_write()
    { using var f = new AllocationLookupFixture(); f.Cancellation.Cancel(); var error = await Assert.ThrowsAnyAsync<OperationCanceledException>(() => f.Result()); Assert.Equal(f.Token, error.CancellationToken); f.ReadOnly("FindOrderRunResultAsync"); }
    [Fact, Trait("CaseId", "RUN-RESULT-08"), Trait("Classification", "B")]
    public async Task Legacy_zero_allocation_without_prices_or_trace_has_short_fallback_and_zero_total()
    {
        using var f = new AllocationLookupFixture(); f.Order.Status = "Short"; f.Lines[0].AllocatedQuantity = 0; f.Parts.Clear(); f.Traces.Clear(); f.Publish();
        var r = await f.Result(); var line = Assert.Single(r.Lines); Assert.Equal("Short", line.Outcome); Assert.Equal(2m, line.ShortageQuantity);
        Assert.Null(line.Reason); Assert.Equal(0m, line.FinalAmount); Assert.Equal(0m, r.FinalAmount); Assert.False(r.HasReservedStock); f.ReadOnly("FindOrderRunResultAsync");
    }
    [Fact, Trait("CaseId", "RUN-RESULT-09"), Trait("Classification", "B")]
    public async Task Missing_approval_timestamp_uses_the_stored_version_update_time()
    { using var f = new AllocationLookupFixture(); f.Version.ApprovedAt = null; var r = await f.Result(); Assert.Equal(At.AddMinutes(2), r.ApprovedAt); Assert.Equal(2, r.PlanVersionNumber); Assert.Equal(160m, r.FinalAmount); f.ReadOnly("FindOrderRunResultAsync"); }
    [Fact, Trait("CaseId", "RUN-RESULT-10"), Trait("Classification", "B")]
    public async Task Zero_priced_fulfilled_order_is_still_fulfilled_and_reserved()
    {
        using var f = new AllocationLookupFixture(); var p = f.Parts[0].Price; p.ShelfLifeDiscountPerUnit = 90; p.DiscountValue = 90; p.FinalNetUnitPrice = 0; p.Amount = 0; f.Publish();
        var r = await f.Result(); Assert.Equal(0m, r.FinalAmount); Assert.True(r.IsFulfilled); Assert.True(r.HasReservedStock);
        Assert.Equal(2m, Assert.Single(r.Lines).AllocatedQuantity); Assert.Equal(0m, Assert.Single(r.Lines).ShortageQuantity); Assert.False(r.CanResubmitKeepingPriority); f.ReadOnly("FindOrderRunResultAsync");
    }
}
