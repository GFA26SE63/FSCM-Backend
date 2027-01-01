using FSCM.Domain.Allocation;
using FSCM.Application.Features.AllocationRuns;

namespace FSCM.UnitTests.AllocationRuns;

// Replaces legacy multi-Act/scenario assertions and shared mutable routing state.
// This target uses only immutable in-memory input and a deterministic pure domain
// calculation; it does not execute persistence, providers, or a service workflow.
[Trait("ProductionMethod", "AllocationPlanner.Plan(IReadOnlyList<PlannerOrder> orders, IReadOnlyCollection<PlannerBatch> pool, Func<Guid, Guid, PlannerRoute?> route, AllocationBatchOrder batchOrder = AllocationBatchOrder.Weighted)")]
public sealed class AllocationPlannerTests
{
    [Fact, Trait("CaseId", "PLANNER-PLAN-01"), Trait("Classification", "N")]
    public void Priority_rank_consumes_the_shared_pool_before_later_orders()
    {
        var stock = Batch(10m); var early = Order(1, Line(10m)); var late = Order(2, Line(10m));
        var result = new AllocationPlanner(new AllocationEngine()).Plan([late, early], [stock], Route);
        Assert.Equal(new[] { early.RunOrderId, late.RunOrderId }, result.Orders.Select(o => o.RunOrderId));
        Assert.True(result.Orders[0].IsFullyAllocated); Assert.False(result.Orders[1].IsFullyAllocated);
        var allocation = Assert.Single(result.Orders[0].Allocations);
        Assert.Equal(stock.BatchId, allocation.BatchId); Assert.Equal(10m, allocation.Quantity);
        Assert.Empty(result.Orders[1].Allocations); Assert.Equal(0m, result.RemainingPool[stock.BatchId]);
        Assert.Equal(10m, stock.RemainingQuantity);
    }

    [Fact, Trait("CaseId", "PLANNER-PLAN-02"), Trait("Classification", "N")]
    public void A_failed_order_releases_successful_earlier_lines_to_the_next_order()
    {
        var stock = Batch(10m); var missingProduct = Guid.NewGuid();
        var early = Order(1, Line(10m), Line(5m, 2) with { ProductId = missingProduct, Sku = "SKU-B" });
        var late = Order(2, Line(10m));
        var result = new AllocationPlanner(new AllocationEngine()).Plan([early, late], [stock], Route);
        var failed = result.Orders[0]; Assert.False(failed.IsFullyAllocated); Assert.Empty(failed.Allocations);
        Assert.Equal("Dòng 2 (SKU-B) thiếu 5 trên 5.", failed.ShortageReason);
        Assert.Equal(2, failed.LineResults.Count); Assert.True(failed.LineResults[0].Result.IsFullyAllocated);
        Assert.Equal(5m, failed.LineResults[1].Result.ShortageQuantity);
        Assert.True(result.Orders[1].IsFullyAllocated);
        Assert.Equal(stock.BatchId, Assert.Single(result.Orders[1].Allocations).BatchId);
        Assert.Equal(0m, result.RemainingPool[stock.BatchId]);
    }

    [Fact, Trait("CaseId", "PLANNER-PLAN-03"), Trait("Classification", "N")]
    public void One_line_can_draw_exact_fragments_from_multiple_warehouses()
    {
        var first = Batch(4m); var second = Batch(6m) with { BatchCode = "B-2", WarehouseCode = "WH-002" };
        var line = Line(10m); var order = Order(1, line);
        var result = new AllocationPlanner(new AllocationEngine()).Plan([order], [first, second], Route, AllocationBatchOrder.Fefo);
        var planned = Assert.Single(result.Orders); Assert.True(planned.IsFullyAllocated); Assert.Null(planned.ShortageReason);
        Assert.Collection(planned.Allocations,
            row => { Assert.Equal(first.BatchId, row.BatchId); Assert.Equal(first.WarehouseId, row.WarehouseId);
                Assert.Equal(line.RunLineId, row.RunLineId); Assert.Equal(4m, row.Quantity); Assert.Equal(1, row.Sequence); },
            row => { Assert.Equal(second.BatchId, row.BatchId); Assert.Equal(second.WarehouseId, row.WarehouseId);
                Assert.Equal(line.RunLineId, row.RunLineId); Assert.Equal(6m, row.Quantity); Assert.Equal(2, row.Sequence); });
        Assert.Equal(0m, result.RemainingPool[first.BatchId]); Assert.Equal(0m, result.RemainingPool[second.BatchId]);
    }

    [Fact, Trait("CaseId", "PLANNER-PLAN-04"), Trait("Classification", "N")]
    public void Equal_priority_ranks_preserve_the_snapshot_queue_order()
    {
        var stock = Batch(10m); var first = Order(1, Line(10m)); var second = Order(1, Line(10m));
        var result = new AllocationPlanner(new AllocationEngine()).Plan([first, second], [stock], Route);
        Assert.Equal(new[] { first.RunOrderId, second.RunOrderId }, result.Orders.Select(o => o.RunOrderId));
        Assert.True(result.Orders[0].IsFullyAllocated); Assert.False(result.Orders[1].IsFullyAllocated);
        Assert.Equal(10m, Assert.Single(result.Orders[0].Allocations).Quantity);
        Assert.Empty(result.Orders[1].Allocations); Assert.Equal(0m, result.RemainingPool[stock.BatchId]);
    }

    [Fact, Trait("CaseId", "PLANNER-PLAN-05"), Trait("Classification", "A")]
    public void Fifo_requires_receipt_timestamps_before_planning_any_order()
    {
        var error = Assert.Throws<ArgumentException>(() => new AllocationPlanner(new AllocationEngine()).Plan(
            [Order(1, Line(10m))], [Batch(10m)], Route, AllocationBatchOrder.Fifo));
        Assert.Equal("pool", error.ParamName); Assert.StartsWith("FIFO requires a receipt timestamp for every batch.", error.Message);
    }

    [Fact, Trait("CaseId", "PLANNER-PLAN-06"), Trait("Classification", "A")]
    public void Duplicate_batch_identity_cannot_create_two_independent_pool_balances()
    {
        var stock = Batch(10m);
        Assert.Throws<ArgumentException>(() => new AllocationPlanner(new AllocationEngine()).Plan(
            [Order(1, Line(10m))], [stock, stock with { BatchCode = "COPY" }], Route));
        Assert.Equal(10m, stock.RemainingQuantity);
    }

    [Fact, Trait("CaseId", "PLANNER-PLAN-07"), Trait("Classification", "A")]
    public void An_unreachable_warehouse_cannot_fulfil_an_order()
    {
        var stock = Batch(10m); var order = Order(1, Line(10m)); var calls = new List<(Guid, Guid)>();
        var result = new AllocationPlanner(new AllocationEngine()).Plan([order], [stock],
            (warehouse, retailer) => { calls.Add((warehouse, retailer)); return null; });
        var failed = Assert.Single(result.Orders); Assert.False(failed.IsFullyAllocated); Assert.Empty(failed.Allocations);
        Assert.Equal(10m, result.RemainingPool[stock.BatchId]);
        Assert.Equal((stock.WarehouseId, order.RetailerId), Assert.Single(calls));
        Assert.Contains(Assert.Single(failed.LineResults).Result.FilterTrace, row =>
            row.BatchId == stock.BatchId && row.Reason == AllocationFilterReason.RouteUnavailable && !row.Passed);
    }

    [Fact, Trait("CaseId", "PLANNER-PLAN-08"), Trait("Classification", "B")]
    public void No_orders_leaves_the_pool_unchanged_and_never_routes()
    {
        var stock = Batch(10m); var calls = 0;
        var result = new AllocationPlanner(new AllocationEngine()).Plan([], [stock],
            (warehouse, retailer) => { calls++; return Route(warehouse, retailer); });
        Assert.Empty(result.Orders); Assert.Equal(10m, Assert.Single(result.RemainingPool).Value); Assert.Equal(0, calls);
    }

    [Fact, Trait("CaseId", "PLANNER-PLAN-09"), Trait("Classification", "B")]
    public void An_empty_pool_keeps_a_precise_shortage_trace()
    {
        var order = Order(1, Line(10m));
        var result = new AllocationPlanner(new AllocationEngine()).Plan([order], [], Route);
        var failed = Assert.Single(result.Orders); Assert.Equal(order.RunOrderId, failed.RunOrderId);
        Assert.False(failed.IsFullyAllocated); Assert.Empty(failed.Allocations); Assert.Empty(result.RemainingPool);
        Assert.Equal("Dòng 1 (SKU-A) thiếu 10 trên 10.", failed.ShortageReason);
        Assert.Equal(10m, Assert.Single(failed.LineResults).Result.ShortageQuantity);
    }

    [Fact, Trait("CaseId", "PLANNER-PLAN-10"), Trait("Classification", "B")]
    public void An_exact_quantity_draw_fulfils_the_order_without_a_negative_pool()
    {
        var stock = Batch(0.5m); var line = Line(0.5m);
        var result = new AllocationPlanner(new AllocationEngine()).Plan([Order(1, line)], [stock], Route);
        var planned = Assert.Single(result.Orders); Assert.True(planned.IsFullyAllocated);
        var allocation = Assert.Single(planned.Allocations);
        Assert.Equal(0.5m, allocation.Quantity); Assert.Equal(line.RunLineId, allocation.RunLineId);
        Assert.Equal(stock.BatchId, allocation.BatchId); Assert.Equal(0m, result.RemainingPool[stock.BatchId]);
    }

    private static readonly DateTimeOffset Arrival = new(2027, 1, 10, 3, 0, 0, TimeSpan.Zero);
    private static readonly Guid Product = Guid.Parse("51000000-0000-0000-0000-000000000001");
    private static PlannerLine Line(decimal quantity, int number = 1) => new(Guid.NewGuid(), Product, "SKU-A", number, quantity, 100, 0.2m);
    private static PlannerOrder Order(int rank, params PlannerLine[] lines) => new(Guid.NewGuid(), "DH-" + rank, Guid.NewGuid(), rank, null, lines);
    private static PlannerBatch Batch(decimal quantity) => new(Guid.NewGuid(), "B-1", Guid.NewGuid(), "WH-001", Product, Arrival.AddHours(50), quantity);
    private static PlannerRoute? Route(Guid warehouse, Guid retailer) => new(1000m, Arrival, new(2027, 1, 10));
}
