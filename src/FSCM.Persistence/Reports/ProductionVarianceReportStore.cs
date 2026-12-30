using System.Text.Json;
using FSCM.Application.Features.Picking;
using FSCM.Application.Features.ProductionPlanning;
using FSCM.Application.Features.Reports;
using FSCM.Domain.Authorization;
using FSCM.Domain.Entities;
using FSCM.Persistence.DbContexts;
using FSCM.Persistence.WarehouseWork;
using Microsoft.EntityFrameworkCore;

namespace FSCM.Persistence.Reports;

public sealed class ProductionVarianceReportStore(AppDbContext db, IFactoryGateway? factory = null)
{
    private static readonly JsonSerializerOptions EvidenceJson = new() { PropertyNameCaseInsensitive = true };

    private sealed record PlanEvidence(ScheduleResult? Schedule);

    public async Task<ProductionVarianceReportResult> ReadAsync(
        ProductionVarianceReportQuery query, string actorRole, CancellationToken ct)
    {
        if (actorRole is not (SystemRoles.Admin or SystemRoles.Operator))
            throw ReportOperationException.Forbidden("Chỉ quản trị viên hoặc điều phối viên được xem báo cáo đối chiếu sản xuất.");
        ProductionVarianceReportBuilder.Validate(query);

        var plans = await db.Set<ProductionPlan>().AsNoTracking()
            .Where(p => p.Status == ProductionPlan.Published && p.StartDate <= query.ToDate && p.EndDate >= query.FromDate)
            .OrderBy(p => p.Period == "range" ? 2 : p.Period == "month" ? 1 : 0)
            .ThenBy(p => p.PublishedAt)
            .ThenBy(p => p.Id)
            .Select(p => new { p.Id, p.Period, p.StartDate, p.EndDate, p.AlgorithmVersion })
            .ToArrayAsync(ct);

        var calendar = new Dictionary<DateOnly, (Guid Id, int AlgorithmVersion)>();
        foreach (var plan in plans)
        {
            var start = plan.StartDate > query.FromDate ? plan.StartDate : query.FromDate;
            var end = plan.EndDate < query.ToDate ? plan.EndDate : query.ToDate;
            for (var day = start; day <= end; day = day.AddDays(1))
                calendar[day] = (plan.Id, plan.AlgorithmVersion);
        }

        var slices = new List<ScheduledVarianceSlice>();
        var notes = new List<string>();
        var hasUnassigned = false;

        if (calendar.Count > 0)
        {
            var winningIds = calendar.Values.Select(x => x.Id).Distinct().ToArray();
            var firstMonth = new DateOnly(query.FromDate.Year, query.FromDate.Month, 1);
            var planLines = await db.Set<ProductionPlanLine>().AsNoTracking()
                .Where(l => winningIds.Contains(l.PlanId) && l.Month >= firstMonth && l.Month <= query.ToDate)
                .Select(l => new
                {
                    l.PlanId,
                    l.Month,
                    l.ProductId,
                    l.Sku,
                    l.ProductName,
                    l.WarehouseId,
                    l.WarehouseCode,
                    l.WarehouseName,
                    l.DailyCartons,
                    l.AnalysisJson
                })
                .ToArrayAsync(ct);

            foreach (var line in planLines)
            {
                var scheduleLines = ReadScheduleLines(line.AnalysisJson);
                for (var day = 0; day < line.DailyCartons.Length; day++)
                {
                    var date = line.Month.AddDays(day);
                    if (date < query.FromDate || date > query.ToDate ||
                        !calendar.TryGetValue(date, out var winner) || winner.Id != line.PlanId)
                        continue;

                    var total = line.DailyCartons[day];
                    if (total <= 0) continue;

                    var assigned = 0;
                    foreach (var load in scheduleLines)
                    {
                        if (day >= load.DailyCartons.Length) continue;
                        var qty = load.DailyCartons[day];
                        if (qty <= 0 || string.IsNullOrWhiteSpace(load.Code)) continue;
                        assigned += qty;
                        slices.Add(new(
                            date,
                            line.ProductId,
                            line.Sku,
                            line.ProductName,
                            line.WarehouseId,
                            line.WarehouseCode,
                            line.WarehouseName,
                            load.Code.Trim().ToUpperInvariant(),
                            null,
                            qty));
                    }

                    var unassigned = total - assigned;
                    if (unassigned > 0)
                    {
                        hasUnassigned = true;
                        slices.Add(new(
                            date,
                            line.ProductId,
                            line.Sku,
                            line.ProductName,
                            line.WarehouseId,
                            line.WarehouseCode,
                            line.WarehouseName,
                            ProductionVarianceReportBuilder.UnassignedLineCode,
                            ProductionVarianceReportBuilder.UnassignedLineLabel,
                            unassigned));
                    }
                }
            }
        }
        else
        {
            notes.Add("Chưa có kế hoạch sản xuất đã công bố nào phủ trong khoảng ngày đã chọn.");
        }

        if (hasUnassigned)
            notes.Add("Một phần lịch sử dụng kế hoạch cũ (V1) hoặc chưa gán được dây chuyền nên được gom vào nhóm 'Chưa xếp line / V1'.");

        var warehouses = await db.WarehouseRecords.AsNoTracking()
            .Select(w => new WarehouseLookupRow(w.Id, w.Code, w.Name))
            .ToDictionaryAsync(w => w.Id, ct);

        FactoryProductionActualsReport? actuals = null;
        var factoryAvailable = false;
        if (factory is null)
        {
            notes.Add("Chưa cấu hình kết nối dịch vụ nhà máy (Traceability). Đang chỉ hiển thị sản lượng lập lịch của hệ thống.");
        }
        else
        {
            try
            {
                actuals = await factory.ProductionActualsAsync(query.FromDate, query.ToDate, ct);
                factoryAvailable = true;
            }
            catch (PickingOperationException ex) when (ex.Code is "not_found" or "service_unavailable" or "bad_gateway")
            {
                notes.Add(ex.Code == "not_found"
                    ? "Dịch vụ nhà máy (Traceability) chưa cập nhật endpoint sản lượng thực tế. Đang chỉ hiển thị sản lượng lập lịch của hệ thống."
                    : "Không lấy được dữ liệu thực tế từ dịch vụ nhà máy (Traceability). Đang chỉ hiển thị sản lượng lập lịch của hệ thống.");
            }
        }

        return ProductionVarianceReportBuilder.Build(query, slices, actuals, factoryAvailable, warehouses, notes);
    }

    private static ProductionLineLoad[] ReadScheduleLines(string? analysisJson)
    {
        if (string.IsNullOrWhiteSpace(analysisJson)) return [];
        try
        {
            return JsonSerializer.Deserialize<PlanEvidence>(analysisJson, EvidenceJson)?.Schedule?.Lines ?? [];
        }
        catch (JsonException)
        {
            return [];
        }
    }
}
