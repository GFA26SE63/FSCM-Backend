using System.Globalization;
using FSCM.Application.Features.Inventory;
using FSCM.Domain.Entities;

namespace FSCM.Application.Features.ProductionPlanning;

/// <summary>A fiscal year configured by an administrator. Planning data is locked at <see cref="ClosingAt"/>.</summary>
public sealed record FiscalYearSetting(string Code, DateOnly StartDate, DateOnly EndDate, DateTimeOffset ClosingAt);

/// <summary>Where an annual production plan reads its demand from.</summary>
public sealed record FiscalCutoff(FiscalYearSetting Target, FiscalYearSetting Previous, DateOnly DataEndExclusive,
    DateTimeOffset LockedAt);

public static class FiscalCalendar
{
    private static readonly TimeSpan Vietnam = TimeSpan.FromHours(7);
    public const int MaxYears = 50;

    public static DateTimeOffset Midnight(DateOnly date) =>
        new(date.ToDateTime(TimeOnly.MinValue), Vietnam);

    public static string Format(DateTimeOffset value) =>
        value.ToOffset(Vietnam).ToString("dd/MM/yyyy HH:mm", CultureInfo.InvariantCulture);

    private static string Format(DateOnly value) => value.ToString("dd/MM/yyyy", CultureInfo.InvariantCulture);

    public static bool IsClosed(FiscalYearSetting year, DateTimeOffset now) => now >= year.ClosingAt;

    /// <summary>Returns the years sorted by start date, or a Vietnamese validation message.</summary>
    public static FiscalYearSetting[] Normalize(IEnumerable<FiscalYearSetting>? years, out string? error)
    {
        error = null;
        var list = (years ?? []).ToArray();
        if (list.Length > MaxYears) { error = $"Chỉ cấu hình tối đa {MaxYears} năm tài chính."; return []; }
        if (list.Any(x => x is null)) { error = "Năm tài chính không hợp lệ."; return []; }
        var normalized = list.Select(x => x with { Code = (x.Code ?? "").Trim().ToUpperInvariant() })
            .OrderBy(x => x.StartDate).ToArray();
        foreach (var year in normalized)
        {
            if (year.Code.Length is < 1 or > 20)
                error = "Mã năm tài chính phải có từ 1 đến 20 ký tự.";
            else if (year.StartDate.Day != 1)
                error = $"{year.Code}: Từ ngày phải là ngày đầu tháng.";
            else if (year.EndDate.Day != DateTime.DaysInMonth(year.EndDate.Year, year.EndDate.Month))
                error = $"{year.Code}: Tới ngày phải là ngày cuối tháng.";
            else if (year.EndDate <= year.StartDate || MonthCount(year.StartDate, year.EndDate) > 12)
                error = $"{year.Code}: Năm tài chính phải dài từ 1 đến 12 tháng.";
            else if (year.EndDate.Year >= 9999)
                error = $"{year.Code}: Tới ngày không hợp lệ.";
            else if (year.ClosingAt == DateTimeOffset.MinValue || year.ClosingAt.UtcDateTime > DateTime.MaxValue.AddHours(-14))
                error = $"{year.Code}: Thời điểm chốt sổ không hợp lệ.";
            else if (DateOnly.FromDateTime(year.ClosingAt.ToOffset(Vietnam).DateTime) < year.EndDate)
                error = $"{year.Code}: Thời điểm chốt sổ phải từ ngày {Format(year.EndDate)} trở đi.";
            if (error is not null) return [];
        }
        if (normalized.Select(x => x.Code).Distinct(StringComparer.Ordinal).Count() != normalized.Length)
        {
            error = "Mã năm tài chính không được trùng nhau.";
            return [];
        }
        for (var i = 1; i < normalized.Length; i++)
            if (normalized[i].StartDate <= normalized[i - 1].EndDate)
            {
                error = $"{normalized[i - 1].Code} và {normalized[i].Code} bị chồng lấn thời gian.";
                return [];
            }
        return normalized;
    }

    /// <summary>A closed year is the source of a published plan, so it can no longer change.</summary>
    public static string? ClosedYearChange(IEnumerable<FiscalYearSetting> before, IEnumerable<FiscalYearSetting> after,
        DateTimeOffset now)
    {
        var next = after.ToDictionary(x => x.Code, StringComparer.Ordinal);
        foreach (var year in before.Where(x => IsClosed(x, now)))
            if (!next.TryGetValue(year.Code, out var current) || current.StartDate != year.StartDate ||
                current.EndDate != year.EndDate || current.ClosingAt != year.ClosingAt)
                return $"{year.Code} đã chốt sổ lúc {Format(year.ClosingAt)} nên không thể sửa hoặc xóa.";
        return null;
    }

    public static FiscalYearSetting? Previous(IReadOnlyCollection<FiscalYearSetting> years, FiscalYearSetting target) =>
        years.FirstOrDefault(x => x.EndDate.AddDays(1) == target.StartDate);

    /// <summary>Why the target year cannot be planned yet, or null when its predecessor is closed.</summary>
    public static string? Blocker(IReadOnlyCollection<FiscalYearSetting> years, FiscalYearSetting target,
        DateTimeOffset now, DateOnly today)
    {
        if (target.EndDate <= today) return $"Năm tài chính {target.Code} đã kết thúc.";
        var previous = Previous(years, target);
        if (previous is null)
            return $"Chưa cấu hình năm tài chính liền trước {target.Code} (kết thúc ngày {Format(target.StartDate.AddDays(-1))}).";
        if (!IsClosed(previous, now))
            return $"{previous.Code} chưa chốt sổ. Lập lịch {target.Code} sau {Format(previous.ClosingAt)}.";
        return null;
    }

    /// <summary>
    /// Orders accepted after the end of the closed year or recorded at/after its closing time are excluded.
    /// </summary>
    public static FiscalCutoff Cutoff(FiscalYearSetting target, FiscalYearSetting previous) =>
        new(target, previous, previous.EndDate.AddDays(1), previous.ClosingAt);

    /// <summary>
    /// Plans the remaining days of the target year. When the books close after it started,
    /// the elapsed days are not scheduled. Each target month is compared with the same month a year earlier.
    /// </summary>
    public static ProductionPlan Plan(IReadOnlyCollection<FiscalYearSetting> years, string code, DateTimeOffset now,
        out FiscalCutoff cutoff)
    {
        var normalized = (code ?? "").Trim().ToUpperInvariant();
        var target = years.FirstOrDefault(x => x.Code == normalized)
            ?? throw InventoryOperationException.Validation("Chọn năm tài chính đã cấu hình để lập lịch.");
        var today = DateOnly.FromDateTime(now.ToOffset(Vietnam).DateTime);
        if (Blocker(years, target, now, today) is { } reason) throw InventoryOperationException.Validation(reason);
        cutoff = Cutoff(target, Previous(years, target)!);
        var start = target.StartDate > today ? target.StartDate : today.AddDays(1);
        var count = MonthCount(start, target.EndDate);
        var history = new DateOnly(start.Year, start.Month, 1).AddMonths(-12);
        var historyEnd = history.AddMonths(count).AddDays(-1);
        if (historyEnd > cutoff.Previous.EndDate) historyEnd = cutoff.Previous.EndDate;
        return new ProductionPlan
        {
            Id = Guid.NewGuid(), Period = "year", StartDate = start, EndDate = target.EndDate,
            HistoryStart = history, HistoryEnd = historyEnd
        };
    }

    private static int MonthCount(DateOnly start, DateOnly end) =>
        (end.Year - start.Year) * 12 + end.Month - start.Month + 1;
}
