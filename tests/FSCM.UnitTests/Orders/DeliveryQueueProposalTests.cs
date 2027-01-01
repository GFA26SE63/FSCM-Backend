using FSCM.Application.Features.DeliveryWaves;
namespace FSCM.UnitTests.Orders;

[Trait("ProductionMethod", "DeliveryQueuePlanner.Propose(IReadOnlyCollection<DeliveryQueueOrder> orders, IReadOnlyCollection<DeliveryCommitment> protectedClaims, AllocationWeights? weights = null)")]
public sealed class DeliveryQueueProposalTests
{
    private static readonly Guid Product = Guid.Parse("c7000000-0000-0000-0000-000000000001");
    private static readonly Guid Warehouse = Guid.Parse("c7000000-0000-0000-0000-000000000002");
    private static readonly Guid First = Guid.Parse("c7000000-0000-0000-0000-000000000003");
    private static readonly Guid Second = Guid.Parse("c7000000-0000-0000-0000-000000000004");
    private static readonly Guid Wave = Guid.Parse("c7000000-0000-0000-0000-000000000005");
    private static readonly DateOnly Day = new(2027, 1, 11);
    private static readonly DateTimeOffset At = new(2027, 1, 11, 3, 0, 0, TimeSpan.Zero);
    private static DeliverySupply Stock(decimal quantity = 5) => new("batch-01", Product, Warehouse, quantity, Day, "Inventory") { SourceVersion = 3 };
    // Legacy candidates without scoring attributes take the implementation's direct inventory branch.
    private static DeliveryQueueOrder Order(Guid? id = null, decimal quantity = 3, decimal stock = 5)
        => new(id ?? First, At, "SO-01", [new(Product, quantity)], [Stock(stock)]);
    private static void Delivery(ProposedDelivery row, decimal quantity, Guid? group = null, DateOnly? date = null)
        => Assert.Equal(new ProposedDelivery(Product, quantity, "batch-01", Warehouse, date ?? Day, "Inventory") { SourceVersion = 3, GroupId = group }, row);
    [Fact, Trait("CaseId", "QUEUE-PROPOSE-01"), Trait("Classification", "N")]
    public void Earlier_received_order_consumes_shared_stock_before_later_order()
    {
        var first = Order(); var second = Order(Second) with { ReceivedAt = At.AddSeconds(1), OrderCode = "SO-02" };
        var result = DeliveryQueuePlanner.Propose([second, first], []); Assert.Equal(new[] { First, Second }, result.Select(x => x.SalesOrderId));
        Delivery(Assert.Single(result[0].Deliveries), 3); Assert.Equal(5, Assert.Single(result[0].Available).Quantity);
        Assert.Collection(result[1].Deliveries, d => Delivery(d, 2), d => Assert.Equal(new ProposedDelivery(Product, 1, null, null, null, "Unscheduled"), d));
        Assert.Equal(2, Assert.Single(result[1].Available).Quantity); Assert.All(result, x => Assert.Empty(x.Selections)); Assert.Equal(5, Assert.Single(first.Supply).Quantity);
    }
    [Fact, Trait("CaseId", "QUEUE-PROPOSE-02"), Trait("Classification", "N")]
    public void Scored_inventory_selection_uses_shelf_life_policy_instead_of_source_input_order()
    {
        var earlyId = Guid.Parse("c7000000-0000-0000-0000-000000000007"); var lateId = Guid.Parse("c7000000-0000-0000-0000-000000000006");
        var early = Stock() with { Key = "early", UsableThroughDate = new(2027, 1, 13), Candidate = new(earlyId, "EARLY", Warehouse, "WH-01", At.AddHours(51), 5, 5000, At.AddHours(3), Day) };
        var late = Stock() with { Key = "late", UsableThroughDate = new(2027, 1, 19), Candidate = new(lateId, "LATE", Warehouse, "WH-01", At.AddHours(195), 5, 5000, At.AddHours(3), Day) };
        var order = Order() with { Demand = [new(Product, 3, "SKU001", 240, .1m)], Supply = [late, early] };
        var result = Assert.Single(DeliveryQueuePlanner.Propose([order], [])); Assert.Equal(First, result.SalesOrderId);
        Assert.Equal(new ProposedDelivery(Product, 3, "early", Warehouse, Day, "Inventory") { SourceVersion = 3 }, Assert.Single(result.Deliveries));
        var selection = Assert.Single(result.Selections); Assert.Equal(Product, selection.ProductId); Assert.Equal(3, selection.Quantity);
        Assert.Collection(selection.Scores,
            score => { Assert.Equal(earlyId, score.BatchId); Assert.True(score.Selected); Assert.Equal(1, score.Iteration); Assert.Equal(1, score.Rank); Assert.Equal(3, score.RemainingDemand); Assert.Equal(3, score.SelectedQuantity); Assert.Equal(.888889m, score.ShelfLifeScore); Assert.Equal(.75m, score.DistanceScore); Assert.Equal(1m, score.CoverageScore); Assert.Equal(.869444m, score.WeightedScore); },
            score => { Assert.Equal(lateId, score.BatchId); Assert.False(score.Selected); Assert.Equal(1, score.Iteration); Assert.Equal(2, score.Rank); Assert.Equal(0, score.SelectedQuantity); Assert.Equal(.222222m, score.ShelfLifeScore); Assert.Equal(.536111m, score.WeightedScore); });
    }
    [Fact, Trait("CaseId", "QUEUE-PROPOSE-03"), Trait("Classification", "N")]
    public void Protected_claims_reduce_available_stock_before_draft_planning()
    {
        var result = Assert.Single(DeliveryQueuePlanner.Propose([Order()], [new("batch-01", Product, 2, Warehouse)]));
        Assert.Equal(First, result.SalesOrderId); Assert.Equal(3, Assert.Single(result.Available).Quantity); Delivery(Assert.Single(result.Deliveries), 3); Assert.Empty(result.Selections);
    }
    [Fact, Trait("CaseId", "QUEUE-PROPOSE-04"), Trait("Classification", "N")]
    public void Feasible_manual_wave_keeps_its_group_identity()
    {
        var order = Order() with { ManualWaves = [new(Wave, Warehouse, Day, [new(Product, 3)])] };
        var result = Assert.Single(DeliveryQueuePlanner.Propose([order], [])); Delivery(Assert.Single(result.Deliveries), 3, Wave); Assert.Equal(5, Assert.Single(result.Available).Quantity); Assert.Empty(result.Selections);
    }
    [Fact, Trait("CaseId", "QUEUE-PROPOSE-05"), Trait("Classification", "A")]
    public void Duplicate_demand_order_identity_is_rejected_before_planning()
    { var error = Assert.Throws<ArgumentException>(() => DeliveryQueuePlanner.Propose([Order(), Order()], [])); Assert.Equal("orders", error.ParamName); Assert.StartsWith("Each demand order must occur once.", error.Message); }
    [Fact, Trait("CaseId", "QUEUE-PROPOSE-06"), Trait("Classification", "A")]
    public void Manual_wave_with_lost_warehouse_source_falls_back_to_a_new_ungrouped_proposal()
    {
        var order = Order() with { ManualWaves = [new(Wave, Second, Day, [new(Product, 3)])] };
        var result = Assert.Single(DeliveryQueuePlanner.Propose([order], [])); Delivery(Assert.Single(result.Deliveries), 3); Assert.Empty(result.Selections); Assert.Equal(5, Assert.Single(result.Available).Quantity);
    }
    [Fact, Trait("CaseId", "QUEUE-PROPOSE-07"), Trait("Classification", "B")]
    public void Empty_queue_returns_no_plans() => Assert.Empty(DeliveryQueuePlanner.Propose([], []));
    [Fact, Trait("CaseId", "QUEUE-PROPOSE-08"), Trait("Classification", "B")]
    public void Demand_equal_to_supply_has_no_unscheduled_remainder()
    { var result = Assert.Single(DeliveryQueuePlanner.Propose([Order(quantity: 5)], [])); Delivery(Assert.Single(result.Deliveries), 5); Assert.Equal(5, Assert.Single(result.Available).Quantity); }
    [Fact, Trait("CaseId", "QUEUE-PROPOSE-09"), Trait("Classification", "B")]
    public void Fully_claimed_source_leaves_the_entire_new_order_unscheduled()
    {
        var result = Assert.Single(DeliveryQueuePlanner.Propose([Order()], [new("batch-01", Product, 5, Warehouse)])); Assert.Equal(0, Assert.Single(result.Available).Quantity);
        Assert.Equal(new ProposedDelivery(Product, 3, null, null, null, "Unscheduled"), Assert.Single(result.Deliveries)); Assert.Empty(result.Selections);
    }
    [Fact, Trait("CaseId", "QUEUE-PROPOSE-10"), Trait("Classification", "B")]
    public void Source_usable_through_the_promised_day_is_still_eligible()
    {
        var promised = new DateOnly(2027, 1, 12); var order = Order() with { NotBeforeDate = promised, Supply = [Stock() with { UsableThroughDate = promised }] };
        var result = Assert.Single(DeliveryQueuePlanner.Propose([order], [])); Delivery(Assert.Single(result.Deliveries), 3, date: promised); Assert.Empty(result.Selections);
    }
}
