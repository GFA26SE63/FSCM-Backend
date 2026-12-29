using FSCM.Application.Features.Inventory;
using FSCM.Application.Features.ProductionPlanning;
using FSCM.Application.Features.WarehouseConfiguration;
using System.Text.Json;
using FSCM.Domain.Authorization;
using FSCM.Domain.Entities;
using Microsoft.EntityFrameworkCore;

namespace FSCM.Persistence.ProductionPlanning;

public sealed partial class ProductionPlanService
{
    private async Task<DateOnly[]> ReadHolidaysAsync(DateOnly start, DateOnly end, CancellationToken ct)
    {
        var configurations = await db.SystemConfigurationRecords.AsNoTracking()
            .Where(x => x.IsActive && (x.ConfigKey == BusinessConfigurationKeys.ProductionHolidays ||
                x.ConfigKey == BusinessConfigurationKeys.DisabledProductionHolidays))
            .ToDictionaryAsync(x => x.ConfigKey, x => x.ConfigValue, ct);
        var holidays = configurations.TryGetValue(BusinessConfigurationKeys.ProductionHolidays, out var json)
            ? JsonSerializer.Deserialize<string[]>(json)!
            : (settings?.Value.Holidays ?? []).Select(day => day.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture)).ToArray();
        var disabled = configurations.TryGetValue(BusinessConfigurationKeys.DisabledProductionHolidays, out var disabledJson)
            ? JsonSerializer.Deserialize<string[]>(disabledJson)! : [];
        return ProductionHolidayCalendar.Expand(holidays, disabled, start, end);
    }

    private static readonly JsonSerializerOptions WebJson = new(JsonSerializerDefaults.Web);

    private async Task<ProductionPlanningSettings> ReadPlanningSettingsAsync(CancellationToken ct)
    {
        var json = await db.SystemConfigurationRecords.AsNoTracking()
            .Where(x => x.IsActive && x.ConfigKey == BackgroundJobSettings.ProductionPlanningKey)
            .Select(x => x.ConfigValue)
            .SingleOrDefaultAsync(ct);
        if (string.IsNullOrWhiteSpace(json)) return new(false, []);
        return JsonSerializer.Deserialize<ProductionPlanningSettings>(json, WebJson) ?? new(false, []);
    }

    public async Task<ProductionPlanSettings> SettingsAsync(CancellationToken ct)
    {
        var config = await ReadPlanningSettingsAsync(ct);
        var years = FiscalCalendar.Normalize(config.FiscalYears, out _);
        if (years.Length == 0) return new(config.Enabled, []);
        var now = clock.GetUtcNow();
        var today = Today;
        var minStart = years[0].StartDate;
        var maxEnd = years[^1].EndDate;
        var active = await Plans.AsNoTracking()
            .Where(x => x.Period == "year" && x.StartDate <= maxEnd && x.EndDate >= minStart &&
                (x.Status == ProductionPlan.Published || x.Status == ProductionPlan.Pending))
            .Select(x => new { x.StartDate, x.EndDate, x.Status })
            .ToArrayAsync(ct);
        var options = years.Select(year =>
        {
            var previous = FiscalCalendar.Previous(years, year);
            var closed = FiscalCalendar.IsClosed(year, now);
            var blocker = FiscalCalendar.Blocker(years, year, now, today);
            if (blocker is null)
            {
                var existing = active.FirstOrDefault(p => p.StartDate <= year.EndDate && p.EndDate >= year.StartDate);
                if (existing is not null)
                    blocker = existing.Status == ProductionPlan.Published
                        ? $"Năm tài chính {year.Code} đã có lịch sản xuất được công bố."
                        : $"Năm tài chính {year.Code} đang có kế hoạch chờ duyệt.";
            }
            DateOnly? start = blocker is null ? (year.StartDate > today ? year.StartDate : today.AddDays(1)) : null;
            return new FiscalYearOption(year.Code, year.StartDate, year.EndDate, year.ClosingAt, closed,
                previous?.Code, previous?.EndDate, previous?.ClosingAt, start, blocker is null, blocker);
        }).ToArray();
        return new(config.Enabled, options);
    }

    public async Task<ProductionPlanDetail> GenerateAsync(GenerateProductionPlan request, ProductionPlanner actor, CancellationToken ct)
    {
        EnsurePlanner(actor);
        var id = await GenerateCoreAsync(request, actor, ct);
        if (id is null) throw InventoryOperationException.Validation(
            "Không có đơn đã xác nhận và phân bổ cho kho trong lịch sử dùng để dự báo.");
        return await GetAsync(id.Value, ct);
    }

    public async Task<Guid?> GenerateNextAsync(CancellationToken ct)
    {
        var config = await ReadPlanningSettingsAsync(ct);
        if (!config.Enabled) return null;
        var years = FiscalCalendar.Normalize(config.FiscalYears, out _);
        var now = clock.GetUtcNow();
        var today = Today;
        Guid? created = null;
        foreach (var target in years)
        {
            if (FiscalCalendar.Blocker(years, target, now, today) is not null) continue;
            var id = await GenerateCoreAsync(new(target.Code), null, ct, config);
            if (id.HasValue) created ??= id;
        }
        return created;
    }

    private async Task<Guid?> GenerateCoreAsync(GenerateProductionPlan request, ProductionPlanner? actor, CancellationToken ct,
        ProductionPlanningSettings? preloaded = null)
    {
        if (!string.IsNullOrWhiteSpace(request.Period) && request.Period != "year")
            throw InventoryOperationException.Validation("Hệ thống chỉ hỗ trợ lập kế hoạch theo năm tài chính đã cấu hình.");
        var config = preloaded ?? await ReadPlanningSettingsAsync(ct);
        var years = FiscalCalendar.Normalize(config.FiscalYears, out _);
        var now = clock.GetUtcNow();
        var plan = FiscalCalendar.Plan(years, request.FiscalYearCode ?? "", now, out var fiscalCutoff);
        var today = Today;
        return await WriteAsync<Guid?>(async () =>
        {
            if (await Plans.AnyAsync(x => x.Id == plan.Id, ct)) return plan.Id;
            var existing = await Plans.Where(x => x.Period == "year" &&
                    x.StartDate <= fiscalCutoff.Target.EndDate && x.EndDate >= fiscalCutoff.Target.StartDate)
                .Select(x => new { x.Status, x.Revision })
                .ToArrayAsync(ct);
            // The scheduler runs once when the previous year closes and never retries rejected years.
            if (actor is null)
            {
                if (existing.Any(x => x.Status is ProductionPlan.Published or ProductionPlan.Pending or ProductionPlan.Rejected))
                    return null;
            }
            else
            {
                if (existing.Any(x => x.Status == ProductionPlan.Published))
                    throw InventoryOperationException.Conflict(
                        $"Năm tài chính {fiscalCutoff.Target.Code} đã có lịch sản xuất được công bố. Chỉnh sửa trực tiếp từ bản hiện tại.");
                if (existing.Any(x => x.Status == ProductionPlan.Pending))
                    throw InventoryOperationException.Conflict(
                        $"Năm tài chính {fiscalCutoff.Target.Code} đang có kế hoạch chờ duyệt. Duyệt, từ chối hoặc chỉnh sửa bản đang chờ.");
            }
            var options = (settings?.Value ?? new ProductionPlanningOptions()) with {
                Holidays = await ReadHolidaysAsync(plan.StartDate, plan.EndDate, ct)
            };
            var lines = options.Enabled
                ? await BuildV2Async(plan, today, options, fiscalCutoff, ct)
                : ProductionForecast.Build(plan, await demand.ReadAsync(
                    plan.HistoryStart, plan.HistoryEnd.AddDays(1), ct, lockedAt: fiscalCutoff.LockedAt), options.Holidays);
            if (lines.Length == 0) return null;
            await CapturePublicationAsync(plan, lines, ct);
            plan.CreatedAt = clock.GetUtcNow();
            var floor = existing.Length == 0 ? 0 : existing.Max(x => x.Revision);
            await SaveRevisionAsync(plan, lines, actor, ct, floor);
            return plan.Id;
        }, ct);
    }

    public async Task<ProductionPlanDetail> AdjustAsync(Guid id, AdjustProductionPlan request,
        ProductionPlanner actor, CancellationToken ct)
    {
        EnsurePlanner(actor);
        var reason = Reason(request.Reason);
        var revisionId = Guid.NewGuid();
        await WriteAsync(async () =>
        {
            if (await Plans.AnyAsync(x => x.Id == revisionId, ct)) return revisionId;
            var plan = await FindAsync(id, ct, includePolicy: true);
            if (plan.Status is not (ProductionPlan.Published or ProductionPlan.Pending) ||
                await SamePeriod(plan).AnyAsync(x => x.Revision > plan.Revision && x.Status == ProductionPlan.Pending, ct))
                throw Stale();
            var lines = await Lines.AsNoTracking().Where(x => x.PlanId == id).ToArrayAsync(ct);
            if (plan.Status == ProductionPlan.Pending) await CheckReviewWindowAsync(plan, lines, ct);
            var before = lines.ToDictionary(line => line, line => line.PlannedCartons);
            // Only detached data is edited. A failed validation cannot alter the published version.
            foreach (var line in lines)
            {
                line.PlanId = revisionId;
                if (plan.Status == ProductionPlan.Published) line.PreviousCartons = null;
            }
            var holidays = await ReadHolidaysAsync(plan.StartDate, plan.EndDate, ct);
            var overridden = await OverridesAsync(plan, ct);
            if (plan.Period == "range" && overridden.Count != 0)
                throw InventoryOperationException.Conflict("Một số ngày đã có lịch mới. Lập lại khoảng ngày cần thay đổi.");
            ProductionForecast.Adjust(lines, request.Changes, Today, overridden,
                plan.AlgorithmVersion == 2 ? null : holidays, plan);
            var revision = new ProductionPlan {
                AlgorithmVersion = plan.AlgorithmVersion, ForecastAsOf = plan.ForecastAsOf, PolicyJson = plan.PolicyJson,
                Id = revisionId, Period = plan.Period, StartDate = plan.StartDate, EndDate = plan.EndDate,
                HistoryStart = plan.HistoryStart, HistoryEnd = plan.HistoryEnd, Reason = reason
            };
            var manual = request.Changes.Select(x => (x.Month, x.ProductId, x.WarehouseId)).ToHashSet();
            if (revision.AlgorithmVersion == 2) lines = await RescheduleAsync(revision, lines, manual, holidays, ct);
            if (plan.Status == ProductionPlan.Published) await CapturePublicationAsync(revision, lines, ct);
            revision.CreatedAt = clock.GetUtcNow();
            // PreviousCartons spans the entire pending chain. Compare with the immediate
            // input instead, so editing a different row never overwrites the first editor.
            foreach (var line in lines)
            {
                if (!line.PreviousCartons.HasValue || !before.TryGetValue(line, out var prior) ||
                    line.PlannedCartons == prior) continue;
                line.ModifiedAt = revision.CreatedAt;
                line.ModifiedBy = actor.Name;
                line.Recalculated = !manual.Contains((line.Month, line.ProductId, line.WarehouseId));
            }
            await SaveRevisionAsync(revision, lines, actor, ct);
            return revisionId;
        }, ct);
        return await GetAsync(revisionId, ct);
    }

    public async Task<ProductionPlanDetail> ReviewAsync(Guid id, ProductionPlanner actor, RejectProductionPlan? rejection,
        CancellationToken ct)
    {
        if (actor.Role != SystemRoles.Admin)
            throw InventoryOperationException.Forbidden("Chỉ quản trị viên được duyệt hoặc từ chối kế hoạch.");
        await WriteAsync(async () =>
        {
            var plan = await Plans.SingleOrDefaultAsync(x => x.Id == id, ct)
                ?? throw InventoryOperationException.NotFound("Không tìm thấy lần lập kế hoạch.");
            if (plan.Status != ProductionPlan.Pending) throw Stale();
            if (rejection is null)
            {
                if (plan.Blocked)
                    throw InventoryOperationException.Conflict("Còn ràng buộc sản xuất chưa đáp ứng. Điều chỉnh hoặc chạy lại trước khi duyệt.");
                await CheckV2CoverageAsync(plan, ct);
                var lines = await Lines.AsNoTracking().Where(x => x.PlanId == id).ToArrayAsync(ct);
                await CheckReviewWindowAsync(plan, lines, ct);
                await SupersedeAsync(plan, ProductionPlan.Published, ct);
                plan.Status = ProductionPlan.Published;
            }
            else
            {
                plan.RejectionReason = Reason(rejection.Reason);
                plan.Status = ProductionPlan.Rejected;
            }
            plan.ReviewedAt = clock.GetUtcNow();
            if (rejection is null) plan.PublishedAt = await PublicationTimeAsync(plan, plan.ReviewedAt.Value, ct);
            plan.ReviewedByUserId = actor.Id;
            plan.ReviewedBy = actor.Name;
            await db.SaveChangesAsync(ct);
            return id;
        }, ct);
        return await GetAsync(id, ct);
    }

    private async Task CheckReviewWindowAsync(ProductionPlan plan, ProductionPlanLine[] lines, CancellationToken ct)
    {
        var today = Today;
        var overridden = await OverridesAsync(plan, ct);
        if (plan.StartDate <= today)
        {
            // In a running year a proposal may only replace future months. Compare
            // against the actual publication, including changes across pending revisions.
            var current = await SamePeriod(plan).SingleOrDefaultAsync(x => x.Status == ProductionPlan.Published, ct);
            if (plan.Reason is null || current is null || plan.HistoryStart != current.HistoryStart ||
                plan.EndDate <= today) throw Stale();
            var prior = await Lines.AsNoTracking().Where(x => x.PlanId == current.Id && x.Month <= today)
                .ToDictionaryAsync(x => (x.Month, x.ProductId, x.WarehouseId), ct);
            // A monthly publication owns the effective schedule for its whole month.
            var started = lines.Where(x => x.Month <= today && !overridden.Contains(x.Month)).ToArray();
            if (started.Length != prior.Keys.Count(x => !overridden.Contains(x.Month)) || started.Any(x =>
                !prior.TryGetValue((x.Month, x.ProductId, x.WarehouseId), out var published) ||
                !x.DailyCartons.SequenceEqual(published.DailyCartons)))
                throw Stale();
        }
        if (lines.Any(x => x.PreviousCartons.HasValue && overridden.Contains(x.Month))) throw Stale();
    }

    private async Task SaveRevisionAsync(ProductionPlan plan, ProductionPlanLine[] lines, ProductionPlanner? actor,
        CancellationToken ct, int minimumRevision = 0)
    {
        plan.Revision = 1 + Math.Max(minimumRevision, await SamePeriod(plan).MaxAsync(x => (int?)x.Revision, ct) ?? 0);
        plan.Status = actor?.Role == SystemRoles.Operator || plan.Blocked || plan.Warnings.Length > 0
            ? ProductionPlan.Pending : ProductionPlan.Published;
        if (plan.Status == ProductionPlan.Published) plan.PublishedAt = await PublicationTimeAsync(plan, plan.CreatedAt, ct);
        plan.CreatedByUserId = actor?.Id;
        plan.CreatedBy = actor?.Name ?? "Hệ thống";
        plan.SkuCount = lines.Select(x => x.ProductId).Distinct().Count();
        plan.WarehouseCount = lines.Select(x => x.WarehouseId).Distinct().Count();
        plan.PlannedCartons = lines.Sum(x => (long)x.PlannedCartons);
        await SupersedeAsync(plan, ProductionPlan.Pending, ct);
        if (plan.Status == ProductionPlan.Published) await SupersedeAsync(plan, ProductionPlan.Published, ct);
        Plans.Add(plan);
        Lines.AddRange(lines);
        await db.SaveChangesAsync(ct);
    }

    private async Task<DateTimeOffset> PublicationTimeAsync(ProductionPlan plan, DateTimeOffset now, CancellationToken ct)
    {
        if (plan.Period != "range") return now;
        // PostgreSQL timestamps have microsecond resolution. Preserve publication
        // order even if two writers read the same clock value under the write lock.
        var previous = await Plans.Where(x => x.Period == "range" && x.Status == ProductionPlan.Published &&
            x.StartDate <= plan.EndDate && x.EndDate >= plan.StartDate).MaxAsync(x => x.PublishedAt, ct);
        return previous is { } last && now < last.AddMicroseconds(1) ? last.AddMicroseconds(1) : now;
    }

    private IQueryable<ProductionPlan> SamePeriod(ProductionPlan plan) =>
        Plans.Where(x => x.Period == plan.Period && x.StartDate == plan.StartDate && x.EndDate == plan.EndDate);

    private Task<int> SupersedeAsync(ProductionPlan plan, string status, CancellationToken ct) =>
        SamePeriod(plan).Where(x => x.Status == status)
            .ExecuteUpdateAsync(s => s.SetProperty(x => x.Status, ProductionPlan.Superseded), ct);

    private Task<T> WriteAsync<T>(Func<Task<T>> action, CancellationToken ct) =>
        db.Database.CreateExecutionStrategy().ExecuteAsync(async () =>
        {
            db.ChangeTracker.Clear();
            await using var tx = await db.Database.BeginTransactionAsync(ct);
            // Different API instances can run the monthly job, a re-run and a review
            // simultaneously. Serialize only plan writes, including month/year overlaps.
            await db.Database.ExecuteSqlRawAsync("SELECT pg_advisory_xact_lock(61811420261214)", ct);
            var result = await action();
            await tx.CommitAsync(ct);
            return result;
        });

    private static void EnsurePlanner(ProductionPlanner actor)
    {
        if (actor.Role is not (SystemRoles.Admin or SystemRoles.Operator))
            throw InventoryOperationException.Forbidden("Tài khoản không được lập kế hoạch sản xuất.");
    }

    private static string Reason(string? reason) =>
        !string.IsNullOrWhiteSpace(reason) && reason.Trim().Length <= 500 ? reason.Trim() :
            throw InventoryOperationException.Validation("Nhập lý do từ 1 đến 500 ký tự.");

    private static InventoryOperationException Stale() =>
        InventoryOperationException.Conflict("Kế hoạch đã thay đổi hoặc kỳ cần điều chỉnh đã bắt đầu. Tải lại danh sách.");
}
