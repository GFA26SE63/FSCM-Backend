using FSCM.Application.Features.AllocationRuns;
using FSCM.Domain.Entities;
using static FSCM.UnitTests.AllocationRuns.AllocationLookupFixture;
namespace FSCM.UnitTests.AllocationRuns;

[Trait("ProductionMethod", "AllocationTraceService.GetByOrderAsync(Guid salesOrderId, CancellationToken cancellationToken)")]
public sealed class AllocationTraceLookupTests
{
    private static AllocationTraceCandidate Candidate(AllocationLineTrace trace, Guid batch, string code, string stage, bool passed = true) => new()
    {
        Id = Guid.NewGuid(), AllocationLineTraceId = trace.Id, BatchId = batch, BatchCodeSnapshot = code,
        WarehouseId = WarehouseId, WarehouseCodeSnapshot = "WH-01", Stage = stage, Passed = passed,
        Reason = passed ? "Eligible" : stage == "Pool" ? "NoRemainingQuantity" : stage == "Distance" ? "OutsideServiceRadius" : "BelowMlor",
        EstimatedArrivalAt = stage == "Delivery" ? At.AddHours(1) : null,
        RemainingShelfLifeHours = stage == "Delivery" ? 215 : null, RequiredShelfLifeHours = stage == "Delivery" ? 60 : null
    };
    private static AllocationTraceScore Score(AllocationLineTrace trace, Guid batch, string code, int iteration = 1, int rank = 1, bool selected = true, decimal quantity = 2, decimal coverage = 1, decimal demand = 2) => new()
    {
        Id = Guid.NewGuid(), AllocationLineTraceId = trace.Id, BatchId = batch, BatchCodeSnapshot = code,
        WarehouseId = WarehouseId, WarehouseCodeSnapshot = "WH-01", Iteration = iteration, Rank = rank,
        RemainingDemand = iteration == 1 ? demand : 1, ShelfLifeScore = .138889m, DistanceScore = .5m, CoverageScore = coverage,
        WeightedScore = coverage == 1 ? .419444m : .319444m, Selected = selected, SelectedQuantity = quantity
    };
    private static AllocationLookupFixture Full()
    { var f = new AllocationLookupFixture(); SeedDetails(f); return f; }
    private static void SeedDetails(AllocationLookupFixture f)
    {
        for (var i = 0; i < f.TraceLines.Count; i++)
        {
            var row = f.TraceLines[i]; var trace = row.Trace;
            f.TraceLines[i] = row with { Candidates = [Candidate(trace, BatchId, "B-01", "Pool"), Candidate(trace, BatchId, "B-01", "Distance"), Candidate(trace, BatchId, "B-01", "Delivery")], Scores = [Score(trace, BatchId, "B-01", quantity: row.Line.OrderedQuantity, demand: row.Line.OrderedQuantity)] };
        }
        f.Publish();
    }
    [Fact, Trait("CaseId", "RUN-TRACE-01"), Trait("Classification", "N")]
    public async Task Trace_projects_frozen_line_policy_weights_candidates_and_scores()
    {
        using var f = Full(); var r = await f.Trace();
        Assert.Equal(OrderId, r.SalesOrderId); Assert.Equal("DH-01", r.OrderCode); Assert.Equal(f.Run.Id, r.AllocationRunId); Assert.Equal("ALT-01", r.RunCode);
        Assert.Equal(f.Version.Id, r.AllocationPlanVersionId); Assert.Equal(2, r.PlanVersionNumber); Assert.Equal("Approved", r.PlanVersionStatus); Assert.True(r.IsApproved);
        var line = Assert.Single(r.Lines); Assert.Equal(LineId, line.AllocationRunLineId); Assert.Equal(f.Lines[0].SalesOrderLineId, line.SalesOrderLineId);
        Assert.Equal("SKU-1", line.Sku); Assert.Equal("Allocated", line.Outcome); Assert.Equal(2m, line.OrderedQuantity); Assert.Equal(2m, line.DrawnQuantity); Assert.Equal(0m, line.ShortageQuantity);
        Assert.Equal("RetailerProduct", line.MlorSource); Assert.Equal(.25m, line.EffectiveMlorRatio); Assert.Equal(240, line.TotalShelfLifeHours); Assert.Equal(60m, line.RequiredShelfLifeHours);
        Assert.Equal(new TraceWeightsResult(.5m, .3m, .2m, 20000), line.Weights); Assert.Equal("Frozen decision", line.Note);
        Assert.Equal(new TraceCandidateResult(BatchId, "B-01", WarehouseId, "WH-01", "Delivery", true, "Eligible", At.AddHours(1), 215, 60), line.Candidates.Last());
        Assert.Equal(new TraceScoreResult(1, 1, BatchId, "B-01", WarehouseId, "WH-01", 2, .138889m, .5m, 1, .419444m, true, 2), Assert.Single(line.Scores));
        f.ReadOnly("FindOrderTraceAsync"); Assert.Equal(OrderId, Assert.Single(f.Store.LookupIds).Id);
    }
    [Fact, Trait("CaseId", "RUN-TRACE-02"), Trait("Classification", "N")]
    public async Task Unordered_trace_rows_are_projected_in_order_line_number_order()
    {
        using var f = Full(); f.AddLine(2, 1); SeedDetails(f); f.TraceLines.Reverse(); f.Publish();
        var r = await f.Trace(); Assert.Equal(new[] { 1, 2 }, r.Lines.Select(l => l.LineNumber)); Assert.Equal(new[] { "SKU-1", "SKU-2" }, r.Lines.Select(l => l.Sku)); f.ReadOnly("FindOrderTraceAsync");
    }
    [Fact, Trait("CaseId", "RUN-TRACE-03"), Trait("Classification", "N")]
    public async Task Candidates_follow_filter_stage_then_ordinal_batch_code_including_rejections()
    {
        using var f = Full(); var row = f.TraceLines[0]; var p = Guid.NewGuid(); var z = Guid.NewGuid(); var a = Guid.NewGuid();
        f.TraceLines[0] = row with { Candidates = [Candidate(row.Trace, BatchId, "D", "Delivery"), Candidate(row.Trace, a, "a", "Distance", false),
            Candidate(row.Trace, z, "Z", "Pool"), Candidate(row.Trace, p, "P", "Pool", false), Candidate(row.Trace, a, "a", "Pool"),
            Candidate(row.Trace, BatchId, "D", "Pool"), Candidate(row.Trace, BatchId, "D", "Distance"), Candidate(row.Trace, z, "Z", "Distance", false)],
            Scores = [Score(row.Trace, BatchId, "D")] }; f.Publish();
        var candidates = Assert.Single((await f.Trace()).Lines).Candidates;
        Assert.Equal(new[] { "Pool:D", "Pool:P", "Pool:Z", "Pool:a", "Distance:D", "Distance:Z", "Distance:a", "Delivery:D" }, candidates.Select(c => c.Stage + ":" + c.BatchCode));
        Assert.Equal(3, candidates.Count(c => !c.Passed)); Assert.Equal(new[] { "NoRemainingQuantity", "OutsideServiceRadius", "OutsideServiceRadius" }, candidates.Where(c => !c.Passed).Select(c => c.Reason)); f.ReadOnly("FindOrderTraceAsync");
    }
    [Fact, Trait("CaseId", "RUN-TRACE-04"), Trait("Classification", "N")]
    public async Task Scores_sort_by_iteration_then_rank_and_keep_losers_and_selected_quantities()
    {
        using var f = Full(); var row = f.TraceLines[0]; var second = Guid.NewGuid();
        var candidates = new[] { "Pool", "Distance", "Delivery" }.SelectMany(stage => new[] { Candidate(row.Trace, BatchId, "A", stage), Candidate(row.Trace, second, "B", stage) }).ToArray();
        f.TraceLines[0] = row with { Candidates = candidates, Scores = [Score(row.Trace, second, "B", 2, 1, true, 1), Score(row.Trace, second, "B", 1, 2, false, 0, coverage: .5m), Score(row.Trace, BatchId, "A", 1, 1, true, 1, coverage: .5m)] }; f.Publish();
        var scores = Assert.Single((await f.Trace()).Lines).Scores.ToArray(); Assert.Equal(new[] { (1, 1), (1, 2), (2, 1) }, scores.Select(s => (s.Iteration, s.Rank)));
        Assert.Equal(new[] { 2m, 2m, 1m }, scores.Select(s => s.RemainingDemand)); Assert.Equal(new[] { true, false, true }, scores.Select(s => s.Selected)); Assert.Equal(new[] { 1m, 0m, 1m }, scores.Select(s => s.SelectedQuantity)); f.ReadOnly("FindOrderTraceAsync");
    }
    [Fact, Trait("CaseId", "RUN-TRACE-05"), Trait("Classification", "N")]
    public async Task Awaiting_approval_trace_is_returned_with_its_actual_unapproved_status()
    { using var f = Full(); f.Version.Status = "AwaitingApproval"; f.Version.ApprovedAt = null; var r = await f.Trace(); Assert.False(r.IsApproved); Assert.Equal("AwaitingApproval", r.PlanVersionStatus); Assert.Equal(2, r.PlanVersionNumber); Assert.Equal("Allocated", Assert.Single(r.Lines).Outcome); f.ReadOnly("FindOrderTraceAsync"); }
    [Fact, Trait("CaseId", "RUN-TRACE-06"), Trait("Classification", "A")]
    public async Task Order_without_trace_is_not_found()
    { using var f = Full(); f.Store.TraceView = null; await Error(() => f.Trace(), "not_found", "This order has no allocation trace; it was never put through a run."); f.ReadOnly("FindOrderTraceAsync"); }
    [Fact, Trait("CaseId", "RUN-TRACE-07"), Trait("Classification", "A")]
    public async Task Trace_store_failure_is_preserved()
    { using var f = Full(); f.Store.FailOn = "FindOrderTraceAsync"; Assert.Same(f.Store.Failure, await Assert.ThrowsAsync<IOException>(() => f.Trace())); f.ReadOnly("FindOrderTraceAsync"); }
    [Fact, Trait("CaseId", "RUN-TRACE-08"), Trait("Classification", "A")]
    public async Task Trace_read_cancellation_keeps_the_callers_token()
    { using var f = Full(); f.Cancellation.Cancel(); var error = await Assert.ThrowsAnyAsync<OperationCanceledException>(() => f.Trace()); Assert.Equal(f.Token, error.CancellationToken); f.ReadOnly("FindOrderTraceAsync"); }
    [Fact, Trait("CaseId", "RUN-TRACE-09"), Trait("Classification", "B")]
    public async Task Empty_stock_pool_leaves_a_short_trace_without_candidates_or_scores()
    {
        using var f = new AllocationLookupFixture(); var t = f.Traces[0]; t.Outcome = "Short"; t.DrawnQuantity = 0; t.ShortageQuantity = 2; f.Lines[0].AllocatedQuantity = 0; f.Publish();
        var line = Assert.Single((await f.Trace()).Lines); Assert.Equal("Short", line.Outcome); Assert.Equal(0m, line.DrawnQuantity); Assert.Equal(2m, line.ShortageQuantity); Assert.Empty(line.Candidates); Assert.Empty(line.Scores); f.ReadOnly("FindOrderTraceAsync");
    }
    [Fact, Trait("CaseId", "RUN-TRACE-10"), Trait("Classification", "B")]
    public async Task All_candidates_rejected_in_pool_have_no_greedy_score_rows()
    {
        using var f = new AllocationLookupFixture(); var t = f.Traces[0]; t.Outcome = "Short"; t.DrawnQuantity = 0; t.ShortageQuantity = 2; f.Lines[0].AllocatedQuantity = 0;
        f.TraceLines[0] = f.TraceLines[0] with { Candidates = [Candidate(t, BatchId, "B-01", "Pool", false)] }; f.Publish();
        var line = Assert.Single((await f.Trace()).Lines); Assert.False(Assert.Single(line.Candidates).Passed); Assert.Equal("NoRemainingQuantity", Assert.Single(line.Candidates).Reason); Assert.Empty(line.Scores); Assert.Equal(2m, line.ShortageQuantity); f.ReadOnly("FindOrderTraceAsync");
    }
}
