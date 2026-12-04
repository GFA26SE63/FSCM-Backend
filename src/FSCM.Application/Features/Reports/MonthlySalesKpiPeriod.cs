namespace FSCM.Application.Features.Reports;

public static class MonthlySalesKpiPeriod
{
    public static (DateTimeOffset Start, DateTimeOffset End) Bounds(DateOnly month)
    {
        if (month.Day != 1 || month.Year is < 2000 or > 9998)
            throw ReportOperationException.Validation("Kỳ KPI phải là ngày đầu tháng.");

        var offset = TimeSpan.FromHours(7);
        return (new DateTimeOffset(month.ToDateTime(TimeOnly.MinValue), offset).ToUniversalTime(),
            new DateTimeOffset(month.AddMonths(1).ToDateTime(TimeOnly.MinValue), offset).ToUniversalTime());
    }

    public static decimal? Attainment(decimal actual, decimal? target) =>
        target is > 0 ? decimal.Round(actual / target.Value, 4) : null;
}
