using FSCM.Application.Features.ProductionPlanning;
using FSCM.Domain.Entities;

namespace FSCM.UnitTests.ProductionPlanning;

[Trait("ProductionMethod", "ProductionForecast.Prorate(ProductionPlan plan, DateOnly month, ForecastResult forecast)")]
[Trait("ReviewStatus", "Partial: five calculation scenarios; no independent abnormal rule established for this nonvalidating calculator")]
public sealed class ProductionProrationTests
{
    private static readonly DateOnly February = new(2027, 2, 1);
    private static ForecastResult Input(decimal amount = 280m, decimal alternative = 140m) => new(amount, "average12", "base formula", "base explanation",
        12, 10, 1, 300m, 280m, 280m, 5m, 300m, new(2026,2,1), 140m, "regular", 3, 8m, "High",
        [new("average12", amount, 8m), new("seasonal", alternative, null)]);
    private static ProductionPlan Window(DateOnly start, DateOnly end) => new() { Id = ForecastScheduleFixture.PlanId, StartDate = start, EndDate = end };

    [Fact, Trait("CaseId", "FORECAST-PRORATE-01"), Trait("Classification", "B")]
    public void Full_calendar_month_returns_the_original_result_and_candidate_array()
    {
        var original = Input(); var result = ProductionForecast.Prorate(Window(February, new(2027,2,28)), February, original);
        Assert.Same(original, result); Assert.Same(original.Candidates, result.Candidates); Assert.Null(result.MonthlyForecast); Assert.Equal(280m, result.Forecast);
    }

    [Fact, Trait("CaseId", "FORECAST-PRORATE-02"), Trait("Classification", "N")]
    public void Half_month_scales_each_candidate_but_keeps_training_and_validation_evidence()
    {
        var original = Input(); var result = ProductionForecast.Prorate(Window(new(2027,2,15), new(2027,2,28)), February, original);
        Scaled(original, result, 280m, 140m, 70m, "14/28", "140");
    }

    [Fact, Trait("CaseId", "FORECAST-PRORATE-03"), Trait("Classification", "N")]
    public void Range_crossing_into_February_uses_only_the_two_selected_January_days()
    {
        var original = Input(31m, 62m); var month = new DateOnly(2028,1,1);
        var result = ProductionForecast.Prorate(Window(new(2028,1,30), new(2028,2,3)), month, original);
        Scaled(original, result, 31m, 2m, 4m, "2/31", "2");
    }

    [Fact, Trait("CaseId", "FORECAST-PRORATE-04"), Trait("Classification", "B")]
    public void Leap_February_proration_uses_twenty_nine_calendar_days()
    {
        var original = Input(290m, 145m); var month = new DateOnly(2028,2,1);
        var result = ProductionForecast.Prorate(Window(month, new(2028,2,10)), month, original);
        Scaled(original, result, 290m, 100m, 50m, "10/29", "100");
    }

    [Fact, Trait("CaseId", "FORECAST-PRORATE-05"), Trait("Classification", "B")]
    public void One_selected_day_preserves_ten_cartons_of_a_two_hundred_eighty_carton_month()
    {
        var original = Input(); var day = new DateOnly(2027,2,28);
        var result = ProductionForecast.Prorate(Window(day, day), February, original);
        Scaled(original, result, 280m, 10m, 5m, "1/28", "10");
    }

    private static void Scaled(ForecastResult original, ForecastResult result, decimal monthly, decimal amount, decimal alternative, string days, string rendered)
    {
        Assert.NotSame(original, result); Assert.Equal(monthly, result.MonthlyForecast); Assert.Equal(amount, result.Forecast);
        Assert.Equal("base formula. Kỳ đã chọn dùng " + days + " ngày, tương ứng " + rendered + " thùng.", result.Formula);
        Assert.Equal("base explanation Nhu cầu được phân bổ đều theo số ngày dương lịch đã chọn.", result.Explanation);
        Assert.Equal("average12", result.Method); Assert.Equal(12, result.HistoryMonths); Assert.Equal(10, result.ActiveMonths); Assert.Equal(1, result.HorizonMonths);
        Assert.Equal(300m, result.Average6); Assert.Equal(280m, result.Average12); Assert.Equal(280m, result.Average24); Assert.Equal(5m, result.TrendPercent);
        Assert.Equal(300m, result.LastClosedCartons); Assert.Equal(new DateOnly(2026,2,1), result.SeasonalMonth); Assert.Equal(140m, result.SeasonalCartons); Assert.Equal("regular", result.Season);
        Assert.Equal(3, result.ValidationMonths); Assert.Equal(8m, result.WapePercent); Assert.Equal("High", result.Confidence);
        Assert.Equal(2, result.Candidates.Length); Assert.Equal("average12", result.Candidates[0].Method); Assert.Equal(amount, result.Candidates[0].Forecast); Assert.Equal(8m, result.Candidates[0].WapePercent);
        Assert.Equal("seasonal", result.Candidates[1].Method); Assert.Equal(alternative, result.Candidates[1].Forecast); Assert.Null(result.Candidates[1].WapePercent);
        Assert.NotSame(original.Candidates, result.Candidates); Assert.Equal(monthly, original.Forecast); Assert.Equal(monthly, original.Candidates[0].Forecast); Assert.Null(original.MonthlyForecast);
        Assert.Equal("base formula", original.Formula); Assert.Equal("base explanation", original.Explanation);
    }
}
