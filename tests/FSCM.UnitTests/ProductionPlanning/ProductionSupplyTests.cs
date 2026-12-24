using FSCM.Application.Features.Inventory;
using FSCM.Application.Features.ProductionPlanning;

namespace FSCM.UnitTests.ProductionPlanning;

public sealed class ProductionSupplyTests
{
    private static readonly Guid Sku = Guid.NewGuid(), Warehouse = Guid.NewGuid();
    private static readonly DateOnly January = new(2027, 1, 1);
    private static ProductionSupplyLot Lot(decimal quantity, DateOnly? expiry = null, DateOnly? dispatched = null) =>
        new(Sku, Warehouse, quantity, expiry ?? new DateOnly(2027, 12, 31), dispatched);
    private static ProductionSupplyRequest Request(decimal forecast = 31, int safety = 0, int lag = 1) =>
        new(January, Sku, Warehouse, forecast, safety, lag);
    private static ProductionSupplySnapshot Snapshot(params ProductionSupplyLot[] lots) =>
        new(January, lots, new Dictionary<Guid, ProductionShelfLife>(), []);
    private static ProductionSupplyBreakdown Calculate(ProductionSupplySnapshot snapshot,
        ProductionSupplyRequest request) => Assert.Single(ProductionSupply.Net(snapshot, [request])).Value;

    [Fact]
    public void A_current_month_range_consumes_stock_before_start_and_excludes_later_receipts()
    {
        var snapshot = Snapshot(Lot(6), Lot(50, dispatched: January.AddDays(17))) with { Today = January.AddDays(10) };
        var request = Request(6, 2) with
        {
            StartDate = January.AddDays(15), EndDate = January.AddDays(17), PriorMonthlyDemand = 31
        };
        var value = Calculate(snapshot, request);
        Assert.Equal(5, value.PriorConsumption);
        Assert.Equal(1, value.UsableStock);
        Assert.Equal(0, value.InboundCartons);
        Assert.Equal(4, value.SafetyCartons);
        Assert.Equal(9, value.SuggestedCartons);
        Assert.Equal(4, value.ClosingStock);
    }

    [Fact]
    public void Crossing_a_month_boundary_carries_the_balance_only_once_and_keeps_the_daily_safety_rate()
    {
        var first = Request(2, 3) with
        {
            StartDate = January.AddDays(29), EndDate = January.AddMonths(1).AddDays(2), FixedProduction = 7
        };
        var second = first with { Month = January.AddMonths(1), Forecast = 3, FixedProduction = null };
        var result = ProductionSupply.Net(Snapshot(), [first, second]);
        Assert.Equal(5, result[(January, Sku, Warehouse)].ClosingStock);
        var next = result[(second.Month, Sku, Warehouse)];
        Assert.Equal(5, next.OpeningStock);
        Assert.Equal(3, next.SafetyCartons);
        Assert.Equal(1, next.SuggestedCartons);
    }

    [Fact]
    public void Repeating_decimals_in_partial_forecast_do_not_add_a_safety_carton()
    {
        var april = January.AddMonths(3);
        var request = Request(10m * 2 / 30, 3) with { Month = april, StartDate = april, EndDate = april.AddDays(1) };
        Assert.Equal(1, Calculate(Snapshot(), request).SafetyCartons);
    }

    [Fact]
    public void Projects_stock_consumed_while_waiting_for_first_target_and_preserves_safety()
    {
        var snapshot = Snapshot(Lot(30), Lot(8, dispatched: January.AddDays(-3)))
            with { Today = January.AddDays(-3) };
        var value = Calculate(snapshot, Request(62, 4) with { PriorMonthlyDemand = 31 });
        Assert.Equal(30, value.OpeningStock);
        Assert.Equal(8, value.InboundCartons);
        Assert.Equal(3, value.PriorConsumption);
        Assert.Equal(35, value.UsableStock);
        Assert.Equal(8, value.SafetyCartons);
        Assert.Equal(35, value.NetRequirement);
        Assert.Equal(35, value.SuggestedCartons);
        Assert.Equal(8, value.ClosingStock);
    }

    [Fact]
    public void Fefo_uses_short_lot_before_long_lot_and_rejects_remaining_cartons_after_mlor_cutoff()
    {
        var snapshot = Snapshot(Lot(5), Lot(20, expiry: January.AddDays(14))) with
        {
            ShelfLife = new Dictionary<Guid, ProductionShelfLife> { [Sku] = new(60, 5) }
        };
        var value = Calculate(snapshot, Request());
        Assert.Equal(10, value.ExpiredCartons);
        Assert.Equal(15, value.UsableStock);
        Assert.Equal(16, value.SuggestedCartons);
        Assert.Equal(0, value.ClosingStock);
        Assert.Equal(5, value.MinimumRemainingDays);
        Assert.Equal(60, value.ShelfLifeDays);
    }

    [Fact]
    public void Late_receipt_cannot_retroactively_cover_earlier_demand_or_be_credited_twice()
    {
        var january = Request(lag: 10);
        var february = january with { Month = new(2027, 2, 1), Forecast = 28 };
        var result = ProductionSupply.Net(Snapshot(Lot(31, dispatched: January)), [february, january]);
        var first = result[(January, Sku, Warehouse)];
        var next = result[(february.Month, Sku, Warehouse)];
        Assert.Equal(10, first.SuggestedCartons);
        Assert.Equal(10, first.DeferredCartons);
        Assert.Equal(10, first.ClosingStock);
        Assert.Equal(first.ClosingStock, next.OpeningStock);
        Assert.Equal(0, next.InboundCartons);
        Assert.Equal(18, next.SuggestedCartons);
    }

    [Fact]
    public void Fixed_month_override_carries_only_unused_production_and_never_reuses_starting_inventory()
    {
        var january = Request() with { FixedProduction = 29 };
        var february = Request(28, 2) with { Month = January.AddMonths(1) };
        var result = ProductionSupply.Net(Snapshot(Lot(10)), [january, february]);
        var first = result[(January, Sku, Warehouse)];
        var next = result[(february.Month, Sku, Warehouse)];
        Assert.Equal(21, first.SuggestedCartons);
        Assert.Equal(8, first.ClosingStock);
        Assert.Equal(8, next.OpeningStock);
        Assert.Equal(22, next.SuggestedCartons);
        Assert.Equal(2, next.ClosingStock);
        var noProduction = Calculate(Snapshot(Lot(10)), january with { FixedProduction = 0 });
        Assert.Equal(0, noProduction.ClosingStock);
        Assert.NotEmpty(noProduction.Warnings);
    }

    [Fact]
    public void Safety_is_a_target_balance_not_an_extra_demand_each_month()
    {
        var january = Request(safety: 3);
        var february = january with { Month = January.AddMonths(1), Forecast = 28 };
        var result = ProductionSupply.Net(Snapshot(), [january, february]);
        Assert.Equal(34, result[(January, Sku, Warehouse)].SuggestedCartons);
        Assert.Equal(28, result[(february.Month, Sku, Warehouse)].SuggestedCartons);
        Assert.Equal(3, result[(february.Month, Sku, Warehouse)].ClosingStock);
    }

    [Fact]
    public void Overdue_unreceived_goods_and_other_warehouses_or_skus_are_never_spendable()
    {
        var value = Calculate(Snapshot(Lot(50, dispatched: January.AddDays(-3)),
            Lot(66) with { ProductId = Guid.NewGuid() }, Lot(77) with { WarehouseId = Guid.NewGuid() }),
            Request(3.1m, 2));
        Assert.Equal(0, value.UsableStock);
        Assert.Equal(0, value.InboundCartons);
        Assert.Equal(1, value.SafetyCartons);
        Assert.Equal(5, value.SuggestedCartons);
        Assert.Equal(1.9m, value.ClosingStock);
        Assert.NotEmpty(value.Warnings);
    }

    [Fact]
    public void Daily_fractional_forecast_conserves_stock_without_phantom_rounding()
    {
        foreach (var forecast in new[] { 0, 1, 13.3m, 28.5m, 30, 100 })
        {
            var value = Calculate(Snapshot(Lot(forecast)), Request(forecast));
            Assert.Equal(0, value.SuggestedCartons);
            Assert.Equal(0, value.ClosingStock);
        }
    }

    [Fact]
    public void A_year_with_expiry_and_partial_inbound_conserves_each_month_and_the_annual_total()
    {
        var requests = Enumerable.Range(0, 12)
            .Select(i => Request(20.5m + i, 4, 2) with { Month = January.AddMonths(i) }).ToArray();
        var snapshot = Snapshot(Lot(40, expiry: January.AddDays(4)), Lot(8, dispatched: January),
            Lot(50) with { WarehouseId = Guid.NewGuid() })
            with { ShelfLife = new Dictionary<Guid, ProductionShelfLife> { [Sku] = new(12, 2) } };
        var result = ProductionSupply.Net(snapshot, requests.Reverse());
        decimal balance = 40;
        foreach (var row in requests)
        {
            var value = result[(row.Month, Sku, Warehouse)];
            Assert.Equal(balance, value.OpeningStock);
            Assert.Equal(row.Month == January ? 8 : 0, value.InboundCartons);
            Assert.Equal(value.OpeningStock + value.InboundCartons - value.ExpiredCartons
                - value.PriorConsumption - value.DeferredCartons, value.UsableStock);
            balance += value.InboundCartons + value.SuggestedCartons - value.ExpiredCartons - row.Forecast;
            Assert.Equal(balance, value.ClosingStock);
            Assert.True(balance >= value.SafetyCartons);
        }
        Assert.Equal(48 + result.Values.Sum(x => x.SuggestedCartons - x.ExpiredCartons - x.Forecast), balance);
    }

    [Fact]
    public void Warns_if_fixed_quantity_covers_current_demand_but_leaves_no_safety_buffer()
    {
        var value = Calculate(Snapshot(), Request(31, 3) with { FixedProduction = 31 });
        Assert.Equal(34, value.SuggestedCartons);
        Assert.Equal(0, value.ClosingStock);
        Assert.Contains(value.Warnings, x => x.Contains("an toàn"));
    }

    [Fact]
    public void Carryover_from_fresh_production_ages_in_transit_before_it_can_cover_next_month()
    {
        var jan = Request(31, 5, 2);
        var feb = jan with { Month = January.AddMonths(1), Forecast = 28 };
        var snapshot = Snapshot() with { ShelfLife = new Dictionary<Guid, ProductionShelfLife> { [Sku] = new(6, 2) } };
        var result = ProductionSupply.Net(snapshot, [jan, feb]);
        var value = result[(feb.Month, Sku, Warehouse)];
        Assert.Equal(5, value.OpeningStock);
        Assert.Equal(3, value.ExpiredCartons);
        Assert.Equal(2, value.UsableStock);
        Assert.Equal(31, value.SuggestedCartons);
    }

    [Fact]
    public void Rejects_duplicate_months_past_periods_and_negative_values()
    {
        Assert.Throws<InventoryOperationException>(() => ProductionSupply.Net(Snapshot(), [Request(), Request()]));
        Assert.Throws<InventoryOperationException>(() => Calculate(Snapshot(), Request() with { Month = January.AddMonths(-1) }));
        Assert.Throws<InventoryOperationException>(() => Calculate(Snapshot(), Request(-1)));
        Assert.Throws<InventoryOperationException>(() => Calculate(Snapshot(), Request(safety: -1)));
    }
}
