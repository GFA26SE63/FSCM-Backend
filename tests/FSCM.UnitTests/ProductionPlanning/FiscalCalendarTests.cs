using FSCM.Application.Features.Inventory;
using FSCM.Application.Features.ProductionPlanning;

namespace FSCM.UnitTests.ProductionPlanning;

public sealed class FiscalCalendarTests
{
    private static readonly TimeSpan Vietnam = TimeSpan.FromHours(7);
    private static DateTimeOffset At(int year, int month, int day, int hour = 0) =>
        new(year, month, day, hour, 0, 0, Vietnam);

    private static readonly FiscalYearSetting Fy2026 =
        new("FY2026", new(2026, 1, 1), new(2026, 12, 31), At(2027, 1, 5, 17));
    private static readonly FiscalYearSetting Fy2027 =
        new("FY2027", new(2027, 1, 1), new(2027, 12, 31), At(2028, 1, 5, 17));

    [Fact]
    public void Normalizes_codes_sorts_by_start_date_and_rejects_invalid_fiscal_years()
    {
        var sorted = FiscalCalendar.Normalize([
            Fy2027 with { Code = " fy2027 " },
            Fy2026 with { Code = "fy2026" },
        ], out var error);
        Assert.Null(error);
        Assert.Equal(["FY2026", "FY2027"], sorted.Select(x => x.Code).ToArray());

        FiscalYearSetting[][] invalid = [
            [Fy2026 with { Code = "   " }],
            [Fy2026 with { StartDate = new(2026, 1, 2) }],
            [Fy2026 with { EndDate = new(2026, 12, 30) }],
            [new("LONG", new(2026, 1, 1), new(2027, 1, 31), At(2027, 2, 1))],
            [Fy2026 with { ClosingAt = At(2026, 12, 30, 23) }],
            [Fy2026, Fy2026 with { StartDate = new(2027, 1, 1), EndDate = new(2027, 12, 31), ClosingAt = At(2028, 1, 5) }],
            [Fy2026, new("OVERLAP", new(2026, 12, 1), new(2027, 11, 30), At(2027, 12, 5))],
        ];
        foreach (var candidate in invalid)
        {
            FiscalCalendar.Normalize(candidate, out var message);
            Assert.False(string.IsNullOrWhiteSpace(message));
        }
    }

    [Fact]
    public void Prevents_editing_or_deleting_a_closed_fiscal_year_while_open_years_remain_editable()
    {
        var before = new[] { Fy2026, Fy2027 };
        // Closed at 2027-01-05 17:00+07; still editable one hour earlier, locked at closing time.
        Assert.Null(FiscalCalendar.ClosedYearChange(before, [Fy2026 with { ClosingAt = At(2027, 1, 5, 18) }, Fy2027],
            At(2027, 1, 5, 16)));

        Assert.NotNull(FiscalCalendar.ClosedYearChange(before, [Fy2027], At(2027, 1, 5, 17)));
        Assert.NotNull(FiscalCalendar.ClosedYearChange(before, [Fy2026 with { ClosingAt = At(2027, 1, 6, 17) }, Fy2027],
            At(2027, 1, 5, 17)));
        Assert.NotNull(FiscalCalendar.ClosedYearChange(before, [Fy2026 with { EndDate = new(2026, 11, 30) }, Fy2027],
            At(2027, 1, 5, 17)));

        // Open FY2027 can still be adjusted after FY2026 closed.
        Assert.Null(FiscalCalendar.ClosedYearChange(before, [Fy2026, Fy2027 with { ClosingAt = At(2028, 1, 10, 17) }],
            At(2027, 1, 5, 17)));
    }

    [Fact]
    public void Blocks_planning_until_previous_year_closes_and_schedules_remaining_days_after_late_close()
    {
        var years = new[] { Fy2026, Fy2027 };
        Assert.Equal("validation_error", Assert.Throws<InventoryOperationException>(() =>
            FiscalCalendar.Plan(years, "FY2027", At(2027, 1, 5, 16), out _)).Code);

        // Books close 2027-01-05 17:00: FY2027 schedules tomorrow (2027-01-06) through 2027-12-31,
        // while keeping locked cutoff at ClosingAt.
        var plan = FiscalCalendar.Plan(years, "fy2027", At(2027, 1, 5, 17), out var cutoff);
        Assert.Equal("year", plan.Period);
        Assert.Equal((new DateOnly(2027, 1, 6), new DateOnly(2027, 12, 31)), (plan.StartDate, plan.EndDate));
        Assert.Equal((new DateOnly(2026, 1, 1), new DateOnly(2026, 12, 31)), (plan.HistoryStart, plan.HistoryEnd));
        Assert.Equal((new DateOnly(2027, 1, 1), Fy2026.ClosingAt), (cutoff.DataEndExclusive, cutoff.LockedAt));
        Assert.Equal(12, ProductionForecast.Months(plan).Length);

        // Missing contiguous predecessor or ended target is also rejected.
        Assert.Equal("validation_error", Assert.Throws<InventoryOperationException>(() =>
            FiscalCalendar.Plan([Fy2026], "FY2026", At(2027, 1, 6), out _)).Code);
        Assert.Equal("validation_error", Assert.Throws<InventoryOperationException>(() =>
            FiscalCalendar.Plan([Fy2027], "FY2027", At(2027, 1, 6), out _)).Code);
    }

    [Fact]
    public void Custom_fiscal_year_boundaries_map_each_month_to_same_month_a_year_earlier()
    {
        var fyPrev = new FiscalYearSetting("FY2026", new(2026, 4, 1), new(2027, 3, 31), At(2027, 4, 5, 17));
        var fyNext = new FiscalYearSetting("FY2027", new(2027, 4, 1), new(2028, 3, 31), At(2028, 4, 5, 17));
        var plan = FiscalCalendar.Plan([fyPrev, fyNext], "FY2027", At(2027, 5, 1, 9), out var cutoff);
        Assert.Equal((new DateOnly(2027, 5, 2), new DateOnly(2028, 3, 31)), (plan.StartDate, plan.EndDate));
        Assert.Equal((new DateOnly(2026, 5, 1), new DateOnly(2027, 3, 31)), (plan.HistoryStart, plan.HistoryEnd));
        Assert.Equal((new DateOnly(2027, 4, 1), fyPrev.ClosingAt), (cutoff.DataEndExclusive, cutoff.LockedAt));
    }
}
