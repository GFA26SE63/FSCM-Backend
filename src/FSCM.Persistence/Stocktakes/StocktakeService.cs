using System.Data;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using FSCM.Application.Features.Inventory;
using FSCM.Application.Features.InventoryLocks;
using FSCM.Application.Features.QrLabels;
using FSCM.Application.Features.Stocktakes;
using FSCM.Domain.Authorization;
using FSCM.Domain.Entities;
using FSCM.Persistence.DbContexts;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace FSCM.Persistence.Stocktakes;

/// <summary>Physical inventory reconciliation; only approved documents change stock.</summary>
public sealed partial class StocktakeService(AppDbContext db, TimeProvider clock)
{
    private IQueryable<Warehouse> Warehouses(Guid actor, string role) => role == SystemRoles.Admin
        ? db.WarehouseRecords.AsNoTracking()
        : ReportingScopeQueries.ManagedWarehouses(db, actor);

    public async Task<StocktakeWarehouse[]> WarehousesAsync(Guid actor, string role, CancellationToken ct) =>
        await (from warehouse in Warehouses(actor, role)
            join region in db.RegionRecords.AsNoTracking() on warehouse.RegionId equals region.Id into regions
            from region in regions.DefaultIfEmpty()
            where warehouse.IsActive
            orderby warehouse.Code
            select new StocktakeWarehouse(warehouse.Id, warehouse.Code, warehouse.Name, warehouse.RegionId,
                region == null ? null : region.Name)).ToArrayAsync(ct);

    private async Task EnsureScopeAsync(Guid warehouseId, Guid actor, string role, CancellationToken ct)
    {
        if (!await Warehouses(actor, role).AnyAsync(w => w.Id == warehouseId, ct))
            throw InventoryOperationException.Forbidden("Kho không thuộc phạm vi quản lý của bạn.");
    }

    public async Task<StocktakeCandidate[]> CandidatesAsync(Guid warehouseId, Guid actor, string role, CancellationToken ct)
    {
        await EnsureScopeAsync(warehouseId, actor, role, ct);
        return await (from batch in db.BatchRecords.AsNoTracking()
            join balance in db.InventoryBalanceRecords.AsNoTracking() on batch.Id equals balance.BatchId
            join product in db.ProductRecords.AsNoTracking() on batch.ProductId equals product.Id
            where batch.WarehouseId == warehouseId
            orderby product.Sku, batch.ExpirationDate, batch.BatchCode
            select new StocktakeCandidate(batch.Id, batch.BatchCode, product.Sku, product.Name,
                batch.ExpirationDate, balance.PhysicalQuantity, balance.ReservedQuantity,
                db.InventoryLockRecords.Where(l => l.BatchId == batch.Id && l.Status == InventoryLockStatuses.Active)
                    .Sum(l => (decimal?)l.LockedQuantity) ?? 0,
                batch.FactoryProductionBatchId != null || db.BatchQrLabelRecords.Any(l => l.BatchId == batch.Id)))
            .ToArrayAsync(ct);
    }

    public async Task<StocktakePage> ListAsync(Guid actor, string role, Guid? warehouseId, string? status,
        int page, int pageSize, CancellationToken ct, Guid? regionId = null, string? search = null)
    {
        if (page < 1 || pageSize is < 1 or > 100 || page > int.MaxValue / pageSize)
            throw InventoryOperationException.Validation("Trang phải từ 1; số dòng mỗi trang từ 1 đến 100.");
        if (!string.IsNullOrEmpty(status) && !new[] { "Draft", "Submitted", "Approved", "Rejected", "Cancelled" }.Contains(status))
            throw InventoryOperationException.Validation("Trạng thái kiểm kê không hợp lệ.");
        if (warehouseId is { } selected) await EnsureScopeAsync(selected, actor, role, ct);
        var warehouses = Warehouses(actor, role);
        if (regionId is { } region) warehouses = warehouses.Where(w => w.RegionId == region);
        var scope = warehouses.Select(w => w.Id);
        var query = db.Set<Stocktake>().AsNoTracking().Where(d => scope.Contains(d.WarehouseId)
            && (warehouseId == null || d.WarehouseId == warehouseId) && (status == null || status == "" || d.Status == status));
        var term = search?.Trim().ToLowerInvariant();
        if (!string.IsNullOrEmpty(term))
        {
            var matchingWarehouses = warehouses.Where(w => w.Name.ToLower().Contains(term) || w.Code.ToLower().Contains(term))
                .Select(w => w.Id);
            query = query.Where(d => d.Code.ToLower().Contains(term) || matchingWarehouses.Contains(d.WarehouseId));
        }
        var total = await query.CountAsync(ct);
        var documents = await query.Include(d => d.Lines).OrderByDescending(d => d.CreatedAt).ThenBy(d => d.Id)
            .Skip((page - 1) * pageSize).Take(pageSize).ToArrayAsync(ct);
        var names = await NamesAsync(documents, ct);
        return new(documents.Select(d => Result(d, names, [])).ToArray(), total, page, pageSize);
    }

    public async Task<StocktakeResult> GetAsync(Guid id, Guid actor, string role, CancellationToken ct)
    {
        var document = await LoadAsync(id, actor, role, ct, false);
        var lines = new List<StocktakeLineResult>();
        var active = document.Status is "Draft" or "Submitted" or "Rejected";
        foreach (var line in document.Lines.OrderBy(l => l.Sku).ThenBy(l => l.BatchCode))
        {
            var stale = active && await IsStaleAsync(line, document.WarehouseId, ct);
            lines.Add(new(line.Id, line.BatchId, line.BatchCode, line.Sku, line.ProductName, line.ExpirationDate,
                line.SystemQuantity, line.ReservedQuantity, line.LockedQuantity, line.ActualQuantity,
                line.ActualQuantity - line.SystemQuantity, line.Reason, line.QrTracked, stale,
                line.Labels.OrderBy(l => l.QrCode).Select(l => new StocktakeLabelResult(l.LabelId,
                    l.QrCode, l.Quantity, l.Status, l.Counted, l.Recoverable)).ToArray()));
        }
        return Result(document, await NamesAsync([document], ct), lines.ToArray());
    }

    public Task<StocktakeResult> CreateAsync(CreateStocktakeData data, Guid actor, string role, CancellationToken ct)
    {
        if (data.OperationId == Guid.Empty || data.WarehouseId == Guid.Empty || data.BatchIds is null
            || data.BatchIds.Length is < 1 or > 100 || data.BatchIds.Any(id => id == Guid.Empty)
            || data.BatchIds.Distinct().Count() != data.BatchIds.Length)
            throw InventoryOperationException.Validation("Chọn từ 1 đến 100 lô khác nhau và mã thao tác hợp lệ.");
        var note = Text(data.Note);
        var requestHash = Hash(JsonSerializer.Serialize(new { data.WarehouseId, BatchIds = data.BatchIds.Order().ToArray(), Note = note }));
        var id = new Guid(SHA256.HashData(Encoding.UTF8.GetBytes($"stocktake:{actor:N}:{data.OperationId:N}"))[..16]);
        return WriteAsync(id, actor, role, async () =>
        {
            await EnsureScopeAsync(data.WarehouseId, actor, role, ct);
            var prior = await db.Set<Stocktake>().SingleOrDefaultAsync(d => d.Id == id, ct);
            if (prior is not null)
            {
                if (prior.RequestHash != requestHash) throw InventoryOperationException.Conflict("Mã thao tác đã được dùng cho nội dung khác.");
                return;
            }
            if (!await db.WarehouseRecords.AnyAsync(w => w.Id == data.WarehouseId && w.IsActive, ct))
                throw InventoryOperationException.Conflict("Kho đã ngừng hoạt động.");
            var now = clock.GetUtcNow();
            var businessDate = DateOnly.FromDateTime(now.ToOffset(TimeSpan.FromHours(7)).DateTime);
            var number = await BusinessDocumentNumbers.NextAsync(db, "KK", businessDate, ct);
            var document = new Stocktake { Id = id, OperationId = data.OperationId, RequestHash = requestHash,
                Code = FormattableString.Invariant($"KK-{businessDate:yyyyMMdd}-{number:D4}"), WarehouseId = data.WarehouseId, CreatedByUserId = actor,
                Note = note, CreatedAt = now, UpdatedAt = now, SnapshotAt = now };
            foreach (var batchId in data.BatchIds)
                document.Lines.Add(await SnapshotAsync(batchId, document.WarehouseId, ct));
            if (document.Lines.Sum(l => l.Labels.Count) > 20_000)
                throw InventoryOperationException.Validation("Phiếu vượt 20.000 mã thùng. Chia thành các phiếu nhỏ hơn.");
            db.Add(document);
            Audit(document, actor, "Create", null);
        }, ct);
    }

    public Task<StocktakeResult> SaveCountsAsync(Guid id, SaveStocktakeCountsData data, Guid actor, string role, CancellationToken ct) =>
        WriteAsync(id, actor, role, async () =>
        {
            var document = await LoadAsync(id, actor, role, ct);
            EnsureVersion(document, data.ExpectedVersion);
            EnsureState(document, "Draft");
            if (data.Lines is null || data.Lines.Length != document.Lines.Count || data.Lines.Any(l => l is null)
                || data.Lines.Select(l => l.LineId).Distinct().Count() != document.Lines.Count
                || data.Lines.Any(l => !document.Lines.Any(saved => saved.Id == l.LineId)))
                throw InventoryOperationException.Validation("Cần gửi đầy đủ các dòng kiểm kê, không trùng lặp.");
            foreach (var input in data.Lines)
            {
                var line = document.Lines.Single(l => l.Id == input.LineId);
                await EnsureFreshAsync(line, document.WarehouseId, ct);
                StocktakeRules.ValidateCount(input.ActualQuantity);
                line.Reason = Text(input.Reason);
                var ids = input.CountedLabelIds ?? [];
                var counted = ids.ToHashSet();
                var known = line.Labels.Select(l => l.LabelId).ToHashSet();
                if (counted.Count != ids.Length || !counted.IsSubsetOf(known))
                    throw InventoryOperationException.Validation("Mã thùng bị trùng hoặc không thuộc lô trong phiếu kiểm kê.");
                if (!line.QrTracked && ids.Length > 0)
                    throw InventoryOperationException.Validation("Lô này kiểm kê bằng số lượng.");
                if (line.QrTracked)
                {
                    var quantity = line.Labels.Where(l => counted.Contains(l.LabelId)).Sum(l => l.Quantity);
                    if ((input.ActualQuantity is null && ids.Length > 0) || (input.ActualQuantity is { } actual && actual != quantity))
                        throw InventoryOperationException.Validation("Số kiểm đếm phải khớp tổng số thùng đã xác nhận bằng QR.");
                    foreach (var label in line.Labels) label.Counted = counted.Contains(label.LabelId);
                }
                line.ActualQuantity = input.ActualQuantity;
            }
            Touch(document);
            Audit(document, actor, "SaveCounts", null);
        }, ct);

    public Task<StocktakeResult> ActAsync(Guid id, string action, StocktakeActionData input, Guid actor, string role, CancellationToken ct) =>
        WriteAsync(id, actor, role, async () =>
        {
            var document = await LoadAsync(id, actor, role, ct);
            var note = Text(input.Note);
            // Replaying a response-lost terminal action must not post a second adjustment.
            if (action == "approve" && document.Status == "Approved" || action == "cancel" && document.Status == "Cancelled") return;
            EnsureVersion(document, input.ExpectedVersion);
            switch (action)
            {
                case "submit":
                    EnsureState(document, "Draft");
                    foreach (var line in document.Lines)
                    {
                        StocktakeRules.ValidateSubmission(line.ActualQuantity, line.SystemQuantity, line.Reason);
                        await EnsureFreshAsync(line, document.WarehouseId, ct);
                    }
                    document.Status = "Submitted";
                    document.SubmittedAt = clock.GetUtcNow();
                    break;
                case "refresh":
                    EnsureState(document, "Draft", "Submitted", "Rejected");
                    foreach (var line in document.Lines)
                    {
                        var fresh = await SnapshotAsync(line.BatchId, document.WarehouseId, ct);
                        db.RemoveRange(line.Labels);
                        line.Labels.Clear();
                        line.BalanceVersion = fresh.BalanceVersion; line.BatchVersion = fresh.BatchVersion;
                        line.SystemQuantity = fresh.SystemQuantity; line.ReservedQuantity = fresh.ReservedQuantity;
                        line.LockedQuantity = fresh.LockedQuantity; line.LockFingerprint = fresh.LockFingerprint;
                        line.QrTracked = fresh.QrTracked; line.ActualQuantity = null; line.Reason = null;
                        foreach (var label in fresh.Labels) label.StocktakeLineId = line.Id;
                        db.AddRange(fresh.Labels);
                        line.Labels.AddRange(fresh.Labels);
                    }
                    document.Status = "Draft"; document.SnapshotAt = clock.GetUtcNow();
                    document.SubmittedAt = null; document.ReviewedAt = null;
                    document.ReviewedByUserId = null; document.ReviewNote = null;
                    break;
                case "cancel":
                    EnsureState(document, "Draft", "Submitted", "Rejected");
                    document.Status = "Cancelled";
                    document.ReviewNote = note;
                    break;
                case "reject":
                    EnsureState(document, "Submitted");
                    if (string.IsNullOrWhiteSpace(note)) throw InventoryOperationException.Validation("Cần ghi lý do từ chối.");
                    document.Status = "Rejected";
                    document.ReviewedByUserId = actor; document.ReviewedAt = clock.GetUtcNow(); document.ReviewNote = note;
                    break;
                case "approve":
                    EnsureState(document, "Submitted");
                    await ApproveAsync(document, actor, ct);
                    document.Status = "Approved";
                    document.ReviewedByUserId = actor; document.ReviewedAt = clock.GetUtcNow(); document.ReviewNote = note;
                    break;
                default: throw InventoryOperationException.Validation("Thao tác kiểm kê không hợp lệ.");
            }
            Touch(document);
            Audit(document, actor, action, note);
        }, ct);

    private async Task<StocktakeResult> WriteAsync(Guid id, Guid actor, string role, Func<Task> action, CancellationToken ct)
    {
        try
        {
            return await db.Database.CreateExecutionStrategy().ExecuteAsync(async () =>
            {
                db.ChangeTracker.Clear();
                await using var transaction = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable, ct);
                await action();
                await db.SaveChangesAsync(ct);
                await transaction.CommitAsync(ct);
                db.ChangeTracker.Clear();
                return await GetAsync(id, actor, role, ct);
            });
        }
        catch (Exception ex) when (StorageConflict(ex))
        {
            throw InventoryOperationException.Conflict("Phiếu hoặc tồn kho vừa thay đổi. Tải lại phiếu; nếu cần, chốt số và kiểm đếm lại.");
        }
    }
}
