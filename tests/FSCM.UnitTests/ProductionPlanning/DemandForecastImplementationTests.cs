using FSCM.Application.Features.ProductionPlanning;
namespace FSCM.UnitTests.ProductionPlanning;

[Trait("ProductionMethod", "DemandForecastV2.Predict(DateOnly target, DateOnly historyEnd, ProductionDemand[] series)")]
public sealed class DemandForecastImplementationTests
{
    private static readonly DateOnly Target = new(2027, 1, 1), End = new(2026, 12, 31);
    private const string Season = "Tết và đầu năm (tháng 1–2)";
    private const string Fallback = "Ít tháng phát sinh đơn hoặc chưa đủ kỳ kiểm tra. Dùng ước lượng dự phòng. Cần rà soát trước khi công bố.";
    private static ProductionDemand Row(DateOnly month, decimal quantity) => new(month, Guid.Parse("cb100000-0000-0000-0000-000000000001"), "SKU001", "Milk", Guid.Parse("cb100000-0000-0000-0000-000000000002"), "WH-01", "South", 1, quantity);
    private static ForecastResult Predict(params ProductionDemand[] rows) => DemandForecastV2.Predict(Target, End, rows);
    private static void Average(ForecastResult result, decimal forecast, int history, int active, decimal last, string formula, string explanation = Fallback)
    {
        Assert.Equal(forecast, result.Forecast); Assert.Equal("average12", result.Method); Assert.Equal(formula, result.Formula); Assert.Equal(explanation, result.Explanation);
        Assert.Equal(history, result.HistoryMonths); Assert.Equal(active, result.ActiveMonths); Assert.Equal(1, result.HorizonMonths); Assert.Equal(forecast, result.Average6); Assert.Equal(forecast, result.Average12); Assert.Equal(forecast, result.Average24); Assert.Null(result.TrendPercent); Assert.Equal(last, result.LastClosedCartons); Assert.Null(result.SeasonalMonth); Assert.Null(result.SeasonalCartons); Assert.Equal(Season, result.Season);
        Assert.Equal(0, result.ValidationMonths); Assert.Null(result.WapePercent); Assert.Equal("low", result.Confidence); Assert.Equal(new ForecastCandidate("average12", forecast, null), Assert.Single(result.Candidates)); Assert.Null(result.MonthlyForecast);
    }
    [Fact, Trait("CaseId", "DEMAND-FORECAST-01"), Trait("Classification", "N")]
    public void First_observed_month_is_not_diluted_with_prelaunch_zero_months()
        => Average(Predict(Row(new(2026, 12, 1), 120)), 120, 1, 1, 120, "120 thùng ÷ 1 tháng = 120 thùng");
    [Fact, Trait("CaseId", "DEMAND-FORECAST-02"), Trait("Classification", "N")]
    public void Missing_internal_month_is_zero_from_the_first_observation_onward()
        => Average(Predict(Row(new(2026, 10, 1), 90), Row(new(2026, 12, 1), 30)), 40, 3, 2, 30, "120 thùng ÷ 3 tháng = 40 thùng");
    [Fact, Trait("CaseId", "DEMAND-FORECAST-03"), Trait("Classification", "N")]
    public void Constant_24_month_history_keeps_the_seasonal_baseline_on_zero_error_ties()
    {
        var rows = Enumerable.Range(0, 24).Select(i => Row(new DateOnly(2025, 1, 1).AddMonths(i), 100)).ToArray(); var result = Predict(rows);
        Assert.Equal(100m, result.Forecast); Assert.Equal("seasonal", result.Method); Assert.Equal("80% × 100 (TB 6 tháng) + 20% × 100 (01/2026) = 100 thùng", result.Formula);
        Assert.Equal("Thử dự báo trước 1 tháng trên 12 kỳ quá khứ. Giữ trung bình 6 tháng kết hợp cùng kỳ vì chưa có phương án giảm sai số vượt một sai số chuẩn.", result.Explanation);
        Assert.Equal(24, result.HistoryMonths); Assert.Equal(24, result.ActiveMonths); Assert.Equal(1, result.HorizonMonths); Assert.Equal(100m, result.Average6); Assert.Equal(100m, result.Average12); Assert.Equal(100m, result.Average24); Assert.Equal(0m, result.TrendPercent); Assert.Equal(100m, result.LastClosedCartons); Assert.Equal(new DateOnly(2026, 1, 1), result.SeasonalMonth); Assert.Equal(100m, result.SeasonalCartons); Assert.Equal(Season, result.Season); Assert.Equal(12, result.ValidationMonths); Assert.Equal(0m, result.WapePercent); Assert.Equal("high", result.Confidence); Assert.Null(result.MonthlyForecast);
        Assert.Equal(new[] { new ForecastCandidate("seasonal", 100, 0), new ForecastCandidate("average12", 100, 0), new ForecastCandidate("trend", 100, 0), new ForecastCandidate("sparse", 100, 0) }, result.Candidates);
    }
    [Fact, Trait("CaseId", "DEMAND-FORECAST-04"), Trait("Classification", "N")]
    public void Recurring_annual_orders_retain_a_conservative_seasonal_forecast_after_six_quiet_months()
    {
        var result = Predict(Row(new(2025, 1, 1), 60), Row(new(2026, 1, 1), 120));
        Assert.Equal(24m, result.Forecast); Assert.Equal("seasonal", result.Method); Assert.Equal("80% × 0 (TB 6 tháng) + 20% × 120 (01/2026) = 24 thùng", result.Formula);
        Assert.Equal("Không có đơn trong 6 tháng gần nhất. Cùng tháng của hai năm liên tiếp có 60 và 120 thùng nên dùng ước lượng cùng kỳ. Nhu cầu gián đoạn, chỉ 2/24 tháng có phân bổ. Cần rà soát trước khi công bố.", result.Explanation);
        Assert.Equal(24, result.HistoryMonths); Assert.Equal(2, result.ActiveMonths); Assert.Equal(1, result.HorizonMonths); Assert.Equal(0m, result.Average6); Assert.Equal(10m, result.Average12); Assert.Equal(7.5m, result.Average24); Assert.Null(result.TrendPercent); Assert.Equal(0m, result.LastClosedCartons); Assert.Equal(new DateOnly(2026, 1, 1), result.SeasonalMonth); Assert.Equal(120m, result.SeasonalCartons); Assert.Equal(Season, result.Season); Assert.Equal(12, result.ValidationMonths); Assert.Equal(170m, result.WapePercent); Assert.Equal("low", result.Confidence); Assert.Null(result.MonthlyForecast);
        // Held-out actual total is 120; absolute-error totals are 204, 225, 199.2 and 240.
        Assert.Equal(new[] { new ForecastCandidate("seasonal", 24, 170), new ForecastCandidate("average12", 10, 187.5m), new ForecastCandidate("trend", 24, 166), new ForecastCandidate("sparse", 0, 200) }, result.Candidates);
    }
    [Fact, Trait("CaseId", "DEMAND-FORECAST-05"), Trait("Classification", "A")]
    public void History_must_close_on_the_last_calendar_day_of_the_month()
    { var error = Assert.Throws<ArgumentException>(() => DemandForecastV2.Predict(Target, new(2026, 12, 30), [])); Assert.Equal("historyEnd", error.ParamName); Assert.StartsWith("Kỳ dữ liệu phải kết thúc vào cuối tháng.", error.Message); }
    [Fact, Trait("CaseId", "DEMAND-FORECAST-06"), Trait("Classification", "A")]
    public void Target_must_be_the_first_day_of_a_production_month()
    { var error = Assert.Throws<ArgumentException>(() => DemandForecastV2.Predict(new(2027, 1, 2), End, [])); Assert.Equal("target", error.ParamName); Assert.StartsWith("Chọn tháng sản xuất sau khi chốt dữ liệu.", error.Message); }
    [Fact, Trait("CaseId", "DEMAND-FORECAST-07"), Trait("Classification", "B")]
    public void Empty_history_returns_zero_with_the_explicit_low_confidence_explanation()
        => Average(Predict(), 0, 0, 0, 0, "Không có lịch sử hợp lệ = 0 thùng", "Chưa có lịch sử phân bổ. Cần rà soát trước khi công bố.");
    [Fact, Trait("CaseId", "DEMAND-FORECAST-08"), Trait("Classification", "B")]
    public void Row_one_month_beyond_the_24_month_window_is_ignored()
        => Average(Predict(Row(new(2024, 12, 1), 999), Row(new(2026, 12, 1), 10)), 10, 1, 1, 10, "10 thùng ÷ 1 tháng = 10 thùng");
    [Fact, Trait("CaseId", "DEMAND-FORECAST-09"), Trait("Classification", "B")]
    public void Row_in_the_month_after_the_cutoff_does_not_leak_into_the_forecast()
        => Average(Predict(Row(new(2027, 1, 1), 999)), 0, 0, 0, 0, "Không có lịch sử hợp lệ = 0 thùng", "Chưa có lịch sử phân bổ. Cần rà soát trước khi công bố.");
    [Fact, Trait("CaseId", "DEMAND-FORECAST-10"), Trait("Classification", "B")]
    public void Unobserved_last_closed_month_is_zero_without_erasing_recent_demand()
        => Average(Predict(Row(new(2026, 11, 1), 60)), 30, 2, 1, 0, "60 thùng ÷ 2 tháng = 30 thùng", "Ít tháng phát sinh đơn hoặc chưa đủ kỳ kiểm tra. Dùng ước lượng dự phòng. Tháng chốt gần nhất (12/2026) không có đơn nhưng các tháng gần đây vẫn có nhu cầu, nên không lấy mức 0 của tháng này làm dự báo. Cần rà soát trước khi công bố.");
}
