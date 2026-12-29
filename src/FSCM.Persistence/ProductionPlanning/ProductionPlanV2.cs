using System.Text.Json;
using FSCM.Application.Features.Inventory;
using FSCM.Application.Features.Picking;
using FSCM.Application.Features.ProductionPlanning;
using FSCM.Domain.Entities;
using Microsoft.EntityFrameworkCore;

namespace FSCM.Persistence.ProductionPlanning;

public sealed partial class ProductionPlanService
{
    // Store the 24-month evidence once per pair, on its first line. Other months only store
    // the calculation for that month. Never query mutable order/inventory tables on drill-down.
    private sealed record Evidence(ForecastResult Forecast, ProductionSupplyBreakdown Supply,
        ScheduleResult Schedule, ProductionDemand[]? History, bool CoveredByMonthlyPlan, DateOnly StockAsOf,
        ProductionPlanComparison? Comparison = null);
    private sealed record Policy(ProductionPlanningOptions Options, FactoryStandards? Standards,
        Dictionary<DateOnly, Guid> MonthVersions, ProductionSupplySnapshot Inventory,
        ProductionSupplyRequest[]? PriorMonths = null, Dictionary<DateOnly, Guid>? DayVersions = null);

    public async Task<ProductionSkuAnalysis> AnalysisAsync(Guid id, Guid productId, CancellationToken ct)
    {
        var plan = await FindAsync(id, ct);
        if (plan.AlgorithmVersion != 2 || plan.ForecastAsOf is not { } cutoff)
            throw InventoryOperationException.NotFound("Bản cũ không lưu phân tích dự báo V2. Hãy lập phiên bản mới.");
        var rows = await Lines.AsNoTracking().Where(x => x.PlanId == id && x.ProductId == productId)
            .OrderBy(x => x.Month).ThenBy(x => x.WarehouseCode).ToArrayAsync(ct);
        if (rows.Length == 0) throw InventoryOperationException.NotFound("SKU không có trong kế hoạch.");
        var history = new List<ProductionDemand>();
        var analyses = rows.Select(line =>
        {
            var e = ReadEvidence(line);
            if (e.History is not null) history.AddRange(e.History);
            return new ProductionLineAnalysis(line.Month, line.WarehouseId, line.WarehouseCode, line.WarehouseName,
                line.SuggestedCartons, line.PlannedCartons, e.Forecast, e.Supply, e.Schedule, e.CoveredByMonthlyPlan, e.StockAsOf, e.Comparison);
        }).ToArray();
        return new(productId, rows[0].Sku, rows[0].ProductName, cutoff.AddDays(1).AddMonths(-24), cutoff,
            history.OrderBy(x => x.Month).ThenBy(x => x.WarehouseCode).ToArray(), analyses);
    }

    private static Evidence ReadEvidence(ProductionPlanLine line) =>
        JsonSerializer.Deserialize<Evidence>(line.AnalysisJson!) ?? throw new InvalidOperationException("Missing V2 evidence.");

    private async Task<ProductionPlanLine[]> BuildV2Async(ProductionPlan plan, DateOnly today,
        ProductionPlanningOptions options, FiscalCutoff fiscalCutoff, CancellationToken ct)
    {
        options.Validate();
        var end = fiscalCutoff.DataEndExclusive;
        var start = end.AddMonths(-24);
        var sales = await demand.ReadAsync(start, end, ct, lockedAt: fiscalCutoff.LockedAt);
        if (sales.Length == 0) return [];
        // An older explicit reference remains available in the original SO column, but never
        // expands training history or smuggles unfinished months into the trend chart.
        var legacy = plan.HistoryStart < start
            ? await demand.ReadAsync(plan.HistoryStart, plan.HistoryEnd < start ? plan.HistoryEnd.AddDays(1) : start, ct,
                lockedAt: fiscalCutoff.LockedAt)
            : [];
        var byKey = sales.Concat(legacy).ToDictionary(x => (x.Month, x.ProductId, x.WarehouseId));
        var cutoff = end.AddDays(-1);
        plan.AlgorithmVersion = 2;
        plan.ForecastAsOf = cutoff;
        var (overrides, days) = await PublishedInputsAsync(plan, today, ct);
        var inventory = await new ProductionSupplyReader(db, factory, clock).ReadAsync(today, plan.EndDate, ct);
        FactoryStandards? standards = null;
        if (factory is not null)
        {
            try
            {
                standards = await factory.PlanningStandardsAsync(ct);
                if (standards?.PackedProducts is null || standards.Lines is not { Length: > 0 } ||
                    standards.Lines.Any(l => l is null || string.IsNullOrWhiteSpace(l.Code) || l.ProductIds is null) ||
                    standards.Lines.DistinctBy(l => l.Code).Count() != standards.Lines.Length) standards = null;
            }
            catch (Exception ex) when (!ct.IsCancellationRequested &&
                ex is PickingOperationException or HttpRequestException or OperationCanceledException or TimeoutException)
            {
                // Unverified constraints always require an explicit review.
            }
        }
        var pairs = sales.Select(x => (x.ProductId, x.WarehouseId)).ToHashSet();
        var products = sales.Select(x => x.ProductId).ToHashSet();
        var policy = new Policy(options, standards, overrides, inventory with
        {
            Lots = inventory.Lots.Where(x => pairs.Contains((x.ProductId, x.WarehouseId))).ToArray(),
            ShelfLife = inventory.ShelfLife.Where(x => products.Contains(x.Key)).ToDictionary()
        });
        var prior = new List<ProductionSupplyRequest>();
        var bridge = PriorPeriods(plan, today, overrides, days, fiscalCutoff.Target.StartDate);
        var targets = ProductionForecast.Months(plan);
        var predictions = new Dictionary<ProductionPlanLine, Prediction>();
        foreach (var pair in sales.GroupBy(x => (x.ProductId, x.WarehouseId)))
        {
            var history = pair.OrderBy(x => x.Month).ToArray();
            var info = history[^1];
            var transit = options.WarehouseTransitDays.GetValueOrDefault(info.WarehouseCode, options.TransitDays);
            foreach (var month in bridge)
            {
                var f = DemandForecastV2.Predict(month, cutoff, history);
                prior.Add(new(month, info.ProductId, info.WarehouseId, f.Forecast, options.SafetyDays, transit, f.Average6));
            }
            for (var m = 0; m < targets.Length; m++)
            {
                var month = targets[m];
                var reference = plan.HistoryStart.AddMonths(m);
                var source = byKey.GetValueOrDefault((reference, info.ProductId, info.WarehouseId));
                var prediction = ProductionForecast.Prorate(plan, month, DemandForecastV2.Predict(month, cutoff, history));
                var line = new ProductionPlanLine
                {
                    PlanId = plan.Id, Month = month, HistoryMonth = reference,
                    ProductId = info.ProductId, Sku = info.Sku, ProductName = info.ProductName,
                    WarehouseId = info.WarehouseId, WarehouseCode = info.WarehouseCode, WarehouseName = info.WarehouseName,
                    OrderCount = source?.OrderCount ?? 0, OrderedCartons = source?.OrderedCartons ?? 0,
                    SourceOrdersJson = JsonSerializer.Serialize(source?.Orders ?? []), TransitDays = transit
                };
                predictions.Add(line, new(prediction, m == 0 ? history : null));
            }
        }
        policy = policy with { PriorMonths = prior.ToArray(), DayVersions = days };
        plan.PolicyJson = JsonSerializer.Serialize(policy);
        await CalculateAsync(plan, policy, predictions, ct);
        return predictions.Keys.ToArray();
    }

    private sealed record Prediction(ForecastResult Result, ProductionDemand[]? History, bool Fixed = false);

    // Reuse the frozen lots, sales and rules for an edit. An explicit quantity changes
    // the closing balance and therefore the need of subsequent months in this revision.
    private async Task CalculateAsync(ProductionPlan plan, Policy policy,
        Dictionary<ProductionPlanLine, Prediction> predictions,
        CancellationToken ct)
    {
        var ids = policy.MonthVersions.Where(x => x.Key >= plan.StartDate).Select(x => x.Value).ToArray();
        var monthly = await Lines.AsNoTracking().Where(x => ids.Contains(x.PlanId) &&
                x.Month >= plan.StartDate && x.Month <= plan.EndDate)
            .ToDictionaryAsync(x => (x.Month, x.ProductId, x.WarehouseId), ct);
        // A published month can contain a discontinued SKU or a warehouse that is
        // no longer in the rolling history. Retain those quantities for that month only.
        var present = predictions.Keys.Select(x => (x.Month, x.ProductId, x.WarehouseId)).ToHashSet();
        foreach (var (key, original) in monthly)
        {
            if (original.PlannedCartons == 0 || present.Contains(key)) continue;
            var offset = (original.Month.Year - plan.StartDate.Year) * 12 + original.Month.Month - plan.StartDate.Month;
            var reference = plan.HistoryStart.AddMonths(offset);
            var line = new ProductionPlanLine
            {
                PlanId = plan.Id, Month = original.Month, HistoryMonth = reference, ProductId = original.ProductId,
                Sku = original.Sku, ProductName = original.ProductName, WarehouseId = original.WarehouseId,
                WarehouseCode = original.WarehouseCode, WarehouseName = original.WarehouseName, SourceOrdersJson = "[]"
            };
            predictions.Add(line, new(DemandForecastV2.Predict(line.Month, plan.ForecastAsOf!.Value, []), []));
        }
        var requests = await PriorSupplyAsync(plan, policy, ct);
        // A prior commitment can end before the new year. Consumption in the gap
        // starts the day after that period, even if the target is several months later.
        var projected = requests.GroupBy(x => (x.ProductId, x.WarehouseId))
            .ToDictionary(g => g.Key, g => g.Max(x => x.Month).AddMonths(1));
        var today = Today;
        foreach (var (line, p) in predictions)
        {
            int? fixedQty = null;
            if (policy.MonthVersions.ContainsKey(line.Month))
            {
                var published = monthly.GetValueOrDefault((line.Month, line.ProductId, line.WarehouseId));
                fixedQty = published?.PlannedCartons ?? 0;
                // A newly covered month no longer uses the annual editor's quantity.
                line.ModifiedAt = null;
                line.ModifiedBy = null;
                line.Recalculated = false;
                line.TransitDays = published?.TransitDays ?? line.TransitDays;
                line.DailyCartons = published?.DailyCartons ?? new int[DateTime.DaysInMonth(line.Month.Year, line.Month.Month)];
            }
            else if ((line.Month <= today && plan.StartDate <= today) || p.Fixed)
                fixedQty = line.PlannedCartons;
            requests.Add(new(line.Month, line.ProductId, line.WarehouseId, p.Result.Forecast,
                policy.Options.SafetyDays, line.TransitDays, p.Result.Average6, fixedQty, plan.StartDate, plan.EndDate));
        }
        var net = await ProjectSupplyAsync(plan, policy, requests, predictions.Keys, ct);
        var evidence = new Dictionary<ProductionPlanLine, Evidence>();
        foreach (var (line, p) in predictions)
        {
            var key = (line.Month, line.ProductId, line.WarehouseId);
            var calculation = net[key];
            var planned = calculation.FixedProduction ?? calculation.SuggestedCartons;
            if (line.AnalysisJson is not null && planned != line.PlannedCartons && !policy.MonthVersions.ContainsKey(line.Month))
                line.PreviousCartons ??= line.PlannedCartons;
            line.SuggestedCartons = calculation.SuggestedCartons;
            line.PlannedCartons = planned;
            var schedule = monthly.TryGetValue(key, out var original) && original.AnalysisJson is not null
                ? ReadEvidence(original).Schedule : new ScheduleResult(0, line.TransitDays, [], []);
            evidence.Add(line, new(p.Result, calculation, schedule, p.History,
                policy.MonthVersions.ContainsKey(line.Month), line.Month == MonthOf(plan.StartDate)
                    ? projected.GetValueOrDefault((line.ProductId, line.WarehouseId), policy.Inventory.Today)
                    : line.Month));
        }
        await CompareAsync(plan, evidence, ct);
        Schedule(plan, policy, evidence);
    }

    // Process overridden months in order. Later forecasts must use the actual
    // daily mix, including published zeroes, without changing the annual baseline.
    private async Task<Dictionary<(DateOnly Month, Guid ProductId, Guid WarehouseId), ProductionSupplyBreakdown>>
        ProjectSupplyAsync(ProductionPlan plan, Policy policy, List<ProductionSupplyRequest> requests,
            IEnumerable<ProductionPlanLine> lines, CancellationToken ct)
    {
        var inventory = await WithPriorDispatchesAsync(plan, policy, ct);
        var net = ProductionSupply.Net(inventory, requests);
        if (plan.Period != "year" || policy.DayVersions is not { Count: > 0 }) return net;

        var overrides = policy.DayVersions.Where(x => x.Key >= plan.StartDate).ToDictionary();
        if (overrides.Count == 0) return net;
        var published = await EffectiveQuantitiesAsync(overrides, ct);
        var indices = requests.Select((r, i) => (r, i))
            .ToDictionary(x => (x.r.Month, x.r.ProductId, x.r.WarehouseId), x => x.i);
        foreach (var month in overrides.Keys.Select(MonthOf).Distinct().Order())
        {
            var rows = lines.Where(l => l.Month == month).ToArray();
            if (!policy.MonthVersions.ContainsKey(month))
            {
                // Do a trial allocation on copies. The scheduler shares capacity
                // across all SKUs of a month and can move cartons between days.
                rows = rows.Select(l => new ProductionPlanLine
                {
                    Month = month, ProductId = l.ProductId, WarehouseId = l.WarehouseId,
                    Sku = l.Sku, WarehouseCode = l.WarehouseCode, TransitDays = l.TransitDays,
                    PlannedCartons = net[(month, l.ProductId, l.WarehouseId)].FixedProduction ??
                        net[(month, l.ProductId, l.WarehouseId)].SuggestedCartons
                }).ToArray();
                ProductionScheduler.Arrange(rows, policy.Options, policy.Standards,
                    l => net[(month, l.ProductId, l.WarehouseId)], plan);
            }
            foreach (var row in rows)
            {
                var key = (month, row.ProductId, row.WarehouseId);
                var baseline = row.DailyCartons.Where((_, i) => !overrides.ContainsKey(month.AddDays(i))).Sum();
                var index = indices[key];
                requests[index] = requests[index] with
                {
                    EffectiveProduction = baseline + published.GetValueOrDefault(key).Quantity
                };
            }
            net = ProductionSupply.Net(inventory, requests);
        }
        return net;
    }

    private static void Schedule(ProductionPlan plan, Policy policy, Dictionary<ProductionPlanLine, Evidence> evidence)
    {
        var open = evidence.Keys.Where(line => !policy.MonthVersions.ContainsKey(line.Month));
        var result = ProductionScheduler.Arrange(open, policy.Options, policy.Standards, line => evidence[line].Supply, plan);
        var warnings = new HashSet<string>(policy.Inventory.Warnings);
        plan.Blocked = false;
        var weak = 0;
        foreach (var (line, e) in evidence)
        {
            var schedule = result.GetValueOrDefault(line, e.Schedule);
            line.AnalysisJson = JsonSerializer.Serialize(e with { Schedule = schedule });
            if (policy.MonthVersions.ContainsKey(line.Month)) continue;
            if (e.Forecast.Confidence == "low" && (line.PlannedCartons > 0 || e.Forecast.SeasonalCartons > 0)) weak++;
            foreach (var warning in e.Supply.Warnings) warnings.Add(warning);
            if (schedule.Blocked) plan.Blocked = true;
            foreach (var warning in schedule.Warnings)
                warnings.Add(schedule.Blocked ? $"{line.Month:MM/yyyy} · {line.Sku} · {line.WarehouseCode} · {warning}" : warning);
        }
        if (weak > 0) warnings.Add($"{weak} dòng có dự báo độ tin cậy thấp. Cần kiểm tra lịch sử mua trước khi duyệt.");
        if (evidence.Keys.All(l => l.PlannedCartons == 0)) warnings.Add("Toàn bộ kỳ có sản lượng bằng 0. Cần xác nhận trước khi thay lịch.");
        if (MonthOf(plan.StartDate) != MonthOf(plan.EndDate) && plan.Reason is not null)
            warnings.Add("Đã tính lại tồn dự kiến và nhu cầu các tháng sau theo sản lượng điều chỉnh. Kiểm tra các dòng thay đổi trước khi duyệt.");
        plan.Warnings = warnings.Order(StringComparer.Ordinal).ToArray();
    }

    private async Task<ProductionPlanLine[]> RescheduleAsync(ProductionPlan plan, ProductionPlanLine[] lines,
        IReadOnlySet<(DateOnly Month, Guid ProductId, Guid WarehouseId)> manual, DateOnly[] holidays, CancellationToken ct)
    {
        var policy = JsonSerializer.Deserialize<Policy>(plan.PolicyJson!)!;
        var (versions, days) = await PublishedInputsAsync(plan, policy.Inventory.Today, ct);
        // Never edit a proposal against superseded opening balances.
        CheckVersions(policy.MonthVersions, versions, plan.StartDate);
        CheckVersions(policy.DayVersions ?? [], days, plan.StartDate);
        // Keep the calendar of months that have already started when revising an annual plan.
        var refreshFrom = plan.StartDate > Today ? plan.StartDate : ProductionForecast.NextMonth(Today);
        var calendar = policy.Options.Holidays.Where(day => day < refreshFrom)
            .Concat(holidays.Where(day => day >= refreshFrom)).ToArray();
        policy = policy with { MonthVersions = versions, DayVersions = days,
            Options = policy.Options with { Holidays = calendar } };
        plan.PolicyJson = JsonSerializer.Serialize(policy);
        var predictions = lines.ToDictionary(x => x, x =>
        {
            var e = ReadEvidence(x);
            return new Prediction(e.Forecast, e.History, e.Supply.FixedProduction.HasValue ||
                manual.Contains((x.Month, x.ProductId, x.WarehouseId)));
        });
        await CalculateAsync(plan, policy, predictions, ct);
        return predictions.Keys.ToArray();
    }

    private async Task CheckV2CoverageAsync(ProductionPlan plan, CancellationToken ct)
    {
        if (plan.AlgorithmVersion != 2) return;
        var saved = JsonSerializer.Deserialize<Policy>(plan.PolicyJson!)!;
        var (current, days) = await PublishedInputsAsync(plan, saved.Inventory.Today, ct);
        CheckVersions(saved.MonthVersions, current, plan.EndDate.AddDays(1));
        CheckVersions(saved.DayVersions ?? [], days, plan.EndDate.AddDays(1));
    }
}
