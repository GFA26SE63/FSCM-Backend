using FSCM.Persistence.WarehouseWork;
using Microsoft.Extensions.Options;
using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text.Json;
using FSCM.Application.Features.Inventory;
using FSCM.Application.Features.ProductionPlanning;
using FSCM.Domain.Entities;
using FSCM.Persistence.DbContexts;
using Microsoft.EntityFrameworkCore;

namespace FSCM.Persistence.ProductionPlanning;

public sealed partial class ProductionPlanService(AppDbContext db, IProductionDemandReader demand, TimeProvider clock,
    IFactoryGateway? factory = null, IOptions<ProductionPlanningOptions>? settings = null)
{
    private DbSet<ProductionPlan> Plans => db.Set<ProductionPlan>();
    private DbSet<ProductionPlanLine> Lines => db.Set<ProductionPlanLine>();
    private DateOnly Today => ProductionForecast.Today(clock);

    // Avoid reading all inventory lots and factory rules while browsing plan history.
    private IQueryable<ProductionPlan> Headers => Plans.AsNoTracking().Select(x => new ProductionPlan
    {
        Id = x.Id, Period = x.Period, StartDate = x.StartDate, EndDate = x.EndDate,
        HistoryStart = x.HistoryStart, HistoryEnd = x.HistoryEnd, Status = x.Status, Revision = x.Revision,
        CreatedAt = x.CreatedAt, CreatedBy = x.CreatedBy, ReviewedAt = x.ReviewedAt, ReviewedBy = x.ReviewedBy,
        Reason = x.Reason, RejectionReason = x.RejectionReason, SkuCount = x.SkuCount, WarehouseCount = x.WarehouseCount,
        PlannedCartons = x.PlannedCartons, AlgorithmVersion = x.AlgorithmVersion, ForecastAsOf = x.ForecastAsOf,
        Warnings = x.Warnings, Blocked = x.Blocked, PublishedAt = x.PublishedAt
    });

    public async Task<ProductionPlanSummary[]> ListAsync(CancellationToken ct)
    {
        var runs = await Headers.OrderByDescending(x => x.CreatedAt)
            .ThenByDescending(x => x.Revision).ToArrayAsync(ct);
        var calendar = Calendar(runs.Where(x => x.Status == ProductionPlan.Published));
        return runs.Select(x => Summary(x, calendar)).ToArray();
    }

    public async Task<ProductionPlanDetail> GetAsync(Guid id, CancellationToken ct)
    {
        var plan = await FindAsync(id, ct);
        var calendar = plan.Status == ProductionPlan.Published
            ? await CalendarAsync(plan.StartDate, plan.EndDate, ct) : [];
        var items = await Lines.AsNoTracking().Where(x => x.PlanId == id)
            .OrderBy(x => x.Month).ThenBy(x => x.Sku).ThenBy(x => x.WarehouseCode)
            .Select(x => new ProductionPlanItem(x.Month, x.HistoryMonth, x.ProductId, x.Sku, x.ProductName,
                x.WarehouseId, x.WarehouseCode, x.WarehouseName, x.OrderCount, x.OrderedCartons,
                x.SuggestedCartons, x.PlannedCartons, x.PreviousCartons, x.DailyCartons,
                x.PublishedCartons, x.ModifiedAt, x.ModifiedBy, x.Recalculated)).ToArrayAsync(ct);
        var summary = Summary(plan, calendar);
        if (summary.OverriddenDates is { Length: > 0 })
        {
            var effective = await EffectiveQuantitiesAsync(calendar, ct);
            summary = summary with { EffectiveCartons = effective.Values.Sum(x => (long)x.Quantity) };
        }
        return new(summary, items);
    }

    public async Task<ProductionOrderDetail> OrdersAsync(Guid id, Guid productId, Guid warehouseId, DateOnly? month,
        CancellationToken ct)
    {
        // The caller can only inspect a pair actually recorded in this plan.
        // Derive the history window from its lines, never from a client-provided date range.
        var rows = await Lines.AsNoTracking()
            .Where(x => x.PlanId == id && x.ProductId == productId && x.WarehouseId == warehouseId &&
                        (month == null || x.Month == month))
            .Select(x => new { x.HistoryMonth, x.OrderCount, x.SourceOrdersJson }).ToArrayAsync(ct);
        if (rows.Length == 0) throw InventoryOperationException.NotFound("Không tìm thấy dòng kế hoạch.");

        var orders = new List<ProductionSourceOrder>();
        var missing = new HashSet<DateOnly>();
        foreach (var line in rows)
        {
            if (line.OrderCount == 0) continue;
            if (line.SourceOrdersJson is null) missing.Add(line.HistoryMonth);
            else orders.AddRange(JsonSerializer.Deserialize<ProductionSourceOrder[]>(line.SourceOrdersJson)!);
        }
        if (missing.Count > 0)
        {
            // Runs created before snapshots are read-only. Never rewrite a published
            // plan or claim that a fresh lookup is the exact historical membership.
            var legacy = await demand.ReadAsync(missing.Min(), missing.Max().AddMonths(1), ct, productId, warehouseId);
            foreach (var row in legacy.Where(x => x.ProductId == productId && x.WarehouseId == warehouseId &&
                                                 missing.Contains(x.Month)))
                orders.AddRange(row.Orders ?? []);
        }
        return new(missing.Count > 0, orders.OrderByDescending(x => x.AcceptedAt)
            .ThenBy(x => x.OrderCode).ThenBy(x => x.OrderId).ToArray());
    }

    public async Task<FactoryScheduleItem[]> ScheduleAsync(DateOnly from, DateOnly to, CancellationToken ct)
    {
        if (from == DateOnly.MinValue || from > to || to.DayNumber - from.DayNumber >= 366)
            throw InventoryOperationException.Validation("Khoảng xem lịch phải từ 1 đến 366 ngày.");
        return (await ScheduleFeedAsync(from, to, ct)).Lines;
    }

    // The execution service also needs months with a published total of zero so
    // it can withdraw previously available supply without deleting receipt history.
    public Task<FactoryScheduleFeed> ActiveScheduleAsync(CancellationToken ct) =>
        ScheduleFeedAsync(DateOnly.MinValue, DateOnly.MaxValue, ct);

    private async Task<FactoryScheduleFeed> ScheduleFeedAsync(DateOnly start, DateOnly end, CancellationToken ct, Guid[]? snapshotIds = null)
    {
        // Select owners before reading quantities. A zero or missing SKU on an
        // overridden day withdraws the previous supply for exactly that day.
        var calendar = await CalendarAsync(start, end, ct, snapshotIds);
        if (calendar.Count == 0) return new([], []);
        var ids = calendar.Values.Distinct().ToArray();
        var first = MonthOf(start);
        var query = from line in Lines.AsNoTracking()
                    where ids.Contains(line.PlanId) && line.Month >= first && line.Month <= end
                    orderby line.Month, line.Sku, line.WarehouseCode, line.ProductId, line.WarehouseId
                    select new { line.PlanId, line.Month, line.ProductId, line.Sku, line.ProductName, line.WarehouseId,
                        line.WarehouseCode, line.WarehouseName, line.DailyCartons, line.TransitDays };
        var result = new List<FactoryScheduleItem>();
        foreach (var line in await query.ToArrayAsync(ct))
        {
            for (var i = 0; i < line.DailyCartons.Length; i++)
            {
                var date = line.Month.AddDays(i);
                if (line.DailyCartons[i] == 0 || calendar.GetValueOrDefault(date) != line.PlanId) continue;
                result.Add(new(date, line.ProductId, line.Sku, line.ProductName, line.WarehouseId,
                    line.WarehouseCode, line.WarehouseName, line.DailyCartons[i],
                    SourceId(date, line.ProductId, Guid.Empty), SourceId(date, line.ProductId, line.WarehouseId),
                    date, date.AddDays(line.TransitDays)));
            }
        }
        var months = calendar.Keys.GroupBy(MonthOf).OrderBy(g => g.Key).ToArray();
        var partial = months.Where(g => g.Count() < DateTime.DaysInMonth(g.Key.Year, g.Key.Month))
            .ToDictionary(g => g.Key, g => g.Order().ToArray());
        return new(months.Select(g => g.Key).ToArray(), result.OrderBy(x => x.Date).ToArray(), partial);
    }

    // Delivery reservations and actual batches must keep their source identity
    // across revisions and when a month replaces an annual baseline.
    private static Guid SourceId(DateOnly date, Guid productId, Guid warehouseId)
    {
        Span<byte> bytes = stackalloc byte[36];
        BinaryPrimitives.WriteInt32LittleEndian(bytes, date.DayNumber);
        productId.TryWriteBytes(bytes[4..20]);
        warehouseId.TryWriteBytes(bytes[20..]);
        Span<byte> hash = stackalloc byte[32];
        SHA256.HashData(bytes, hash);
        return new Guid(hash[..16]);
    }

    private async Task<ProductionPlan> FindAsync(Guid id, CancellationToken ct, bool includePolicy = false) =>
        await (includePolicy ? Plans.AsNoTracking() : Headers).SingleOrDefaultAsync(x => x.Id == id, ct)
        ?? throw InventoryOperationException.NotFound("Không tìm thấy lần lập kế hoạch.");

    private static DateOnly MonthOf(DateOnly date) => new(date.Year, date.Month, 1);

    private static IEnumerable<DateOnly> Days(ProductionPlan plan) =>
        Enumerable.Range(0, plan.EndDate.DayNumber - plan.StartDate.DayNumber + 1).Select(plan.StartDate.AddDays);

    private static Dictionary<DateOnly, Guid> Calendar(IEnumerable<ProductionPlan> plans,
        DateOnly? start = null, DateOnly? end = null)
    {
        // More specific publications win. For overlapping custom runs the most
        // recently published one wins, regardless of the order proposals were created.
        var result = new Dictionary<DateOnly, Guid>();
        foreach (var plan in plans.OrderBy(x => x.Period switch { "range" => 2, "month" => 1, _ => 0 })
                     .ThenBy(x => x.PublishedAt).ThenBy(x => x.Id))
            foreach (var day in Days(plan))
                if (!(day < start || day > end)) result[day] = plan.Id;
        return result;
    }

    private async Task<Dictionary<DateOnly, Guid>> CalendarAsync(DateOnly start, DateOnly end,
        CancellationToken ct, Guid[]? snapshotIds = null)
    {
        var query = snapshotIds == null ? Headers.Where(x => x.Status == ProductionPlan.Published)
            : Headers.Where(x => snapshotIds.Contains(x.Id));
        var runs = await query.Where(x => x.StartDate <= end && x.EndDate >= start)
            .Select(x => new ProductionPlan { Id = x.Id, StartDate = x.StartDate, EndDate = x.EndDate,
                Period = x.Period, PublishedAt = x.PublishedAt }).ToArrayAsync(ct);
        return Calendar(runs, start, end);
    }

    private async Task<HashSet<DateOnly>> OverridesAsync(ProductionPlan plan, CancellationToken ct)
    {
        if (plan.Status == ProductionPlan.Published)
        {
            var calendar = await CalendarAsync(plan.StartDate, plan.EndDate, ct);
            return Days(plan).Where(day => calendar.GetValueOrDefault(day) != plan.Id).Select(MonthOf).ToHashSet();
        }
        return plan.Period != "year" ? [] : await Plans.AsNoTracking()
            .Where(x => x.Period == "month" && x.Status == ProductionPlan.Published &&
                x.StartDate >= plan.StartDate && x.StartDate <= plan.EndDate)
            .Select(x => x.StartDate).ToHashSetAsync(ct);
    }

    private static ProductionPlanSummary Summary(ProductionPlan plan, Dictionary<DateOnly, Guid> calendar)
    {
        var published = plan.Status == ProductionPlan.Published;
        DateOnly[] active = !published ? [] : Days(plan).Where(d => calendar.GetValueOrDefault(d) == plan.Id)
            .Select(MonthOf).Distinct().ToArray();
        DateOnly[] masked = !published ? [] : Days(plan).Where(d => calendar.GetValueOrDefault(d) != plan.Id).ToArray();
        return new(plan.Id, plan.Period, plan.StartDate, plan.EndDate, plan.HistoryStart, plan.HistoryEnd,
            plan.Status, plan.Revision, plan.CreatedAt, plan.CreatedBy, plan.ReviewedBy, plan.ReviewedAt,
            plan.Reason, plan.RejectionReason, plan.SkuCount, plan.WarehouseCount, plan.PlannedCartons, active,
            plan.AlgorithmVersion, plan.ForecastAsOf, plan.Warnings, plan.Blocked, plan.PublishedAt, masked);
    }
}
