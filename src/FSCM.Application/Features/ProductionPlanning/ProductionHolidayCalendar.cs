using System.Globalization;

namespace FSCM.Application.Features.ProductionPlanning;

public static class ProductionHolidayCalendar
{
    public static bool TryParse(string? value, out DateOnly date) =>
        DateOnly.TryParseExact(value?.Length == 5 ? $"2000-{value}" : value,
            "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out date);

    public static DateOnly[] Expand(IEnumerable<string> dates, IEnumerable<string> disabled, DateOnly start, DateOnly end)
    {
        var excluded = disabled.ToHashSet(StringComparer.Ordinal);
        var recurringDays = new HashSet<(int Month, int Day)>();
        foreach (var value in dates)
        {
            if (excluded.Contains(value) || !TryParse(value, out var date)) continue;
            if (!excluded.Contains(date.ToString("MM-dd", CultureInfo.InvariantCulture)))
                recurringDays.Add((date.Month, date.Day));
        }

        var result = new List<DateOnly>();
        for (var day = start; day <= end; day = day.AddDays(1))
        {
            if (recurringDays.Contains((day.Month, day.Day))) result.Add(day);
            if (day == end) break;
        }
        return result.ToArray();
    }
}
