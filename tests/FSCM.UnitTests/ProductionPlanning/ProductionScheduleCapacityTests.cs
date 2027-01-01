using System.Globalization;
using FSCM.Application.Features.Inventory;
using FSCM.Application.Features.ProductionPlanning;
using FSCM.Domain.Entities;

namespace FSCM.UnitTests.ProductionPlanning;

[Trait("ProductionMethod", "ProductionScheduler.Arrange(IEnumerable<ProductionPlanLine> rows, ProductionPlanningOptions options, FactoryStandards? standards, Func<ProductionPlanLine, ProductionSupplyBreakdown> supply, ProductionPlan? plan = null)")]
public sealed class ProductionScheduleCapacityTests
{
    private static readonly DateOnly February = new(2027,2,1);
    private static Guid Id(int value) => new(value, 0, 0, new byte[8]);
    private static ProductionPlanLine Row(int quantity, int sku = 1, int transit = 1) => new()
    {
        PlanId = ForecastScheduleFixture.PlanId, Month = February, ProductId = Id(sku), WarehouseId = Id(sku),
        Sku = "SKU" + sku.ToString("000", CultureInfo.InvariantCulture), ProductName = "Product " + sku,
        WarehouseCode = "WH-" + sku.ToString("000", CultureInfo.InvariantCulture), WarehouseName = "Warehouse " + sku,
        PlannedCartons = quantity, SuggestedCartons = quantity, OrderedCartons = quantity, TransitDays = transit,
        OrderCount = 1, HistoryMonth = new(2026,11,1), SourceOrdersJson = null
    };
    private static ProductionPlanningOptions Options(int capacity = 2, int transit = 1) => new() { TransitDays = transit, DailyLineCapacity = new() { ["A"] = capacity } };
    private static FactoryStandards Factory(params int[] products) => new(products.Select(Id).ToArray(), [new("A", [])]);
    private static int[] Daily(int length, params (int Day, int Quantity)[] entries)
    { var values = new int[length]; foreach (var entry in entries) values[entry.Day - 1] = entry.Quantity; return values; }

    [Fact, Trait("CaseId", "PRODUCTION-SCHEDULE-01"), Trait("Classification", "N")]
    public void Shared_line_capacity_spreads_colliding_SKUs_and_resets_for_the_next_month()
    {
        using var culture = new ForecastScheduleFixture(); var first = Row(3); var second = Row(1, 2); var march = Row(4); march.Month = new(2027,3,1);
        var options = Options(); options.Holidays = Enumerable.Range(2, 26).Select(February.AddDays).Concat(Enumerable.Range(2, 29).Select(march.Month.AddDays)).ToArray();
        var supply = new SupplySpy(); var result = ProductionScheduler.Arrange([march, second, first], options, Factory(1, 2), supply.Read);
        Assert.Equal(3, result.Count);
        Scheduled(first, result[first], Daily(28, (1,1), (2,2)), 2); Load(Assert.Single(result[first].Lines), "A", 3, Daily(28, (1,1), (2,2)), 2);
        Scheduled(second, result[second], Daily(28, (1,1)), 2); Load(Assert.Single(result[second].Lines), "A", 1, Daily(28, (1,1)), 2);
        Scheduled(march, result[march], Daily(31, (1,2), (2,2)), 2); Load(Assert.Single(result[march].Lines), "A", 4, Daily(31, (1,2), (2,2)), 2);
        Assert.Equal(new[] { 2, 2 }, new[] { first.DailyCartons[0] + second.DailyCartons[0], first.DailyCartons[1] + second.DailyCartons[1] });
        supply.OnceEach(first, second, march);
    }

    [Fact, Trait("CaseId", "PRODUCTION-SCHEDULE-02"), Trait("Classification", "N")]
    public void Augmenting_path_moves_two_existing_loads_to_free_the_last_products_eligible_lines()
    {
        using var culture = new ForecastScheduleFixture(); var first = Row(1, 1, 27); var second = Row(1, 2, 27); var last = Row(2, 3, 27);
        var options = Options(1, 27); foreach (var code in new[] { "B", "C", "D" }) options.DailyLineCapacity[code] = 1;
        var factory = new FactoryStandards([Id(1), Id(2), Id(3)], [new("A", [Id(1), Id(3)]), new("B", [Id(1), Id(2)]), new("C", [Id(2)]), new("D", [Id(3)])]);
        var supply = new SupplySpy(); var result = ProductionScheduler.Arrange([last, second, first], options, factory, supply.Read);
        Scheduled(first, result[first], Daily(28, (1,1)), 1); Load(Assert.Single(result[first].Lines), "B", 1, Daily(28, (1,1)), 1);
        Scheduled(second, result[second], Daily(28, (1,1)), 1); Load(Assert.Single(result[second].Lines), "C", 1, Daily(28, (1,1)), 1);
        Scheduled(last, result[last], Daily(28, (1,2)), 1); Assert.Equal(new[] { "A", "D" }, result[last].Lines.Select(l => l.Code));
        Assert.All(result[last].Lines, l => Load(l, l.Code, 1, Daily(28, (1,1)), 1));
        Assert.Equal(new[] { first, second, last }, supply.Calls); Assert.Equal(3, result.Count);
    }

    [Fact, Trait("CaseId", "PRODUCTION-SCHEDULE-03"), Trait("Classification", "A")]
    public void Offline_factory_keeps_only_draft_daily_totals_without_claiming_verified_line_assignments()
    {
        using var culture = new ForecastScheduleFixture(); var row = Row(27); var supply = new SupplySpy();
        var result = ProductionScheduler.Arrange([row], Options(), null, supply.Read); var schedule = Assert.Single(result).Value;
        var expected = Enumerable.Repeat(1, 28).ToArray(); expected[27] = 0;
        Scheduled(row, schedule, expected, 27, unassigned: 27,
            warnings: ["Chưa đồng bộ được quy chuẩn từ nhà máy. Lịch chỉ là dự kiến, cần kiểm tra dây chuyền trước khi duyệt."]);
        Assert.Empty(schedule.Lines); supply.OnceEach(row);
    }

    [Fact, Trait("CaseId", "PRODUCTION-SCHEDULE-04"), Trait("Classification", "A")]
    public void Missing_packaging_blocks_assignment_but_preserves_all_unassigned_draft_cartons()
    {
        using var culture = new ForecastScheduleFixture(); var row = Row(27); var supply = new SupplySpy();
        var result = ProductionScheduler.Arrange([row], Options(), new([], [new("A", [])]), supply.Read); var schedule = Assert.Single(result).Value;
        var expected = Enumerable.Repeat(1, 28).ToArray(); expected[27] = 0;
        Scheduled(row, schedule, expected, 27, unassigned: 27, blocked: true,
            warnings: ["Thiếu quy chuẩn đóng gói của SKU tại nhà máy.", "Còn 27 thùng chưa xếp được lên dây chuyền. Cần giảm lượng hoặc lập lại sau khi cập nhật quy chuẩn, công suất."]);
        Assert.Empty(schedule.Lines); supply.OnceEach(row);
    }

    [Fact, Trait("CaseId", "PRODUCTION-SCHEDULE-05"), Trait("Classification", "A")]
    public void Shelf_life_below_minimum_after_transit_blocks_all_factory_loads()
    {
        using var culture = new ForecastScheduleFixture(); var row = Row(26, transit: 2); var supply = new SupplySpy(6, 5, ["Hạn dùng có thể không đủ sau vận chuyển và mức hạn dùng tối thiểu."]);
        var result = ProductionScheduler.Arrange([row], Options(transit: 2), Factory(1), supply.Read); var schedule = Assert.Single(result).Value;
        var expected = Enumerable.Repeat(1, 28).ToArray(); expected[26] = 0; expected[27] = 0;
        Scheduled(row, schedule, expected, 26, unassigned: 26, blocked: true,
            warnings: ["Hạn dùng còn lại khi đến kho thấp hơn mức yêu cầu.", "Còn 26 thùng chưa xếp được lên dây chuyền. Cần giảm lượng hoặc lập lại sau khi cập nhật quy chuẩn, công suất."]);
        Assert.Empty(schedule.Lines); supply.OnceEach(row);
    }

    [Fact, Trait("CaseId", "PRODUCTION-SCHEDULE-06"), Trait("Classification", "B")]
    public void Last_selected_range_day_can_ship_after_month_end_at_exact_minimum_remaining_life()
    {
        using var culture = new ForecastScheduleFixture(); var row = Row(3, transit: 2); var supply = new SupplySpy(7, 5, ["Hạn dùng có thể không đủ sau vận chuyển và mức hạn dùng tối thiểu."]);
        var plan = new ProductionPlan { Id = ForecastScheduleFixture.PlanId, Period = "range", StartDate = new(2027,2,28), EndDate = new(2027,2,28) };
        var result = ProductionScheduler.Arrange([row], Options(3, 2), Factory(1), supply.Read, plan); var schedule = Assert.Single(result).Value;
        Scheduled(row, schedule, Daily(28, (28,3)), 1); Load(Assert.Single(schedule.Lines), "A", 3, Daily(28, (28,3)), 3); supply.OnceEach(row);
    }

    [Fact, Trait("CaseId", "PRODUCTION-SCHEDULE-07"), Trait("Classification", "B")]
    public void Exact_daily_carton_limit_is_allowed_with_an_explicit_warning_when_line_capacity_is_unknown()
    {
        using var culture = new ForecastScheduleFixture(); var row = Row(9999, transit: 27); var supply = new SupplySpy(); var options = new ProductionPlanningOptions { TransitDays = 27 };
        var result = ProductionScheduler.Arrange([row], options, Factory(1), supply.Read); var schedule = Assert.Single(result).Value;
        Scheduled(row, schedule, Daily(28, (1,9999)), 1, warnings: ["Thiếu công suất ngày của một số dây chuyền. Cần kiểm tra trước khi duyệt."]);
        Load(Assert.Single(schedule.Lines), "A", 9999, Daily(28, (1,9999)), null); supply.OnceEach(row);
    }

    [Fact, Trait("CaseId", "PRODUCTION-SCHEDULE-08"), Trait("Classification", "B")]
    public void One_carton_above_daily_limit_is_rejected_even_when_line_capacity_is_higher()
    {
        using var culture = new ForecastScheduleFixture(); var row = Row(10000, transit: 27); row.DailyCartons = [10000]; var supply = new SupplySpy();
        var error = Assert.Throws<InventoryOperationException>(() => ProductionScheduler.Arrange([row], Options(12000, 27), Factory(1), supply.Read));
        Assert.Equal("validation_error", error.Code); Assert.Equal("Số thùng SKU001 vượt giới hạn 9.999 thùng mỗi ngày làm việc tại WH-001.", error.Message);
        Assert.Equal(10000, row.PlannedCartons); Assert.Equal(new int[28], row.DailyCartons); supply.OnceEach(row);
    }

    [Fact, Trait("CaseId", "PRODUCTION-SCHEDULE-09"), Trait("Classification", "B")]
    public void Zero_quantity_clears_stale_daily_totals_even_when_no_shipping_day_remains()
    {
        using var culture = new ForecastScheduleFixture(); var row = Row(0, transit: 27); row.DailyCartons = Daily(28, (1,1)); var supply = new SupplySpy(); var options = Options(1, 27); options.Holidays = [February];
        var result = ProductionScheduler.Arrange([row], options, null, supply.Read); var schedule = Assert.Single(result).Value;
        Scheduled(row, schedule, new int[28], 0); Assert.Empty(schedule.Lines); supply.OnceEach(row);
    }

    [Fact, Trait("CaseId", "PRODUCTION-SCHEDULE-10"), Trait("Classification", "B")]
    public void Positive_quantity_with_zero_shipping_days_is_rejected_after_clearing_stale_totals()
    {
        using var culture = new ForecastScheduleFixture(); var row = Row(1, transit: 27); row.DailyCartons = [1]; var supply = new SupplySpy(); var options = Options(1, 27); options.Holidays = [February];
        var error = Assert.Throws<InventoryOperationException>(() => ProductionScheduler.Arrange([row], options, Factory(1), supply.Read));
        Assert.Equal("validation_error", error.Code); Assert.Equal("Không còn ngày làm việc phù hợp trong kỳ đã chọn cho kho WH-001 vào tháng 02/2027.", error.Message);
        Assert.Equal(1, row.PlannedCartons); Assert.Equal(new int[28], row.DailyCartons); supply.OnceEach(row);
    }

    private static void Scheduled(ProductionPlanLine row, ScheduleResult schedule, int[] daily, int days, int unassigned = 0, bool blocked = false, string[]? warnings = null)
    {
        Assert.Equal(daily, row.DailyCartons); Assert.Equal(row.PlannedCartons, row.DailyCartons.Sum()); Assert.Equal(days, schedule.WorkingDays); Assert.Equal(row.TransitDays, schedule.TransitDays);
        Assert.Equal(unassigned, schedule.UnassignedCartons); Assert.Equal(blocked, schedule.Blocked); Assert.Equal(warnings ?? [], schedule.Warnings);
        Assert.Equal(row.PlannedCartons - unassigned, schedule.Lines.Sum(l => l.Cartons)); Assert.Equal(row.PlannedCartons, row.SuggestedCartons); Assert.Equal((decimal)row.PlannedCartons, row.OrderedCartons);
        Assert.Equal(ForecastScheduleFixture.PlanId, row.PlanId); Assert.Equal(new DateOnly(2026,11,1), row.HistoryMonth); Assert.Equal(1, row.OrderCount); Assert.Null(row.SourceOrdersJson);
        Assert.Null(row.PreviousCartons); Assert.Null(row.ModifiedAt); Assert.Null(row.ModifiedBy); Assert.False(row.Recalculated);
    }
    private static void Load(ProductionLineLoad load, string code, int quantity, int[] daily, int? capacity)
    { Assert.Equal(code, load.Code); Assert.Equal(quantity, load.Cartons); Assert.Equal(daily, load.DailyCartons); Assert.Equal(capacity, load.CapacityPerDay); }
    private sealed class SupplySpy(int? shelfLife = 60, int minimum = 0, string[]? warnings = null)
    {
        internal List<ProductionPlanLine> Calls { get; } = [];
        internal ProductionSupplyBreakdown Read(ProductionPlanLine row)
        {
            Calls.Add(row);
            return new(row.SuggestedCartons, row.OrderedCartons, 0, 0, row.TransitDays, 0, 0, 0, 0, 0, row.OrderedCartons, 0, null, warnings ?? [], MinimumRemainingDays: minimum, ShelfLifeDays: shelfLife);
        }
        internal void OnceEach(params ProductionPlanLine[] rows)
        { Assert.Equal(rows.Length, Calls.Count); Assert.All(rows, row => Assert.Single(Calls, c => ReferenceEquals(c, row))); }
    }
}
