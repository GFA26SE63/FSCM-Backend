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
        var monthly = runs.Where(x => x.Period == "month" && x.Status == ProductionPlan.Published)
            .Select(x => x.StartDate).ToHashSet();
        return runs.Select(x => Summary(x, monthly)).ToArray();
    }

    public async Task<ProductionPlanDetail> GetAsync(Guid id, CancellationToken ct)
    {
        var plan = await FindAsync(id, ct);
        var monthly = await OverridesAsync(plan, ct);
        var items = await Lines.AsNoTracking().Where(x => x.PlanId == id)
            .OrderBy(x => x.Month).ThenBy(x => x.Sku).ThenBy(x => x.WarehouseCode)
            .Select(x => new ProductionPlanItem(x.Month, x.HistoryMonth, x.ProductId, x.Sku, x.ProductName,
                x.WarehouseId, x.WarehouseCode, x.WarehouseName, x.OrderCount, x.OrderedCartons,
                x.SuggestedCartons, x.PlannedCartons, x.PreviousCartons, x.DailyCartons,
                x.PublishedCartons, x.ModifiedAt, x.ModifiedBy, x.Recalculated)).ToArrayAsync(ct);
        return new(Summary(plan, monthly), items);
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
        var first = new DateOnly(start.Year, start.Month, 1);
        // Select the effective version in one statement. Even a zero-volume
        // monthly plan replaces the entire month of the annual baseline.
        var published = snapshotIds is null
            ? Plans.AsNoTracking().Where(x => x.Status == ProductionPlan.Published)
            : Plans.AsNoTracking().Where(x => snapshotIds.Contains(x.Id));
        var query = from plan in published
                    where plan.StartDate <= end && plan.EndDate >= start
                    join line in Lines.AsNoTracking() on plan.Id equals line.PlanId
                    where line.Month >= first && line.Month <= end
                    where plan.Period == "month" || !published.Any(x => x.Period == "month" && x.StartDate == line.Month)
                    orderby line.Month, line.Sku, line.WarehouseCode, line.ProductId, line.WarehouseId
                    select new { line.Month, line.ProductId, line.Sku, line.ProductName, line.WarehouseId,
                        line.WarehouseCode, line.WarehouseName, line.DailyCartons, line.TransitDays };
        var result = new List<FactoryScheduleItem>();
        var months = new SortedSet<DateOnly>();
        foreach (var line in await query.ToArrayAsync(ct))
        {
            months.Add(line.Month);
            for (var i = 0; i < line.DailyCartons.Length; i++)
            {
                var date = line.Month.AddDays(i);
                if (date < start || date > end || line.DailyCartons[i] == 0) continue;
                result.Add(new(date, line.ProductId, line.Sku, line.ProductName, line.WarehouseId,
                    line.WarehouseCode, line.WarehouseName, line.DailyCartons[i],
                    SourceId(date, line.ProductId, Guid.Empty), SourceId(date, line.ProductId, line.WarehouseId),
                    date, date.AddDays(line.TransitDays)));
            }
        }
        return new(months.ToArray(), result.OrderBy(x => x.Date).ToArray());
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

    private async Task<HashSet<DateOnly>> OverridesAsync(ProductionPlan plan, CancellationToken ct) =>
        plan.Period == "month" ? [] : await Plans.AsNoTracking()
            .Where(x => x.Period == "month" && x.Status == ProductionPlan.Published &&
                x.StartDate >= plan.StartDate && x.StartDate <= plan.EndDate)
            .Select(x => x.StartDate).ToHashSetAsync(ct);

    private static ProductionPlanSummary Summary(ProductionPlan plan, HashSet<DateOnly> monthly)
    {
        DateOnly[] active = plan.Status != ProductionPlan.Published ? [] :
            plan.Period == "month" ? [plan.StartDate] :
            Enumerable.Range(0, 12).Select(plan.StartDate.AddMonths).Where(x => !monthly.Contains(x)).ToArray();
        return new(plan.Id, plan.Period, plan.StartDate, plan.EndDate, plan.HistoryStart, plan.HistoryEnd,
            plan.Status, plan.Revision, plan.CreatedAt, plan.CreatedBy, plan.ReviewedBy, plan.ReviewedAt,
            plan.Reason, plan.RejectionReason, plan.SkuCount, plan.WarehouseCount, plan.PlannedCartons, active,
            plan.AlgorithmVersion, plan.ForecastAsOf, plan.Warnings, plan.Blocked, plan.PublishedAt);
    }
}
