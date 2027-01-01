using FSCM.Application.Features.DeliveryWaves;

namespace FSCM.UnitTests.Orders;

[Trait("ProductionMethod", "DeliveryWavePlanner.Propose(IReadOnlyCollection<DeliveryDemand> demand, IReadOnlyCollection<DeliverySupply> supply, IReadOnlyCollection<DeliveryCommitment> commitments, DateOnly? notBeforeDate = null)")]
public sealed class DeliveryWavePlannerTests
{
    private static readonly Guid Product = Guid.NewGuid();
    private static readonly Guid Warehouse = Guid.NewGuid();
    private static readonly DateOnly Today = new(2026, 12, 11);

    [Fact, Trait("CaseId", "DELIVERY-PROPOSE-01"), Trait("Classification", "N")]
    public void Splits_demand_between_eligible_stock_and_dated_production()
    {
        var plan = DeliveryWavePlanner.Propose([new(Product, 100)],
            [new("stock", Product, Warehouse, 40, Today, "Inventory"),
             new("production", Product, Warehouse, 60, Today.AddDays(3), "Production")], []);
        Assert.Equal(new decimal[] { 40, 60 }, plan.Select(x => x.Quantity));
        Assert.Equal(Today.AddDays(3), plan[1].DeliveryDate);
        Assert.All(plan, x => Assert.False(x.IsPriced));
        Assert.Equal(new[] { "stock", "production" }, plan.Select(x => x.SourceKey));
        Assert.All(plan, x => Assert.Equal((Product, (Guid?)Warehouse), (x.ProductId, x.WarehouseId)));
    }

    [Fact, Trait("CaseId", "DELIVERY-PROPOSE-02"), Trait("Classification", "N")]
    public void Subtracts_commitments_instead_of_promising_the_same_supply_twice()
    {
        var plan = DeliveryWavePlanner.Propose([new(Product, 100)],
            [new("production", Product, Warehouse, 100, Today.AddDays(3), "Production")],
            [new("production", Product, 70)]);
        Assert.Equal(30, plan.Single(x => x.SourceKey == "production").Quantity);
        Assert.Equal(70, plan.Single(x => x.SourceKey is null).Quantity);
        Assert.Null(plan.Single(x => x.SourceKey is null).DeliveryDate);
        Assert.Equal("Unscheduled", plan.Single(x => x.SourceKey is null).SourceKind);
        Assert.Equal(100m, plan.Sum(x => x.Quantity));
    }

    [Fact, Trait("CaseId", "DELIVERY-PROPOSE-03"), Trait("Classification", "N")]
    public void Unknown_readiness_does_not_create_a_delivery_promise()
    {
        var plan = DeliveryWavePlanner.Propose([new(Product, 10)],
            [new("production", Product, Warehouse, 100, null, "Production")], []);
        Assert.Null(Assert.Single(plan).SourceKey);
        Assert.Null(plan[0].DeliveryDate);
        Assert.Equal((10m, "Unscheduled", (Guid?)null), (plan[0].Quantity, plan[0].SourceKind, plan[0].WarehouseId));
    }

    [Fact, Trait("CaseId", "DELIVERY-PROPOSE-04"), Trait("Classification", "N")]
    public void Allocates_stock_before_future_production_and_never_exceeds_demand()
    {
        var plan = DeliveryWavePlanner.Propose([new(Product, 15)],
            [new("production", Product, Warehouse, 100, Today.AddDays(1), "Production"),
             new("stock", Product, Warehouse, 20, Today, "Inventory")], []);
        Assert.Equal("stock", Assert.Single(plan).SourceKey);
        Assert.Equal(15, plan[0].Quantity);
    }

    [Fact, Trait("CaseId", "DELIVERY-PROPOSE-05"), Trait("Classification", "A")]
    public void Stock_that_cannot_satisfy_MLOR_on_the_requested_day_is_not_promised()
    {
        var plan = DeliveryWavePlanner.Propose([new(Product, 10)],
            [new("stock", Product, Warehouse, 100, Today, "Inventory", Today.AddDays(1))], [], Today.AddDays(7));
        Assert.Null(Assert.Single(plan).SourceKey);
        Assert.Null(plan[0].DeliveryDate);
        Assert.Equal((10m, "Unscheduled"), (plan[0].Quantity, plan[0].SourceKind));
    }

    [Fact, Trait("CaseId", "DELIVERY-PROPOSE-06"), Trait("Classification", "N")]
    public void Materialized_production_still_consumes_its_forecast_capacity()
    {
        var plan = DeliveryWavePlanner.Propose([new(Product, 50)],
            [new("production", Product, Warehouse, 100, Today.AddDays(3), "Production")],
            [new("production", Product, 100, Warehouse, true)]);
        Assert.Null(Assert.Single(plan).SourceKey);
        Assert.Equal(50, plan[0].Quantity);
        Assert.Equal("Unscheduled", plan[0].SourceKind);
    }

    [Fact, Trait("CaseId", "DELIVERY-PROPOSE-07"), Trait("Classification", "A")]
    public void Negative_demand_is_rejected_before_creating_a_delivery_promise()
    {
        Assert.Equal("Demand and source keys must be unique; quantities must be valid.",
            Assert.Throws<ArgumentException>(() => DeliveryWavePlanner.Propose([new(Product, -1)], [], [])).Message);
    }

    [Fact, Trait("CaseId", "DELIVERY-PROPOSE-08"), Trait("Classification", "A")]
    public void Duplicate_source_keys_are_rejected_instead_of_double_promising_supply()
    {
        Assert.Equal("Demand and source keys must be unique; quantities must be valid.",
            Assert.Throws<ArgumentException>(() => DeliveryWavePlanner.Propose([new(Product, 1)],
            [new("same", Product, Warehouse, 1, Today, "Inventory"),
             new("same", Product, Warehouse, 1, Today, "Inventory")], [])).Message);
    }

    [Fact, Trait("CaseId", "DELIVERY-PROPOSE-09"), Trait("Classification", "N")]
    public void Production_already_arrived_remains_committed_when_it_becomes_physical_stock()
    {
        var plan = DeliveryWavePlanner.Propose([new(Product, 100)],
            [new("new-stock", Product, Warehouse, 100, Today, "Inventory")],
            [new("production-that-arrived", Product, 70, Warehouse)]);
        Assert.Equal(30, plan.Single(x => x.SourceKey == "new-stock").Quantity);
        Assert.Equal(70, plan.Single(x => x.SourceKey is null).Quantity);
        Assert.Equal(100m, plan.Sum(x => x.Quantity));
    }

    [Fact, Trait("CaseId", "DELIVERY-PROPOSE-10"), Trait("Classification", "B")]
    public void No_demand_creates_no_deliveries_even_when_stock_is_available()
    {
        DeliverySupply[] supply = [new("stock", Product, Warehouse, 40, Today, "Inventory")];
        Assert.Empty(DeliveryWavePlanner.Propose([], supply, []));
        Assert.Equal(40m, supply[0].Quantity);
    }
}
