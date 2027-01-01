using FSCM.Application.Features.Reports;

namespace FSCM.UnitTests.Reports;

[Trait("ProductionMethod", "MonthlySalesKpiPeriod.Bounds(DateOnly month)")]
public sealed class MonthlySalesKpiPeriodTests
{
    [Theory, Trait("Classification", "N")]
    [InlineData("KPI-BOUNDS-01", 2026, 1, "2025-12-31T17:00:00Z", "2026-01-31T17:00:00Z")]
    [InlineData("KPI-BOUNDS-02", 2026, 9, "2026-08-31T17:00:00Z", "2026-09-30T17:00:00Z")]
    [InlineData("KPI-BOUNDS-03", 2026, 12, "2026-11-30T17:00:00Z", "2026-12-31T17:00:00Z")]
    [InlineData("KPI-BOUNDS-04", 2027, 2, "2027-01-31T17:00:00Z", "2027-02-28T17:00:00Z")]
    [InlineData("KPI-BOUNDS-05", 2028, 2, "2028-01-31T17:00:00Z", "2028-02-29T17:00:00Z")]
    public void Calendar_months_have_exact_Vietnam_midnight_bounds_in_UTC(string caseId, int year, int month, string start, string end) =>
        AssertBounds(caseId, new(year, month, 1), start, end);

    [Fact, Trait("CaseId", "KPI-BOUNDS-06"), Trait("Classification", "A")]
    public void A_day_inside_the_month_cannot_identify_a_KPI_period()
    {
        var error = Assert.Throws<ReportOperationException>(() => MonthlySalesKpiPeriod.Bounds(new(2026, 12, 10)));
        Assert.Equal("validation_error", error.Code);
    }

    [Theory, Trait("Classification", "B")]
    [InlineData("KPI-BOUNDS-07", 2000, 1, "1999-12-31T17:00:00Z", "2000-01-31T17:00:00Z")]
    [InlineData("KPI-BOUNDS-08", 9998, 12, "9998-11-30T17:00:00Z", "9998-12-31T17:00:00Z")]
    public void The_minimum_year_and_last_supported_period_are_accepted(string caseId, int year, int month, string start, string end) =>
        AssertBounds(caseId, new(year, month, 1), start, end);

    [Theory, Trait("Classification", "B")]
    [InlineData("KPI-BOUNDS-09", 1999)]
    [InlineData("KPI-BOUNDS-10", 9999)]
    public void Years_immediately_outside_the_supported_range_are_rejected(string caseId, int year)
    {
        Assert.StartsWith("KPI-BOUNDS-", caseId);
        var error = Assert.Throws<ReportOperationException>(() => MonthlySalesKpiPeriod.Bounds(new(year, 1, 1)));
        Assert.Equal("validation_error", error.Code);
    }

    private static void AssertBounds(string caseId, DateOnly month, string expectedStart, string expectedEnd)
    {
        Assert.StartsWith("KPI-BOUNDS-", caseId);
        var (start, end) = MonthlySalesKpiPeriod.Bounds(month);
        Assert.Equal(DateTimeOffset.Parse(expectedStart), start);
        Assert.Equal(DateTimeOffset.Parse(expectedEnd), end);
        Assert.Equal(TimeSpan.Zero, start.Offset);
        Assert.Equal(TimeSpan.Zero, end.Offset);
    }
}

[Trait("ProductionMethod", "MonthlySalesKpiPeriod.Attainment(decimal actual, decimal? target)")]
public sealed class MonthlySalesKpiTests
{
    [Theory, Trait("Classification", "N")]
    [InlineData("KPI-ATTAIN-01", 75, 100, 0.75)]
    [InlineData("KPI-ATTAIN-02", 100, 100, 1)]
    [InlineData("KPI-ATTAIN-03", 125, 100, 1.25)]
    public void Attainment_preserves_below_on_and_above_target_ratios(string caseId, int actual, int target, double expected)
    {
        Assert.StartsWith("KPI-ATTAIN-", caseId);
        Assert.Equal((decimal)expected, MonthlySalesKpiPeriod.Attainment(actual, target));
    }

    [Fact, Trait("CaseId", "KPI-ATTAIN-04"), Trait("Classification", "N")]
    public void Missing_target_is_distinct_from_zero_attainment() => Assert.Null(MonthlySalesKpiPeriod.Attainment(125m, null));

    [Fact, Trait("CaseId", "KPI-ATTAIN-05"), Trait("Classification", "A")]
    public void A_negative_target_has_no_defined_attainment() => Assert.Null(MonthlySalesKpiPeriod.Attainment(125m, -100m));

    [Fact, Trait("CaseId", "KPI-ATTAIN-06"), Trait("Classification", "A")]
    public void A_ratio_that_exceeds_decimal_range_propagates_overflow() =>
        Assert.Throws<OverflowException>(() => MonthlySalesKpiPeriod.Attainment(decimal.MaxValue, 0.1m));

    [Fact, Trait("CaseId", "KPI-ATTAIN-07"), Trait("Classification", "B")]
    public void Zero_target_has_no_defined_attainment() => Assert.Null(MonthlySalesKpiPeriod.Attainment(125m, 0m));

    [Fact, Trait("CaseId", "KPI-ATTAIN-08"), Trait("Classification", "B")]
    public void Zero_actual_with_a_positive_target_has_zero_attainment() => Assert.Equal(0m, MonthlySalesKpiPeriod.Attainment(0m, 100m));

    [Fact, Trait("CaseId", "KPI-ATTAIN-09"), Trait("Classification", "B")]
    public void A_midpoint_with_an_even_fourth_digit_rounds_down() => Assert.Equal(1.2344m, MonthlySalesKpiPeriod.Attainment(123445m, 100000m));

    [Fact, Trait("CaseId", "KPI-ATTAIN-10"), Trait("Classification", "B")]
    public void A_midpoint_with_an_odd_fourth_digit_rounds_up() => Assert.Equal(1.2346m, MonthlySalesKpiPeriod.Attainment(123455m, 100000m));
}
