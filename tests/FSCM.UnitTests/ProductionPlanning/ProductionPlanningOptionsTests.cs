using FSCM.Application.Features.Inventory;
using FSCM.Application.Features.ProductionPlanning;

namespace FSCM.UnitTests.ProductionPlanning;

[Trait("ProductionMethod", "ProductionPlanningOptions.Validate()")]
public sealed class ProductionPlanningOptionsTests
{
    [Fact, Trait("CaseId", "PLANNING-OPTIONS-01"), Trait("Classification", "N")]
    public void Default_options_are_valid_and_remain_unchanged()
    {
        var options = new ProductionPlanningOptions();
        Accept(options);
        Assert.True(options.Enabled);
        Assert.Equal(0, options.SafetyDays);
        Assert.Equal(1, options.TransitDays);
        Assert.Empty(options.WarehouseTransitDays);
        Assert.Empty(options.DailyLineCapacity);
        Assert.Empty(options.DaysOff);
        Assert.Empty(options.Holidays);
    }

    [Fact, Trait("CaseId", "PLANNING-OPTIONS-02"), Trait("Classification", "N")]
    public void Per_warehouse_transit_all_supported_lines_and_calendar_settings_are_preserved()
    {
        var options = new ProductionPlanningOptions
        {
            Enabled = false, SafetyDays = 3, TransitDays = 2,
            WarehouseTransitDays = new() { ["WH-A"] = 4, ["WH-B"] = 5 },
            DailyLineCapacity = new() { ["A"] = 100, ["B"] = 200, ["C"] = 300, ["D"] = 400 },
            DaysOff = [DayOfWeek.Saturday, DayOfWeek.Sunday], Holidays = [new(2027, 1, 1)]
        };
        Accept(options);
        Assert.False(options.Enabled);
        Assert.Equal(3, options.SafetyDays);
        Assert.Equal(2, options.TransitDays);
        Assert.Equal(new[] { 4, 5 }, options.WarehouseTransitDays.Values);
        Assert.Equal(new[] { 100, 200, 300, 400 }, options.DailyLineCapacity.Values);
        Assert.Equal([DayOfWeek.Saturday, DayOfWeek.Sunday], options.DaysOff);
        Assert.Equal([new DateOnly(2027, 1, 1)], options.Holidays);
    }

    [Fact, Trait("CaseId", "PLANNING-OPTIONS-03"), Trait("Classification", "A")]
    public void Negative_safety_days_are_rejected() => Reject(new() { SafetyDays = -1 });

    [Fact, Trait("CaseId", "PLANNING-OPTIONS-04"), Trait("Classification", "A")]
    public void Zero_default_transit_days_are_rejected() => Reject(new() { TransitDays = 0 });

    [Fact, Trait("CaseId", "PLANNING-OPTIONS-05"), Trait("Classification", "A")]
    public void A_warehouse_transit_above_the_supported_range_is_rejected() =>
        Reject(new() { WarehouseTransitDays = new() { ["WH-A"] = 28 } });

    [Fact, Trait("CaseId", "PLANNING-OPTIONS-06"), Trait("Classification", "A")]
    public void An_unknown_production_line_is_rejected() => Reject(new() { DailyLineCapacity = new() { ["E"] = 100 } });

    [Fact, Trait("CaseId", "PLANNING-OPTIONS-07"), Trait("Classification", "A")]
    public void Negative_capacity_on_a_supported_line_is_rejected() => Reject(new() { DailyLineCapacity = new() { ["A"] = -1 } });

    [Fact, Trait("CaseId", "PLANNING-OPTIONS-08"), Trait("Classification", "A")]
    public void An_undefined_day_of_week_is_rejected() => Reject(new() { DaysOff = [(DayOfWeek)7] });

    [Fact, Trait("CaseId", "PLANNING-OPTIONS-09"), Trait("Classification", "B")]
    public void Minimum_days_and_zero_capacity_for_a_closed_line_are_valid() =>
        Accept(new() { SafetyDays = 0, TransitDays = 1, WarehouseTransitDays = new() { ["WH-A"] = 1 }, DailyLineCapacity = new() { ["A"] = 0 } });

    [Fact, Trait("CaseId", "PLANNING-OPTIONS-10"), Trait("Classification", "B")]
    public void Maximum_supported_safety_and_transit_days_are_valid() =>
        Accept(new() { SafetyDays = 365, TransitDays = 27, WarehouseTransitDays = new() { ["WH-A"] = 27 } });

    private static void Accept(ProductionPlanningOptions options)
    {
        var before = Snapshot(options);
        Assert.Null(Record.Exception(options.Validate));
        Assert.Equal(before, Snapshot(options));
    }

    private static void Reject(ProductionPlanningOptions options)
    {
        var before = Snapshot(options);
        var error = Assert.Throws<InventoryOperationException>(options.Validate);
        Assert.Equal("validation_error", error.Code);
        Assert.Equal("Kiểm tra số ngày tồn an toàn, vận chuyển, lịch nghỉ và công suất dây chuyền.", error.Message);
        Assert.Equal(before, Snapshot(options));
    }

    private static string Snapshot(ProductionPlanningOptions options) => System.Text.Json.JsonSerializer.Serialize(options);
}
