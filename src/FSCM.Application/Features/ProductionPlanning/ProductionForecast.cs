using System.Text.Json;
using FSCM.Application.Features.Inventory;
using FSCM.Domain.Entities;

namespace FSCM.Application.Features.ProductionPlanning;

public static class ProductionForecast
{
    public static DateOnly Today(TimeProvider clock) =>
        DateOnly.FromDateTime(clock.GetUtcNow().ToOffset(TimeSpan.FromHours(7)).DateTime);

    public static DateOnly Next(string period, DateOnly today) => period switch
    {
        "month" => new DateOnly(today.Year, today.Month, 1).AddMonths(1),
        "year" => new DateOnly(today.Year + 1, 1, 1),
        _ => throw InventoryOperationException.Validation("Chọn kỳ sản xuất theo tháng hoặc năm.")
    };

    public static ProductionPlan Period(GenerateProductionPlan request, DateOnly today)
    {
        var next = Next(request.Period, today);
        var count = request.Period == "month" ? 1 : 12;
        var start = request.StartDate;
        var history = request.HistoryStart ?? next.AddMonths(-2 * count);
        bool IsBoundary(DateOnly day) => day.Day == 1 && (count == 1 || day.Month == 1);
        if (!IsBoundary(start) || start < next || start.Year == 9999)
            throw InventoryOperationException.Validation("Chọn ngày đầu của tháng hoặc năm sản xuất trong tương lai.");
        if (!IsBoundary(history) || history > next.AddMonths(-2 * count) || history == DateOnly.MinValue)
            throw InventoryOperationException.Validation("Kỳ đối chiếu phải là một tháng hoặc năm đã kết thúc.");
        return new ProductionPlan {
            Id = Guid.NewGuid(), Period = request.Period, StartDate = start, EndDate = start.AddMonths(count).AddDays(-1),
            HistoryStart = history, HistoryEnd = history.AddMonths(count).AddDays(-1)
        };
    }

    // Seasonal naïve forecast in whole cartons. Never silently project one busy
    // month across a year or fill missing sales with an invented quantity.
    public static ProductionPlanLine[] Build(ProductionPlan plan, ProductionDemand[] demand, DateOnly[]? holidays = null)
    {
        var result = new List<ProductionPlanLine>();
        foreach (var group in demand.GroupBy(x => (x.ProductId, x.WarehouseId)))
        {
            var pair = group.First();
            var months = group.ToDictionary(x => x.Month);
            for (int i = 0; i < (plan.Period == "year" ? 12 : 1); i++)
            {
                var month = plan.StartDate.AddMonths(i);
                var sourceMonth = plan.HistoryStart.AddMonths(i);
                var source = months.GetValueOrDefault(sourceMonth);
                var ordered = source?.OrderedCartons ?? 0;
                if (ordered > Limit(month))
                    throw InventoryOperationException.Validation($"Nhu cầu {pair.Sku} tại {pair.WarehouseCode} vượt 9.999 thùng mỗi ngày.");
                var suggested = (int)decimal.Ceiling(ordered);
                var line = new ProductionPlanLine {
                    PlanId = plan.Id, Month = month, HistoryMonth = sourceMonth,
                    ProductId = pair.ProductId, Sku = pair.Sku, ProductName = pair.ProductName,
                    WarehouseId = pair.WarehouseId, WarehouseCode = pair.WarehouseCode, WarehouseName = pair.WarehouseName,
                    SourceOrdersJson = source is null ? "[]" :
                        source.Orders is null ? null : JsonSerializer.Serialize(source.Orders),
                    OrderCount = source?.OrderCount ?? 0, OrderedCartons = ordered, SuggestedCartons = suggested
                };
                Distribute(line, suggested, holidays);
                result.Add(line);
            }
        }
        return result.ToArray();
    }

    public static void Adjust(ProductionPlanLine[] lines, ProductionChange[] changes, DateOnly today,
        IReadOnlySet<DateOnly> overridden, DateOnly[]? holidays = null)
    {
        if (changes is not { Length: > 0 })
            throw InventoryOperationException.Validation("Chọn ít nhất một dòng cần điều chỉnh.");
        var lookup = lines.ToDictionary(x => (x.Month, x.ProductId, x.WarehouseId));
        var changed = false;
        foreach (var change in changes)
        {
            if (change is null || !lookup.Remove((change.Month, change.ProductId, change.WarehouseId), out var line))
                throw InventoryOperationException.Validation("Dòng điều chỉnh không thuộc kế hoạch hoặc bị lặp.");
            if (change.Month <= today || overridden.Contains(change.Month))
                throw InventoryOperationException.Conflict("Tháng này đã bắt đầu hoặc đã có kế hoạch tháng riêng.");
            if (line.PlannedCartons == change.PlannedCartons) continue;
            line.PreviousCartons ??= line.PlannedCartons;
            Distribute(line, change.PlannedCartons, holidays);
            changed = true;
        }
        if (!changed) throw InventoryOperationException.Validation("Số thùng chưa thay đổi.");
        if (holidays is not { Length: > 0 }) return;
        foreach (var line in lines.Where(x => x.Month > today && !overridden.Contains(x.Month)))
        {
            if (holidays.Any(day => day.Year == line.Month.Year && day.Month == line.Month.Month && line.DailyCartons[day.Day - 1] > 0))
                Distribute(line, line.PlannedCartons, holidays);
        }
    }

    private static int Limit(DateOnly date) => 9999 * DateTime.DaysInMonth(date.Year, date.Month);

    private static void Distribute(ProductionPlanLine line, int quantity, DateOnly[]? holidays)
    {
        if (quantity < 0 || quantity > Limit(line.Month))
            throw InventoryOperationException.Validation($"Số thùng phải nằm trong khoảng 0 đến {Limit(line.Month)}.");
        var length = DateTime.DaysInMonth(line.Month.Year, line.Month.Month);
        var workingDays = Enumerable.Range(0, length).Where(d => holidays?.Contains(line.Month.AddDays(d)) != true).ToArray();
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
