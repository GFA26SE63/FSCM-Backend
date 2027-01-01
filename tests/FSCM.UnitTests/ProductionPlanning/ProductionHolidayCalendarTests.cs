using FSCM.Application.Features.ProductionPlanning;

namespace FSCM.UnitTests.ProductionPlanning;

[Trait("ProductionMethod", "ProductionHolidayCalendar.TryParse(string? value, out DateOnly date)")]
public sealed class ProductionHolidayParseTests
{
    [Theory, Trait("Classification", "N")]
    [InlineData("HOLIDAY-PARSE-01", "2026-12-25", 2026, 12, 25)]
    [InlineData("HOLIDAY-PARSE-02", "12-25", 2000, 12, 25)]
    public void Full_and_recurring_dates_use_the_expected_year(string caseId, string value, int year, int month, int day)
    {
        Assert.StartsWith("HOLIDAY-PARSE-", caseId);
        Assert.True(ProductionHolidayCalendar.TryParse(value, out var actual));
        Assert.Equal(new DateOnly(year, month, day), actual);
    }

    [Theory, Trait("Classification", "A")]
    [InlineData("HOLIDAY-PARSE-03", "2026/12/25")]
    [InlineData("HOLIDAY-PARSE-04", "2026-13-01")]
    [InlineData("HOLIDAY-PARSE-05", "2026-02-29")]
    [InlineData("HOLIDAY-PARSE-06", " 12-25 ")]
    public void Noncanonical_and_impossible_dates_return_false_and_reset_the_out_value(string caseId, string value)
    {
        Assert.StartsWith("HOLIDAY-PARSE-", caseId);
        Assert.False(ProductionHolidayCalendar.TryParse(value, out var actual));
        Assert.Equal(default, actual);
    }

    [Fact, Trait("CaseId", "HOLIDAY-PARSE-07"), Trait("Classification", "B")]
    public void Recurring_February_29_is_parsed_against_the_leap_reference_year()
    {
        Assert.True(ProductionHolidayCalendar.TryParse("02-29", out var actual));
        Assert.Equal(new DateOnly(2000, 2, 29), actual);
    }

    [Theory, Trait("Classification", "B")]
    [InlineData("HOLIDAY-PARSE-08", null)]
    [InlineData("HOLIDAY-PARSE-09", "")]
    public void An_absent_date_returns_false_and_the_default_out_value(string caseId, string? value)
    {
        Assert.StartsWith("HOLIDAY-PARSE-", caseId);
        Assert.False(ProductionHolidayCalendar.TryParse(value, out var actual));
        Assert.Equal(default, actual);
    }

    [Fact, Trait("CaseId", "HOLIDAY-PARSE-10"), Trait("Classification", "B")]
    public void The_maximum_DateOnly_value_can_be_parsed()
    {
        Assert.True(ProductionHolidayCalendar.TryParse("9999-12-31", out var actual));
        Assert.Equal(DateOnly.MaxValue, actual);
    }
}

[Trait("ProductionMethod", "ProductionHolidayCalendar.Expand(IEnumerable<string> dates, IEnumerable<string> disabled, DateOnly start, DateOnly end)")]
public sealed class ProductionHolidayCalendarTests
{
    [Fact, Trait("CaseId", "HOLIDAY-EXPAND-01"), Trait("Classification", "N")]
    public void Recurring_and_legacy_dates_expand_across_years_and_honor_both_exclusion_forms()
    {
        var actual = ProductionHolidayCalendar.Expand(
            ["12-31", "2026-01-01", "02-29", "02-28", "2026-01-02", "2027-01-02"],
            ["02-28", "2026-01-02", "2027-01-02"], new(2027, 12, 31), new(2029, 3, 1));
        Assert.Equal([new(2027, 12, 31), new(2028, 1, 1), new(2028, 2, 29), new(2028, 12, 31), new(2029, 1, 1)], actual);
    }

    [Fact, Trait("CaseId", "HOLIDAY-EXPAND-02"), Trait("Classification", "N")]
    public void Repeated_recurring_and_legacy_definitions_produce_unique_dates_in_calendar_order()
    {
        var actual = ProductionHolidayCalendar.Expand(["12-25", "01-01", "12-25", "2020-01-01"], [], new(2027, 1, 1), new(2027, 12, 31));
        Assert.Equal([new(2027, 1, 1), new(2027, 12, 25)], actual);
    }

    [Fact, Trait("CaseId", "HOLIDAY-EXPAND-03"), Trait("Classification", "N")]
    public void Disabling_a_legacy_value_suppresses_that_definition_without_removing_other_holidays() =>
        Assert.Equal([new DateOnly(2027, 5, 1)], ProductionHolidayCalendar.Expand(
            ["2026-04-30", "05-01"], ["2026-04-30"], new(2027, 4, 30), new(2027, 5, 1)));

    [Fact, Trait("CaseId", "HOLIDAY-EXPAND-04"), Trait("Classification", "N")]
    public void A_month_day_exclusion_suppresses_legacy_definitions_from_any_year() =>
        Assert.Empty(ProductionHolidayCalendar.Expand(["2025-04-30", "2026-04-30"], ["04-30"], new(2027, 4, 30), new(2027, 4, 30)));

    [Fact, Trait("CaseId", "HOLIDAY-EXPAND-05"), Trait("Classification", "A")]
    public void Malformed_definitions_are_ignored_without_losing_valid_holidays() =>
        Assert.Equal([new DateOnly(2027, 1, 1)], ProductionHolidayCalendar.Expand(
            ["not-a-date", "02-30", "01-01"], [], new(2027, 1, 1), new(2027, 2, 28)));

    // HOLIDAY-EXPAND-06 retired: a null dereference is not validation of holiday input.
    [Fact, Trait("CaseId", "HOLIDAY-EXPAND-11"), Trait("Classification", "A")]
    public void A_reversed_window_does_not_emit_dates_outside_that_window() =>
        Assert.Empty(ProductionHolidayCalendar.Expand(["01-01"], [], new(2027, 1, 2), new(2027, 1, 1)));

    [Fact, Trait("CaseId", "HOLIDAY-EXPAND-07"), Trait("Classification", "A")]
    public void A_null_exclusion_sequence_is_outside_the_nonnullable_contract() =>
        Assert.Throws<ArgumentNullException>(() => ProductionHolidayCalendar.Expand([], null!, new(2027, 1, 1), new(2027, 1, 1)));

    [Fact, Trait("CaseId", "HOLIDAY-EXPAND-08"), Trait("Classification", "B")]
    public void An_inclusive_single_day_window_keeps_a_holiday_on_that_day() =>
        Assert.Equal([new DateOnly(2027, 1, 1)], ProductionHolidayCalendar.Expand(["01-01"], [], new(2027, 1, 1), new(2027, 1, 1)));

    [Fact, Trait("CaseId", "HOLIDAY-EXPAND-09"), Trait("Classification", "B")]
    public void A_leap_holiday_is_omitted_in_nonleap_years_and_kept_in_the_leap_year() =>
        Assert.Equal([new DateOnly(2028, 2, 29)], ProductionHolidayCalendar.Expand(["02-29"], [], new(2027, 2, 28), new(2029, 3, 1)));

    [Fact, Trait("CaseId", "HOLIDAY-EXPAND-10"), Trait("Classification", "B")]
    public void Ending_at_DateOnly_MaxValue_does_not_increment_past_the_supported_calendar() =>
        Assert.Equal([DateOnly.MaxValue], ProductionHolidayCalendar.Expand(["12-31"], [], DateOnly.MaxValue, DateOnly.MaxValue));
}
