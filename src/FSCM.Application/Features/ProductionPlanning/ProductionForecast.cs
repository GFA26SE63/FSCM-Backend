using System.Text.Json;
using FSCM.Application.Features.Inventory;
using FSCM.Domain.Entities;

namespace FSCM.Application.Features.ProductionPlanning;

public static class ProductionForecast
{
    public static DateOnly Today(TimeProvider clock) =>
        DateOnly.FromDateTime(clock.GetUtcNow().ToOffset(TimeSpan.FromHours(7)).DateTime);

    public static DateOnly FiscalYearStart(DateOnly date, int fiscalYearStartMonth = 1)
    {
        if (fiscalYearStartMonth is < 1 or > 12)
            throw InventoryOperationException.Validation("Tháng bắt đầu năm tài chính phải từ 1 đến 12.");
        var year = date.Month >= fiscalYearStartMonth ? date.Year : date.Year - 1;
        return year < 1 ? DateOnly.MinValue : new DateOnly(year, fiscalYearStartMonth, 1);
    }

    public static DateOnly Next(string period, DateOnly today, int fiscalYearStartMonth = 1) => period switch
    {
        "month" => new DateOnly(today.Year, today.Month, 1).AddMonths(1),
        "year" => FiscalYearStart(today, fiscalYearStartMonth).AddYears(1),
        _ => throw InventoryOperationException.Validation("Chọn kỳ sản xuất theo tháng hoặc năm.")
    };

    public static ProductionPlan Period(GenerateProductionPlan request, DateOnly today, int fiscalYearStartMonth = 1)
    {
        if (fiscalYearStartMonth is < 1 or > 12)
            throw InventoryOperationException.Validation("Tháng bắt đầu năm tài chính phải từ 1 đến 12.");
        var start = request.StartDate;
        DateOnly end, latestHistory;
        int count;
        if (request.Period == "range")
        {
            if (request.EndDate is not { } last || start <= today || last < start || last.Year == 9999 ||
                last.DayNumber - start.DayNumber >= 366)
                throw InventoryOperationException.Validation(
                    "Chọn khoảng sản xuất từ ngày mai, dài từ 1 đến 366 ngày, tính cả ngày kết thúc.");
            end = last;
            count = MonthCount(start, end);
            latestHistory = new DateOnly(today.Year, today.Month, 1).AddMonths(-count);
        }
        else
        {
            var next = Next(request.Period, today, fiscalYearStartMonth);
            count = request.Period == "month" ? 1 : 12;
            if (start.Day != 1 || count == 12 && start.Month != fiscalYearStartMonth || start < next ||
                start.Year == 9999 || start.AddMonths(count - 1).Year >= 9999)
                throw InventoryOperationException.Validation("Chọn ngày đầu của tháng hoặc năm sản xuất trong tương lai.");
            end = start.AddMonths(count).AddDays(-1);
            latestHistory = count == 1
                ? next.AddMonths(-2)
                : FiscalYearStart(new DateOnly(today.Year, today.Month, 1).AddMonths(-12), fiscalYearStartMonth);
        }
        var history = request.HistoryStart ?? latestHistory;
        if (history.Day != 1 || request.Period == "year" && history.Month != fiscalYearStartMonth ||
            history > latestHistory || history == DateOnly.MinValue)
            throw InventoryOperationException.Validation("Kỳ đối chiếu phải gồm các tháng hoặc năm đã kết thúc.");
        return new ProductionPlan {
            Id = Guid.NewGuid(), Period = request.Period, StartDate = start, EndDate = end,
            HistoryStart = history, HistoryEnd = history.AddMonths(count).AddDays(-1)
        };
    }

    private static int MonthCount(DateOnly start, DateOnly end) =>
        (end.Year - start.Year) * 12 + end.Month - start.Month + 1;

    // Keep the first of the month as the line key even when only part of its calendar is selected.
    public static DateOnly[] Months(ProductionPlan plan)
    {
        var first = new DateOnly(plan.StartDate.Year, plan.StartDate.Month, 1);
        return Enumerable.Range(0, MonthCount(first, plan.EndDate)).Select(first.AddMonths).ToArray();
    }

    internal static (DateOnly Start, DateOnly End) Window(DateOnly month, DateOnly? start, DateOnly? end)
    {
        var last = new DateOnly(month.Year, month.Month, DateTime.DaysInMonth(month.Year, month.Month));
        return (start > month ? start.Value : month, end < last ? end.Value : last);
    }

    internal static IEnumerable<int> DayOffsets(DateOnly month, ProductionPlan? plan)
    {
        var (start, end) = Window(month, plan?.StartDate, plan?.EndDate);
        return Enumerable.Range(start.Day - 1, Math.Max(0, end.DayNumber - start.DayNumber + 1));
    }

    public static ForecastResult Prorate(ProductionPlan plan, DateOnly month, ForecastResult forecast)
    {
        var days = DayOffsets(month, plan).Count();
        var length = DateTime.DaysInMonth(month.Year, month.Month);
        if (days == length) return forecast;
        var amount = forecast.Forecast * days / length;
        return forecast with
        {
            MonthlyForecast = forecast.Forecast,
            Forecast = amount,
            Formula = $"{forecast.Formula}. Kỳ đã chọn dùng {days}/{length} ngày, tương ứng {DemandForecastV2.Qty(amount)} thùng.",
            Explanation = $"{forecast.Explanation} Nhu cầu được phân bổ đều theo số ngày dương lịch đã chọn.",
            Candidates = forecast.Candidates.Select(c => c with { Forecast = c.Forecast * days / length }).ToArray()
        };
    }

    // Seasonal naïve forecast in whole cartons. Never silently project one busy
    // month across a year or fill missing sales with an invented quantity.
    public static ProductionPlanLine[] Build(ProductionPlan plan, ProductionDemand[] demand, DateOnly[]? holidays = null)
    {
        var result = new List<ProductionPlanLine>();
        var targets = Months(plan);
        foreach (var group in demand.GroupBy(x => (x.ProductId, x.WarehouseId)))
        {
            var pair = group.First();
            var months = group.ToDictionary(x => x.Month);
            for (int i = 0; i < targets.Length; i++)
            {
                var month = targets[i];
                var sourceMonth = plan.HistoryStart.AddMonths(i);
                var source = months.GetValueOrDefault(sourceMonth);
                var ordered = source?.OrderedCartons ?? 0;
                if (ordered > Limit(month))
                    throw InventoryOperationException.Validation($"Nhu cầu {pair.Sku} tại {pair.WarehouseCode} vượt 9.999 thùng mỗi ngày.");
                var days = DayOffsets(month, plan).Count();
                var suggested = (int)decimal.Ceiling(ordered * days / DateTime.DaysInMonth(month.Year, month.Month));
                var line = new ProductionPlanLine {
                    PlanId = plan.Id, Month = month, HistoryMonth = sourceMonth,
                    ProductId = pair.ProductId, Sku = pair.Sku, ProductName = pair.ProductName,
                    WarehouseId = pair.WarehouseId, WarehouseCode = pair.WarehouseCode, WarehouseName = pair.WarehouseName,
                    SourceOrdersJson = source is null ? "[]" :
                        source.Orders is null ? null : JsonSerializer.Serialize(source.Orders),
                    OrderCount = source?.OrderCount ?? 0, OrderedCartons = ordered, SuggestedCartons = suggested
                };
                Distribute(line, suggested, holidays, plan);
                result.Add(line);
            }
        }
        return result.ToArray();
    }

    public static void Adjust(ProductionPlanLine[] lines, ProductionChange[] changes, DateOnly today,
        IReadOnlySet<DateOnly> overridden, DateOnly[]? holidays = null, ProductionPlan? plan = null)
    {
        if (changes is not { Length: > 0 })
            throw InventoryOperationException.Validation("Chọn ít nhất một dòng cần điều chỉnh.");
        var lookup = lines.ToDictionary(x => (x.Month, x.ProductId, x.WarehouseId));
        bool Locked(DateOnly month) => overridden.Contains(month) ||
            Window(month, plan?.StartDate, plan?.EndDate).Start <= today;
        var changed = false;
        foreach (var change in changes)
        {
            if (change is null || !lookup.Remove((change.Month, change.ProductId, change.WarehouseId), out var line))
                throw InventoryOperationException.Validation("Dòng điều chỉnh không thuộc kế hoạch hoặc bị lặp.");
            if (Locked(change.Month))
                throw InventoryOperationException.Conflict("Kỳ này đã bắt đầu hoặc đã có kế hoạch riêng.");
            if (line.PlannedCartons == change.PlannedCartons) continue;
            line.PreviousCartons ??= line.PlannedCartons;
            Distribute(line, change.PlannedCartons, holidays, plan);
            changed = true;
        }
        if (!changed) throw InventoryOperationException.Validation("Số thùng chưa thay đổi.");
        if (holidays is not { Length: > 0 }) return;
        foreach (var line in lines.Where(x => !Locked(x.Month)))
        {
            if (holidays.Any(day => day.Year == line.Month.Year && day.Month == line.Month.Month && line.DailyCartons[day.Day - 1] > 0))
                Distribute(line, line.PlannedCartons, holidays, plan);
        }
    }

    private static int Limit(DateOnly date) => 9999 * DateTime.DaysInMonth(date.Year, date.Month);

    private static void Distribute(ProductionPlanLine line, int quantity, DateOnly[]? holidays, ProductionPlan? plan)
    {
        if (quantity < 0 || quantity > Limit(line.Month))
            throw InventoryOperationException.Validation($"Số thùng phải nằm trong khoảng 0 đến {Limit(line.Month)}.");
        var length = DateTime.DaysInMonth(line.Month.Year, line.Month.Month);
        var workingDays = DayOffsets(line.Month, plan).Where(d => holidays?.Contains(line.Month.AddDays(d)) != true).ToArray();
        var days = workingDays.Length;
        if (quantity > days * 9999)
            throw InventoryOperationException.Validation($"Tháng {line.Month:MM/yyyy} không đủ ngày làm việc để sản xuất {line.Sku}.");
        line.DailyCartons = new int[length];
        line.PlannedCartons = quantity;
        if (quantity == 0) return;
        // Stagger the extra cartons across SKU/warehouse pairs. The difference
        // between cumulative integer targets preserves every carton, even in February.
        var phase = (uint)(line.ProductId.GetHashCode() ^ line.WarehouseId.GetHashCode()) % (uint)days;
        for (int d = 0; d < days; d++)
            line.DailyCartons[workingDays[d]] = ((d + 1) * quantity + (int)phase) / days - (d * quantity + (int)phase) / days;
    }
}
