using FSCM.Application.Features.Inventory;
using FSCM.Application.Features.ProductionPlanning;
using FSCM.Domain.Entities;

namespace FSCM.UnitTests.ProductionPlanning;

public sealed class ProductionForecastTests
{
    private static readonly DateOnly Today = new(2027, 12, 14);
    private static readonly DateOnly January = new(2028, 1, 1);
    private static readonly DateOnly February = January.AddMonths(1);
    private static readonly ProductionDemand Demand = new(new(2027, 11, 1),
        Guid.NewGuid(), "MILK", "Milk", Guid.NewGuid(), "WH-A", "Warehouse A", 3, 31.001m);

    private static ProductionPlan Span(string period, DateOnly start, DateOnly end, DateOnly history) =>
        new()
        {
            Id = Guid.NewGuid(), Period = period, StartDate = start, EndDate = end,
            HistoryStart = history, HistoryEnd = history.AddMonths(
                (end.Year - start.Year) * 12 + end.Month - start.Month + 1).AddDays(-1)
        };

    [Fact]
    public void Legacy_partial_month_prorates_each_month_before_rounding_and_keeps_original_order_totals()
    {
        var plan = Span("range", new(2028, 1, 30), new(2028, 2, 3), new(2027, 4, 1));
        var first = Demand with { Month = plan.HistoryStart };
        var second = first with { Month = plan.HistoryStart.AddMonths(1), OrderedCartons = 58 };
        var lines = ProductionForecast.Build(plan, [first, second], [plan.StartDate, February.AddDays(1)]);
        Assert.Equal(2, lines.Length);
        Assert.Equal((January, first.Month, 31.001m, 3),
            (lines[0].Month, lines[0].HistoryMonth, lines[0].OrderedCartons, lines[0].SuggestedCartons));
        Assert.Equal(3, lines[0].DailyCartons[30]);
        Assert.Equal(3, lines[0].DailyCartons.Sum());
        Assert.Equal((February, second.Month, 58m, 6),
            (lines[1].Month, lines[1].HistoryMonth, lines[1].OrderedCartons, lines[1].SuggestedCartons));
        Assert.Equal(29, lines[1].DailyCartons.Length);
        Assert.Equal(new[] { 3, 0, 3 }, lines[1].DailyCartons[..3]);
        Assert.Equal(6, lines[1].DailyCartons.Sum());
    }

    [Fact]
    public void A_single_future_day_in_the_current_month_can_be_edited_until_it_starts()
    {
        var day = Today.AddDays(1);
        var plan = Span("year", day, day, new(2027, 11, 1));
        var line = Assert.Single(ProductionForecast.Build(plan, [Demand]));
        var change = new ProductionChange(line.Month, line.ProductId, line.WarehouseId, 5);
        ProductionForecast.Adjust([line], [change], Today, new HashSet<DateOnly>(), plan: plan);
        Assert.Equal(5, line.DailyCartons[day.Day - 1]);
        Assert.Equal(5, line.DailyCartons.Sum());
        Assert.Equal("conflict", Assert.Throws<InventoryOperationException>(() =>
            ProductionForecast.Adjust([line], [change], day, new HashSet<DateOnly>(), plan: plan)).Code);
        Assert.Throws<InventoryOperationException>(() => ProductionForecast.Adjust([line],
            [change with { PlannedCartons = 10_000 }], Today, new HashSet<DateOnly>(), plan: plan));
    }

    [Fact]
    public void Legacy_forecast_skips_holidays_without_losing_cartons()
    {
        var plan = Span("month", January, new(2028, 1, 31), new(2027, 11, 1));
        var line = Assert.Single(ProductionForecast.Build(plan, [Demand], [January, January.AddDays(30)]));
        Assert.Equal(0, line.DailyCartons[0]);
        Assert.Equal(0, line.DailyCartons[30]);
        Assert.Equal(32, line.DailyCartons.Sum());
        var closed = Enumerable.Range(0, 31).Select(January.AddDays).ToArray();
        Assert.Throws<InventoryOperationException>(() => ProductionForecast.Build(plan, [Demand], closed));
    }

    [Fact]
    public void Defaults_use_Vietnam_calendar_and_next_month()
    {
        var midnight = new DateTimeOffset(2027, 12, 31, 17, 0, 0, TimeSpan.Zero);
        var today = ProductionForecast.Today(new FixedClock(midnight.AddSeconds(-1)));
        Assert.Equal(new DateOnly(2027, 12, 31), today);
        Assert.Equal(January, ProductionForecast.Today(new FixedClock(midnight)));
        Assert.Equal(January, ProductionForecast.NextMonth(today));
    }

    [Fact]
    public void Annual_forecast_keeps_each_SKU_warehouse_and_month_separate_including_gaps()
    {
        var plan = Span("year", January, new(2028, 12, 31), new(2024, 1, 1));
        var jan = Demand with { Month = plan.HistoryStart };
        var feb = jan with { Month = jan.Month.AddMonths(1), OrderCount = 2, OrderedCartons = 18 };
        var otherWarehouse = feb with { WarehouseId = Guid.NewGuid(), WarehouseCode = "WH-B", OrderedCartons = 45 };
        var otherSku = jan with { ProductId = Guid.NewGuid(), Sku = "TEA", OrderedCartons = 100 };
        var lines = ProductionForecast.Build(plan, [feb, otherWarehouse, otherSku, jan]);
        Assert.Equal(36, lines.Length);
        Assert.Equal(195, lines.Sum(x => x.PlannedCartons));
        var milk = lines.Where(x => x.ProductId == jan.ProductId && x.WarehouseId == jan.WarehouseId).OrderBy(x => x.Month).ToArray();
        Assert.Equal(12, milk.Length);
        Assert.Equal((jan.Month, 3, 31.001m, 32), (milk[0].HistoryMonth, milk[0].OrderCount, milk[0].OrderedCartons, milk[0].SuggestedCartons));
        Assert.Equal((February, 2, 18), (milk[1].Month, milk[1].OrderCount, milk[1].PlannedCartons));
        Assert.All(milk.Skip(2), line => Assert.Equal((0, 0m, 0), (line.OrderCount, line.OrderedCartons, line.PlannedCartons)));
        Assert.All(lines, line =>
        {
            Assert.Equal(plan.Id, line.PlanId);
            Assert.Equal(line.Month.AddYears(-4), line.HistoryMonth);
            Assert.Equal(line.SuggestedCartons, line.PlannedCartons);
            Assert.Equal(line.PlannedCartons, line.DailyCartons.Sum());
        });
        Assert.Empty(ProductionForecast.Build(plan, []));
    }

    [Theory]
    [InlineData(2028, 2, 29, 1)]
    [InlineData(2028, 2, 29, 29 * 9999)]
    [InlineData(2029, 2, 28, 57)]
    [InlineData(2028, 4, 30, 30)]
    [InlineData(2028, 5, 31, 610)]
    public void Daily_quantities_are_repeatable_balanced_and_conserve_cartons(int year, int month, int days, int cartons)
    {
        var start = new DateOnly(year, month, 1);
        var plan = Span("year", start, new(year, month, days), new(2027, 11, 1));
        var demand = Demand with { OrderedCartons = cartons };
        int[] Generate() => Assert.Single(ProductionForecast.Build(plan, [demand])).DailyCartons;
        var daily = Generate();
        Assert.Equal(Generate(), daily);
        Assert.Equal(days, daily.Length);
        Assert.Equal(cartons, daily.Sum());
        Assert.All(daily, q => Assert.InRange(q, cartons / days, (cartons + days - 1) / days));
        Assert.Equal("validation_error", Assert.Throws<InventoryOperationException>(() =>
            ProductionForecast.Build(plan, [demand with { OrderedCartons = 9999 * days + 0.001m }])).Code);
    }

    [Fact]
    public void Adjustment_redistributes_only_selected_rows_and_retains_original_demand_and_suggestion()
    {
        var plan = Span("year", February, new(2028, 2, 29), new(2027, 11, 1));
        var other = Demand with { WarehouseId = Guid.NewGuid(), WarehouseCode = "WH-B" };
        var lines = ProductionForecast.Build(plan, [Demand, other]);
        var line = lines.Single(x => x.WarehouseId == Demand.WarehouseId);
        var change = new ProductionChange(February, line.ProductId, line.WarehouseId, 58);
        ProductionForecast.Adjust([line], [change], Today, new HashSet<DateOnly>());
        Assert.Equal(32, line.PreviousCartons);
        Assert.Equal((3, 31.001m, 32, 58), (line.OrderCount, line.OrderedCartons, line.SuggestedCartons, line.PlannedCartons));
        Assert.All(line.DailyCartons, qty => Assert.Equal(2, qty));
        Assert.Null(lines.Single(x => x.WarehouseId == other.WarehouseId).PreviousCartons);
        ProductionForecast.Adjust([line], [change with { PlannedCartons = 0 }], Today, new HashSet<DateOnly>());
        Assert.Equal(32, line.PreviousCartons);
        Assert.Equal(0, line.DailyCartons.Sum());
        Assert.Equal(32, line.SuggestedCartons);
    }

    [Fact]
    public void Adjustment_rejects_duplicates_unknown_rows_unchanged_or_invalid_quantities_and_locked_months()
    {
        var plan = Span("year", February, new(2028, 2, 29), new(2027, 11, 1));
        var edit = new ProductionChange(February, Demand.ProductId, Demand.WarehouseId, 1);
        string Error(ProductionChange[] changes, DateOnly? today = null, params DateOnly[] locked) =>
            Assert.Throws<InventoryOperationException>(() => ProductionForecast.Adjust(
                ProductionForecast.Build(plan, [Demand]), changes, today ?? Today, locked.ToHashSet())).Code;
        Assert.Equal("validation_error", Error([]));
        Assert.Equal("validation_error", Error([edit, edit]));
        Assert.Equal("validation_error", Error([edit with { WarehouseId = Guid.NewGuid() }]));
        Assert.Equal("validation_error", Error([edit with { PlannedCartons = 32 }]));
        Assert.Equal("validation_error", Error([edit with { PlannedCartons = -1 }]));
        Assert.Equal("validation_error", Error([edit with { PlannedCartons = 29 * 9999 + 1 }]));
        Assert.Equal("conflict", Error([edit], February));
        Assert.Equal("conflict", Error([edit], Today, February));
    }

    private sealed class FixedClock(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }
}
