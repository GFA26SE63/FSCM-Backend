using System.Globalization;
using FSCM.Application.Features.ProductionPlanning;
using FSCM.Domain.Entities;
using Microsoft.EntityFrameworkCore;

namespace FSCM.Persistence.ProductionPlanning;

public sealed partial class ProductionPlanService
{
    // A comparison to the immediately preceding run can include a pending draft.
    // Freeze the effective factory quantities separately, before replacing any publication.
    private async Task CapturePublicationAsync(ProductionPlan plan, ProductionPlanLine[] lines, CancellationToken ct)
    {
        var end = plan.EndDate.AddDays(1);
        var versions = await EffectiveMonthsAsync(plan.StartDate, end, end, ct);
        if (versions.Count == 0) return;

        var ids = versions.Values.Distinct().ToArray();
        var quantities = await Lines.AsNoTracking()
            .Where(x => ids.Contains(x.PlanId) && x.Month >= plan.StartDate && x.Month < end)
            .Select(x => new { x.PlanId, x.Month, x.ProductId, x.WarehouseId, x.PlannedCartons })
            .ToDictionaryAsync(x => (x.PlanId, x.Month, x.ProductId, x.WarehouseId), x => x.PlannedCartons, ct);
        foreach (var line in lines)
        {
            // A publication covers the entire month, including absent pairs with zero production.
            line.PublishedCartons = versions.TryGetValue(line.Month, out var version)
                ? quantities.GetValueOrDefault((version, line.Month, line.ProductId, line.WarehouseId))
                : null;
        }
    }

    // Capture the previous revision at write time. Later approvals cannot change the
    // explanation attached to a historical run. Never read live orders for this comparison.
    private async Task CompareAsync(ProductionPlan plan, Dictionary<ProductionPlanLine, Evidence> evidence, CancellationToken ct)
    {
        var previous = await Plans.AsNoTracking()
            .Where(p => (p.Status == ProductionPlan.Pending || p.Status == ProductionPlan.Published) &&
                p.StartDate <= plan.EndDate && p.EndDate >= plan.StartDate)
            .OrderByDescending(p => p.Period == plan.Period)
            .ThenByDescending(p => p.Revision)
            .Select(p => new { p.Id, p.StartDate, p.EndDate, p.Period, p.Revision })
            .ToArrayAsync(ct);
        if (previous.Length == 0) return;

        var versions = evidence.Keys.Select(l => l.Month).Distinct().ToDictionary(m => m,
            m => previous.FirstOrDefault(p => p.StartDate <= m && m <= p.EndDate));
        var ids = versions.Values.Where(x => x != null).Select(x => x!.Id).Distinct().ToArray();
        var lines = await Lines.AsNoTracking()
            .Where(l => ids.Contains(l.PlanId) && l.Month >= plan.StartDate && l.Month <= plan.EndDate)
            .Select(l => new ProductionPlanLine
            {
                PlanId = l.PlanId, Month = l.Month, ProductId = l.ProductId, WarehouseId = l.WarehouseId,
                PlannedCartons = l.PlannedCartons, SuggestedCartons = l.SuggestedCartons, AnalysisJson = l.AnalysisJson
            })
            .ToDictionaryAsync(l => (l.PlanId, l.Month, l.ProductId, l.WarehouseId), ct);
        foreach (var (line, current) in evidence)
        {
            var version = versions[line.Month];
            if (version == null || !lines.TryGetValue((version.Id, line.Month, line.ProductId, line.WarehouseId), out var old))
                continue;
            var reasons = Changes(old, line, current);
            evidence[line] = current with
            {
                Comparison = new(version.Period, version.Revision, old.SuggestedCartons, old.PlannedCartons, reasons)
            };
        }
    }

    private static string[] Changes(ProductionPlanLine prior, ProductionPlanLine line, Evidence current)
    {
        var reasons = new List<string>();
        static string Qty(decimal n) => n.ToString("0.##########", CultureInfo.InvariantCulture).Replace('.', ',');
        void Compare(string label, decimal from, decimal to)
        {
            if (from != to) reasons.Add($"{label} thay đổi từ {Qty(from)} thành {Qty(to)} thùng.");
        }
        if (prior.AnalysisJson is null)
            reasons.Add("Bản cũ tính theo lượng đặt của kỳ tham chiếu. Bản này dự báo nhu cầu và trừ tồn đủ điều kiện.");
        else
        {
            var old = ReadEvidence(prior);
            Compare("Nhu cầu dự báo", old.Forecast.Forecast, current.Forecast.Forecast);
            Compare("Tồn an toàn", old.Supply.SafetyCartons, current.Supply.SafetyCartons);
            if (old.Supply.UsableStock != current.Supply.UsableStock)
            {
                Compare("Tồn đầu kỳ", old.Supply.OpeningStock, current.Supply.OpeningStock);
                Compare("Hàng đang về", old.Supply.InboundCartons, current.Supply.InboundCartons);
                Compare("Tiêu thụ trước kỳ", old.Supply.PriorConsumption, current.Supply.PriorConsumption);
                Compare("Lượng không đủ hạn dùng", old.Supply.ExpiredCartons, current.Supply.ExpiredCartons);
                Compare("Lượng đến muộn", old.Supply.DeferredCartons, current.Supply.DeferredCartons);
            }
            if (prior.PlannedCartons != line.PlannedCartons && current.Supply.FixedProduction is null &&
                old.Supply.FixedProduction.HasValue)
                reasons.Add("Lần chạy này tính lại sản lượng thay cho số đã chốt ở bản trước.");
        }
        if (current.CoveredByMonthlyPlan)
            reasons.Add("Sản lượng thực hiện lấy từ kế hoạch tháng đã công bố.");
        else if (current.Supply.FixedProduction.HasValue && prior.PlannedCartons != line.PlannedCartons)
            reasons.Add("Sản lượng được điều chỉnh thủ công.");
        if (reasons.Count == 0 && prior.PlannedCartons == line.PlannedCartons && prior.SuggestedCartons == line.SuggestedCartons)
            reasons.Add("Đề xuất và sản lượng kế hoạch giữ nguyên.");
        return reasons.ToArray();
    }
}
