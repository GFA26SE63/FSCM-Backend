using FSCM.Application.Features.AllocationRuns;

namespace FSCM.UnitTests.AllocationRuns;

public sealed class AllocationCutoffTests
{
    [Theory]
    [InlineData("2026-12-31T08:29:59+07:00", "2026-12-31T08:30:00+07:00")]
    [InlineData("2026-12-31T08:30:00+07:00", "2026-12-31T08:30:00+07:00")]
    [InlineData("2026-12-31T08:30:01+07:00", "2026-12-31T12:15:00+07:00")]
    [InlineData("2026-12-31T12:15:01+07:00", "2026-12-31T18:45:00+07:00")]
    [InlineData("2026-12-31T18:45:01+07:00", "2027-01-01T08:30:00+07:00")]
    [InlineData("2026-12-31T17:00:00Z", "2027-01-01T08:30:00+07:00")]
    public void Published_minute_slots_control_cutoffs_and_Vietnam_day_rollover(string submitted, string expected)
    {
        Assert.Equal(DateTimeOffset.Parse(expected), PurchaseOrderCutoffs.For(DateTimeOffset.Parse(submitted),
            ["08:30", "12:15", "18:45"]));
    }
}
