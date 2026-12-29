using FSCM.Application.Features.Inventory;
using FSCM.Application.Features.ProductionPlanning;
using FSCM.Domain.Entities;
using Microsoft.EntityFrameworkCore;

namespace FSCM.Persistence.ProductionPlanning;

public sealed partial class ProductionPlanService
{
    // Preserve whole-month references for existing V2 snapshots. A custom publication
    // can replace just some days in a prior month, or precede a run in the same month.
    private async Task<(Dictionary<DateOnly, Guid> Months, Dictionary<DateOnly, Guid> Days)>
        PublishedInputsAsync(ProductionPlan plan, DateOnly asOf, CancellationToken ct)
    {
        var first = ProductionForecast.Next("month", asOf);
        var target = MonthOf(plan.StartDate);
        var end = plan.Period == "year" ? plan.EndDate.AddDays(1) : plan.StartDate;
        var published = await Headers.Where(p => p.Status == ProductionPlan.Published &&
            p.StartDate < end && p.EndDate > asOf).ToArrayAsync(ct);
        var versions = new Dictionary<DateOnly, Guid>();
        foreach (var p in published.Where(x => x.Period == "year"))
            foreach (var month in ProductionForecast.Months(p))
                if (month >= first && month < target) versions[month] = p.Id;
        foreach (var p in published.Where(x => x.Period == "month" && x.StartDate >= first &&
                     (x.StartDate < target || plan.Period == "year")))
            versions[p.StartDate] = p.Id;

        // A range uses only dates before its start. An annual run also needs the
        // published custom days in its own year to project the following months.
        var days = Calendar(published.Where(p => p.Period == "range"), asOf.AddDays(1), end.AddDays(-1));
        if (plan.Period == "range" && plan.StartDate > target)
        {
            var prefix = Calendar(published, target > asOf ? target : asOf.AddDays(1), plan.StartDate.AddDays(-1));
            foreach (var (day, id) in prefix) days[day] = id;
        }
        return (versions, days);
    }

    // Standalone months reproduce the annual ledger up to (but excluding) the target.
    // Outside the target year, honour existing commitments without inventing entire years
    // of production. ProductionSupply accounts for consumption during uncovered gaps.
    private static DateOnly[] PriorPeriods(ProductionPlan plan, DateOnly today, Dictionary<DateOnly, Guid> versions,
        Dictionary<DateOnly, Guid> days, int fiscalYearStartMonth = 1)
    {
        var first = ProductionForecast.Next("month", today);
        var target = MonthOf(plan.StartDate);
        var fyStart = ProductionForecast.FiscalYearStart(plan.StartDate, fiscalYearStartMonth);
        var periods = new SortedSet<DateOnly>(versions.Keys.Where(m => m < target));
        periods.UnionWith(days.Keys.Where(d => d >= first && d < target).Select(MonthOf));
        for (var m = first > fyStart ? first : fyStart; m < target; m = m.AddMonths(1))
            periods.Add(m);
        return periods.ToArray();
    }

    private async Task<Dictionary<(DateOnly, Guid, Guid), (int Quantity, int Transit)>> EffectiveQuantitiesAsync(
        Dictionary<DateOnly, Guid> calendar, CancellationToken ct)
    {
        if (calendar.Count == 0) return [];
        var first = MonthOf(calendar.Keys.Min());
        var last = calendar.Keys.Max();
        var ids = calendar.Values.Distinct().ToArray();
        var rows = await Lines.AsNoTracking().Where(l => ids.Contains(l.PlanId) && l.Month >= first && l.Month <= last)
            .Select(l => new { l.PlanId, l.Month, l.ProductId, l.WarehouseId, l.DailyCartons, l.TransitDays })
            .ToArrayAsync(ct);
        var result = new Dictionary<(DateOnly, Guid, Guid), (int Quantity, int Transit)>();
        foreach (var row in rows)
        {
            var key = (row.Month, row.ProductId, row.WarehouseId);
            var total = result.GetValueOrDefault(key);
            for (var i = 0; i < row.DailyCartons.Length; i++)
                if (calendar.GetValueOrDefault(row.Month.AddDays(i)) == row.PlanId)
                {
                    total.Quantity += row.DailyCartons[i];
                    total.Transit = Math.Max(total.Transit, row.TransitDays);
                }
            if (total.Transit > 0) result[key] = total;
        }
        return result;
    }

    private async Task<List<ProductionSupplyRequest>> PriorSupplyAsync(ProductionPlan plan, Policy policy, CancellationToken ct)
    {
        if (policy.PriorMonths is not { Length: > 0 } prior) return [];
        var calendar = new Dictionary<DateOnly, Guid>();
        var target = MonthOf(plan.StartDate);
        foreach (var (month, id) in policy.MonthVersions.Where(x => x.Key < target))
            for (var day = month; day < month.AddMonths(1); day = day.AddDays(1))
                calendar[day] = id;
        var first = ProductionForecast.Next("month", policy.Inventory.Today);
        foreach (var (day, id) in policy.DayVersions ?? [])
            if (day >= first && day < target) calendar[day] = id;
        if (calendar.Count == 0) return [.. prior];
        var months = calendar.Keys.Select(MonthOf).ToHashSet();
        var rows = await EffectiveQuantitiesAsync(calendar, ct);
        var requests = new List<ProductionSupplyRequest>(prior.Length);
        foreach (var row in prior)
        {
            if (!months.Contains(row.Month))
            {
                requests.Add(row);
                continue;
            }
            var previous = rows.GetValueOrDefault((row.Month, row.ProductId, row.WarehouseId));
            requests.Add(row with { FixedProduction = previous.Quantity,
                TransitDays = previous.Transit > 0 ? previous.Transit : row.TransitDays });
        }
        return requests;
    }

    // Project only future dispatches outside the whole-month ledger. Keep their
    // actual ready dates, so a delivery cannot offset demand before it arrives.
    private async Task<ProductionSupplySnapshot> WithPriorDispatchesAsync(ProductionPlan plan, Policy policy, CancellationToken ct)
    {
        var inventory = policy.Inventory;
        if (policy.DayVersions is not { Count: > 0 } days) return inventory;
        var first = ProductionForecast.Next("month", inventory.Today);
        var target = MonthOf(plan.StartDate);
        var prefix = days.Where(x => x.Key < plan.StartDate && (x.Key < first || x.Key >= target)).ToDictionary();
        if (prefix.Count == 0) return inventory;
        var feed = await ScheduleFeedAsync(prefix.Keys.Min(), prefix.Keys.Max(), ct, prefix.Values.Distinct().ToArray());
        var lots = new List<ProductionSupplyLot>(inventory.Lots);
        foreach (var row in feed.Lines.Where(x => prefix.ContainsKey(x.Date)))
        {
            var life = inventory.ShelfLife.GetValueOrDefault(row.ProductId)?.ShelfLifeDays;
            var expiry = life is int n && n < DateOnly.MaxValue.DayNumber - row.Date.DayNumber
                ? row.Date.AddDays(n) : DateOnly.MaxValue;
            lots.Add(new(row.ProductId, row.WarehouseId, row.CartonCount, expiry, row.Date, row.ReadyAtWarehouseDate));
        }
        return inventory with { Lots = lots.ToArray() };
    }

    private static void CheckVersions(Dictionary<DateOnly, Guid> saved, Dictionary<DateOnly, Guid> current,
        DateOnly untilExclusive)
    {
        if (saved.Keys.Union(current.Keys).Any(m => m < untilExclusive &&
            saved.GetValueOrDefault(m) != current.GetValueOrDefault(m)))
            throw InventoryOperationException.Conflict(
                "Lịch sản xuất dùng để tính tồn kho đã thay đổi. Chạy lại kế hoạch trước khi duyệt.");
    }
}
