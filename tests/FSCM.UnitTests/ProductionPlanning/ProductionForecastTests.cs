using FSCM.Application.Features.ProductionPlanning;

namespace FSCM.UnitTests.ProductionPlanning;

[Trait("ProductionMethod", "ProductionForecast.Today(TimeProvider clock)")]
[Trait("ReviewStatus", "Partial: retained Vietnam year-boundary cases only; broader scenario review pending")]
public sealed class ProductionForecastTodayTests
{
    [Fact, Trait("CaseId", "FORECAST-TODAY-01"), Trait("Classification", "B")]
    public void One_second_before_Vietnam_new_year_still_returns_December_thirty_first()
    {
        var result = ProductionForecast.Today(new FixedClock(new(2027,12,31,16,59,59,TimeSpan.Zero)));
        Assert.Equal(new DateOnly(2027,12,31), result);
    }

    [Fact, Trait("CaseId", "FORECAST-TODAY-02"), Trait("Classification", "B")]
    public void Exact_Vietnam_new_year_midnight_returns_January_first()
    {
        var result = ProductionForecast.Today(new FixedClock(new(2027,12,31,17,0,0,TimeSpan.Zero)));
        Assert.Equal(new DateOnly(2028,1,1), result);
    }

    private sealed class FixedClock(DateTimeOffset now) : TimeProvider
    { public override DateTimeOffset GetUtcNow() => now; }
}

[Trait("ProductionMethod", "ProductionForecast.NextMonth(DateOnly today)")]
[Trait("ReviewStatus", "Partial: retained year rollover case only; broader scenario review pending")]
public sealed class ProductionForecastNextMonthTests
{
    [Fact, Trait("CaseId", "FORECAST-NEXT-MONTH-01"), Trait("Classification", "B")]
    public void Last_day_of_December_returns_the_first_day_of_the_next_year()
    {
        Assert.Equal(new DateOnly(2028,1,1), ProductionForecast.NextMonth(new(2027,12,31)));
    }
}
