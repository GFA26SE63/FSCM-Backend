using System.Globalization;

namespace FSCM.Application.Features.ProductionPlanning;

public sealed record ForecastCandidate(string Method, decimal Forecast, decimal? WapePercent);

public sealed record ForecastResult(
    decimal Forecast, string Method, string Formula, string Explanation,
    int HistoryMonths, int ActiveMonths, int HorizonMonths,
    decimal Average6, decimal Average12, decimal Average24, decimal? TrendPercent,
    decimal LastClosedCartons, DateOnly? SeasonalMonth, decimal? SeasonalCartons, string? Season,
    int ValidationMonths, decimal? WapePercent, string Confidence, ForecastCandidate[] Candidates,
    decimal? MonthlyForecast = null);

/// <summary>One SKU at one warehouse. No stock, production constraints or rounding to cartons here.</summary>
public static class DemandForecastV2
{
    private const int MaxHistory = 24;
    private const int MinimumTraining = 6;
    private const int MinimumValidation = 3;

    public static ForecastResult Predict(DateOnly target, DateOnly historyEnd, ProductionDemand[] series)
    {
        var cutoff = new DateOnly(historyEnd.Year, historyEnd.Month, 1);
        if (historyEnd.Day != DateTime.DaysInMonth(historyEnd.Year, historyEnd.Month))
            throw new ArgumentException("Kỳ dữ liệu phải kết thúc vào cuối tháng.", nameof(historyEnd));
        if (target.Day != 1 || target <= historyEnd)
            throw new ArgumentException("Chọn tháng sản xuất sau khi chốt dữ liệu.", nameof(target));

        // Do not treat pre-launch months as zero. From the first observed month onwards
        // an absent allocation is a zero, including trailing gaps at the cutoff.
        var history = new decimal[MaxHistory];
        var length = 0;
        foreach (var row in series)
        {
            var age = Distance(row.Month, cutoff);
            if (age is < 0 or >= MaxHistory) continue;
            history[MaxHistory - 1 - age] += row.OrderedCartons;
            length = Math.Max(length, age + 1);
        }
        var values = history.AsSpan(MaxHistory - length);
        var horizon = Distance(cutoff, target);
        var final = Estimate(values, target, horizon);
        var validation = Validate(values, cutoff, horizon, final);
        var candidates = final.Options.Select(o =>
        {
            decimal? wape = validation.Errors.TryGetValue(o.Key, out var error)
                ? Round(100 * error / validation.Actual) : null;
            return new ForecastCandidate(o.Key, Round(o.Value), wape);
        }).ToArray();

        // Avoid erasing ongoing sales solely because the last closed month was empty.
        // Prefer the more stable method on ties. Unscored methods never win on a spurious 0%.
        var best = candidates.Where(c => c.WapePercent.HasValue &&
                !(c.Method == "lastClosed" && c.Forecast == 0 && final.Mean6 > 0))
            .MinBy(c => c.WapePercent);
        var quiet = final.Mean12 == 0;
        var sparse = length >= 6 && final.Active * 2 <= length;
        var insufficient = best is null || final.Active < 3;
        // Keep the seasonal blend (or the recent average) when the benefit of switching
        // is within one standard error of the paired monthly error differences.
        var baseline = final.Baseline;
        var switchMethod = best is not null && !insufficient && validation.Improves(best.Method, baseline);
        var method = quiet ? "average6" :
            insufficient && sparse ? "sparse" :
            switchMethod ? best!.Method : baseline;
        // A six-month frequency of zero can hide an annual order. Require purchases
        // in both observable years before retaining the conservative seasonal blend.
        var recurring = sparse && final.Active6 == 0 && final.Options[method] == 0 &&
                        final.Seasonal > 0 && final.PreviousSeasonal > 0;
        if (recurring) method = "seasonal";
        var selected = candidates.Single(c => c.Method == method);
        var confidence = insufficient || sparse || quiet || validation.Count < 6 ||
                         horizon > 12 || selected.WapePercent is null or > 50
            ? "low" : selected.WapePercent <= 20 && length >= 18 ? "high" : "medium";
        var baseName = baseline == "seasonal" ? "trung bình 6 tháng kết hợp cùng kỳ" : "trung bình 6 tháng";
        var reason = length == 0 ? "Chưa có lịch sử phân bổ." :
            quiet ? $"Không có thùng được phân bổ trong {Math.Min(12, length)} tháng gần nhất." :
            recurring ? $"Không có đơn trong 6 tháng gần nhất. Cùng tháng của hai năm liên tiếp có " +
                $"{Qty(final.PreviousSeasonal!.Value)} và {Qty(final.Seasonal!.Value)} thùng nên dùng ước lượng cùng kỳ." :
            insufficient ? "Ít tháng phát sinh đơn hoặc chưa đủ kỳ kiểm tra. Dùng ước lượng dự phòng." :
            selected.WapePercent is null ? "Chưa đủ lịch sử để kiểm tra cùng kỳ ở khoảng cách dự báo này." :
            $"Thử dự báo trước {horizon} tháng trên {validation.Count} kỳ quá khứ. " +
            (switchMethod ? $"WAPE giảm từ {Qty(decimal.Round(candidates.Single(c => c.Method == baseline).WapePercent!.Value, 2))}% " +
                $"({baseName}) xuống {Qty(decimal.Round(selected.WapePercent.Value, 2))}%. Mức giảm sai số vượt một sai số chuẩn." :
                $"Giữ {baseName} vì chưa có phương án giảm sai số vượt một sai số chuẩn.");
        if (method == "trend")
            reason += " Áp dụng một nửa mức thay đổi giữa hai giai đoạn 3 tháng gần nhất, giới hạn ±10%.";
        if (method == "lastClosed")
            reason += $" Dùng lượng phân bổ của tháng chốt gần nhất ({cutoff:MM/yyyy}) làm dự báo.";
        else if (final.LastClosed == 0 && final.Mean6 > 0)
            reason += $" Tháng chốt gần nhất ({cutoff:MM/yyyy}) không có đơn nhưng các tháng gần đây vẫn có nhu cầu, " +
                      "nên không lấy mức 0 của tháng này làm dự báo.";
        if (sparse) reason += $" Nhu cầu gián đoạn, chỉ {final.Active}/{length} tháng có phân bổ.";
        if (confidence == "low") reason += " Cần rà soát trước khi công bố.";
        return new(selected.Forecast, method, Formula(method, final, length, cutoff), reason,
            length, final.Active, horizon, Round(final.Mean6), Round(final.Mean12), Round(final.Mean24),
            final.Trend is decimal trend ? Round(100 * trend) : null, final.LastClosed,
            final.SeasonalMonth, final.Seasonal, final.Season, validation.Count,
            selected.WapePercent, confidence, candidates);
    }

    private static int Distance(DateOnly from, DateOnly to) => (to.Year - from.Year) * 12 + to.Month - from.Month;
    private static decimal Round(decimal x) => decimal.Round(x, 6, MidpointRounding.AwayFromZero);
    internal static string Qty(decimal x) => Round(x).ToString("0.######", CultureInfo.InvariantCulture).Replace('.', ',');

    private sealed record EstimateSet(
        Dictionary<string, decimal> Options, int Active, decimal Mean6, decimal Mean12, decimal Mean24,
        DateOnly? SeasonalMonth, decimal? Seasonal, decimal? PreviousSeasonal, string? Season,
        decimal? WindowMean, int WindowCount, decimal? Trend, decimal Adjustment, int Active6, int Active12)
    {
        public decimal LastClosed => Options.GetValueOrDefault("lastClosed");
        public string Baseline => Options.ContainsKey("seasonal") ? "seasonal" : "average6";
    }

    private static EstimateSet Estimate(ReadOnlySpan<decimal> values, DateOnly target, int horizon)
    {
        var n = values.Length;
        decimal total = 0, sum12 = 0, sum6 = 0, sum3 = 0, window = 0;
        int active = 0, active12 = 0, active6 = 0, windowCount = 0;
        var season = Season(target.Month);
        for (var age = 0; age < n; age++)
        {
            var x = values[n - 1 - age];
            total += x;
            if (x > 0) active++;
            if (age < 12) { sum12 += x; if (x > 0) active12++; }
            if (age < 6) { sum6 += x; if (x > 0) active6++; }
            if (age < 3) sum3 += x;
            // A calendar window is a comparison group, never a predefined uplift.
            // Exclude the target year's partial season when projecting its remaining months.
            var when = target.AddMonths(-horizon - age);
            if (season is not null && when.Year < target.Year && Season(when.Month) == season)
            {
                window += x;
                windowCount++;
            }
        }
        var mean6 = sum6 / Math.Max(1, Math.Min(n, 6));
        var mean12 = sum12 / Math.Max(1, Math.Min(n, 12));
        var mean24 = total / Math.Max(1, n);
        decimal? trend = n >= 6 && sum6 > sum3 ? sum3 / (sum6 - sum3) - 1 : null;
        var adjustment = Math.Clamp((trend ?? 0) / 2, -.10m, .10m);
        // Back up whole years until the comparable month is at or before the origin.
        // A December forecast made with data through November may need to go back two years.
        var seasonalLag = (horizon + 11) / 12 * 12;
        var seasonIndex = n - 1 + horizon - seasonalLag;
        decimal? same = seasonIndex >= 0 ? values[seasonIndex] : null;
        decimal? windowMean = windowCount > 0 ? window / windowCount : null;
        var blended = same.HasValue ? .8m * mean6 + .2m * same.Value : mean6;
        var options = new Dictionary<string, decimal>();
        if (same.HasValue && n >= 6) options.Add("seasonal", blended);
        options.Add("average6", mean6);
        if (n >= 6)
        {
            options.Add("average12", mean12);
            options.Add("average24", mean24);
            options.Add("trend", blended * (1 + adjustment));
            // Estimated frequency in six months × mean volume per active month in up to twelve.
            options.Add("sparse", active12 == 0 ? 0 : active6 * sum12 / (6 * active12));
            if (windowMean.HasValue) options.Add("seasonWindow", .8m * mean6 + .2m * windowMean.Value);
        }
        // Every validation slice ends at its own origin, including a trailing zero.
        if (n > 0) options.Add("lastClosed", values[^1]);
        return new(options, active, mean6, mean12, mean24,
            same.HasValue ? target.AddMonths(-seasonalLag) : null, same, seasonIndex >= 12 ? values[seasonIndex - 12] : null, season,
            windowMean, windowCount, trend, adjustment, active6, active12);
    }

    private static string? Season(int month) => month switch
    {
        1 or 2 => "Tết và đầu năm (tháng 1–2)",
        >= 4 and <= 7 => "Mùa nóng (tháng 4–7)",
        >= 8 and <= 10 => "Tựu trường (tháng 8–10)",
        _ => null
    };

    private sealed record Validation(int Count, decimal Actual, Dictionary<string, decimal> Errors,
        Dictionary<string, decimal> DifferenceSquares)
    {
        public bool Improves(string method, string baseline)
        {
            if (method == baseline || !Errors.TryGetValue(baseline, out var cost)) return false;
            var gain = cost - Errors[method];
            // mean(gain) > stdev(gain)/sqrt(n), expressed in totals.
            return gain > 0 && gain * gain > DifferenceSquares[method];
        }
    }

    private static Validation Validate(ReadOnlySpan<decimal> values, DateOnly cutoff,
        int horizon, EstimateSet final)
    {
        // At each origin the input ends exactly 'horizon' months before the held-out
        // target. All scored methods use the same observed months and denominator.
        var n = values.Length;
        var first = Math.Max(n - 12, MinimumTraining + horizon - 1);
        if (horizon <= 12 && n >= 12 + MinimumValidation) first = Math.Max(first, 12);
        if (n - first < MinimumValidation) return new(0, 0, [], []);
        var errors = final.Options.Keys.ToDictionary(key => key, _ => 0m);
        var methods = errors.Keys.ToArray();
        var squares = methods.ToDictionary(key => key, _ => 0m);
        var baseline = final.Baseline;
        decimal actual = 0;
        for (var i = first; i < n; i++)
        {
            var target = cutoff.AddMonths(i - n + 1);
            var estimate = Estimate(values[..(i - horizon + 1)], target, horizon);
            actual += values[i];
            var baseLoss = Math.Abs(estimate.Options.GetValueOrDefault(baseline) - values[i]);
            foreach (var method in methods)
            {
                if (!errors.ContainsKey(method)) continue;
                // Outside the named seasons, this strategy reverts to a normal seasonal blend.
                var key = method == "seasonWindow" && estimate.Season is null ? "seasonal" : method;
                if (estimate.Options.TryGetValue(key, out var forecast))
                {
                    var loss = Math.Abs(forecast - values[i]);
                    errors[method] += loss;
                    squares[method] += (baseLoss - loss) * (baseLoss - loss);
                }
                else
                    errors.Remove(method);
            }
        }
        return actual == 0 ? new(0, 0, [], []) : new(n - first, actual, errors, squares);
    }

    private static string Formula(string method, EstimateSet x, int n, DateOnly cutoff)
    {
        var recent = $"TB {Math.Min(n, 6)} tháng";
        var blend = x.Seasonal.HasValue
            ? $"80% × {Qty(x.Mean6)} ({recent}) + 20% × {Qty(x.Seasonal.Value)} ({x.SeasonalMonth:MM/yyyy})"
            : $"{Qty(x.Mean6)} ({recent})";
        var sign = x.Adjustment < 0 ? "−" : "+";
        var calculation = method switch
        {
            "lastClosed" => $"Phân bổ hợp lệ tháng chốt gần nhất ({cutoff:MM/yyyy})",
            "average6" when n == 0 => "Không có lịch sử hợp lệ",
            "average6" => $"{Qty(x.Mean6 * Math.Min(n, 6))} thùng ÷ {Math.Min(n, 6)} tháng",
            "average12" => $"{Qty(x.Mean12 * Math.Min(n, 12))} thùng ÷ {Math.Min(n, 12)} tháng",
            "average24" => $"{Qty(x.Mean24 * n)} thùng ÷ {n} tháng",
            "seasonal" => blend,
            "seasonWindow" => $"80% × {Qty(x.Mean6)} ({recent}) + 20% × {Qty(x.WindowMean!.Value)} (TB {x.WindowCount} tháng cùng mùa)",
            "trend" => $"({blend}) × (1 {sign} {Qty(Math.Abs(x.Adjustment) * 100)}%)",
            "sparse" => $"{x.Active6}/6 tháng có mua × {Qty(x.Active12 > 0 ? x.Mean12 * Math.Min(n, 12) / x.Active12 : 0)} thùng/tháng có mua (trong {Math.Min(n, 12)} tháng)",
            _ => throw new ArgumentOutOfRangeException(nameof(method))
        };
        return $"{calculation} = {Qty(x.Options[method])} thùng";
    }
}
