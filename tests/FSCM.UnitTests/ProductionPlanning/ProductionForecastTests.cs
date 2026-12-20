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

    [Fact]
    public void Legacy_forecast_skips_holidays_without_losing_cartons()
    {
        var plan = ProductionForecast.Period(new("month", January), Today);
        var line = Assert.Single(ProductionForecast.Build(plan, [Demand], [January, January.AddDays(30)]));
        Assert.Equal(0, line.DailyCartons[0]);
        Assert.Equal(0, line.DailyCartons[30]);
        Assert.Equal(32, line.DailyCartons.Sum());
        var closed = Enumerable.Range(0, 31).Select(January.AddDays).ToArray();
        Assert.Throws<InventoryOperationException>(() => ProductionForecast.Build(plan, [Demand], closed));
    }

    [Fact]
    public void Defaults_use_Vietnam_calendar_and_the_last_complete_month_or_year()
    {
        var midnight = new DateTimeOffset(2027, 12, 31, 17, 0, 0, TimeSpan.Zero);
        var today = ProductionForecast.Today(new FixedClock(midnight.AddSeconds(-1)));
        Assert.Equal(new DateOnly(2027, 12, 31), today);
        Assert.Equal(January, ProductionForecast.Today(new FixedClock(midnight)));
        Assert.Equal(January, ProductionForecast.Next("month", today));
        Assert.Equal(January, ProductionForecast.Next("year", today));
        var month = ProductionForecast.Period(new("month", January), today);
        Assert.Equal((new DateOnly(2027, 11, 1), new DateOnly(2027, 11, 30)), (month.HistoryStart, month.HistoryEnd));
        Assert.Equal(new DateOnly(2028, 1, 31), month.EndDate);
        var year = ProductionForecast.Period(new("year", January), today);
        Assert.Equal((new DateOnly(2026, 1, 1), new DateOnly(2026, 12, 31)), (year.HistoryStart, year.HistoryEnd));
        Assert.Equal(new DateOnly(2028, 12, 31), year.EndDate);
    }

    [Theory]
    [InlineData("week", "2028-01-01", "2027-11-01")]
    [InlineData("month", "2027-12-01", "2027-11-01")]
    [InlineData("month", "2028-01-02", "2027-11-01")]
    [InlineData("month", "2028-01-01", "2027-12-01")]
    [InlineData("month", "2028-01-01", "2027-11-02")]
    [InlineData("year", "2028-02-01", "2026-01-01")]
    [InlineData("year", "2028-01-01", "2027-01-01")]
    [InlineData("year", "2028-01-01", "2026-02-01")]
    [InlineData("year", "9999-01-01", "2026-01-01")]
    public void Rejects_invalid_boundaries_started_targets_and_incomplete_history(string period, string start, string history)
    {
        var request = new GenerateProductionPlan(period, DateOnly.Parse(start), DateOnly.Parse(history));
        Assert.Equal("validation_error", Assert.Throws<InventoryOperationException>(() =>
            ProductionForecast.Period(request, Today)).Code);
    }

    [Fact]
    public void Annual_forecast_keeps_each_SKU_warehouse_and_month_separate_including_gaps()
    {
        var plan = ProductionForecast.Period(new("year", January, new(2024, 1, 1)), Today);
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
        var plan = ProductionForecast.Period(new("month", new(year, month, 1)), Today);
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
        var plan = ProductionForecast.Period(new("month", February), Today);
        var other = Demand with { WarehouseId = Guid.NewGuid(), WarehouseCode = "WH-B" };
        var lines = ProductionForecast.Build(plan, [Demand, other]);
        var line = lines.Single(x => x.WarehouseId == Demand.WarehouseId);
        var change = new ProductionChange(February, line.ProductId, line.WarehouseId, 58);
        ProductionForecast.Adjust(lines, [change], Today, new HashSet<DateOnly>());
        Assert.Equal(32, line.PreviousCartons);
        Assert.Equal((3, 31.001m, 32, 58), (line.OrderCount, line.OrderedCartons, line.SuggestedCartons, line.PlannedCartons));
        Assert.All(line.DailyCartons, qty => Assert.Equal(2, qty));
        Assert.Null(lines.Single(x => x.WarehouseId == other.WarehouseId).PreviousCartons);
        ProductionForecast.Adjust(lines, [change with { PlannedCartons = 0 }], Today, new HashSet<DateOnly>());
        // Multiple edits under review must still show the original baseline to the approver.
        Assert.Equal(32, line.PreviousCartons);
        Assert.Equal(0, line.DailyCartons.Sum());
        Assert.Equal(32, line.SuggestedCartons);
    }

    [Fact]
    public void Adjustment_rejects_duplicates_unknown_rows_unchanged_or_invalid_quantities_and_locked_months()
    {
        var plan = ProductionForecast.Period(new("month", February), Today);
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
