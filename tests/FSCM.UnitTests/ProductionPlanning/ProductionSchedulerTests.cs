using FSCM.Application.Features.Inventory;
using FSCM.Application.Features.ProductionPlanning;
using FSCM.Domain.Entities;

namespace FSCM.UnitTests.ProductionPlanning;

public sealed class ProductionSchedulerTests
{
    private static readonly DateOnly February = new(2027, 2, 1);

    private static Guid Id(int number) => new(number, 0, 0, new byte[8]);

    private static ProductionPlanLine Row(int cartons, int sku = 1, int warehouse = 1, int transit = 1) =>
        new()
        {
            Month = February, ProductId = Id(sku), Sku = $"SKU{sku}",
            WarehouseId = Id(warehouse), WarehouseCode = $"WH{warehouse}",
            PlannedCartons = cartons, TransitDays = transit
        };

    private static ProductionSupplyBreakdown Supply(ProductionPlanLine row) =>
        new(row.PlannedCartons, row.PlannedCartons, 0, 0, row.TransitDays, 0, 0, 0, 0, 0,
            row.PlannedCartons, 0, null, []);

    private static ProductionPlanningOptions Capacity(int perDay) =>
        new() { DailyLineCapacity = new() { ["A"] = perDay } };

    private static FactoryStandards Factory(params int[] skus) =>
        new(skus.Select(Id).ToArray(), [new("A", [])]);

    private static void CheckTotals(ProductionPlanLine row, ScheduleResult schedule)
    {
        Assert.Equal(DateTime.DaysInMonth(row.Month.Year, row.Month.Month), row.DailyCartons.Length);
        Assert.Equal(row.PlannedCartons, row.DailyCartons.Sum());
        Assert.Equal(row.PlannedCartons, schedule.Lines.Sum(x => x.Cartons) + schedule.UnassignedCartons);
        foreach (var line in schedule.Lines)
        {
            Assert.Equal(row.DailyCartons.Length, line.DailyCartons.Length);
            Assert.Equal(line.Cartons, line.DailyCartons.Sum());
            Assert.All(line.DailyCartons, qty => Assert.InRange(qty, 0, line.CapacityPerDay ?? 9999));
        }
        for (var day = 0; day < row.DailyCartons.Length; day++)
        {
            var placed = schedule.Lines.Sum(x => x.DailyCartons[day]);
            Assert.InRange(row.DailyCartons[day], placed, 9999);
            if (schedule.UnassignedCartons == 0) Assert.Equal(placed, row.DailyCartons[day]);
        }
    }

    [Fact]
    public void A_range_shares_only_selected_working_days_and_can_ship_after_month_end()
    {
        var plan = new ProductionPlan { Id = Guid.NewGuid(), Period = "range", StartDate = new(2027, 2, 25), EndDate = new(2027, 2, 28) };
        var options = Capacity(2);
        options.DaysOff = [DayOfWeek.Saturday];
        options.Holidays = [new(2027, 2, 26)];
        var first = Row(3, transit: 3);
        var second = Row(2, sku: 2);
        var results = ProductionScheduler.Arrange([first, second], options, Factory(1, 2), Supply, plan);
        Assert.False(results[first].Blocked);
        Assert.True(results[second].Blocked);
        Assert.Equal(1, results[second].UnassignedCartons);
        foreach (var (row, schedule) in results)
        {
            Assert.Equal(2, schedule.WorkingDays);
            Assert.Equal(row.PlannedCartons, row.DailyCartons[24] + row.DailyCartons[27]);
            CheckTotals(row, schedule);
        }
    }

    [Fact]
    public void Only_working_days_with_time_to_reach_the_warehouse_receive_cartons()
    {
        var row = Row(41, transit: 3);
        var options = Capacity(4);
        options.DaysOff = [DayOfWeek.Saturday, DayOfWeek.Sunday];
        options.Holidays = [February];
        var schedule = ProductionScheduler.Arrange([row], options, Factory(1), Supply)[row];

        Assert.False(schedule.Blocked);
        Assert.Empty(schedule.Warnings);
        Assert.Equal(18, schedule.WorkingDays);
        Assert.Equal(3, schedule.TransitDays);
        for (var d = 0; d < 28; d++)
        {
            var date = February.AddDays(d);
            if (date == February || options.DaysOff.Contains(date.DayOfWeek) || date.AddDays(3).Month != 2)
                Assert.Equal(0, row.DailyCartons[d]);
            else
                Assert.InRange(row.DailyCartons[d], 2, 3);
        }
        CheckTotals(row, schedule);
    }

    [Fact]
    public void Capacity_is_shared_across_skus_and_warehouses_but_resets_in_the_next_month()
    {
        var first = Row(16);
        var second = Row(20, warehouse: 2);
        var excess = Row(28, sku: 2);
        var next = Row(60);
        next.Month = February.AddMonths(1);
        var result = ProductionScheduler.Arrange([excess, next, second, first], Capacity(2), Factory(1, 2), Supply);

        foreach (var (row, schedule) in result) CheckTotals(row, schedule);
        Assert.False(result[first].Blocked);
        Assert.False(result[second].Blocked);
        Assert.False(result[next].Blocked);
        Assert.True(result[excess].Blocked);
        Assert.Equal(10, result[excess].UnassignedCartons);
        Assert.Equal(18, Assert.Single(result[excess].Lines).Cartons);
        var loads = new[] { first, second, excess }.SelectMany(row => result[row].Lines).ToArray();
        for (var d = 0; d < 28; d++)
            Assert.Equal(d < 27 ? 2 : 0, loads.Sum(line => line.DailyCartons[d]));
        Assert.Equal(60, Assert.Single(result[next].Lines).Cartons);
    }

    [Fact]
    public void A_product_with_a_single_eligible_line_gets_priority_over_a_flexible_product()
    {
        var flexible = Row(10, transit: 27);
        var restricted = Row(9, sku: 2, transit: 27);
        var standards = new FactoryStandards([Id(1), Id(2)], [new("A", []), new("B", [Id(1)])]);
        var options = Capacity(10);
        options.DailyLineCapacity["B"] = 9;
        var result = ProductionScheduler.Arrange([flexible, restricted], options, standards, Supply);

        Assert.Equal("A", Assert.Single(result[restricted].Lines).Code);
        Assert.Equal(9, Assert.Single(result[flexible].Lines, l => l.Code == "B").Cartons);
        Assert.Equal(1, Assert.Single(result[flexible].Lines, l => l.Code == "A").Cartons);
        foreach (var (row, schedule) in result)
        {
            Assert.False(schedule.Blocked);
            CheckTotals(row, schedule);
        }
    }

    [Fact]
    public void Equal_eligibility_orders_by_longer_transit_then_sku_then_warehouse_on_every_run()
    {
        var far = Row(3, sku: 3, transit: 2);
        var first = Row(3);
        var second = Row(3, warehouse: 2);
        var last = Row(3, sku: 2);
        var options = Capacity(8);
        options.Holidays = Enumerable.Range(1, 27).Select(February.AddDays).ToArray();
        var rows = new[] { last, second, first, far };
        foreach (var order in new[] { rows, rows.Reverse().ToArray() })
        {
            var result = ProductionScheduler.Arrange(order, options, Factory(1, 2, 3), Supply);
            Assert.Equal(0, result[far].UnassignedCartons);
            Assert.Equal(0, result[first].UnassignedCartons);
            Assert.Equal(1, result[second].UnassignedCartons);
            Assert.Equal(3, result[last].UnassignedCartons);
            Assert.Empty(result[last].Lines);
            foreach (var (row, schedule) in result) CheckTotals(row, schedule);
        }
    }

    [Fact]
    public void A_collision_is_moved_to_a_free_day_before_capacity_is_reported_short()
    {
        var first = Row(1, transit: 26);
        var second = Row(1, sku: 2, warehouse: 2, transit: 26);
        var result = ProductionScheduler.Arrange([first, second], Capacity(1), Factory(1, 2), Supply);
        Assert.Equal(1, first.DailyCartons[1]);
        Assert.Equal(1, second.DailyCartons[0]);
        foreach (var (row, schedule) in result)
        {
            Assert.False(schedule.Blocked);
            Assert.Empty(schedule.Warnings);
            CheckTotals(row, schedule);
        }
    }

    [Fact]
    public void Moves_a_flexible_day_to_free_the_only_shipping_day_for_a_later_request()
    {
        var twoDays = Row(1, sku: 1, warehouse: 2, transit: 26);
        var oneDay = Row(2, sku: 2, transit: 27);
        var options = Capacity(1);
        options.DailyLineCapacity["B"] = 1;
        var factory = new FactoryStandards([Id(1), Id(2)], [new("A", []), new("B", [Id(2)])]);

        ProductionScheduler.Arrange([twoDays], options, factory, Supply);
        Assert.Equal(1, twoDays.DailyCartons[0]);
        var result = ProductionScheduler.Arrange([twoDays, oneDay], options, factory, Supply);
        Assert.Equal(1, twoDays.DailyCartons[1]);
        Assert.Equal(2, oneDay.DailyCartons[0]);
        foreach (var (row, schedule) in result)
        {
            Assert.False(schedule.Blocked);
            Assert.Empty(schedule.Warnings);
            CheckTotals(row, schedule);
        }
    }

    [Fact]
    public void Can_move_two_existing_loads_across_lines_without_changing_their_totals()
    {
        var first = Row(1, sku: 1, transit: 27);
        var second = Row(1, sku: 2, transit: 27);
        var last = Row(2, sku: 3, transit: 27);
        var options = Capacity(1);
        foreach (var code in new[] { "B", "C", "D" }) options.DailyLineCapacity[code] = 1;
        var standards = new FactoryStandards([Id(1), Id(2), Id(3)], [
            new("A", [Id(1), Id(3)]), new("B", [Id(1), Id(2)]), new("C", [Id(2)]), new("D", [Id(3)])]);

        foreach (var rows in new[] { new[] { first, second, last }, new[] { last, second, first } })
        {
            var result = ProductionScheduler.Arrange(rows, options, standards, Supply);
            Assert.Equal("B", Assert.Single(result[first].Lines).Code);
            Assert.Equal("C", Assert.Single(result[second].Lines).Code);
            Assert.Equal(new[] { "A", "D" }, result[last].Lines.Select(x => x.Code));
            foreach (var (row, schedule) in result)
            {
                Assert.False(schedule.Blocked);
                CheckTotals(row, schedule);
            }
        }
    }

    [Fact]
    public void Partial_reassignment_respects_the_daily_limit_and_reports_the_true_shortfall()
    {
        var large = Row(19_997, sku: 1, warehouse: 2, transit: 26);
        var urgent = Row(4, sku: 2, transit: 27);
        var options = Capacity(10_000);
        options.DailyLineCapacity["B"] = 1;
        var factory = new FactoryStandards([Id(1), Id(2)], [new("A", []), new("B", [Id(2)])]);
        var result = ProductionScheduler.Arrange([large, urgent], options, factory, Supply);

        Assert.Equal(9_998, large.DailyCartons[0]);
        Assert.Equal(9_999, large.DailyCartons[1]);
        Assert.False(result[large].Blocked);
        Assert.True(result[urgent].Blocked);
        Assert.Equal(1, result[urgent].UnassignedCartons);
        foreach (var (row, schedule) in result) CheckTotals(row, schedule);
    }

    [Fact]
    public void Matches_exhaustive_search_for_every_three_product_line_mapping_over_two_days()
    {
        var options = Capacity(1);
        options.DailyLineCapacity["B"] = options.DailyLineCapacity["C"] = 1;
        string[] choices = ["A", "B", "C", "AB", "AC", "BC", "ABC"];
        foreach (var a in choices)
        foreach (var b in choices)
        foreach (var c in choices)
        {
            var rows = new[] { Row(2, 1, transit: 26), Row(2, 2, transit: 27), Row(1, 3, transit: 26) };
            var eligible = new[] { a, b, c };
            var rules = "ABC".Select(code => new FactoryLine(code.ToString(),
                rows.Where((_, i) => eligible[i].Contains(code)).Select(r => r.ProductId).ToArray()))
                .Where(rule => rule.ProductIds.Length > 0).ToArray();
            var result = ProductionScheduler.Arrange(rows, options, new([Id(1), Id(2), Id(3)], rules), Supply);

            // Independent oracle: enumerate every valid slot for each carton, including leaving it out.
            var cartons = rows.SelectMany((r, i) => Enumerable.Repeat(i, r.PlannedCartons)).ToArray();
            var occupied = new HashSet<(char, int)>();
            int Maximum(int index)
            {
                if (index == cartons.Length) return 0;
                var product = cartons[index];
                var best = Maximum(index + 1);
                foreach (var code in eligible[product])
                for (var d = 0; d + rows[product].TransitDays < 28; d++)
                {
                    if (!occupied.Add((code, d))) continue;
                    best = Math.Max(best, 1 + Maximum(index + 1));
                    occupied.Remove((code, d));
                }
                return best;
            }

            Assert.Equal(Maximum(0), result.Values.Sum(r => r.Lines.Sum(l => l.Cartons)));
            foreach (var (row, schedule) in result) CheckTotals(row, schedule);
        }
    }

    [Fact]
    public void Offline_factory_and_unspecified_capacity_warn_without_inventing_a_verified_limit()
    {
        var row = Row(35);
        var offline = ProductionScheduler.Arrange([row], Capacity(2), null, Supply)[row];
        Assert.False(offline.Blocked);
        Assert.NotEmpty(offline.Warnings);
        Assert.Equal(35, offline.UnassignedCartons);
        Assert.Empty(offline.Lines);
        CheckTotals(row, offline);

        var unknown = ProductionScheduler.Arrange([row], new(), Factory(1), Supply)[row];
        Assert.False(unknown.Blocked);
        Assert.NotEmpty(unknown.Warnings);
        Assert.Equal(0, unknown.UnassignedCartons);
        Assert.Null(Assert.Single(unknown.Lines).CapacityPerDay);
        CheckTotals(row, unknown);
    }

    [Fact]
    public void Missing_packaging_ineligible_or_closed_lines_block_assignment_but_keep_draft_totals()
    {
        var row = Row(25);
        var cases = new (ProductionPlanningOptions Options, FactoryStandards Standards)[]
        {
            (Capacity(1), Factory(2)),
            (Capacity(1), new([Id(1)], [new("A", [Id(2)])])),
            (Capacity(0), Factory(1)),
            (Capacity(1), new([Id(1)], []))
        };
        foreach (var (options, standards) in cases)
        {
            var result = ProductionScheduler.Arrange([row], options, standards, Supply)[row];
            Assert.True(result.Blocked);
            Assert.NotEmpty(result.Warnings);
            Assert.Empty(result.Lines);
            Assert.Equal(25, result.UnassignedCartons);
            CheckTotals(row, result);
        }
    }

    [Theory]
    [InlineData(6, true)]
    [InlineData(7, false)]
    public void Minimum_life_is_checked_on_arrival_including_transit(int shelfLife, bool blocked)
    {
        var row = Row(25, transit: 2);
        var schedule = ProductionScheduler.Arrange([row], Capacity(1), Factory(1),
            r => Supply(r) with { MinimumRemainingDays = 5, ShelfLifeDays = shelfLife })[row];
        Assert.Equal(blocked, schedule.Blocked);
        Assert.Equal(blocked ? 25 : 0, schedule.UnassignedCartons);
        CheckTotals(row, schedule);
    }

    [Fact]
    public void Zero_quantity_clears_an_earlier_schedule_even_if_no_working_day_remains()
    {
        var row = Row(1, transit: 27);
        var options = Capacity(1);
        ProductionScheduler.Arrange([row], options, Factory(1), Supply);
        Assert.Equal(1, row.DailyCartons[0]);
        options.Holidays = [February];
        Assert.Throws<InventoryOperationException>(() => ProductionScheduler.Arrange([row], options, Factory(1), Supply));
        row.PlannedCartons = 0;
        var result = ProductionScheduler.Arrange([row], options, null, Supply)[row];
        Assert.False(result.Blocked);
        Assert.Empty(result.Warnings);
        Assert.Empty(result.Lines);
        Assert.Equal(0, result.WorkingDays);
        CheckTotals(row, result);
    }

    [Fact]
    public void Cannot_assign_more_than_9999_cartons_per_day_even_with_more_line_capacity()
    {
        var row = Row(10_000, transit: 27);
        Assert.Throws<InventoryOperationException>(() =>
            ProductionScheduler.Arrange([row], Capacity(12_000), Factory(1), Supply));
    }
}
