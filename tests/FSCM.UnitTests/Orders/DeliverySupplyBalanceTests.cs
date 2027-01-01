using System.Globalization;
using FSCM.Application.Features.DeliveryWaves;

namespace FSCM.UnitTests.Orders;

[Trait("ProductionMethod", "DeliveryWavePlanner.AvailableSupply(IReadOnlyCollection<DeliverySupply> supply, IReadOnlyCollection<DeliveryCommitment> commitments)")]
public sealed class DeliveryAvailableSupplyTests
{
    private static readonly Guid Product = Guid.Parse("11111111-1111-1111-1111-111111111111");
    private static readonly Guid Warehouse = Guid.Parse("22222222-2222-2222-2222-222222222222");
    private static readonly DateOnly Day = new(2027, 1, 1);
    private static DeliverySupply Stock(string key = "stock", decimal quantity = 100m) =>
        new(key, Product, Warehouse, quantity, Day, "Inventory") { SourceVersion = 7 };

    [Fact, Trait("CaseId", "DELIVERY-AVAILABLE-01"), Trait("Classification", "N")]
    public void Matching_commitments_reduce_supply_without_changing_the_input_record()
    {
        var input = Stock();
        var result = Assert.Single(DeliveryWavePlanner.AvailableSupply([input], [new("stock", Product, 30)]));
        Assert.Equal(input with { Quantity = 70 }, result);
        Assert.Equal(100m, input.Quantity);
        Assert.NotSame(input, result);
    }

    [Fact, Trait("CaseId", "DELIVERY-AVAILABLE-02"), Trait("Classification", "N")]
    public void A_commitment_for_another_product_does_not_consume_this_product()
    {
        var input = Stock();
        Assert.Equal(input, Assert.Single(DeliveryWavePlanner.AvailableSupply([input],
            [new("stock", Guid.Parse("33333333-3333-3333-3333-333333333333"), 30)])));
    }

    [Fact, Trait("CaseId", "DELIVERY-AVAILABLE-03"), Trait("Classification", "N")]
    public void A_missing_forecast_does_not_consume_stock_in_another_warehouse()
    {
        var input = Stock();
        Assert.Equal(input, Assert.Single(DeliveryWavePlanner.AvailableSupply([input],
            [new("arrived-production", Product, 30, Guid.Parse("33333333-3333-3333-3333-333333333333"))])));
    }

    [Fact, Trait("CaseId", "DELIVERY-AVAILABLE-04"), Trait("Classification", "N")]
    public void A_materialized_missing_forecast_does_not_hold_physical_stock_again()
    {
        var input = Stock();
        Assert.Equal(input, Assert.Single(DeliveryWavePlanner.AvailableSupply([input],
            [new("arrived-production", Product, 30, Warehouse, true)])));
    }

    [Fact, Trait("CaseId", "DELIVERY-AVAILABLE-05"), Trait("Classification", "A")]
    public void An_overcommitted_source_is_floored_at_zero()
    {
        var input = Stock();
        Assert.Equal(input with { Quantity = 0 }, Assert.Single(DeliveryWavePlanner.AvailableSupply([input],
            [new("stock", Product, 101)])));
        Assert.Equal(100m, input.Quantity);
    }

    [Fact, Trait("CaseId", "DELIVERY-AVAILABLE-06"), Trait("Classification", "A")]
    public void Multiple_promises_are_summed_before_clamping_an_oversubscribed_source()
    {
        var input = Stock();
        Assert.Equal(input with { Quantity = 0 }, Assert.Single(DeliveryWavePlanner.AvailableSupply([input],
            [new("stock", Product, 60), new("stock", Product, 50)])));
    }

    [Fact, Trait("CaseId", "DELIVERY-AVAILABLE-07"), Trait("Classification", "A")]
    public void An_arrived_forecast_keeps_its_promise_across_multiple_physical_stock_sources()
    {
        DeliverySupply[] input = [Stock("first", 20), Stock("second", 50), Stock("third", 40)];
        var result = DeliveryWavePlanner.AvailableSupply(input, [new("arrived-production", Product, 60, Warehouse)]);
        Assert.Equal(new decimal[] { 0, 10, 40 }, result.Select(x => x.Quantity));
        Assert.Equal(new[] { "first", "second", "third" }, result.Select(x => x.Key));
        Assert.Equal(new decimal[] { 20, 50, 40 }, input.Select(x => x.Quantity));
        Assert.All(result, x => Assert.Equal(7, x.SourceVersion));
    }

    [Fact, Trait("CaseId", "DELIVERY-AVAILABLE-08"), Trait("Classification", "B")]
    public void An_empty_supply_pool_stays_empty_with_outstanding_promises() =>
        Assert.Empty(DeliveryWavePlanner.AvailableSupply([], [new("arrived-production", Product, 60, Warehouse)]));

    [Fact, Trait("CaseId", "DELIVERY-AVAILABLE-09"), Trait("Classification", "B")]
    public void No_commitments_preserve_all_supply_values()
    {
        DeliverySupply[] input = [Stock("first", 20), Stock("second", 50)];
        Assert.Equal(input, DeliveryWavePlanner.AvailableSupply(input, []));
    }

    [Fact, Trait("CaseId", "DELIVERY-AVAILABLE-10"), Trait("Classification", "B")]
    public void An_exactly_committed_source_has_zero_remaining_quantity()
    {
        var input = Stock();
        Assert.Equal(input with { Quantity = 0 }, Assert.Single(DeliveryWavePlanner.AvailableSupply([input],
            [new("stock", Product, 100)])));
    }
}

[Trait("ProductionMethod", "DeliveryDemandBalance.get_Remaining()")]
public sealed class DeliveryDemandRemainingTests
{
    [Theory, Trait("Classification", "N")]
    [InlineData("DELIVERY-REMAINING-01", "100", "20", "10", "5", "65")]
    [InlineData("DELIVERY-REMAINING-02", "100", "0", "20", "0", "80")]
    [InlineData("DELIVERY-REMAINING-03", "100", "0", "0", "20", "80")]
    public void Consumption_and_each_cancellation_kind_are_subtracted(string id, string ordered, string consumed,
        string cancelled, string proposed, string expected) => Check(id, ordered, consumed, cancelled, proposed, expected);

    [Theory, Trait("Classification", "A")]
    [InlineData("DELIVERY-REMAINING-04", "100", "101", "0", "0", "0")]
    [InlineData("DELIVERY-REMAINING-05", "100", "70", "20", "20", "0")]
    [InlineData("DELIVERY-REMAINING-06", "-1", "0", "0", "0", "0")]
    public void Oversubscription_and_negative_demand_do_not_expose_negative_remaining_quantity(string id,
        string ordered, string consumed, string cancelled, string proposed, string expected) =>
        Check(id, ordered, consumed, cancelled, proposed, expected);

    [Theory, Trait("Classification", "B")]
    [InlineData("DELIVERY-REMAINING-07", "0", "0", "0", "0", "0")]
    [InlineData("DELIVERY-REMAINING-08", "100", "70", "20", "10", "0")]
    [InlineData("DELIVERY-REMAINING-09", "0.0000000000000000000000000001", "0", "0", "0", "0.0000000000000000000000000001")]
    [InlineData("DELIVERY-REMAINING-10", "79228162514264337593543950335", "0", "0", "0", "79228162514264337593543950335")]
    public void Zero_exact_depletion_and_decimal_limits_are_preserved(string id, string ordered, string consumed,
        string cancelled, string proposed, string expected) => Check(id, ordered, consumed, cancelled, proposed, expected);

    private static void Check(string id, string ordered, string consumed, string cancelled, string proposed, string expected)
    {
        Assert.StartsWith("DELIVERY-REMAINING-", id);
        static decimal Number(string value) => decimal.Parse(value, CultureInfo.InvariantCulture);
        var subject = new DeliveryDemandBalance(Number(ordered), Number(consumed), Number(cancelled), Number(proposed));
        var snapshot = subject with { };
        Assert.Equal(Number(expected), subject.Remaining);
        Assert.Equal(snapshot, subject);
    }
}
