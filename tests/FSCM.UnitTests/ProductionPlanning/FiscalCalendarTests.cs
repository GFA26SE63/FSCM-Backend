using FSCM.Application.Features.Inventory;
using FSCM.Application.Features.ProductionPlanning;
using FSCM.Domain.Entities;

namespace FSCM.UnitTests.ProductionPlanning;

internal static class FiscalFixture
{
    internal static DateTimeOffset At(int y, int m, int d, int hour = 0) =>
        new(y, m, d, hour, 0, 0, TimeSpan.FromHours(7));
    internal static readonly FiscalYearSetting Previous =
        new("FY2026", new(2026, 1, 1), new(2026, 12, 31), At(2027, 1, 5, 17));
    internal static readonly FiscalYearSetting Target =
        new("FY2027", new(2027, 1, 1), new(2027, 12, 31), At(2028, 1, 5, 17));
}
[Trait("ProductionMethod", "FiscalCalendar.Normalize(IEnumerable<FiscalYearSetting>? years, out string? error)")]
public sealed class FiscalCalendarNormalizeTests
{
    private static readonly FiscalYearSetting Previous = FiscalFixture.Previous;
    private static readonly FiscalYearSetting Target = FiscalFixture.Target;
    [Fact, Trait("CaseId", "FY-NORMALIZE-01"), Trait("Classification", "N")]
    public void Codes_are_normalized_and_sorted_without_mutating_input()
    {
        var first = Target with { Code = " fy2027 " };
        var second = Previous with { Code = "fy2026" };
        FiscalYearSetting[] input = [first, second];
        var result = FiscalCalendar.Normalize(input, out var error);
        Assert.Null(error);
        Assert.Equal([second with { Code = "FY2026" }, first with { Code = "FY2027" }], result);
        Assert.Same(first, input[0]);
        Assert.Same(second, input[1]);
        Assert.Equal(" fy2027 ", input[0].Code);
    }

    [Fact, Trait("CaseId", "FY-NORMALIZE-02"), Trait("Classification", "A")]
    public void Whitespace_code_is_rejected()
    {
        Reject([Previous with { Code = "   " }], "Mã năm tài chính phải có từ 1 đến 20 ký tự.");
    }

    [Fact, Trait("CaseId", "FY-NORMALIZE-03"), Trait("Classification", "A")]
    public void Start_after_the_first_of_the_month_is_rejected()
    {
        Reject([Previous with { StartDate = new(2026, 1, 2) }], "FY2026: Từ ngày phải là ngày đầu tháng.");
    }

    [Fact, Trait("CaseId", "FY-NORMALIZE-04"), Trait("Classification", "A")]
    public void End_before_the_last_of_the_month_is_rejected()
    {
        Reject([Previous with { EndDate = new(2026, 12, 30) }], "FY2026: Tới ngày phải là ngày cuối tháng.");
    }

    [Fact, Trait("CaseId", "FY-NORMALIZE-05"), Trait("Classification", "A")]
    public void Thirteen_calendar_months_are_rejected()
    {
        Reject([new("LONG", new(2026, 1, 1), new(2027, 1, 31), FiscalFixture.At(2027, 2, 1))], "LONG: Năm tài chính phải dài từ 1 đến 12 tháng.");
    }

    [Fact, Trait("CaseId", "FY-NORMALIZE-06"), Trait("Classification", "A")]
    public void Closing_before_the_final_Vietnam_day_is_rejected()
    {
        Reject([Previous with { ClosingAt = FiscalFixture.At(2026, 12, 30, 23) }], "FY2026: Thời điểm chốt sổ phải từ ngày 31/12/2026 trở đi.");
    }

    [Fact, Trait("CaseId", "FY-NORMALIZE-07"), Trait("Classification", "A")]
    public void Duplicate_codes_are_detected_after_normalization()
    {
        Reject([Previous, Target with { Code = " fy2026 " }], "Mã năm tài chính không được trùng nhau.");
    }

    [Fact, Trait("CaseId", "FY-NORMALIZE-08"), Trait("Classification", "A")]
    public void Overlaps_are_detected_after_sorting()
    {
        Reject([new("OVERLAP", new(2026, 12, 1), new(2027, 11, 30), FiscalFixture.At(2027, 12, 5)), Previous], "FY2026 và OVERLAP bị chồng lấn thời gian.");
    }

    [Fact, Trait("CaseId", "FY-NORMALIZE-09"), Trait("Classification", "B")]
    public void Exactly_fifty_nonoverlapping_years_are_accepted()
    {
        var input = Years(50);
        Assert.Equal(input, FiscalCalendar.Normalize(input, out var error));
        Assert.Null(error);
    }

    [Fact, Trait("CaseId", "FY-NORMALIZE-10"), Trait("Classification", "B")]
    public void The_fifty_first_year_rejects_the_whole_configuration()
    {
        Reject(Years(51), "Chỉ cấu hình tối đa 50 năm tài chính.");
    }

    private static FiscalYearSetting[] Years(int count) => Enumerable.Range(2000, count)
        .Select(y => new FiscalYearSetting($"FY{y}", new(y, 1, 1), new(y, 12, 31), FiscalFixture.At(y + 1, 1, 5)))
        .ToArray();

    private static void Reject(FiscalYearSetting[] input, string message)
    {
        var snapshot = input.ToArray();
        Assert.Empty(FiscalCalendar.Normalize(input, out var error));
        Assert.Equal(message, error);
        Assert.Equal(snapshot, input);
    }
}

[Trait("ProductionMethod", "FiscalCalendar.ClosedYearChange(IEnumerable<FiscalYearSetting> before, IEnumerable<FiscalYearSetting> after, DateTimeOffset now)")]
public sealed class FiscalCalendarClosedYearChangeTests
{
    private static readonly FiscalYearSetting Previous = FiscalFixture.Previous;
    private static readonly FiscalYearSetting Target = FiscalFixture.Target;
    [Fact, Trait("CaseId", "FY-CHANGE-01"), Trait("Classification", "N")]
    public void Unchanged_closed_years_allow_configuration_reordering()
    {
        Assert.Null(FiscalCalendar.ClosedYearChange([Previous, Target], [Target, Previous], Previous.ClosingAt.AddDays(1)));
    }

    [Fact, Trait("CaseId", "FY-CHANGE-02"), Trait("Classification", "N")]
    public void A_new_open_year_can_be_added_while_closed_years_are_preserved()
    {
        Assert.Null(FiscalCalendar.ClosedYearChange([Previous], [Previous, Target], Previous.ClosingAt));
    }

    [Fact, Trait("CaseId", "FY-CHANGE-03"), Trait("Classification", "N")]
    public void An_open_year_can_change_after_another_year_closed()
    {
        Assert.Null(FiscalCalendar.ClosedYearChange([Previous, Target], [Previous, Target with { ClosingAt = FiscalFixture.At(2028, 1, 10, 17) }], Previous.ClosingAt));
    }

    [Fact, Trait("CaseId", "FY-CHANGE-04"), Trait("Classification", "A")]
    public void A_closed_year_cannot_be_deleted()
    {
        Reject([]);
    }

    [Fact, Trait("CaseId", "FY-CHANGE-05"), Trait("Classification", "A")]
    public void A_closed_year_start_cannot_change()
    {
        Reject([Previous with { StartDate = new(2026, 2, 1) }]);
    }

    [Fact, Trait("CaseId", "FY-CHANGE-06"), Trait("Classification", "A")]
    public void A_closed_year_end_cannot_change()
    {
        Reject([Previous with { EndDate = new(2026, 11, 30) }]);
    }

    [Fact, Trait("CaseId", "FY-CHANGE-07"), Trait("Classification", "A")]
    public void A_closed_year_closing_instant_cannot_change()
    {
        Reject([Previous with { ClosingAt = Previous.ClosingAt.AddDays(1) }]);
    }

    [Fact, Trait("CaseId", "FY-CHANGE-08"), Trait("Classification", "B")]
    public void The_last_tick_before_closing_still_allows_an_edit()
    {
        Assert.Null(FiscalCalendar.ClosedYearChange([Previous], [Previous with { ClosingAt = Previous.ClosingAt.AddHours(1) }], Previous.ClosingAt.AddTicks(-1)));
    }

    [Fact, Trait("CaseId", "FY-CHANGE-09"), Trait("Classification", "B")]
    public void The_exact_closing_instant_locks_edits()
    {
        Assert.Equal(Locked, FiscalCalendar.ClosedYearChange([Previous], [Previous with { ClosingAt = Previous.ClosingAt.AddHours(1) }], Previous.ClosingAt));
    }

    [Fact, Trait("CaseId", "FY-CHANGE-10"), Trait("Classification", "B")]
    public void An_empty_previous_configuration_has_no_closed_year_to_lock()
    {
        Assert.Null(FiscalCalendar.ClosedYearChange([], [Previous], Previous.ClosingAt));
    }

    private const string Locked = "FY2026 đã chốt sổ lúc 05/01/2027 17:00 nên không thể sửa hoặc xóa.";
    private static void Reject(FiscalYearSetting[] after) => Assert.Equal(Locked,
        FiscalCalendar.ClosedYearChange([Previous], after, Previous.ClosingAt.AddTicks(1)));
}

[Trait("ProductionMethod", "FiscalCalendar.Blocker(IReadOnlyCollection<FiscalYearSetting> years, FiscalYearSetting target, DateTimeOffset now, DateOnly today)")]
public sealed class FiscalCalendarBlockerTests
{
    private static readonly FiscalYearSetting Previous = FiscalFixture.Previous;
    private static readonly FiscalYearSetting Target = FiscalFixture.Target;
    [Fact, Trait("CaseId", "FY-BLOCKER-01"), Trait("Classification", "N")]
    public void A_closed_contiguous_predecessor_allows_an_active_target()
    {
        Assert.Null(FiscalCalendar.Blocker([Previous, Target], Target, Previous.ClosingAt.AddDays(1), new(2027, 1, 6)));
    }

    [Fact, Trait("CaseId", "FY-BLOCKER-02"), Trait("Classification", "N")]
    public void Collection_order_does_not_affect_predecessor_selection()
    {
        Assert.Null(FiscalCalendar.Blocker([Target, Previous], Target, Previous.ClosingAt.AddDays(2), new(2027, 1, 7)));
    }

    [Fact, Trait("CaseId", "FY-BLOCKER-03"), Trait("Classification", "N")]
    public void Custom_fiscal_years_use_the_configured_boundary()
    {
        var previous = new FiscalYearSetting("OLD", new(2026, 4, 1), new(2027, 3, 31), FiscalFixture.At(2027, 4, 5));
        var target = new FiscalYearSetting("NEXT", new(2027, 4, 1), new(2028, 3, 31), FiscalFixture.At(2028, 4, 5));
        Assert.Null(FiscalCalendar.Blocker([previous, target], target, previous.ClosingAt, new(2027, 4, 5)));
    }

    [Fact, Trait("CaseId", "FY-BLOCKER-04"), Trait("Classification", "A")]
    public void An_ended_target_is_rejected_before_predecessor_lookup()
    {
        Assert.Equal("Năm tài chính FY2027 đã kết thúc.", FiscalCalendar.Blocker([], Target, FiscalFixture.At(2028, 1, 1), new(2028, 1, 1)));
    }

    [Fact, Trait("CaseId", "FY-BLOCKER-05"), Trait("Classification", "A")]
    public void An_unconfigured_predecessor_reports_the_required_end_date()
    {
        Assert.Equal(Missing, FiscalCalendar.Blocker([Target], Target, Previous.ClosingAt, new(2027, 1, 5)));
    }

    [Fact, Trait("CaseId", "FY-BLOCKER-06"), Trait("Classification", "A")]
    public void A_gap_between_years_does_not_count_as_a_predecessor()
    {
        Assert.Equal(Missing, FiscalCalendar.Blocker([Previous with { EndDate = new(2026, 11, 30) }, Target], Target, Previous.ClosingAt, new(2027, 1, 5)));
    }

    [Fact, Trait("CaseId", "FY-BLOCKER-07"), Trait("Classification", "A")]
    public void An_open_predecessor_reports_its_Vietnam_deadline()
    {
        Assert.Equal(Open, FiscalCalendar.Blocker([Previous, Target], Target, FiscalFixture.At(2027, 1, 4), new(2027, 1, 4)));
    }

    [Fact, Trait("CaseId", "FY-BLOCKER-08"), Trait("Classification", "B")]
    public void The_target_final_day_is_already_too_late()
    {
        Assert.Equal("Năm tài chính FY2027 đã kết thúc.", FiscalCalendar.Blocker([Previous, Target], Target, FiscalFixture.At(2027, 12, 31), Target.EndDate));
    }

    [Fact, Trait("CaseId", "FY-BLOCKER-09"), Trait("Classification", "B")]
    public void One_tick_before_predecessor_closing_is_still_blocked()
    {
        Assert.Equal(Open, FiscalCalendar.Blocker([Previous, Target], Target, Previous.ClosingAt.AddTicks(-1), new(2027, 1, 5)));
    }

    [Fact, Trait("CaseId", "FY-BLOCKER-10"), Trait("Classification", "B")]
    public void The_exact_closing_instant_is_allowed_with_a_UTC_offset()
    {
        Assert.Null(FiscalCalendar.Blocker([Previous, Target], Target, Previous.ClosingAt.ToUniversalTime(), new(2027, 1, 5)));
    }

    private const string Missing = "Chưa cấu hình năm tài chính liền trước FY2027 (kết thúc ngày 31/12/2026).";
    private const string Open = "FY2026 chưa chốt sổ. Lập lịch FY2027 sau 05/01/2027 17:00.";
}

[Trait("ProductionMethod", "FiscalCalendar.Plan(IReadOnlyCollection<FiscalYearSetting> years, string code, DateTimeOffset now, out FiscalCutoff cutoff)")]
public sealed class FiscalCalendarPlanTests
{
    private static readonly FiscalYearSetting Previous = FiscalFixture.Previous;
    private static readonly FiscalYearSetting Target = FiscalFixture.Target;
    [Fact, Trait("CaseId", "FY-PLAN-01"), Trait("Classification", "N")]
    public void Late_closing_schedules_tomorrow_with_locked_history()
    {
        var plan = FiscalCalendar.Plan([Previous, Target], " fy2027 ", Previous.ClosingAt.AddHours(1), out var cutoff);
        AssertPlan(plan, cutoff, Previous, Target, new(2027, 1, 6), new(2026, 1, 1), new(2026, 12, 31));
    }

    [Fact, Trait("CaseId", "FY-PLAN-02"), Trait("Classification", "N")]
    public void Custom_fiscal_years_map_each_remaining_month_to_a_year_earlier()
    {
        var previous = new FiscalYearSetting("FY2026", new(2026, 4, 1), new(2027, 3, 31), FiscalFixture.At(2027, 4, 5, 17));
        var target = new FiscalYearSetting("FY2027", new(2027, 4, 1), new(2028, 3, 31), FiscalFixture.At(2028, 4, 5, 17));
        var plan = FiscalCalendar.Plan([previous, target], "FY2027", FiscalFixture.At(2027, 5, 1, 9), out var cutoff);
        AssertPlan(plan, cutoff, previous, target, new(2027, 5, 2), new(2026, 5, 1), new(2027, 3, 31));
    }

    [Fact, Trait("CaseId", "FY-PLAN-03"), Trait("Classification", "N")]
    public void A_short_target_limits_history_to_the_matching_months()
    {
        var target = Target with { EndDate = new(2027, 6, 30) };
        var plan = FiscalCalendar.Plan([Previous, target], "FY2027", FiscalFixture.At(2027, 2, 15), out var cutoff);
        AssertPlan(plan, cutoff, Previous, target, new(2027, 2, 16), new(2026, 2, 1), new(2026, 6, 30));
    }

    [Fact, Trait("CaseId", "FY-PLAN-04"), Trait("Classification", "A")]
    public void An_unknown_code_is_rejected()
    {
        Reject([Previous, Target], "MISSING", Previous.ClosingAt, "Chọn năm tài chính đã cấu hình để lập lịch.");
    }

    [Fact, Trait("CaseId", "FY-PLAN-05"), Trait("Classification", "A")]
    public void A_missing_predecessor_prevents_planning()
    {
        Reject([Target], "FY2027", Previous.ClosingAt, "Chưa cấu hình năm tài chính liền trước FY2027 (kết thúc ngày 31/12/2026).");
    }

    [Fact, Trait("CaseId", "FY-PLAN-06"), Trait("Classification", "A")]
    public void An_open_predecessor_prevents_planning()
    {
        Reject([Previous, Target], "FY2027", Previous.ClosingAt.AddHours(-1), "FY2026 chưa chốt sổ. Lập lịch FY2027 sau 05/01/2027 17:00.");
    }

    [Fact, Trait("CaseId", "FY-PLAN-07"), Trait("Classification", "A")]
    public void An_ended_target_prevents_planning()
    {
        Reject([Previous, Target], "FY2027", FiscalFixture.At(2028, 1, 1), "Năm tài chính FY2027 đã kết thúc.");
    }

    [Fact, Trait("CaseId", "FY-PLAN-08"), Trait("Classification", "B")]
    public void The_exact_closing_tick_unlocks_the_annual_plan()
    {
        var plan = FiscalCalendar.Plan([Previous, Target], "FY2027", Previous.ClosingAt, out var cutoff);
        AssertPlan(plan, cutoff, Previous, Target, new(2027, 1, 6), new(2026, 1, 1), new(2026, 12, 31));
    }

    [Fact, Trait("CaseId", "FY-PLAN-09"), Trait("Classification", "B")]
    public void UTC_midnight_conversion_uses_the_next_Vietnam_day()
    {
        var now = new DateTimeOffset(2027, 1, 31, 17, 0, 0, TimeSpan.Zero);
        var plan = FiscalCalendar.Plan([Previous, Target], "FY2027", now, out var cutoff);
        AssertPlan(plan, cutoff, Previous, Target, new(2027, 2, 2), new(2026, 2, 1), new(2026, 12, 31));
    }

    [Fact, Trait("CaseId", "FY-PLAN-10"), Trait("Classification", "B")]
    public void The_penultimate_day_leaves_exactly_one_schedulable_day()
    {
        var plan = FiscalCalendar.Plan([Previous, Target], "FY2027", FiscalFixture.At(2027, 12, 30), out var cutoff);
        AssertPlan(plan, cutoff, Previous, Target, new(2027, 12, 31), new(2026, 12, 1), new(2026, 12, 31));
    }

    private static void Reject(IReadOnlyCollection<FiscalYearSetting> years, string code, DateTimeOffset now, string message)
    {
        var error = Assert.Throws<InventoryOperationException>(() => FiscalCalendar.Plan(years, code, now, out _));
        Assert.Equal("validation_error", error.Code);
        Assert.Equal(message, error.Message);
    }

    private static void AssertPlan(ProductionPlan plan, FiscalCutoff cutoff, FiscalYearSetting previous,
        FiscalYearSetting target, DateOnly start, DateOnly historyStart, DateOnly historyEnd)
    {
        Assert.NotEqual(Guid.Empty, plan.Id);
        Assert.Equal("year", plan.Period);
        Assert.Equal(start, plan.StartDate);
        Assert.Equal(target.EndDate, plan.EndDate);
        Assert.Equal(historyStart, plan.HistoryStart);
        Assert.Equal(historyEnd, plan.HistoryEnd);
        Assert.Same(target, cutoff.Target);
        Assert.Same(previous, cutoff.Previous);
        Assert.Equal(previous.EndDate.AddDays(1), cutoff.DataEndExclusive);
        Assert.Equal(previous.ClosingAt, cutoff.LockedAt);
    }
}

[Trait("ProductionMethod", "FiscalCalendar.Midnight(DateOnly date)")]
public sealed class FiscalCalendarMidnightTests
{
    [Fact, Trait("CaseId", "FY-MIDNIGHT-01"), Trait("Classification", "N")]
    public void An_ordinary_day_starts_at_midnight_with_the_Vietnam_offset()
    {
        Check(new(2027, 6, 15), 2027, 6, 14, 17);
    }

    [Fact, Trait("CaseId", "FY-MIDNIGHT-02"), Trait("Classification", "N")]
    public void A_fiscal_year_start_keeps_the_selected_local_year()
    {
        Check(new(2027, 1, 1), 2026, 12, 31, 17);
    }

    [Fact, Trait("CaseId", "FY-MIDNIGHT-03"), Trait("Classification", "N")]
    public void A_custom_fiscal_start_keeps_the_selected_local_month()
    {
        Check(new(2027, 4, 1), 2027, 3, 31, 17);
    }

    [Fact, Trait("CaseId", "FY-MIDNIGHT-04"), Trait("Classification", "A")]
    public void The_default_DateOnly_has_no_representable_UTC_instant_at_plus_seven()
    {
        // Midnight has no validation layer: DateTimeOffset rejects UTC before year 1.
        Assert.Throws<ArgumentOutOfRangeException>(() => FiscalCalendar.Midnight(default));
    }

    [Fact, Trait("CaseId", "FY-MIDNIGHT-05"), Trait("Classification", "B")]
    public void The_first_representable_Vietnam_midnight_is_January_second()
    {
        Check(new(1, 1, 2), 1, 1, 1, 17);
    }

    [Fact, Trait("CaseId", "FY-MIDNIGHT-06"), Trait("Classification", "B")]
    public void The_maximum_DateOnly_still_has_a_representable_midnight()
    {
        Check(DateOnly.MaxValue, 9999, 12, 30, 17);
    }

    [Fact, Trait("CaseId", "FY-MIDNIGHT-07"), Trait("Classification", "B")]
    public void Leap_day_midnight_uses_the_previous_UTC_day()
    {
        Check(new(2028, 2, 29), 2028, 2, 28, 17);
    }

    [Fact, Trait("CaseId", "FY-MIDNIGHT-08"), Trait("Classification", "B")]
    public void The_day_after_leap_day_uses_February_29_in_UTC()
    {
        Check(new(2028, 3, 1), 2028, 2, 29, 17);
    }

    [Fact, Trait("CaseId", "FY-MIDNIGHT-09"), Trait("Classification", "B")]
    public void A_nonleap_March_start_uses_February_28_in_UTC()
    {
        Check(new(2027, 3, 1), 2027, 2, 28, 17);
    }

    [Fact, Trait("CaseId", "FY-MIDNIGHT-10"), Trait("Classification", "B")]
    public void A_thirty_day_month_end_is_not_advanced()
    {
        Check(new(2027, 4, 30), 2027, 4, 29, 17);
    }

    private static void Check(DateOnly date, int y, int m, int d, int h)
    {
        var actual = FiscalCalendar.Midnight(date);
        Assert.Equal(TimeSpan.FromHours(7), actual.Offset);
        Assert.Equal(date, DateOnly.FromDateTime(actual.DateTime));
        Assert.Equal(TimeOnly.MinValue, TimeOnly.FromDateTime(actual.DateTime));
        Assert.Equal(new DateTimeOffset(y, m, d, h, 0, 0, TimeSpan.Zero), actual.ToUniversalTime());
    }
}

[Trait("ProductionMethod", "FiscalCalendar.Format(DateTimeOffset value)")]
public sealed class FiscalCalendarFormatTests
{
    [Fact, Trait("CaseId", "FY-FORMAT-01"), Trait("Classification", "N")]
    public void Vietnam_time_uses_day_first_and_24_hour_format()
    {
        Assert.Equal("15/06/2027 13:00", FiscalCalendar.Format(FiscalFixture.At(2027, 6, 15, 13)));
    }

    [Fact, Trait("CaseId", "FY-FORMAT-02"), Trait("Classification", "N")]
    public void UTC_is_converted_to_Vietnam_time()
    {
        Assert.Equal("15/06/2027 13:45", FiscalCalendar.Format(new(2027, 6, 15, 6, 45, 0, TimeSpan.Zero)));
    }

    [Fact, Trait("CaseId", "FY-FORMAT-03"), Trait("Classification", "N")]
    public void A_negative_offset_is_converted_before_formatting()
    {
        Assert.Equal("15/06/2027 12:30", FiscalCalendar.Format(new(2027, 6, 15, 1, 30, 0, TimeSpan.FromHours(-4))));
    }

    [Fact, Trait("CaseId", "FY-FORMAT-04"), Trait("Classification", "A")]
    public void An_instant_too_late_for_the_Vietnam_calendar_is_rejected()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => FiscalCalendar.Format(DateTimeOffset.MaxValue));
    }

    [Fact, Trait("CaseId", "FY-FORMAT-05"), Trait("Classification", "B")]
    public void The_last_UTC_minute_before_local_New_Year_remains_in_the_old_year()
    {
        Assert.Equal("31/12/2026 23:59", FiscalCalendar.Format(new(2026, 12, 31, 16, 59, 59, TimeSpan.Zero)));
    }

    [Fact, Trait("CaseId", "FY-FORMAT-06"), Trait("Classification", "B")]
    public void UTC_17_hours_is_local_midnight_on_New_Year()
    {
        Assert.Equal("01/01/2027 00:00", FiscalCalendar.Format(new(2026, 12, 31, 17, 0, 0, TimeSpan.Zero)));
    }

    [Fact, Trait("CaseId", "FY-FORMAT-07"), Trait("Classification", "B")]
    public void Leap_day_survives_conversion_from_the_previous_UTC_day()
    {
        Assert.Equal("29/02/2028 00:00", FiscalCalendar.Format(new(2028, 2, 28, 17, 0, 0, TimeSpan.Zero)));
    }

    [Fact, Trait("CaseId", "FY-FORMAT-08"), Trait("Classification", "B")]
    public void The_minimum_instant_has_a_valid_plus_seven_representation()
    {
        Assert.Equal("01/01/0001 07:00", FiscalCalendar.Format(DateTimeOffset.MinValue));
    }

    [Fact, Trait("CaseId", "FY-FORMAT-09"), Trait("Classification", "B")]
    public void The_maximum_representable_local_minute_can_be_formatted()
    {
        Assert.Equal("31/12/9999 23:59", FiscalCalendar.Format(new(9999, 12, 31, 16, 59, 59, TimeSpan.Zero)));
    }

    [Fact, Trait("CaseId", "FY-FORMAT-10"), Trait("Classification", "B")]
    public void Subminute_precision_is_not_rounded_into_the_next_minute()
    {
        Assert.Equal("15/06/2027 13:59", FiscalCalendar.Format(new DateTimeOffset(2027, 6, 15, 13, 59, 59, TimeSpan.FromHours(7)).AddTicks(9999999)));
    }

}

[Trait("ReviewStatus", "Partial: incidental null-dereference cases removed; meaningful ten-case quota not established")]
[Trait("ProductionMethod", "FiscalCalendar.IsClosed(FiscalYearSetting year, DateTimeOffset now)")]
public sealed class FiscalCalendarIsClosedTests
{
    private static readonly FiscalYearSetting Previous = FiscalFixture.Previous;
    private static readonly FiscalYearSetting Target = FiscalFixture.Target;
    [Fact, Trait("CaseId", "FY-CLOSED-01"), Trait("Classification", "N")]
    public void A_future_closing_time_leaves_the_year_open()
    {
        Assert.False(FiscalCalendar.IsClosed(Previous, FiscalFixture.At(2027, 1, 4)));
    }

    [Fact, Trait("CaseId", "FY-CLOSED-02"), Trait("Classification", "N")]
    public void A_past_closing_time_marks_the_year_closed()
    {
        Assert.True(FiscalCalendar.IsClosed(Previous, FiscalFixture.At(2027, 1, 6)));
    }

    // Retired incidental null-dereference case; no contract promises that rejection.

    [Fact, Trait("CaseId", "FY-CLOSED-05"), Trait("Classification", "B")]
    public void One_tick_before_closing_is_open()
    {
        Assert.False(FiscalCalendar.IsClosed(Previous, Previous.ClosingAt.AddTicks(-1)));
    }

    [Fact, Trait("CaseId", "FY-CLOSED-06"), Trait("Classification", "B")]
    public void Exactly_at_closing_is_closed()
    {
        Assert.True(FiscalCalendar.IsClosed(Previous, Previous.ClosingAt));
    }

    [Fact, Trait("CaseId", "FY-CLOSED-07"), Trait("Classification", "B")]
    public void One_tick_after_closing_is_closed()
    {
        Assert.True(FiscalCalendar.IsClosed(Previous, Previous.ClosingAt.AddTicks(1)));
    }

    [Fact, Trait("CaseId", "FY-CLOSED-08"), Trait("Classification", "B")]
    public void An_equivalent_UTC_instant_is_also_closed()
    {
        Assert.True(FiscalCalendar.IsClosed(Previous, Previous.ClosingAt.ToUniversalTime()));
    }

}

[Trait("ReviewStatus", "Partial: incidental null-dereference cases removed; meaningful ten-case quota not established")]
[Trait("ProductionMethod", "FiscalCalendar.Previous(IReadOnlyCollection<FiscalYearSetting> years, FiscalYearSetting target)")]
public sealed class FiscalCalendarPreviousTests
{
    private static readonly FiscalYearSetting Previous = FiscalFixture.Previous;
    private static readonly FiscalYearSetting Target = FiscalFixture.Target;
    [Fact, Trait("CaseId", "FY-PREVIOUS-01"), Trait("Classification", "N")]
    public void The_contiguous_predecessor_is_found_in_an_unsorted_collection()
    {
        Assert.Same(Previous, FiscalCalendar.Previous([Target, Previous], Target));
    }

    [Fact, Trait("CaseId", "FY-PREVIOUS-02"), Trait("Classification", "N")]
    public void Custom_fiscal_boundaries_use_the_day_after_the_configured_end()
    {
        var previous = Previous with { StartDate = new(2026, 4, 1), EndDate = new(2027, 3, 31), ClosingAt = FiscalFixture.At(2027, 4, 5) };
        var target = Target with { StartDate = new(2027, 4, 1) };
        Assert.Same(previous, FiscalCalendar.Previous([previous, target], target));
    }

    [Fact, Trait("CaseId", "FY-PREVIOUS-03"), Trait("Classification", "N")]
    public void An_unrelated_earlier_year_does_not_hide_the_contiguous_match()
    {
        var older = Previous with { Code = "FY2025", StartDate = new(2025, 1, 1), EndDate = new(2025, 12, 31) };
        Assert.Same(Previous, FiscalCalendar.Previous([older, Previous, Target], Target));
    }

    // Retired incidental null-dereference case; no contract promises that rejection.

    // Retired incidental null-dereference case; no contract promises that rejection.

    [Fact, Trait("CaseId", "FY-PREVIOUS-07"), Trait("Classification", "B")]
    public void An_empty_configuration_has_no_predecessor()
    {
        Assert.Null(FiscalCalendar.Previous([], Target));
    }

    [Fact, Trait("CaseId", "FY-PREVIOUS-11"), Trait("Classification", "A")]
    public void A_missing_month_between_valid_fiscal_years_has_no_contiguous_predecessor()
    {
        Assert.Null(FiscalCalendar.Previous([Previous with { EndDate = new(2026, 11, 30) }], Target));
    }

    [Fact, Trait("CaseId", "FY-PREVIOUS-09"), Trait("Classification", "B")]
    public void A_leap_day_end_is_contiguous_with_March_first()
    {
        var previous = Previous with { StartDate = new(2027, 3, 1), EndDate = new(2028, 2, 29), ClosingAt = FiscalFixture.At(2028, 3, 1) };
        Assert.Same(previous, FiscalCalendar.Previous([previous], Target with { StartDate = new(2028, 3, 1), EndDate = new(2028, 12, 31), ClosingAt = FiscalFixture.At(2029, 1, 5) }));
    }

}

[Trait("ReviewStatus", "Partial: incidental null-dereference cases removed; meaningful ten-case quota not established")]
[Trait("ProductionMethod", "FiscalCalendar.Cutoff(FiscalYearSetting target, FiscalYearSetting previous)")]
public sealed class FiscalCalendarCutoffTests
{
    private static readonly FiscalYearSetting Previous = FiscalFixture.Previous;
    private static readonly FiscalYearSetting Target = FiscalFixture.Target;
    [Fact, Trait("CaseId", "FY-CUTOFF-01"), Trait("Classification", "N")]
    public void Calendar_year_data_ends_exclusively_on_January_first()
    {
        Check(Target, Previous, new(2027, 1, 1));
    }

    [Fact, Trait("CaseId", "FY-CUTOFF-02"), Trait("Classification", "N")]
    public void A_custom_fiscal_year_ends_exclusively_on_its_next_day()
    {
        Check(Target with { StartDate = new(2027, 4, 1) }, Previous with { StartDate = new(2026, 4, 1), EndDate = new(2027, 3, 31), ClosingAt = FiscalFixture.At(2027, 4, 5) }, new(2027, 4, 1));
    }

    [Fact, Trait("CaseId", "FY-CUTOFF-03"), Trait("Classification", "N")]
    public void The_cutoff_preserves_a_closing_time_recorded_with_a_UTC_offset()
    {
        Check(Target, Previous with { ClosingAt = Previous.ClosingAt.ToUniversalTime() }, new(2027, 1, 1));
    }

    [Fact, Trait("CaseId", "FY-CUTOFF-04"), Trait("Classification", "N")]
    public void A_short_fiscal_year_does_not_expand_its_data_window()
    {
        Check(Target with { StartDate = new(2026, 7, 1), EndDate = new(2026, 12, 31) }, Previous with { EndDate = new(2026, 6, 30) }, new(2026, 7, 1));
    }

    [Fact, Trait("CaseId", "FY-CUTOFF-07"), Trait("Classification", "B")]
    public void Leap_February_ends_exclusively_on_March_first()
    {
        Check(Target with { StartDate = new(2028, 3, 1), EndDate = new(2028, 12, 31), ClosingAt = FiscalFixture.At(2029, 1, 5) },
            Previous with { StartDate = new(2027, 3, 1), EndDate = new(2028, 2, 29), ClosingAt = FiscalFixture.At(2028, 3, 1) }, new(2028, 3, 1));
    }

    [Fact, Trait("CaseId", "FY-CUTOFF-08"), Trait("Classification", "B")]
    public void Ordinary_February_ends_exclusively_on_March_first()
    {
        Check(Target with { StartDate = new(2027, 3, 1) }, Previous with { StartDate = new(2026, 3, 1), EndDate = new(2027, 2, 28), ClosingAt = FiscalFixture.At(2027, 3, 1) }, new(2027, 3, 1));
    }

    private static void Check(FiscalYearSetting target, FiscalYearSetting previous, DateOnly exclusive)
    {
        var result = FiscalCalendar.Cutoff(target, previous);
        Assert.Same(target, result.Target);
        Assert.Same(previous, result.Previous);
        Assert.Equal(exclusive, result.DataEndExclusive);
        Assert.Equal(previous.ClosingAt, result.LockedAt);
        Assert.Equal(previous.ClosingAt.Offset, result.LockedAt.Offset);
    }
}
