using FSCM.Application.Features.ProductionPlanning;

namespace FSCM.UnitTests.ProductionPlanning;

public sealed class ProductionHolidayCalendarTests
{
    [Fact]
    public void ExpandsRecurringAndLegacyDaysAcrossYears()
    {
        var actual = ProductionHolidayCalendar.Expand(
            ["12-31", "2026-01-01", "02-29", "02-28", "2026-01-02", "2027-01-02"],
            ["02-28", "2026-01-02", "2027-01-02"],
            new(2027, 12, 31), new(2029, 3, 1));

        Assert.Equal(
            [new(2027, 12, 31), new(2028, 1, 1), new(2028, 2, 29), new(2028, 12, 31), new(2029, 1, 1)],
            actual);
    }
}
