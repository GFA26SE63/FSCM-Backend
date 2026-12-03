using System.Data;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using FSCM.Application.Features.Inventory;
using FSCM.Application.Features.InventoryLocks;
using FSCM.Application.Features.QrLabels;
using FSCM.Domain.Authorization;
using FSCM.Domain.Entities;
using FSCM.Persistence.DbContexts;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace FSCM.Persistence.Inventory;

public sealed record DisposalInput(string[] BatchCodes, string Method, Guid OperationId, Guid[]? LockedTargetIds = null, string? Reason = null);
public sealed record DisposalLine(string Sku, string ProductName, string BatchCode,
    DateOnly Expiry, decimal Qty, string? TargetKind = null, string? TargetCode = null, string[]? CartonCodes = null);
public sealed record DisposalResult(string Code, string WarehouseCode, string WarehouseName,
    DateTimeOffset CreatedAt, string CreatedBy, string Reason, string Method, int BatchCount,
    decimal TotalQty, decimal? TotalValue, DisposalLine[] Lines);
public sealed record DisposalCandidate(string BatchCode, string WarehouseCode, string WarehouseName,
    string Sku, string ProductName, DateOnly Expiry, int DaysOverdue, decimal Qty, decimal? Value);

/// <summary>Write-offs share the inventory ledger, locks and physical QR history.</summary>
public sealed partial class DisposalService(AppDbContext db, TimeProvider clock)
{
    private sealed record Metadata(string Method, string RequestHash, string? Reason = null);
    private sealed record LineMetadata(string Kind, string Code, string[] CartonCodes);
    private DateOnly Today => DateOnly.FromDateTime(clock.GetUtcNow().ToOffset(TimeSpan.FromHours(7)).DateTime);
    private IQueryable<Warehouse> Warehouses(Guid actor, string role) =>
        role is SystemRoles.Admin or SystemRoles.Operator
            ? db.WarehouseRecords.AsNoTracking()
            : ReportingScopeQueries.ManagedWarehouses(db, actor);

    public async Task<DisposalCandidate[]> CandidatesAsync(Guid actor, string role, CancellationToken ct)
    {
        var today = Today;
        var rows = await (from batch in db.BatchRecords.AsNoTracking()
            join balance in db.InventoryBalanceRecords.AsNoTracking() on batch.Id equals balance.BatchId
            join warehouse in Warehouses(actor, role) on batch.WarehouseId equals warehouse.Id
            join product in db.ProductRecords.AsNoTracking() on batch.ProductId equals product.Id
            where warehouse.IsActive && batch.ExpirationDate < today && balance.PhysicalQuantity > 0
                && balance.ReservedQuantity == 0
                && !db.Set<BatchQrLabel>().Any(q => q.BatchId == batch.Id && q.Status == QrLabelStatuses.Picked)
                && !db.Set<InventoryLock>().Any(l => l.BatchId == batch.Id && l.Status == InventoryLockStatuses.Active
                    && l.RequiresResolution)
            orderby batch.ExpirationDate, batch.BatchCode
            select new { batch.BatchCode, warehouse.Code, WarehouseName = warehouse.Name,
                product.Sku, ProductName = product.Name, batch.ExpirationDate, balance.PhysicalQuantity }).ToArrayAsync(ct);
        return rows.Select(x => new DisposalCandidate(x.BatchCode, x.Code, x.WarehouseName,
            x.Sku, x.ProductName, x.ExpirationDate, today.DayNumber - x.ExpirationDate.DayNumber,
            x.PhysicalQuantity, null)).ToArray();
    }

    public async Task<DisposalResult[]> ListAsync(Guid actor, string role, string? code, CancellationToken ct)
    {
        var headers = await (from document in db.WriteOffRecords.AsNoTracking()
            join warehouse in Warehouses(actor, role) on document.WarehouseId equals warehouse.Id
            join user in db.UserAccountRecords.AsNoTracking() on document.CreatedByUserId equals user.Id
            where code == null || document.WriteOffCode == code
            orderby document.CreatedAt descending
            select new { Document = document, Warehouse = warehouse, User = user }).ToArrayAsync(ct);
        var ids = headers.Select(x => x.Document.Id).ToArray();
        var lines = await (from line in db.WriteOffItemRecords.AsNoTracking()
            join batch in db.BatchRecords.AsNoTracking() on line.BatchId equals batch.Id
            join product in db.ProductRecords.AsNoTracking() on batch.ProductId equals product.Id
            where ids.Contains(line.WriteOffId)
            select new { line.WriteOffId, line.Reason, Line = new DisposalLine(product.Sku, product.Name,
                batch.BatchCode, batch.ExpirationDate, line.Quantity) }).ToArrayAsync(ct);
        return headers.Select(x =>
        {
            var items = lines.Where(l => l.WriteOffId == x.Document.Id).Select(row =>
            {
                var target = ReadJson<LineMetadata>(row.Reason);
                return target is null ? row.Line : row.Line with
                    { TargetKind = target.Kind, TargetCode = target.Code, CartonCodes = target.CartonCodes };
            }).ToArray();
            var metadata = ReadMetadata(x.Document.Reason);
            return new DisposalResult(x.Document.WriteOffCode, x.Warehouse.Code, x.Warehouse.Name,
                x.Document.CreatedAt, x.User.FullName, metadata?.Reason ?? "Xử lý hàng hết hạn", metadata?.Method ?? "Tiêu hủy tại kho",
                items.Select(l => l.BatchCode).Distinct().Count(), items.Sum(l => l.Qty), null, items);
        }).ToArray();
    }

    public async Task<DisposalResult[]> CreateAsync(DisposalInput input, Guid actor, string role, CancellationToken ct)
    {
        var batchCodes = input.BatchCodes ?? [];
        var lockedIds = input.LockedTargetIds ?? [];
        if (input.OperationId == Guid.Empty || batchCodes.Length + lockedIds.Length is < 1 or > 100
            || batchCodes.Any(string.IsNullOrWhiteSpace)
            || batchCodes.Distinct(StringComparer.Ordinal).Count() != batchCodes.Length
            || lockedIds.Contains(Guid.Empty) || lockedIds.Distinct().Count() != lockedIds.Length)
            throw InventoryOperationException.Validation("Chọn từ 1 đến 100 đối tượng khác nhau và mã thao tác hợp lệ.");
        if (input.Method is not ("Tiêu hủy tại kho" or "Trả nhà cung cấp"))
            throw InventoryOperationException.Validation("Hình thức xử lý không hợp lệ.");
        var reason = input.Reason?.Trim();
        if (input.Reason is not null && (string.IsNullOrEmpty(reason) || reason.Length > 500))
            throw InventoryOperationException.Validation("Lý do hủy phải có từ 1 đến 500 ký tự.");
        var codes = batchCodes.Order(StringComparer.Ordinal).ToArray();
        var ids = lockedIds.Order().ToArray();
        // Keep existing hashes valid for retries of requests made before the two sources were combined.
        var requestJson = ids.Length == 0
            ? JsonSerializer.Serialize(new { Codes = codes, input.Method })
            : codes.Length == 0
                ? JsonSerializer.Serialize(new { LockedTargetIds = ids, input.Method })
                : JsonSerializer.Serialize(new { Codes = codes, LockedTargetIds = ids, input.Method });
        if (reason is not null)
            requestJson = JsonSerializer.Serialize(new { Codes = codes, LockedTargetIds = ids, input.Method, Reason = reason });
        var hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(requestJson)));
        var prefix = $"HUY-{input.OperationId:N}";
        return await db.Database.CreateExecutionStrategy().ExecuteAsync(async () =>
        {
            db.ChangeTracker.Clear();
            await using var transaction = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable, ct);
            try
            {
                var prior = await db.WriteOffRecords.AsNoTracking()
                    .Where(w => w.Reason != null && w.Reason.Contains(prefix)).ToArrayAsync(ct);
                if (prior.Length > 0)
                {
                    if (prior.Any(w => w.CreatedByUserId != actor || ReadMetadata(w.Reason)?.RequestHash != hash))
                        throw InventoryOperationException.Conflict("Mã thao tác đã được dùng cho nội dung khác.");
                    var result = await ListAsync(actor, role, null, ct);
                    return result.Where(r => prior.Any(w => w.WriteOffCode == r.Code)).ToArray();
                }

                var batches = await db.BatchRecords.Where(b => codes.Contains(b.BatchCode))
                    .OrderBy(b => b.Id).ToArrayAsync(ct);
                if (batches.Length != codes.Length)
                    throw InventoryOperationException.NotFound("Một hoặc nhiều batch không tồn tại.");
                var expiryWarehouseIds = batches.Select(b => b.WarehouseId).Distinct().ToArray();
                if (await Warehouses(actor, role).CountAsync(w => expiryWarehouseIds.Contains(w.Id) && w.IsActive, ct) != expiryWarehouseIds.Length)
                    throw InventoryOperationException.Forbidden("Chỉ được xử lý batch tại kho đang hoạt động được giao.");

                var locked = ids.Length == 0 ? [] : (await LockedChoicesAsync(actor, role, ct))
                    .Where(choice => ids.Contains(choice.Target.Id))
                    .SelectMany(choice => choice.Stock.Select(row => (choice.Target, Row: row))).ToArray();
                if (locked.Select(item => item.Target.Id).Distinct().Count() != ids.Length)
                    throw InventoryOperationException.Conflict("Một đối tượng đã mở khóa, thay đổi tồn hoặc không thuộc kho được phép.");
                if (locked.Select(item => item.Row.Batch.Id).Intersect(batches.Select(batch => batch.Id)).Any())
                    throw InventoryOperationException.Validation("Một lô hết hạn đã chọn bao gồm hàng đang khóa cũng được chọn. Vui lòng bỏ chọn phần hàng trùng.");

                var now = clock.GetUtcNow();
                var today = DateOnly.FromDateTime(now.ToOffset(TimeSpan.FromHours(7)).DateTime);
                var expiredByWarehouse = batches.ToLookup(batch => batch.WarehouseId);
                var lockedByWarehouse = locked.ToLookup(item => item.Row.Warehouse.Id);
                var warehouseIds = expiryWarehouseIds.Union(lockedByWarehouse.Select(stock => stock.Key)).Order();
                var documents = new List<WriteOff>();
                foreach (var warehouseId in warehouseIds)
                {
                    var id = DocumentId(input.OperationId, actor, warehouseId);
                    var hasExpired = expiredByWarehouse.Contains(warehouseId);
                    var hasLocked = lockedByWarehouse.Contains(warehouseId);
                    var number = await BusinessDocumentNumbers.NextAsync(db, "HUY", today, ct);
                    var code = FormattableString.Invariant($"HUY-{today:yyyyMMdd}-{number:D4}");
                    var documentReason = reason ?? ((hasExpired, hasLocked) switch
                    {
                        (true, true) => "Xử lý hàng hết hạn và hàng đang khóa",
                        (_, true) => "Xử lý hàng đang khóa",
                        _ => "Xử lý hàng hết hạn"
                    });
                    var document = new WriteOff { Id = id, WriteOffCode = code, WarehouseId = warehouseId,
                        CreatedByUserId = actor, Status = "Disposed",
                        Reason = JsonSerializer.Serialize(new { input.Method, RequestHash = hash, Operation = prefix, Reason = documentReason }),
                        CreatedAt = now, UpdatedAt = now };
                    db.WriteOffRecords.Add(document);
                    documents.Add(document);
                    foreach (var batch in expiredByWarehouse[warehouseId])
                        await DisposeExpiredBatchAsync(document, batch, input.Method, actor, today, now, ct);
                    foreach (var lot in lockedByWarehouse[warehouseId].GroupBy(item => item.Row.Batch.Id).OrderBy(lot => lot.Key))
                        await DisposeLockedStockAsync(document, lot.Key, lot.ToArray(), input.Method, actor, now, ct);
                }
                await db.SaveChangesAsync(ct);
                await transaction.CommitAsync(ct);
                var all = await ListAsync(actor, role, null, ct);
                return all.Where(r => documents.Any(w => w.WriteOffCode == r.Code)).ToArray();
            }
            catch (Exception ex) when (IsStorageConflict(ex))
            {
                throw InventoryOperationException.Conflict("Tồn kho vừa thay đổi. Tải lại và thử lại cùng mã thao tác.");
            }
        });
    }

    private static void EnsureBatchQuantityMatchesBalance(Batch batch, InventoryBalance balance)
    {
        if (batch.Quantity != balance.PhysicalQuantity)
            throw InventoryOperationException.Conflict(
                $"Lô {batch.BatchCode}: số lượng trên lô {batch.Quantity:0.###} thùng, sổ tồn {balance.PhysicalQuantity:0.###} thùng. Cần duyệt kiểm kê trước khi hủy.");
    }

    private async Task DisposeExpiredBatchAsync(WriteOff document, Batch batch, string method, Guid actor,
        DateOnly today, DateTimeOffset now, CancellationToken ct)
    {
        var balance = await db.InventoryBalanceRecords.SingleOrDefaultAsync(b => b.BatchId == batch.Id, ct)
            ?? throw InventoryOperationException.Conflict("Batch không có sổ tồn kho.");
        var labels = await db.Set<BatchQrLabel>().Where(q => q.BatchId == batch.Id
            && (q.Status == QrLabelStatuses.Available || q.Status == QrLabelStatuses.Picked ||
                q.Status == QrLabelStatuses.Quarantined && q.InventoryLockId.HasValue)).ToArrayAsync(ct);
        var locks = await db.Set<InventoryLock>().Where(l => l.BatchId == batch.Id
            && l.Status == InventoryLockStatuses.Active).ToArrayAsync(ct);
        if (batch.ExpirationDate >= today || balance.PhysicalQuantity <= 0)
            throw InventoryOperationException.Conflict("Chỉ được xử lý batch đã quá HSD và còn tồn thực tế.");
        if (balance.ReservedQuantity != 0 || labels.Any(q => q.Status == QrLabelStatuses.Picked)
            || locks.Any(l => l.RequiresResolution))
            throw InventoryOperationException.Conflict("Batch còn giữ chỗ, đang soạn hoặc có khóa cần xử lý trước khi hủy.");
        EnsureBatchQuantityMatchesBalance(batch, balance);
        var quantity = balance.PhysicalQuantity;
        db.WriteOffItemRecords.Add(new WriteOffItem { Id = Guid.NewGuid(), WriteOffId = document.Id,
            BatchId = batch.Id, Quantity = quantity, Reason = method, CreatedAt = now });
        balance.PhysicalQuantity = 0; balance.AvailableQuantity = 0; balance.Version++; balance.UpdatedAt = now;
        batch.Quantity = 0; batch.ExpiryStatus = BatchExpiryStatuses.Expired;
        batch.StockStatus = BatchStockStatuses.Depleted; batch.Version++; batch.UpdatedAt = now;
        foreach (var inventoryLock in locks)
        {
            inventoryLock.Status = InventoryLockStatuses.WrittenOff;
            inventoryLock.RequiresResolution = false; inventoryLock.ReleasedByUserId = actor;
            inventoryLock.ReleasedAt = now; inventoryLock.UpdatedAt = now; inventoryLock.Version++;
        }
        foreach (var label in labels)
        {
            var from = label.Status;
            label.Status = QrLabelStatuses.Invalidated; label.InvalidatedAt = now;
            label.CurrentPalletId = null;
            label.InventoryLockId = null;
            label.Version++; label.UpdatedAt = now;
            db.Set<QrLabelEvent>().Add(new QrLabelEvent { Id = Guid.NewGuid(), BatchQrLabelId = label.Id,
                WarehouseId = document.WarehouseId, PerformedByUserId = actor, OperationKey = $"writeoff:{document.Id:N}:{label.Id:N}",
                EventType = QrLabelEventTypes.Invalidated, FromStatus = from, ToStatus = label.Status,
                Quantity = label.Quantity, ReferenceCode = document.WriteOffCode, Note = method, OccurredAt = now });
        }
        db.Set<InventoryTransaction>().Add(new InventoryTransaction { Id = Guid.NewGuid(), BatchId = batch.Id,
            WarehouseId = document.WarehouseId, ProductId = batch.ProductId, CreatedByUserId = actor,
            TransactionType = InventoryTransactionTypes.WriteOff, SourceType = "WriteOff", SourceId = document.Id,
            ReferenceCode = document.WriteOffCode, PhysicalQuantityDelta = -quantity,
            PhysicalQuantityAfter = 0, ReservedQuantityAfter = 0, AvailableQuantityAfter = 0,
            Note = method, OccurredAt = now });
    }

    private static bool IsStorageConflict(Exception exception) => exception switch
    {
        DbUpdateConcurrencyException => true,
        PostgresException { SqlState: "40001" or "40P01" or "23505" } => true,
        _ when exception.InnerException is not null => IsStorageConflict(exception.InnerException),
        _ => false
    };

    private static Guid DocumentId(Guid operation, Guid actor, Guid warehouse) =>
        new(SHA256.HashData(Encoding.UTF8.GetBytes($"{operation:N}:{actor:N}:{warehouse:N}"))[..16]);
    private static Metadata? ReadMetadata(string? reason) => ReadJson<Metadata>(reason);

    private static T? ReadJson<T>(string? value) where T : class
    {
        try { return value?.StartsWith('{') == true ? JsonSerializer.Deserialize<T>(value) : null; }
        catch (JsonException) { return null; }
    }
}
