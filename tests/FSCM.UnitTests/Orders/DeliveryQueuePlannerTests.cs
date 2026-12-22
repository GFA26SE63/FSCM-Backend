using FSCM.Application.Features.DeliveryWaves;
using FSCM.Domain.Allocation;

namespace FSCM.UnitTests.Orders;

public sealed class DeliveryQueuePlannerTests
{
    private static readonly Guid Product = Guid.NewGuid(), Warehouse = Guid.NewGuid();
    private static readonly DateOnly Today = new(2026, 12, 12);
    private static readonly DateTimeOffset Received = new(2026, 12, 12, 8, 0, 0, TimeSpan.FromHours(7));
    private static DeliverySupply Stock(decimal quantity) => new("stock", Product, Warehouse, quantity, Today, "Inventory");

    [Theory]
    [InlineData(25, 5, 3, 2, 15)]
    [InlineData(25, 20, 4, 2, 0)]
    public void Remaining_demand_deducts_DO_claims_and_both_cancellation_states(int ordered, int consumed,
        int cancelled, int proposed, int expected) =>
        Assert.Equal(expected, new DeliveryDemandBalance(ordered, consumed, cancelled, proposed).Remaining);

    private static DeliveryQueueOrder Order(int sequence, decimal quantity, DeliverySupply[] supply) =>
        new(Guid.Parse($"00000000-0000-0000-0000-{sequence:000000000000}"), Received.AddSeconds(sequence), $"SO-{sequence:000}",
            [new(Product, quantity)], supply);

    [Fact]
    public void Five_drafts_share_one_pool_in_server_receive_order_before_any_approval()
    {
        DeliverySupply[] supply = [Stock(30), new("tomorrow", Product, Warehouse, 40, Today.AddDays(1), "Production"),
            new("day2", Product, Warehouse, 30, Today.AddDays(2), "Production")];
        var orders = Enumerable.Range(1, 5).Select(i => Order(i, 20, supply)).Reverse().ToArray();
        var result = DeliveryQueuePlanner.Propose(orders, []);
        Assert.Equal(new decimal[] { 20, 10, 0, 0, 0 }, result.Select(x => x.Deliveries.Where(p => p.SourceKey == "stock").Sum(p => p.Quantity)));
        Assert.Equal(new decimal[] { 0, 10, 20, 10, 0 }, result.Select(x => x.Deliveries.Where(p => p.SourceKey == "tomorrow").Sum(p => p.Quantity)));
        Assert.Equal(new decimal[] { 0, 0, 0, 10, 20 }, result.Select(x => x.Deliveries.Where(p => p.SourceKey == "day2").Sum(p => p.Quantity)));
        Assert.Equal(100, result.Sum(x => x.Deliveries.Sum(p => p.Quantity)));
        Assert.Equal(new decimal[] { 30, 10, 0, 0, 0 },
            result.Select(x => x.Available.Single(s => s.Key == "stock").Quantity));
    }

    [Fact]
    public void New_day_order_cannot_take_earlier_orders_future_capacity()
    {
        DeliverySupply[] supply = [new("day2", Product, Warehouse, 30, Today.AddDays(2), "Production"),
            new("day3", Product, Warehouse, 20, Today.AddDays(3), "Production")];
        var old = Order(1, 30, supply); var next = Order(2, 20, supply) with { ReceivedAt = Received.AddDays(1) };
        var result = DeliveryQueuePlanner.Propose([next, old], []);
        Assert.Equal("day2", Assert.Single(result[0].Deliveries).SourceKey);
        Assert.Equal("day3", Assert.Single(result[1].Deliveries).SourceKey);
    }

    [Fact]
    public void Reduced_published_supply_preserves_older_priority_and_leaves_shortage_visible()
    {
        DeliverySupply[] supply = [new("production", Product, Warehouse, 60, Today.AddDays(1), "Production")];
        var result = DeliveryQueuePlanner.Propose([Order(2, 40, supply), Order(1, 60, supply)], []);
        Assert.Equal(60, Assert.Single(result[0].Deliveries).Quantity);
        Assert.Equal("Unscheduled", Assert.Single(result[1].Deliveries).SourceKind);
        Assert.Null(result[1].Deliveries[0].DeliveryDate);
    }

    [Fact]
    public void Materializing_DO_keeps_its_physical_stock_hold_until_real_reservation_commits()
    {
        var result = DeliveryQueuePlanner.Propose([Order(1, 30, [Stock(30)])], [new("stock", Product, 30, Warehouse)]);
        Assert.Equal("Unscheduled", Assert.Single(result[0].Deliveries).SourceKind);
    }

    [Fact]
    public void Actual_receipt_replaces_forecast_capacity_without_increasing_total_supply()
    {
        DeliverySupply[] supply = [Stock(40), new("production", Product, Warehouse, 60, Today.AddDays(1), "Production")];
        var result = DeliveryQueuePlanner.Propose([Order(1, 80, supply), Order(2, 30, supply)], []);
        Assert.Equal(40, result[0].Deliveries.Where(x => x.SourceKind == "Inventory").Sum(x => x.Quantity));
        Assert.Equal(10, result[1].Deliveries.Where(x => x.SourceKind == "Unscheduled").Sum(x => x.Quantity));
        Assert.Equal(100, result.Sum(x => x.Deliveries.Where(p => p.SourceKey != null).Sum(p => p.Quantity)));
    }

    [Fact]
    public void Stock_selection_uses_existing_FEFO_policy_instead_of_batch_identifier_order()
    {
        var early = Guid.Parse("ffffffff-ffff-ffff-ffff-ffffffffffff"); var late = Guid.Parse("00000000-0000-0000-0000-000000000001");
        var arrival = Received.AddHours(3);
        DeliverySupply Batch(Guid id, string code, int days) => new($"Inventory:{id}", Product, Warehouse, 10, Today, "Inventory")
        { Candidate = new(id, code, Warehouse, "WH", Received.AddDays(days), 10, 5000, arrival, Today) };
        var order = Order(1, 10, [Batch(late, "LATE", 60), Batch(early, "EARLY", 10)]) with
        { Demand = [new(Product, 10, "SKU", 90 * 24, 0.1m)] };
        var result = DeliveryQueuePlanner.Propose([order], []);
        Assert.Equal($"Inventory:{early}", Assert.Single(result[0].Deliveries).SourceKey);
        var compared = Assert.Single(result[0].Selections);
        Assert.Equal(10, compared.Quantity);
        Assert.Equal(2, compared.Scores.Count);
        Assert.Equal(early, Assert.Single(compared.Scores, s => s.Selected).BatchId);
        Assert.Equal(late, Assert.Single(compared.Scores, s => !s.Selected).BatchId);
    }

    [Fact]
    public void Discarded_manual_proposals_do_not_duplicate_scores_in_final_trace()
    {
        var source = Stock(10) with { Candidate = new(Guid.NewGuid(), "A", Warehouse, "WH",
            Received.AddDays(10), 10, 5000, Received.AddHours(3), Today) };
        DeliveryDemand line = new(Product, 10, "SKU", 90 * 24, 0.1m);
        var order = Order(1, 10, [source]) with { Demand = [line], ManualWaves = [
            new(Guid.NewGuid(), Warehouse, Today, [line with { Quantity = 5 }]),
            new(Guid.NewGuid(), Guid.NewGuid(), Today, [line with { Quantity = 5 }])] };
        var result = Assert.Single(DeliveryQueuePlanner.Propose([order], []));
        Assert.Equal(10, Assert.Single(result.Selections).Quantity);
        Assert.Null(Assert.Single(result.Deliveries).GroupId);
    }


    [Fact]
    public void Day_level_expired_stock_does_not_hide_a_valid_alternative_in_FEFO_selection()
    {
        var early = Guid.NewGuid(); var valid = Guid.NewGuid();
        DeliverySupply Batch(Guid id, int days, DateOnly through) => new($"Inventory:{id}", Product, Warehouse, 10, Today, "Inventory", through)
        { Candidate = new(id, id.ToString(), Warehouse, "WH", Received.AddDays(days), 10, 5000, Received.AddHours(3), Today) };
        var order = Order(1, 10, [Batch(early, 10, Today.AddDays(-1)), Batch(valid, 60, Today.AddDays(30))]) with
        { Demand = [new(Product, 10, "SKU", 90 * 24, 0.1m)] };
        var result = DeliveryQueuePlanner.Propose([order], []);
        Assert.Equal($"Inventory:{valid}", Assert.Single(result[0].Deliveries).SourceKey);
    }

    [Fact]
    public void Earliest_promised_day_is_a_lower_bound_and_does_not_reject_stock_with_later_ETA()
    {
        var id = Guid.NewGuid();
        var source = new DeliverySupply($"Inventory:{id}", Product, Warehouse, 10, Today.AddDays(1), "Inventory", Today.AddDays(20))
        { Candidate = new(id, "BATCH", Warehouse, "WH", Received.AddDays(60), 10, 5000, Received.AddDays(1), Today.AddDays(1)) };
        var order = Order(1, 10, [source]) with { NotBeforeDate = Today, Demand = [new(Product, 10, "SKU", 90 * 24, 0.1m)] };
        Assert.Equal("Inventory", Assert.Single(DeliveryQueuePlanner.Propose([order], [])[0].Deliveries).SourceKind);
    }

    [Fact]
    public void Feasible_manual_same_day_splits_survive_reconciliation_but_lost_sources_require_a_new_proposal()
    {
        var first = Guid.NewGuid(); var second = Guid.NewGuid();
        var date = Today.AddDays(2);
        var order = Order(1, 20, [Stock(20)]) with { ManualWaves = [new(first,Warehouse,date,[new(Product,10)]),new(second,Warehouse,date,[new(Product,10)])] };
        var retained = DeliveryQueuePlanner.Propose([order], [])[0].Deliveries;
        Assert.Equal(new Guid?[] { first,second }, retained.Select(x=>x.GroupId));
        Assert.All(retained,x=>Assert.Equal(date,x.DeliveryDate));
        var changed = DeliveryQueuePlanner.Propose([order with { Supply=[Stock(10)] }], [])[0].Deliveries;
        Assert.All(changed,x=>Assert.Null(x.GroupId));
        Assert.Equal(10,changed.Single(x=>x.SourceKind=="Unscheduled").Quantity);
    }

    [Fact]
    public void Partial_stock_does_not_wait_for_unknown_manufacturing()
    {
        var result = DeliveryQueuePlanner.Propose([Order(1, 100, [Stock(30)])], []);
        Assert.Equal(30, result[0].Deliveries.Single(x => x.SourceKind == "Inventory").Quantity);
        Assert.Equal(70, result[0].Deliveries.Single(x => x.SourceKind == "Unscheduled").Quantity);
    }

    [Fact]
    public void Explicit_unassigned_manual_remainder_stays_unassigned_until_staff_replans()
    {
        var scheduled = Guid.NewGuid(); var unassigned = Guid.NewGuid();
        var order = Order(1, 20, [Stock(20)]) with { ManualWaves = [
            new(scheduled, Warehouse, Today.AddDays(2), [new(Product, 5)]),
            new(unassigned, null, null, [new(Product, 15)])] };
        var result = DeliveryQueuePlanner.Propose([order], [])[0].Deliveries;
        Assert.Equal(5, result.Where(x => x.SourceKind == "Inventory").Sum(x => x.Quantity));
        var remainder = Assert.Single(result.Where(x => x.SourceKind == "Unscheduled"));
        Assert.Equal(15, remainder.Quantity); Assert.Equal(unassigned, remainder.GroupId);
    }
}
