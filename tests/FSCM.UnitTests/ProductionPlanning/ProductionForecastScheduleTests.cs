using System.Text.Json;
using FSCM.Application.Features.ProductionPlanning;
using static FSCM.UnitTests.ProductionPlanning.ForecastScheduleFixture;

namespace FSCM.UnitTests.ProductionPlanning;

[Trait("ProductionMethod", "ProductionForecast.Build(ProductionPlan plan, ProductionDemand[] demand, DateOnly[]? holidays = null)")]
public sealed class ForecastBuildTests
{
    [Fact, Trait("CaseId", "FORECAST-BUILD-01"), Trait("Classification", "N")]
    public void Full_February_distributes_fifty_six_cartons_as_two_per_day_and_captures_source_order()
    {
        using var fixture = new ForecastScheduleFixture(); var plan = Plan(); var orderId = Guid.Parse("44444444-4444-4444-4444-444444444444");
        var accepted = new DateTimeOffset(2026, 11, 10, 0, 0, 0, TimeSpan.Zero);
        var source = Demand() with { Orders = [new(orderId, "SO-001", accepted, "RT-001", "Shop", "HCM", 56m)] };
        var line = Assert.Single(ProductionForecast.Build(plan, [source])); Built(line, 56m, 56, Enumerable.Repeat(2, 28).ToArray(), captured: true);
        using var json = JsonDocument.Parse(line.SourceOrdersJson!); var order = Assert.Single(json.RootElement.EnumerateArray());
        Assert.Equal(orderId, order.GetProperty("OrderId").GetGuid()); Assert.Equal("SO-001", order.GetProperty("OrderCode").GetString()); Assert.Equal(accepted, order.GetProperty("AcceptedAt").GetDateTimeOffset());
        Assert.Equal("RT-001", order.GetProperty("RetailerCode").GetString()); Assert.Equal("Shop", order.GetProperty("RetailerName").GetString()); Assert.Equal("HCM", order.GetProperty("Region").GetString()); Assert.Equal(56m, order.GetProperty("Cartons").GetDecimal());
        Assert.Equal(56m, source.OrderedCartons); Assert.Equal(new DateOnly(2027, 2, 28), plan.EndDate);
    }

    [Fact, Trait("CaseId", "FORECAST-BUILD-02"), Trait("Classification", "N")]
    public void Two_holidays_leave_twenty_six_working_days_with_two_cartons_each()
    {
        using var fixture = new ForecastScheduleFixture(); var expected = Enumerable.Repeat(2, 28).ToArray(); expected[0] = 0; expected[1] = 0;
        var line = Assert.Single(ProductionForecast.Build(Plan(), [Demand(52m)], [February, February.AddDays(1)])); Built(line, 52m, 52, expected);
    }

    [Fact, Trait("CaseId", "FORECAST-BUILD-03"), Trait("Classification", "N")]
    public void Annual_rows_keep_SKU_warehouse_and_history_month_gaps_separate()
    {
        using var fixture = new ForecastScheduleFixture(); var january = new DateOnly(2028, 1, 1); var history = new DateOnly(2024, 1, 1);
        var plan = Plan(january, new(2028, 12, 31)); plan.Period = "year"; plan.HistoryStart = history; plan.HistoryEnd = new(2024, 12, 31);
        var jan = Demand(31.001m) with { Month = history }; var feb = jan with { Month = new(2024, 2, 1), OrderedCartons = 18m };
        var warehouse = feb with { WarehouseId = Other, WarehouseCode = "WH-B", WarehouseName = "Warehouse B", OrderedCartons = 45m };
        var sku = jan with { ProductId = Other, Sku = "SKU002", ProductName = "Tea", OrderedCartons = 100m };
        var lines = ProductionForecast.Build(plan, [feb, warehouse, sku, jan]); Assert.Equal(36, lines.Length); Assert.Equal(195, lines.Sum(l => l.PlannedCartons));
        var primary = lines.Where(l => l.ProductId == Pair && l.WarehouseId == Pair).ToArray(); Assert.Equal(12, primary.Length);
        Assert.Equal(new DateOnly[] { new(2028,1,1), new(2028,2,1), new(2028,3,1), new(2028,4,1), new(2028,5,1), new(2028,6,1), new(2028,7,1), new(2028,8,1), new(2028,9,1), new(2028,10,1), new(2028,11,1), new(2028,12,1) }, primary.Select(l => l.Month));
        Assert.Equal((new DateOnly(2024,1,1), 31.001m, 32), (primary[0].HistoryMonth, primary[0].OrderedCartons, primary[0].PlannedCartons));
        Assert.Equal((new DateOnly(2024,2,1), 18m, 18), (primary[1].HistoryMonth, primary[1].OrderedCartons, primary[1].PlannedCartons));
        Assert.Null(primary[0].SourceOrdersJson); Assert.Null(primary[1].SourceOrdersJson);
        Assert.All(primary.Skip(2), l => { Assert.Equal(0m, l.OrderedCartons); Assert.Equal(0, l.OrderCount); Assert.Equal(0, l.PlannedCartons); Assert.Equal("[]", l.SourceOrdersJson); Assert.All(l.DailyCartons, q => Assert.Equal(0, q)); });
        Assert.Equal(45, lines.Single(l => l.WarehouseId == Other && l.Month == new DateOnly(2028,2,1)).PlannedCartons);
        Assert.Equal(100, lines.Single(l => l.ProductId == Other && l.Month == january).PlannedCartons);
        Assert.All(lines, l => { Assert.Equal(PlanId, l.PlanId); Assert.Equal(l.PlannedCartons, l.DailyCartons.Sum()); Assert.Equal(l.SuggestedCartons, l.PlannedCartons); });
    }

    [Fact, Trait("CaseId", "FORECAST-BUILD-04"), Trait("Classification", "A")]
    public void Negative_demand_reaches_the_current_quantity_validation()
    {
        using var fixture = new ForecastScheduleFixture(); Error(() => ProductionForecast.Build(Plan(), [Demand(-1m)]), "validation_error", "Số thùng phải nằm trong khoảng 0 đến 279972.");
    }

    [Fact, Trait("CaseId", "FORECAST-BUILD-05"), Trait("Classification", "A")]
    public void Demand_above_monthly_daily_capacity_is_rejected_before_distribution()
    {
        using var fixture = new ForecastScheduleFixture(); Error(() => ProductionForecast.Build(Plan(), [Demand(279972.001m)]), "validation_error", "Nhu cầu SKU001 tại WH-A vượt 9.999 thùng mỗi ngày.");
    }

    [Fact, Trait("CaseId", "FORECAST-BUILD-06"), Trait("Classification", "A")]
    public void Working_day_capacity_rejects_one_carton_above_two_days_capacity()
    {
        using var fixture = new ForecastScheduleFixture(); var holidays = Enumerable.Range(2, 26).Select(February.AddDays).ToArray();
        Error(() => ProductionForecast.Build(Plan(), [Demand(19999m)], holidays), "validation_error", "Tháng 02/2027 không đủ ngày làm việc để sản xuất SKU001.");
    }

    [Fact, Trait("CaseId", "FORECAST-BUILD-07"), Trait("Classification", "B")]
    public void No_demand_pairs_produces_no_invented_plan_lines()
    {
        using var fixture = new ForecastScheduleFixture(); Assert.Empty(ProductionForecast.Build(Plan(), []));
    }

    [Fact, Trait("CaseId", "FORECAST-BUILD-08"), Trait("Classification", "B")]
    public void Zero_demand_remains_zero_in_every_calendar_day()
    {
        using var fixture = new ForecastScheduleFixture(); var row = Demand(0m) with { OrderCount = 0, Orders = [] };
        Built(Assert.Single(ProductionForecast.Build(Plan(), [row])), 0m, 0, new int[28], source: "[]");
    }

    [Fact, Trait("CaseId", "FORECAST-BUILD-09"), Trait("Classification", "B")]
    public void Leap_February_accepts_exactly_nine_thousand_nine_hundred_ninety_nine_per_day()
    {
        using var fixture = new ForecastScheduleFixture(); var month = new DateOnly(2028, 2, 1); var plan = Plan(month, new(2028, 2, 29));
        Built(Assert.Single(ProductionForecast.Build(plan, [Demand(289971m)])), 289971m, 289971, Enumerable.Repeat(9999, 29).ToArray(), month: month);
    }

    [Fact, Trait("CaseId", "FORECAST-BUILD-10"), Trait("Classification", "B")]
    public void Half_month_proration_rounds_two_and_a_half_cartons_up_to_three()
    {
        // Fourteen of twenty-eight days: 5 * 14 / 28 = 2.5, so SuggestedCartons is 3.
        using var fixture = new ForecastScheduleFixture(); var plan = Plan(new(2027,2,15), new(2027,2,28)); var expected = new int[28]; expected[18] = 1; expected[23] = 1; expected[27] = 1;
        Built(Assert.Single(ProductionForecast.Build(plan, [Demand(5m)])), 5m, 3, expected);
    }

}

[Trait("ProductionMethod", "ProductionForecast.Adjust(ProductionPlanLine[] lines, ProductionChange[] changes, DateOnly today, IReadOnlySet<DateOnly> overridden, DateOnly[]? holidays = null, ProductionPlan? plan = null)")]
public sealed class ForecastAdjustTests
{
    [Fact, Trait("CaseId", "FORECAST-ADJUST-01"), Trait("Classification", "N")]
    public void Holiday_redistribution_preserves_original_previous_amount_and_updates_other_open_rows()
    {
        using var fixture = new ForecastScheduleFixture(); var selected = Line(); selected.PreviousCartons = 14; var other = Line(Other);
        ProductionForecast.Adjust([selected, other], [Change(52)], Today, new HashSet<DateOnly>(), [February, February.AddDays(1)], Plan());
        var expected = Enumerable.Repeat(2, 28).ToArray(); expected[0] = 0; expected[1] = 0;
        Assert.Equal(52, selected.PlannedCartons); Assert.Equal(14, selected.PreviousCartons); Assert.Equal(expected, selected.DailyCartons); Evidence(selected);
        var retained = Enumerable.Repeat(1, 28).ToArray(); retained[0] = 0; retained[1] = 0; retained[14] = 2; retained[27] = 2;
        Assert.Equal(28, other.PlannedCartons); Assert.Null(other.PreviousCartons); Assert.Equal(retained, other.DailyCartons); Evidence(other);
    }

    [Fact, Trait("CaseId", "FORECAST-ADJUST-02"), Trait("Classification", "A")]
    public void Empty_change_set_is_rejected_without_modifying_the_schedule()
    {
        using var fixture = new ForecastScheduleFixture(); var line = Line(); Error(() => ProductionForecast.Adjust([line], [], Today, new HashSet<DateOnly>()), "validation_error", "Chọn ít nhất một dòng cần điều chỉnh."); Untouched(line);
    }

    [Fact, Trait("CaseId", "FORECAST-ADJUST-03"), Trait("Classification", "A")]
    public void Change_for_an_unknown_pair_is_rejected_without_modifying_existing_rows()
    {
        using var fixture = new ForecastScheduleFixture(); var line = Line(); Error(() => ProductionForecast.Adjust([line], [Change(56, Other)], Today, new HashSet<DateOnly>()), "validation_error", "Dòng điều chỉnh không thuộc kế hoạch hoặc bị lặp."); Untouched(line);
    }

    [Fact, Trait("CaseId", "FORECAST-ADJUST-04"), Trait("Classification", "A")]
    public void Repeated_change_is_rejected_after_the_first_in_memory_change_has_been_applied()
    {
        using var fixture = new ForecastScheduleFixture(); var line = Line(); var change = Change(56);
        Error(() => ProductionForecast.Adjust([line], [change, change], Today, new HashSet<DateOnly>()), "validation_error", "Dòng điều chỉnh không thuộc kế hoạch hoặc bị lặp.");
        Assert.Equal(56, line.PlannedCartons); Assert.Equal(28, line.PreviousCartons); Assert.Equal(Enumerable.Repeat(2, 28), line.DailyCartons); Evidence(line);
    }

    [Fact, Trait("CaseId", "FORECAST-ADJUST-05"), Trait("Classification", "A")]
    public void Unchanged_quantity_is_rejected_without_creating_a_previous_value()
    {
        using var fixture = new ForecastScheduleFixture(); var line = Line(); Error(() => ProductionForecast.Adjust([line], [Change(28)], Today, new HashSet<DateOnly>()), "validation_error", "Số thùng chưa thay đổi."); Untouched(line);
    }

    [Fact, Trait("CaseId", "FORECAST-ADJUST-06"), Trait("Classification", "A")]
    public void Overridden_month_cannot_be_adjusted_even_before_it_starts()
    {
        using var fixture = new ForecastScheduleFixture(); var line = Line(); Error(() => ProductionForecast.Adjust([line], [Change(56)], Today, new HashSet<DateOnly> { February }), "conflict", "Kỳ này đã bắt đầu hoặc đã có kế hoạch riêng."); Untouched(line);
    }

    [Fact, Trait("CaseId", "FORECAST-ADJUST-07"), Trait("Classification", "B")]
    public void Schedule_is_locked_on_its_exact_first_selected_day()
    {
        using var fixture = new ForecastScheduleFixture(); var line = Line(); Error(() => ProductionForecast.Adjust([line], [Change(56)], February, new HashSet<DateOnly>(), plan: Plan()), "conflict", "Kỳ này đã bắt đầu hoặc đã có kế hoạch riêng."); Untouched(line);
    }

    [Fact, Trait("CaseId", "FORECAST-ADJUST-08"), Trait("Classification", "B")]
    public void Negative_one_quantity_is_rejected_after_previous_amount_is_recorded()
    {
        using var fixture = new ForecastScheduleFixture(); var line = Line(); Error(() => ProductionForecast.Adjust([line], [Change(-1)], Today, new HashSet<DateOnly>()), "validation_error", "Số thùng phải nằm trong khoảng 0 đến 279972.");
        Assert.Equal(28, line.PreviousCartons); Assert.Equal(28, line.PlannedCartons); Assert.Equal(Enumerable.Repeat(1, 28), line.DailyCartons); Evidence(line);
    }

    [Fact, Trait("CaseId", "FORECAST-ADJUST-09"), Trait("Classification", "B")]
    public void One_carton_above_monthly_capacity_is_rejected_without_replacing_daily_quantities()
    {
        using var fixture = new ForecastScheduleFixture(); var line = Line(); Error(() => ProductionForecast.Adjust([line], [Change(279973)], Today, new HashSet<DateOnly>()), "validation_error", "Số thùng phải nằm trong khoảng 0 đến 279972.");
        Assert.Equal(28, line.PreviousCartons); Assert.Equal(28, line.PlannedCartons); Assert.Equal(Enumerable.Repeat(1, 28), line.DailyCartons); Evidence(line);
    }

    [Fact, Trait("CaseId", "FORECAST-ADJUST-10"), Trait("Classification", "B")]
    public void Zero_quantity_is_valid_for_a_future_selected_day_even_when_that_day_is_closed()
    {
        // February has begun, but the selected production window starts tomorrow, so it is still editable.
        using var fixture = new ForecastScheduleFixture(); var day = new DateOnly(2027,2,15); var line = Line(); line.PlannedCartons = 1; line.SuggestedCartons = 1; line.PublishedCartons = 1;
        line.DailyCartons = new int[28]; line.DailyCartons[14] = 1; var plan = Plan(day, day);
        ProductionForecast.Adjust([line], [Change(0)], new(2027,2,14), new HashSet<DateOnly>(), [day], plan);
        Assert.Equal(0, line.PlannedCartons); Assert.Equal(1, line.PreviousCartons); Assert.Equal(new int[28], line.DailyCartons); Assert.Equal(1, line.SuggestedCartons); Assert.Equal(1, line.PublishedCartons);
        Assert.Equal(28m, line.OrderedCartons); Assert.Equal(1, line.OrderCount); Assert.Equal(History, line.HistoryMonth); Assert.Equal(Pair, line.ProductId); Assert.Equal(Pair, line.WarehouseId); Assert.Null(line.SourceOrdersJson); Assert.Null(line.AnalysisJson);
    }

}
