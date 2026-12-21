using FSCM.Application.Features.Inventory;
using FSCM.Application.Features.ProductionPlanning;
using FSCM.Domain.Entities;
using Microsoft.EntityFrameworkCore;

namespace FSCM.Persistence.ProductionPlanning;

public sealed partial class ProductionPlanService
{
    // Only earlier publications and monthly overrides of an annual run are inputs.
    // Never use the target month's existing plan to predict its own replacement.
    private Task<Dictionary<DateOnly, Guid>> PublishedMonths(ProductionPlan plan, DateOnly asOf, CancellationToken ct)
    {
        var first = ProductionForecast.Next("month", asOf);
        var end = plan.Period == "year" ? plan.EndDate.AddDays(1) : plan.StartDate;
        return EffectiveMonthsAsync(first, end, plan.StartDate, ct);
    }

    private async Task<Dictionary<DateOnly, Guid>> EffectiveMonthsAsync(DateOnly first, DateOnly end,
        DateOnly annualBefore, CancellationToken ct)
    {
        if (first >= end) return [];
        var published = await Plans.AsNoTracking()
            .Where(p => p.Status == ProductionPlan.Published && p.StartDate < end && p.EndDate >= first)
            .Select(p => new { p.Id, p.StartDate, p.Period }).ToArrayAsync(ct);
        var versions = new Dictionary<DateOnly, Guid>();
        foreach (var p in published.Where(x => x.Period == "year"))
            for (var i = 0; i < 12; i++)
            {
                var month = p.StartDate.AddMonths(i);
                if (month >= first && month < annualBefore) versions[month] = p.Id;
            }
        foreach (var p in published.Where(x => x.Period == "month"))
            versions[p.StartDate] = p.Id;
        return versions;
    }

    // Standalone months reproduce the annual ledger up to (but excluding) the target.
    // Outside the target year, honour existing commitments without inventing entire years
    // of production. ProductionSupply accounts for consumption during uncovered gaps.
    private static DateOnly[] PriorPeriods(ProductionPlan plan, DateOnly today, Dictionary<DateOnly, Guid> versions)
    {
        var first = ProductionForecast.Next("month", today);
        var jan = new DateOnly(plan.StartDate.Year, 1, 1);
        var periods = new SortedSet<DateOnly>(versions.Keys.Where(m => m < plan.StartDate));
        for (var m = first > jan ? first : jan; m < plan.StartDate; m = m.AddMonths(1))
            periods.Add(m);
        return periods.ToArray();
    }

    private async Task<List<ProductionSupplyRequest>> PriorSupplyAsync(ProductionPlan plan, Policy policy, CancellationToken ct)
    {
        if (policy.PriorMonths is not { Length: > 0 } prior) return [];
        var ids = policy.MonthVersions.Where(x => x.Key < plan.StartDate).Select(x => x.Value).Distinct().ToArray();
        if (ids.Length == 0) return [.. prior];
        var first = prior.Min(x => x.Month);
        var rows = await Lines.AsNoTracking().Where(l => ids.Contains(l.PlanId) &&
                l.Month >= first && l.Month < plan.StartDate)
            .Select(l => new { l.PlanId, l.Month, l.ProductId, l.WarehouseId, l.PlannedCartons, l.TransitDays })
            .ToDictionaryAsync(l => (l.PlanId, l.Month, l.ProductId, l.WarehouseId), ct);
        var requests = new List<ProductionSupplyRequest>(prior.Length);
        foreach (var row in prior)
        {
            if (!policy.MonthVersions.TryGetValue(row.Month, out var version))
            {
                requests.Add(row);
                continue;
            }
            var previous = rows.GetValueOrDefault((version, row.Month, row.ProductId, row.WarehouseId));
            // A published month replaces the whole month, including zero and absent pairs.
            requests.Add(row with { FixedProduction = previous?.PlannedCartons ?? 0,
                TransitDays = previous?.TransitDays ?? row.TransitDays });
        }
        return requests;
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
