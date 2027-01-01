using FSCM.Application.Features.Reports;
namespace FSCM.UnitTests.Reports;

[Trait("ProductionMethod", "WarehouseLogisticsReportBuilder.IsNearExpiry(DateOnly expiry, int thresholdHours, DateOnly today)")]
public sealed class WarehouseNearExpiryTests
{
    private static readonly DateOnly Today = new(2027, 1, 11);
    [Theory, InlineData("LOGISTICS-NEAR-01", 10, 48, false), InlineData("LOGISTICS-NEAR-02", 1, 48, true), InlineData("LOGISTICS-NEAR-03", 2, 25, true), Trait("Classification", "N")]
    public void Evaluates_current_and_ceiling_rounded_thresholds(string caseId, int days, int hours, bool expected)
        => Assert.Equal(expected, WarehouseLogisticsReportBuilder.IsNearExpiry(Today.AddDays(days), hours, Today));
    [Fact, Trait("CaseId", "LOGISTICS-NEAR-04"), Trait("Classification", "A")]
    public void Negative_full_day_threshold_does_not_treat_today_as_near_expiry()
        => Assert.False(WarehouseLogisticsReportBuilder.IsNearExpiry(Today, -24, Today));
    [Fact, Trait("CaseId", "LOGISTICS-NEAR-05"), Trait("Classification", "B")]
    public void Calendar_overflow_is_propagated_when_threshold_exceeds_the_date_range()
        => Assert.Throws<ArgumentOutOfRangeException>(() => WarehouseLogisticsReportBuilder.IsNearExpiry(DateOnly.MaxValue, 24, DateOnly.MaxValue));
    [Theory, InlineData("LOGISTICS-NEAR-06", 0, 0, true), InlineData("LOGISTICS-NEAR-07", -1, 24, false), InlineData("LOGISTICS-NEAR-08", 1, 0, false), InlineData("LOGISTICS-NEAR-09", 1, 24, true), InlineData("LOGISTICS-NEAR-10", 3, 25, false), Trait("Classification", "B")]
    public void Evaluates_expiry_day_and_the_inclusive_day_cutoff(string caseId, int days, int hours, bool expected)
        => Assert.Equal(expected, WarehouseLogisticsReportBuilder.IsNearExpiry(Today.AddDays(days), hours, Today));
}
