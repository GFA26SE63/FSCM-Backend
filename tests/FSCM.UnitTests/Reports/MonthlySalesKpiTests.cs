using FSCM.Application.Features.Reports;

namespace FSCM.UnitTests.Reports;

public sealed class MonthlySalesKpiTests
{
    [Fact]
    public void Reports_month_boundaries_in_Vietnam_time()
    {
        var (start, end) = MonthlySalesKpiPeriod.Bounds(new DateOnly(2026, 12, 1));
        Assert.Equal(new DateTimeOffset(2026, 11, 30, 17, 0, 0, TimeSpan.Zero), start.ToUniversalTime());
        Assert.Equal(new DateTimeOffset(2026, 12, 31, 17, 0, 0, TimeSpan.Zero), end.ToUniversalTime());
    }

    [Fact]
    public void Rejects_a_day_inside_the_month()
    {
        Assert.Throws<ReportOperationException>(() => MonthlySalesKpiPeriod.Bounds(new DateOnly(2026, 12, 10)));
    }

    [Fact]
    public void Preserves_actual_attainment_above_target_and_distinguishes_missing_target()
    {
        Assert.Equal(1.25m, MonthlySalesKpiPeriod.Attainment(125m, 100m));
        Assert.Null(MonthlySalesKpiPeriod.Attainment(125m, null));
    }
}
