using FSCM.Application.Features.DeliveryWaves;

namespace FSCM.UnitTests.Orders;

public sealed class DeliveryWavePlannerTests
{
    private static readonly Guid Product = Guid.NewGuid();
    private static readonly Guid Warehouse = Guid.NewGuid();
    private static readonly DateOnly Today = new(2026, 12, 11);

    [Fact]
    public void Splits_demand_between_eligible_stock_and_dated_production()
    {
        var plan = DeliveryWavePlanner.Propose([new(Product, 100)],
            [new("stock", Product, Warehouse, 40, Today, "Inventory"),
             new("production", Product, Warehouse, 60, Today.AddDays(3), "Production")], []);
        Assert.Equal(new decimal[] { 40, 60 }, plan.Select(x => x.Quantity));
        Assert.Equal(Today.AddDays(3), plan[1].DeliveryDate);
        Assert.All(plan, x => Assert.False(x.IsPriced));
    }

    [Fact]
    public void Subtracts_commitments_instead_of_promising_the_same_supply_twice()
    {
        var plan = DeliveryWavePlanner.Propose([new(Product, 100)],
            [new("production", Product, Warehouse, 100, Today.AddDays(3), "Production")],
            [new("production", Product, 70)]);
        Assert.Equal(30, plan.Single(x => x.SourceKey == "production").Quantity);
        Assert.Equal(70, plan.Single(x => x.SourceKey is null).Quantity);
        Assert.Null(plan.Single(x => x.SourceKey is null).DeliveryDate);
    }

    [Fact]
    public void Unknown_readiness_does_not_create_a_delivery_promise()
    {
        var plan = DeliveryWavePlanner.Propose([new(Product, 10)],
            [new("production", Product, Warehouse, 100, null, "Production")], []);
        Assert.Null(Assert.Single(plan).SourceKey);
        Assert.Null(plan[0].DeliveryDate);
    }

    [Fact]
    public void Allocates_stock_before_future_production_and_never_exceeds_demand()
    {
        var plan = DeliveryWavePlanner.Propose([new(Product, 15)],
            [new("production", Product, Warehouse, 100, Today.AddDays(1), "Production"),
             new("stock", Product, Warehouse, 20, Today, "Inventory")], []);
        Assert.Equal("stock", Assert.Single(plan).SourceKey);
        Assert.Equal(15, plan[0].Quantity);
    }

    [Fact]
    public void Stock_that_cannot_satisfy_MLOR_on_the_requested_day_is_not_promised()
    {
        var plan = DeliveryWavePlanner.Propose([new(Product, 10)],
            [new("stock", Product, Warehouse, 100, Today, "Inventory", Today.AddDays(1))], [], Today.AddDays(7));
        Assert.Null(Assert.Single(plan).SourceKey);
        Assert.Null(plan[0].DeliveryDate);
    }

    [Fact]
    public void Materialized_production_still_consumes_its_forecast_capacity()
    {
        var plan = DeliveryWavePlanner.Propose([new(Product, 50)],
            [new("production", Product, Warehouse, 100, Today.AddDays(3), "Production")],
            [new("production", Product, 100, Warehouse, true)]);
        Assert.Null(Assert.Single(plan).SourceKey);
        Assert.Equal(50, plan[0].Quantity);
    }

    [Fact]
    public void Rejects_duplicate_source_keys_and_nonpositive_demand()
    {
        Assert.Throws<ArgumentException>(() => DeliveryWavePlanner.Propose([new(Product, -1)], [], []));
        Assert.Throws<ArgumentException>(() => DeliveryWavePlanner.Propose([new(Product, 1)],
            [new("same", Product, Warehouse, 1, Today, "Inventory"),
             new("same", Product, Warehouse, 1, Today, "Inventory")], []));
    }

    [Fact]
    public void Production_already_arrived_remains_committed_when_it_becomes_physical_stock()
    {
        var plan = DeliveryWavePlanner.Propose([new(Product, 100)],
            [new("new-stock", Product, Warehouse, 100, Today, "Inventory")],
            [new("production-that-arrived", Product, 70, Warehouse)]);
        Assert.Equal(30, plan.Single(x => x.SourceKey == "new-stock").Quantity);
        Assert.Equal(70, plan.Single(x => x.SourceKey is null).Quantity);
    }
}
