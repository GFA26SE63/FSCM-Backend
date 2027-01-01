using FSCM.Domain.Allocation;
using FSCM.Application.Features.AllocationRuns;

namespace FSCM.UnitTests.Allocation;

// Replaces legacy multi-Act/scenario assertions and shared mutable routing state.
// This target uses only immutable in-memory input and a deterministic pure domain
// calculation; it does not execute persistence, providers, or a service workflow.
[Trait("ProductionMethod", "AllocationEngine.Allocate(AllocationRequest request, IReadOnlyCollection<BatchCandidate> candidates, AllocationBatchOrder batchOrder = AllocationBatchOrder.Weighted, IReadOnlyDictionary<Guid, DateTimeOffset>? receivedAt = null)")]
public sealed class AllocationEngineTests
{
    [Fact, Trait("CaseId", "ENGINE-ALLOCATE-01"), Trait("Classification", "N")]
    public void Weighted_selection_recomputes_coverage_after_each_draw()
    {
        var first = Batch("B-1", 6m) with { ExpiresAt = Arrival.AddHours(40), DistanceMeters = 10000m };
        var second = Batch("B-2", 4m) with { ExpiresAt = Arrival.AddHours(60), DistanceMeters = 0m };
        var result = new AllocationEngine().Allocate(Request(), [second, first]);
        Assert.True(result.IsFullyAllocated); Assert.Equal(0m, result.ShortageQuantity);
        Assert.Equal(20m, result.RequiredShelfLifeHours);
        Assert.Collection(result.Allocations,
            row => Decision(row, first, 6m, 1, 0.645m),
            row => Decision(row, second, 4m, 2, 0.75m));
        Assert.Equal(3, result.ScoreTrace.Count);
        var reranked = Assert.Single(result.ScoreTrace, r => r.Iteration == 2);
        Assert.Equal(second.BatchId, reranked.BatchId); Assert.Equal(4m, reranked.RemainingDemand);
        Assert.Equal(1m, reranked.CoverageScore); Assert.True(reranked.Selected); Assert.Equal(4m, reranked.SelectedQuantity);
    }

    [Fact, Trait("CaseId", "ENGINE-ALLOCATE-02"), Trait("Classification", "N")]
    public void Fifo_uses_the_receipt_timestamp_instead_of_expiry()
    {
        var old = Batch("OLD", 10m) with { ExpiresAt = Arrival.AddHours(80) };
        var recent = Batch("NEW", 10m) with { ExpiresAt = Arrival.AddHours(30) };
        var received = new Dictionary<Guid, DateTimeOffset> { [old.BatchId] = Arrival.AddDays(-3), [recent.BatchId] = Arrival.AddDays(-1) };
        var result = new AllocationEngine().Allocate(Request(), [recent, old], AllocationBatchOrder.Fifo, received);
        Assert.True(result.IsFullyAllocated); Decision(Assert.Single(result.Allocations), old, 10m, 1, 0m);
        Assert.Empty(result.ScoreTrace);
    }

    [Fact, Trait("CaseId", "ENGINE-ALLOCATE-03"), Trait("Classification", "N")]
    public void Fefo_selects_the_earliest_eligible_expiry_before_distance()
    {
        var older = Batch("OLDER", 10m) with { ExpiresAt = Arrival.AddHours(30), DistanceMeters = 19000m };
        var nearer = Batch("NEAR", 10m) with { ExpiresAt = Arrival.AddHours(80), DistanceMeters = 0m };
        var result = new AllocationEngine().Allocate(Request(), [nearer, older], AllocationBatchOrder.Fefo);
        Assert.True(result.IsFullyAllocated); Decision(Assert.Single(result.Allocations), older, 10m, 1, 0m);
        Assert.Empty(result.ScoreTrace);
    }

    [Fact, Trait("CaseId", "ENGINE-ALLOCATE-04"), Trait("Classification", "N")]
    public void Nearest_warehouse_order_selects_distance_before_expiry()
    {
        var older = Batch("OLDER", 10m) with { ExpiresAt = Arrival.AddHours(30), DistanceMeters = 19000m };
        var nearer = Batch("NEAR", 10m) with { ExpiresAt = Arrival.AddHours(80), DistanceMeters = 0m };
        var result = new AllocationEngine().Allocate(Request(), [older, nearer], AllocationBatchOrder.NearestWarehouseFefo);
        Assert.True(result.IsFullyAllocated); Decision(Assert.Single(result.Allocations), nearer, 10m, 1, 0m);
        Assert.Empty(result.ScoreTrace);
    }

    [Fact, Trait("CaseId", "ENGINE-ALLOCATE-05"), Trait("Classification", "A")]
    public void Insufficient_stock_returns_no_partial_allocation_to_commit()
    {
        var batch = Batch("ONLY", 9m);
        var result = new AllocationEngine().Allocate(Request(), [batch]);
        Assert.False(result.IsFullyAllocated); Assert.Empty(result.Allocations); Assert.Equal(1m, result.ShortageQuantity);
        var attempt = Assert.Single(result.ScoreTrace); Assert.True(attempt.Selected); Assert.Equal(9m, attempt.SelectedQuantity);
        Assert.Equal(9m, batch.AvailableQuantity);
    }

    [Fact, Trait("CaseId", "ENGINE-ALLOCATE-06"), Trait("Classification", "A")]
    public void An_arrival_instant_without_its_calendar_date_is_rejected()
    {
        var batch = Batch("INVALID", 10m) with { EstimatedArrivalDate = null };
        var error = Assert.Throws<ArgumentException>(() => new AllocationEngine().Allocate(Request(), [batch]));
        Assert.Equal("candidate", error.ParamName);
        Assert.StartsWith("Arrival instant and calendar date must be supplied together.", error.Message);
    }

    [Fact, Trait("CaseId", "ENGINE-ALLOCATE-07"), Trait("Classification", "A")]
    public void An_mlor_ratio_equal_to_one_is_outside_the_allowed_open_interval()
    {
        var error = Assert.Throws<ArgumentOutOfRangeException>(() => new AllocationEngine().Allocate(Request() with { MlorRatio = 1m }, []));
        Assert.Equal("request", error.ParamName); Assert.StartsWith("MLOR ratio must be between zero and one.", error.Message);
    }

    [Fact, Trait("CaseId", "ENGINE-ALLOCATE-08"), Trait("Classification", "B")]
    public void Exactly_the_absolute_minimum_life_is_eligible_when_stronger_than_the_ratio()
    {
        var batch = Batch("EXACT", 10m) with { ExpiresAt = Arrival.AddHours(30) };
        var result = new AllocationEngine().Allocate(Request() with { MinimumLifeHours = 30 }, [batch]);
        Assert.True(result.IsFullyAllocated); Assert.Equal(30m, result.RequiredShelfLifeHours);
        Assert.Equal(batch.BatchId, Assert.Single(result.Allocations).BatchId);
        Assert.Equal(30m, Assert.Single(result.Allocations).RemainingShelfLifeHours);
    }

    [Fact, Trait("CaseId", "ENGINE-ALLOCATE-09"), Trait("Classification", "B")]
    public void One_tick_below_the_required_life_cannot_be_allocated()
    {
        var batch = Batch("UNDER", 10m) with { ExpiresAt = Arrival.AddHours(30).AddTicks(-1) };
        var result = new AllocationEngine().Allocate(Request() with { MinimumLifeHours = 30 }, [batch]);
        Assert.False(result.IsFullyAllocated); Assert.Empty(result.Allocations); Assert.Empty(result.ScoreTrace);
        Assert.Equal(10m, result.ShortageQuantity);
        var rejected = Assert.Single(result.FilterTrace, r => !r.Passed);
        Assert.Equal(batch.BatchId, rejected.BatchId); Assert.Equal(AllocationFilterStage.Delivery, rejected.Stage);
        Assert.Equal(AllocationFilterReason.BelowMlor, rejected.Reason); Assert.Equal(30m, rejected.RequiredShelfLifeHours);
    }

    [Fact, Trait("CaseId", "ENGINE-ALLOCATE-10"), Trait("Classification", "B")]
    public void Exactly_the_configured_service_radius_is_eligible()
    {
        var batch = Batch("RADIUS", 10m) with { DistanceMeters = 20000m };
        var result = new AllocationEngine().Allocate(Request(), [batch]);
        Assert.True(result.IsFullyAllocated); Assert.Equal(batch.BatchId, Assert.Single(result.Allocations).BatchId);
        var gate = Assert.Single(result.FilterTrace, r => r.Stage == AllocationFilterStage.Distance);
        Assert.True(gate.Passed); Assert.Equal(AllocationFilterReason.Eligible, gate.Reason); Assert.Equal(20000m, gate.DistanceMeters);
    }

    private static readonly DateTimeOffset Arrival = new(2027, 1, 10, 3, 0, 0, TimeSpan.Zero);
    private static AllocationRequest Request() => new("SKU-A", 10m, 100, 0.2m, null);
    private static BatchCandidate Batch(string code, decimal quantity) => new(Guid.NewGuid(), code,
        Guid.NewGuid(), "WH-001", Arrival.AddHours(50), quantity, 1000m, Arrival, new(2027, 1, 10));
    private static void Decision(AllocationDecision result, BatchCandidate batch, decimal quantity, int sequence, decimal score)
    {
        Assert.Equal(batch.BatchId, result.BatchId); Assert.Equal(batch.BatchCode, result.BatchCode);
        Assert.Equal(batch.WarehouseId, result.WarehouseId); Assert.Equal(batch.WarehouseCode, result.WarehouseCode);
        Assert.Equal(quantity, result.Quantity); Assert.Equal(sequence, result.Sequence);
        Assert.Equal(batch.DistanceMeters, result.DistanceMeters); Assert.Equal(Arrival, result.EstimatedArrivalAt);
        Assert.Equal(score, result.WeightedScore);
    }
}
