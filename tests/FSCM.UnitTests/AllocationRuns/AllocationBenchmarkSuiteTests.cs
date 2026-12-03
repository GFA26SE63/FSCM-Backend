using FSCM.Application.Features.AllocationRuns;
using FSCM.Domain.Allocation;

namespace FSCM.UnitTests.AllocationRuns;

public sealed class AllocationBenchmarkSuiteTests
{
    private static readonly DateTimeOffset At=DateTimeOffset.Parse("2026-11-11T00:00:00Z");
    private static readonly Guid Product=Guid.NewGuid(),Retailer=Guid.NewGuid(),Wa=Guid.NewGuid(),Wb=Guid.NewGuid(),Wc=Guid.NewGuid();
    private static PlannerLine Line(decimal quantity,decimal mlor=.25m,Guid? product=null) => new(Guid.NewGuid(),product??Product,"SKU",1,quantity,720,mlor);
    private static PlannerOrder Order(int rank,params PlannerLine[] lines) => new(Guid.NewGuid(),$"ORDER-{rank}",Retailer,rank,null,lines);
    private static PlannerBatch Batch(string code,Guid warehouse,decimal quantity,int hours) => new(Guid.NewGuid(),code,warehouse,code,Product,At.AddHours(hours),quantity);
    private static BenchmarkScenario Scenario(IReadOnlyList<PlannerBatch> pool,IReadOnlyList<PlannerOrder> orders) => new("test",At,new(),pool,orders,
        [new(Wa,Retailer,new(2000,At,new(2026,11,11))),new(Wb,Retailer,new(4000,At,new(2026,11,11))),new(Wc,Retailer,new(6000,At,new(2026,11,11)))],
        new Dictionary<Guid,int> { [Product]=220 },[]);

    [Fact]
    [Trait("Report5Case", "UT-Allocation Engine + Benchmark-UTCID07")]
    public void Coverage_is_batch_coverage_and_can_split_warehouses_and_starve_the_next_order()
    {
        var fixture=Scenario([Batch("A-OLD",Wa,10,200),Batch("B-OLD",Wa,10,200),Batch("C-FRESH",Wb,15,400),Batch("D-FRESH",Wc,5,400)],
            [Order(1,Line(20)),Order(2,Line(15,.5m))]);
        var results=AllocationBenchmarkSuite.Run(fixture,[new("coverage",new(0,0,1)),new("FEFO",new(),true)],1);
        var greedy=results[0];var fefo=results[1];
        Assert.Equal(1,greedy.FulfilledOrders);Assert.Equal(1,greedy.SplitOrders);Assert.Equal(5,greedy.NearExpiryQuantity);
        Assert.Equal(2,fefo.FulfilledOrders);Assert.Equal(0,fefo.SplitOrders);Assert.Equal(20,fefo.NearExpiryQuantity);
        Assert.Equal(35,fefo.CommittedQuantity);Assert.False(greedy.Pareto);Assert.True(fefo.Pareto);
        Assert.NotNull(greedy.MedianMilliseconds);Assert.NotNull(greedy.ScoreTraceRows);
        Assert.Null(fefo.MedianMilliseconds);Assert.Null(fefo.ScoreTraceRows);
        Assert.True(greedy.FulfilledOrders < fefo.FulfilledOrders);
        Assert.True(greedy.NearExpiryQuantity < fefo.NearExpiryQuantity);
        Assert.True(greedy.RouteKilometers > 0);Assert.True(fefo.RouteKilometers > 0);
        Assert.True(greedy.WarehouseLegs > 0);Assert.True(fefo.WarehouseLegs > 0);
        Assert.Equal(new decimal[]{10,10,15,5},fixture.Pool.Select(b=>b.RemainingQuantity));
    }

    [Fact]
    public void Multi_line_failure_releases_the_pool_and_matches_the_production_planner()
    {
        var fixture=Scenario([Batch("ONLY",Wa,10,200)],
            [Order(1,Line(10),Line(1,product:Guid.NewGuid())),Order(2,Line(10))]);
        var profile=new BenchmarkProfile("weighted",new());
        var actual=Assert.Single(AllocationBenchmarkSuite.Run(fixture,[profile],1));
        var expected=new AllocationPlanner(new()).Plan(fixture.Orders,fixture.Pool,
            (wh,retailer)=>fixture.Routes.Single(r=>r.WarehouseId==wh && r.RetailerId==retailer).Route);
        Assert.Equal(expected.Fulfilled.Count(),actual.FulfilledOrders);
        Assert.Equal(1,actual.FulfilledOrders);Assert.Equal(10,actual.CommittedQuantity);Assert.Equal(11,actual.UnfulfilledDemand);
        Assert.Equal(10,actual.NearExpiryQuantity);Assert.Equal(1,actual.WarehouseLegs);Assert.Equal(2,actual.RouteKilometers);
    }

    [Fact]
    public void Fifo_uses_receipt_date_and_keeps_the_same_eligibility_and_rollback()
    {
        var olderReceipt = Batch("RECEIVED-FIRST", Wa, 10, 400) with { ReceivedAt = At.AddDays(-2) };
        var earlierExpiry = Batch("EXPIRES-FIRST", Wa, 10, 200) with { ReceivedAt = At.AddDays(-1) };
        var ineligible = Batch("BELOW-MLOR", Wa, 10, 100) with { ReceivedAt = At.AddDays(-3) };
        var pool = new[] { earlierExpiry, ineligible, olderReceipt };
        var orders = new[] { Order(1, Line(10), Line(1, product: Guid.NewGuid())), Order(2, Line(10)) };
        var planner = new AllocationPlanner(new AllocationEngine());
        PlannerRoute Route(Guid warehouse, Guid retailer) => new(2000, At, new(2026, 11, 11));

        var fifo = planner.Plan(orders, pool, Route, AllocationBatchOrder.Fifo);
        var weighted = planner.Plan(orders, pool, Route);

        Assert.Empty(fifo.Orders[0].Allocations);
        Assert.Equal(olderReceipt.BatchId, Assert.Single(fifo.Orders[1].Allocations).BatchId);
        Assert.Equal(earlierExpiry.BatchId, Assert.Single(weighted.Orders[1].Allocations).BatchId);
        Assert.Equal(10, fifo.RemainingPool[ineligible.BatchId]);
    }

    [Fact]
    public void Global_fefo_picks_earliest_expiry_and_nearest_fefo_exhausts_the_closest_warehouse_first()
    {
        var nearLater = Batch("NEAR-LATER", Wa, 6, 400);
        var nearEarlier = Batch("NEAR-EARLIER", Wa, 4, 320);
        var nearIneligible = Batch("NEAR-BELOW-MLOR", Wa, 25, 100);
        var farEarliest = Batch("FAR-EARLIEST", Wb, 20, 210);
        var pool = new[] { nearLater, farEarliest, nearEarlier, nearIneligible };
        var fixture = Scenario(pool, [Order(1, Line(13))]);
        var planner = new AllocationPlanner(new AllocationEngine());
        PlannerRoute? Route(Guid warehouse, Guid retailer) => fixture.Routes
            .Single(route => route.WarehouseId == warehouse && route.RetailerId == retailer).Route;

        var global = planner.Plan(fixture.Orders, pool, Route, AllocationBatchOrder.Fefo);
        var nearest = planner.Plan(fixture.Orders, pool, Route, AllocationBatchOrder.NearestWarehouseFefo);

        Assert.Equal(farEarliest.BatchId, Assert.Single(Assert.Single(global.Orders).Allocations).BatchId);
        Assert.Equal(new[] { nearEarlier.BatchId, nearLater.BatchId, farEarliest.BatchId },
            Assert.Single(nearest.Orders).Allocations.Select(draw => draw.BatchId));
        Assert.Equal(new[] { 4m, 6m, 3m }, Assert.Single(nearest.Orders).Allocations.Select(draw => draw.Quantity));
        Assert.Equal(25m, nearest.RemainingPool[nearIneligible.BatchId]);
    }

    [Fact]
    public void Comparison_replays_identical_inputs_and_reconciles_risk_and_stock()
    {
        var weights = new AllocationWeights();
        var request = new AllocationComparisonRequest(40, 42, 7, new(.5m, .3m, .2m), null, IncludeFefo: true);
        var report = AllocationComparison.Run(request, weights);
        var replay = AllocationComparison.Run(request, weights);

        Assert.Equal(report.OrderLines, replay.OrderLines);
        Assert.Equal(report.Stock, replay.Stock);
        Assert.Equal(report.Profiles[0].Metrics, report.Profiles.Single(p => p.Key == "trial").Metrics);
        Assert.Equal(report.Profiles.Select(p => p.Metrics), replay.Profiles.Select(p => p.Metrics));
        foreach (var profile in report.Profiles)
        {
            Assert.Equal(report.AtRiskStartingQuantity,
                profile.Metrics.AtRiskAllocatedQuantity + profile.Metrics.AtRiskRemainingQuantity);
            Assert.Equal(report.RequestedQuantity, profile.Metrics.AllocatedQuantity + profile.Metrics.UnfulfilledQuantity);
            Assert.Equal(report.Stock.Count,
                profile.Metrics.UntouchedBatches + profile.Metrics.DepletedBatches + profile.Metrics.PartialBatches);
            Assert.Equal(report.Stock.Sum(b => b.StartingQuantity),
                profile.Metrics.AllocatedQuantity + profile.Batches.Sum(b => b.RemainingQuantity));
        }
        var trial = AllocationComparison.Run(request with { Weights = new(0, 1, 0) }, weights);
        Assert.Equal(report.Profiles.Where(p => p.Key != "trial").Select(p => p.Metrics),
            trial.Profiles.Where(p => p.Key != "trial").Select(p => p.Metrics));
        Assert.NotEqual(report.Profiles[0].Metrics, trial.Profiles.Single(p => p.Key == "trial").Metrics);
    }

    [Fact]
    public void Transfer_received_after_new_stock_keeps_its_earlier_expiry_and_can_be_rescued()
    {
        var report = AllocationComparison.Run(new(1, 42, 10, null, null, "transfer", IncludeFefo: true), new());
        var stock = report.Stock.Where(batch => batch.Sku == "SKU-3").ToArray();
        var newStock = Assert.Single(stock, batch => batch.TransferredFrom is null);
        var movedStock = Assert.Single(stock, batch => batch.TransferredFrom is not null);
        Assert.Equal(newStock.WarehouseCode, movedStock.WarehouseCode);
        Assert.Equal("WH-4", movedStock.TransferredFrom);
        Assert.True(newStock.ReceivedAt < movedStock.ReceivedAt);
        Assert.Equal(30, newStock.ExpiresAt.Day);
        Assert.Equal(15, movedStock.ExpiresAt.Day);

        var current = report.Profiles[0];
        var fifo = report.Profiles[1];
        Assert.Equal(movedStock.BatchCode, Assert.Single(Assert.Single(current.Orders).Draws).BatchCode);
        Assert.Equal(newStock.BatchCode, Assert.Single(Assert.Single(fifo.Orders).Draws).BatchCode);
        Assert.Equal(24, current.Metrics.TransferredAllocatedQuantity);
        Assert.Equal(0, fifo.Metrics.TransferredAllocatedQuantity);
        Assert.Equal(24, fifo.Metrics.AtRiskRemainingQuantity - current.Metrics.AtRiskRemainingQuantity);
        Assert.Equal(current.Metrics.FulfilledOrders, fifo.Metrics.FulfilledOrders);
        Assert.All(report.Profiles.Where(p => p.Key is "fefo" or "nearestFefo"),
            p => Assert.Equal(movedStock.BatchCode, Assert.Single(Assert.Single(p.Orders).Draws).BatchCode));
    }

    [Fact]
    public void Stock_scenarios_vary_supply_without_changing_orders_with_the_same_seed()
    {
        var request = new AllocationComparisonRequest(40, 42, 7, null, null);
        var mixed = AllocationComparison.Run(request, new());
        var routine = AllocationComparison.Run(request with { Scenario = "routine" }, new());
        var shortage = AllocationComparison.Run(request with { Scenario = "shortage" }, new());
        Assert.Equal(mixed.OrderLines, routine.OrderLines);
        Assert.Equal(mixed.OrderLines, shortage.OrderLines);
        Assert.Equal(mixed.Stock.Select(batch => batch.StartingQuantity), routine.Stock.Select(batch => batch.StartingQuantity));
        Assert.True(shortage.Stock.Sum(batch => batch.StartingQuantity) < mixed.Stock.Sum(batch => batch.StartingQuantity));
        Assert.All(routine.Stock.GroupBy(batch => batch.Sku), sku => Assert.Equal(
            sku.OrderBy(batch => batch.ReceivedAt).Select(batch => batch.BatchCode),
            sku.OrderBy(batch => batch.ExpiresAt).Select(batch => batch.BatchCode)));
        Assert.Throws<ArgumentException>(() => AllocationComparison.Run(request with { Scenario = "invalid" }, new()));
    }

    [Fact]
    public void Imported_order_priority_follows_first_row_and_invalid_inputs_are_rejected()
    {
        var request = new AllocationComparisonRequest(null, 42, 7, null,
            [new("Z", "rt-1", "sku-1", 8), new("A", "RT-2", "SKU-1", 8), new("z", "RT-1", "SKU-2", 8)]);
        var report = AllocationComparison.Run(request, new());
        Assert.Equal(["Z", "A"], report.Profiles[0].Orders.Select(order => order.OrderCode));
        Assert.Equal(24, report.RequestedQuantity);
        Assert.Throws<ArgumentException>(() => AllocationComparison.Run(request with { Weights = new(.5m, .4m, .2m) }, new()));
        Assert.Throws<ArgumentException>(() => AllocationComparison.Run(request with { OrderCount = 5 }, new()));
        Assert.Throws<ArgumentException>(() => AllocationComparison.Run(request with
        {
            OrderLines = [new("Z", "RT-1", "SKU-1", 8), new("z", "RT-1", "SKU-1", 12)]
        }, new()));
    }

    [Fact]
    public void A_grid_changes_only_weights_and_rejects_an_invalid_step_or_radius_change()
    {
        var baseline=new AllocationWeights(MaximumDistanceMeters:30000);
        var profiles=AllocationBenchmarkSuite.Profiles(baseline,10);
        Assert.All(profiles,p=> { Assert.Equal(1,p.Weights.ShelfLife+p.Weights.Distance+p.Weights.Coverage);Assert.Equal(30000,p.Weights.MaximumDistanceMeters); });
        Assert.Contains(profiles,p=>p.Weights.ShelfLife==1 && p.Weights.Distance==0 && p.Weights.Coverage==0);
        Assert.Contains(profiles,p=>p.Weights.ShelfLife==0 && p.Weights.Distance==0 && p.Weights.Coverage==1);
        Assert.Throws<ArgumentException>(()=>AllocationBenchmarkSuite.Profiles(baseline,7));
        Assert.Throws<ArgumentException>(()=>AllocationBenchmarkSuite.Run(Scenario([Batch("B",Wa,10,200)],[Order(1,Line(1))]),[new("wrong-radius",baseline)],1));
    }
}
