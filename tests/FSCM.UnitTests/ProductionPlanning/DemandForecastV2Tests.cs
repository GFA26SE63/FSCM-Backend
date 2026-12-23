using System.Text.Json;
using FSCM.Application.Features.ProductionPlanning;

namespace FSCM.UnitTests.ProductionPlanning;

public sealed class DemandForecastV2Tests
{
    private static readonly DateOnly Cutoff = new(2026, 11, 30);
    private static readonly DateOnly Target = new(2027, 1, 1);
    private static readonly DateOnly LastClosed = new(2026, 11, 1);

    private static ProductionDemand Row(DateOnly month, decimal amount) =>
        new(month, Guid.Empty, "SKU025", "Sản phẩm", Guid.Empty, "WH-Q7", "Quận 7", 1, amount);

    private static ProductionDemand[] Months(params decimal[] amounts) =>
        amounts.Select((x, i) => Row(LastClosed.AddMonths(1 + i - amounts.Length), x)).ToArray();

    private static ForecastResult Predict(params ProductionDemand[] rows) =>
        DemandForecastV2.Predict(Target, Cutoff, rows);

    private static ForecastCandidate Option(ForecastResult result, string method) =>
        Assert.Single(result.Candidates, x => x.Method == method);

    [Fact]
    public void A_partial_month_scales_each_candidate_but_keeps_training_and_monthly_evidence()
    {
        var plan = ProductionForecast.Period(new("range", Target.AddDays(20), EndDate: Target.AddMonths(1)),
            Cutoff.AddDays(1));
        var original = Predict(Months(31, 31, 31, 31, 31, 31));
        var forecast = ProductionForecast.Prorate(plan, Target, original);
        Assert.Equal(11m, forecast.Forecast);
        Assert.Equal(31m, forecast.MonthlyForecast);
        Assert.Equal(31m, forecast.Average6);
        Assert.Equal(original.Method, forecast.Method);
        Assert.Contains("11/31", forecast.Formula);
        Assert.All(forecast.Candidates, option => Assert.Equal(11m, option.Forecast));
        Assert.All(original.Candidates, option => Assert.Equal(31m, option.Forecast));
    }

    [Fact]
    public void Cold_start_has_no_artificial_zeros_and_trailing_or_internal_gaps_count_as_zero()
    {
        var empty = Predict();
        Assert.Equal(0m, empty.Forecast);
        Assert.Equal(0, empty.HistoryMonths);
        Assert.Equal("low", empty.Confidence);
        Assert.Null(empty.WapePercent);
        Assert.Null(empty.TrendPercent);
        Assert.Equal(0m, empty.LastClosedCartons);
        Assert.DoesNotContain(empty.Candidates, x => x.Method == "lastClosed");

        var first = Predict(Row(LastClosed, 31.001m));
        Assert.Equal(31.001m, first.Forecast);
        Assert.Equal(1, first.HistoryMonths);
        Assert.Null(first.SeasonalMonth);
        Assert.Equal(0, first.ValidationMonths);
        Assert.Contains("31,001", first.Formula);

        var gaps = Predict(Row(LastClosed.AddMonths(-3), 6), Row(LastClosed.AddMonths(-1), 2));
        Assert.Equal(4, gaps.HistoryMonths);
        Assert.Equal(2, gaps.ActiveMonths);
        Assert.Equal(2m, gaps.Forecast);
        Assert.Equal(0m, gaps.LastClosedCartons);
        Assert.Null(gaps.TrendPercent);
    }

    [Fact]
    public void Input_order_future_partial_month_and_rows_older_than_24_months_do_not_change_any_snapshot_field()
    {
        var rows = Months(Enumerable.Range(1, 24).Select(i => (decimal)i).ToArray());
        var original = Predict(rows);
        var changed = Predict([Row(LastClosed.AddMonths(-24), 9999), Row(LastClosed.AddMonths(1), 9999),
            .. rows.Reverse(), Row(Target, 9999)]);
        Assert.Equal(JsonSerializer.Serialize(original), JsonSerializer.Serialize(changed));
        Assert.Equal(24, original.HistoryMonths);
        Assert.Equal(24m, original.LastClosedCartons);
        Assert.Equal(21.5m, original.Average6);
        Assert.Equal(18.5m, original.Average12);
        Assert.Equal(12.5m, original.Average24);
        Assert.Equal(new DateOnly(2026, 1, 1), original.SeasonalMonth);
        Assert.Equal(14m, original.SeasonalCartons);
        Assert.Equal(15m, original.TrendPercent);
        Assert.Equal(20m, Option(original, "seasonal").Forecast);
        Assert.Equal(21.5m, Option(original, "trend").Forecast);
    }

    [Fact]
    public void A_quiet_last_closed_month_does_not_erase_recent_orders_or_use_data_from_december()
    {
        var result = Predict(Row(new(2026, 1, 1), 10),
            Row(new(2026, 6, 1), 7), Row(new(2026, 7, 1), 18), Row(new(2026, 8, 1), 7),
            Row(new(2026, 9, 1), 7), Row(new(2026, 10, 1), 16), Row(new(2026, 12, 1), 200));
        Assert.Equal(0m, Option(result, "lastClosed").Forecast);
        Assert.Equal(9.166667m, result.Average6);
        Assert.Equal(9.333333m, Option(result, "seasonal").Forecast);
        Assert.Equal(-28.125m, result.TrendPercent);
        Assert.Equal(8.4m, Option(result, "trend").Forecast);
        Assert.True(result.Forecast > 0);
        Assert.Contains("Tháng chốt gần nhất (11/2026) không có đơn", result.Explanation);
    }

    [Fact]
    public void Rolling_validation_holds_out_the_entire_forecast_horizon_for_every_candidate()
    {
        // 24 months of linear demand. Actuals 13..24 total 222. With a two-month
        // horizon the latest known quantity at each origin is always actual minus 2.
        var result = Predict(Months(Enumerable.Range(1, 24).Select(i => (decimal)i).ToArray()));
        Assert.Equal(12, result.ValidationMonths);
        Assert.Equal(2, result.HorizonMonths);
        Assert.Equal(decimal.Round(100m * 24 / 222, 6), Option(result, "lastClosed").WapePercent);
        Assert.Equal(decimal.Round(100m * 54 / 222, 6), Option(result, "average6").WapePercent);
        Assert.Equal(result.WapePercent, Option(result, result.Method).WapePercent);
        Assert.Equal(result.Forecast, Option(result, result.Method).Forecast);

        var annual = DemandForecastV2.Predict(new(2027, 9, 1), Cutoff,
            Months(Enumerable.Range(1, 24).Select(i => (decimal)i).ToArray()));
        Assert.Equal(10, annual.HorizonMonths);
        Assert.Equal(9, annual.ValidationMonths);
        Assert.Equal(decimal.Round(100m * 12.5m * 9 / 180, 6), Option(annual, "average6").WapePercent);
        Assert.Equal(50m, Option(annual, "lastClosed").WapePercent);
    }

    [Fact]
    public void December_of_next_year_uses_last_observed_december_without_claiming_a_backtest()
    {
        var d = DemandForecastV2.Predict(new(2027, 12, 1), Cutoff,
            [Row(new(2025, 1, 1), 1), Row(new(2025, 12, 1), 18), Row(new(2026, 8, 1), 30),
                Row(new(2026, 10, 1), 30), Row(new(2026, 12, 1), 1000)]);
        Assert.Equal(13, d.HorizonMonths);
        Assert.Equal(new DateOnly(2025, 12, 1), d.SeasonalMonth);
        Assert.Equal(18m, d.SeasonalCartons);
        Assert.Equal(11.6m, Option(d, "seasonal").Forecast);
        Assert.Null(Option(d, "seasonal").WapePercent);
        Assert.Null(d.WapePercent);
        Assert.Equal("low", d.Confidence);
    }

    [Theory]
    [InlineData(1, "Tết")]
    [InlineData(6, "Mùa nóng")]
    [InlineData(9, "Tựu trường")]
    public void A_season_is_a_historical_comparison_group_without_an_automatic_uplift(int month, string label)
    {
        var result = DemandForecastV2.Predict(new(2027, month, 1), Cutoff,
            Months(Enumerable.Repeat(14m, 24).ToArray()));
        Assert.Contains(label, result.Season);
        Assert.Equal(14m, Option(result, "seasonWindow").Forecast);
        Assert.Equal(14m, result.Forecast);
        Assert.Equal(0m, result.WapePercent);
        Assert.Equal("high", result.Confidence);
    }

    [Fact]
    public void The_seasonal_group_uses_observed_magnitude_and_includes_internal_zero_months()
    {
        var result = Predict(Row(new(2025, 1, 1), 24), Row(new(2025, 2, 1), 8),
            Row(new(2026, 1, 1), 48), Row(new(2026, 8, 1), 60));
        // (24 + 8 + 48 + 0) / 4 = 20, most recent six months average 10.
        Assert.Equal(12m, Option(result, "seasonWindow").Forecast);
        Assert.Equal(17.6m, Option(result, "seasonal").Forecast);
    }

    [Fact]
    public void Sparse_demand_accounts_for_purchase_frequency_and_dormant_pairs_remain_zero()
    {
        var sparse = Predict(Row(LastClosed.AddMonths(-11), 7), Row(LastClosed.AddMonths(-3), 17));
        Assert.Equal("sparse", sparse.Method);
        Assert.Equal(2m, sparse.Forecast);
        Assert.Equal("low", sparse.Confidence);
        Assert.Equal(-100m, sparse.TrendPercent);

        var stale = Predict(Row(LastClosed.AddMonths(-18), 200), Row(LastClosed.AddMonths(-13), 100));
        Assert.Equal(0m, stale.Forecast);
        Assert.Equal("low", stale.Confidence);
        Assert.Null(stale.WapePercent);
    }

    [Fact]
    public void Two_repeated_seasons_preserve_a_low_confidence_forecast_after_six_quiet_months()
    {
        var january = Predict(Row(new(2025, 1, 1), 50), Row(new(2026, 1, 1), 70));
        Assert.Equal(0m, january.Average6);
        Assert.Equal(0m, Option(january, "sparse").Forecast);
        Assert.Equal("seasonal", january.Method);
        Assert.Equal(14m, january.Forecast);
        Assert.Equal("low", january.Confidence);
        Assert.Contains("50", january.Explanation);
        Assert.Contains("70", january.Explanation);
        Assert.Equal(0m, january.LastClosedCartons);

        // For a target over a year away, two observable matching months may be
        // two and three years before the target rather than one and two.
        var december = DemandForecastV2.Predict(new(2027, 12, 1), Cutoff,
            [Row(new(2024, 12, 1), 50), Row(new(2025, 12, 1), 70), Row(new(2026, 12, 1), 999)]);
        Assert.Equal(13, december.HorizonMonths);
        Assert.Equal(14m, december.Forecast);
        Assert.Equal("seasonal", december.Method);
        Assert.Equal("low", december.Confidence);
        Assert.Equal(0m, Option(december, "lastClosed").Forecast);

        // The older observation must match the target month and lie inside the history window.
        var isolated = Predict(Row(new(2025, 2, 1), 50), Row(new(2026, 1, 1), 70));
        Assert.Equal("sparse", isolated.Method);
        Assert.Equal(0m, isolated.Forecast);
        var expired = Predict(Row(new(2024, 1, 1), 50), Row(new(2026, 1, 1), 70));
        Assert.Equal(0m, expired.Forecast);
    }

    [Fact]
    public void Undefined_trend_and_insufficient_backtesting_do_not_produce_false_precision()
    {
        var result = Predict(Months(0, 0, 0, 8, 9, 10));
        Assert.Null(result.TrendPercent);
        Assert.Null(result.WapePercent);
        Assert.Equal("low", result.Confidence);
        Assert.All(result.Candidates, x => Assert.Null(x.WapePercent));
        var distant = DemandForecastV2.Predict(new(2030, 1, 1), Cutoff,
            Months(Enumerable.Repeat(23m, 24).ToArray()));
        Assert.Equal(23m, distant.Forecast);
        Assert.Equal(0, distant.ValidationMonths);
        Assert.Null(distant.WapePercent);
        Assert.Null(Option(distant, "lastClosed").WapePercent);
    }

    [Fact]
    public void An_isolated_difference_does_not_change_the_selected_method_but_consistent_improvements_do()
    {
        var oneChange = Enumerable.Repeat(10m, 24).ToArray();
        oneChange[0] = 20;
        var stable = Predict(Months(oneChange));
        Assert.Equal(0m, Option(stable, "average6").WapePercent);
        Assert.True(stable.WapePercent > 0);
        Assert.Equal("seasonal", stable.Method);

        var steadyRise = Predict(Months(Enumerable.Range(1, 24).Select(i => (decimal)i).ToArray()));
        Assert.Equal("lastClosed", steadyRise.Method);
        Assert.True(steadyRise.WapePercent < Option(steadyRise, "seasonal").WapePercent);
        Assert.Contains("WAPE giảm", steadyRise.Explanation);
        Assert.Contains("tháng chốt gần nhất (11/2026)", steadyRise.Explanation);
        Assert.Contains("tháng chốt gần nhất (11/2026) = 24 thùng", steadyRise.Formula);
    }

    [Fact]
    public void All_months_use_the_same_last_closed_month_and_backtest_against_their_own_horizon()
    {
        var rows = Months(Enumerable.Range(1, 24).Select(i => (decimal)i).ToArray());
        for (var month = 1; month <= 12; month++)
        {
            var target = new DateOnly(2027, month, 1);
            var result = DemandForecastV2.Predict(target, Cutoff, rows);
            var candidate = Option(result, "lastClosed");
            Assert.DoesNotContain(result.Candidates, x => x.Method == "reference");
            Assert.Equal(24m, result.LastClosedCartons);
            Assert.Equal(24m, candidate.Forecast);
            Assert.Equal(month + 1, result.HorizonMonths);
            // Linear demand grows by 1 per month. Persistence misses each holdout
            // by exactly the distance from its own forecast origin to its target.
            var count = result.ValidationMonths;
            Assert.True(count >= 6);
            var actual = Enumerable.Range(25 - count, count).Sum();
            var expected = 100m * (month + 1) * count / actual;
            Assert.Equal(decimal.Round(expected, 6, MidpointRounding.AwayFromZero), candidate.WapePercent);
        }
    }

    [Fact]
    public void Closing_another_month_advances_the_origin_and_fills_no_sales_with_zero()
    {
        var rows = Months(Enumerable.Range(1, 24).Select(i => (decimal)i).ToArray());
        var december = LastClosed.AddMonths(1);
        var nextCutoff = Target.AddDays(-1);
        var updated = DemandForecastV2.Predict(Target, nextCutoff,
            [.. rows, Row(december, 18), Row(december, 7), Row(Target, 9999)]);
        Assert.Equal(1, updated.HorizonMonths);
        Assert.Equal(25m, updated.LastClosedCartons);
        Assert.Equal(25m, Option(updated, "lastClosed").Forecast);
        Assert.Equal(24, updated.HistoryMonths);
        Assert.Equal(13.5m, updated.Average24);

        var zero = DemandForecastV2.Predict(Target, nextCutoff, rows);
        Assert.Equal(0m, zero.LastClosedCartons);
        Assert.Equal(0m, Option(zero, "lastClosed").Forecast);
        Assert.NotEqual("lastClosed", zero.Method);
        Assert.True(zero.Forecast > 0);
        Assert.Contains("12/2026", zero.Explanation);
    }

    [Fact]
    public void Invalid_periods_are_rejected_before_forecasting()
    {
        Assert.Throws<ArgumentException>(() => DemandForecastV2.Predict(Target, Cutoff.AddDays(-1), []));
        Assert.Throws<ArgumentException>(() => DemandForecastV2.Predict(LastClosed, Cutoff, []));
        Assert.Throws<ArgumentException>(() => DemandForecastV2.Predict(Target.AddDays(1), Cutoff, []));
    }
}
