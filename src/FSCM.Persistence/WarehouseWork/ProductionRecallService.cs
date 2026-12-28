using System.Data;
using System.Text.Json;
using FSCM.Application.Features.Inventory;
using FSCM.Application.Features.InventoryLocks;
using FSCM.Application.Features.Picking;
using FSCM.Application.Features.QrLabels;
using FSCM.Domain.Authorization;
using FSCM.Domain.Entities;
using FSCM.Persistence.DbContexts;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace FSCM.Persistence.WarehouseWork;

public sealed record OpenProductionRecallRequest(string Bid, string Reason);
public sealed record AssignProductionRecallRequest(int ExpectedVersion, Guid AssigneeId);
public sealed record ChangeProductionRecallRequest(int ExpectedVersion);
public sealed record ResolveProductionRecallRequest(
    int ExpectedVersion, string Outcome, string Note, string EvidenceReference, string? DocumentReference);

public sealed record ProductionRecallSummary(Guid Id, string Bid, string ProductName, string Reason,
    DateTimeOffset OpenedAt, DateTimeOffset? ClosedAt, int Version, int PendingCount, int TargetCount);
public sealed record ProductionRecallStaff(Guid Id, string Name, string Role);
public sealed record ProductionRecallTargetView(Guid Id, string RootQrCode, string QrCode, decimal Quantity,
    string LabelStatus, Guid? BatchId, string? BatchCode, string? WarehouseCode, string? WarehouseName, string? OrderCode,
    string? RetailerName, bool Superseded, Guid? AssignedToUserId, string? AssignedToName, string? Outcome,
    string? Note, string? EvidenceReference, string? DocumentReference, DateTimeOffset? ResolvedAt);
public sealed record ProductionRecallDetail(
    ProductionRecallSummary Case, ProductionRecallTargetView[] Targets, ProductionRecallStaff[] Staff);

public sealed class ProductionRecallService(AppDbContext db, IFactoryGateway factory, TimeProvider clock)
{
    private const string Locked = "Locked";
    private const string Returned = "Returned";
    private const string Disposed = "Disposed";
    private const string Unavailable = "Unavailable";
    private const string FactoryPending = "FactoryPending";
    private const string FactorySecured = "FactorySecured";

    private DbSet<ProductionRecall> Cases => db.Set<ProductionRecall>();
    private DbSet<ProductionRecallTarget> Targets => db.Set<ProductionRecallTarget>();

    private IQueryable<ProductionRecallSummary> Summaries(IQueryable<ProductionRecall> recalls) =>
        from recall in recalls
        join batch in db.Set<FactoryProductionBatch>().AsNoTracking() on recall.ProductionBatchId equals batch.Id
        select new ProductionRecallSummary(recall.Id, batch.Code, batch.ProductName, recall.Reason, recall.OpenedAt,
            recall.ClosedAt, recall.Version,
            Targets.Count(target => target.CaseId == recall.Id && !target.Superseded && target.Outcome == null),
            Targets.Count(target => target.CaseId == recall.Id && !target.Superseded));

    public Task<ProductionRecallSummary[]> ListAsync(CancellationToken ct) =>
        Summaries(Cases.AsNoTracking().OrderBy(recall => recall.ClosedAt != null)
            .ThenByDescending(recall => recall.OpenedAt)).ToArrayAsync(ct);

    public Task<Guid[]> ListHeldProductionIdsAsync(Guid[] batchIds, CancellationToken ct) =>
        Cases.AsNoTracking().Where(recall => batchIds.Contains(recall.ProductionBatchId))
            .Select(recall => recall.ProductionBatchId).Distinct().ToArrayAsync(ct);

    private IQueryable<UserAccount> EligibleStaff() =>
        db.UserAccountRecords.AsNoTracking().Where(user => user.IsActive &&
            (user.Role == SystemRoles.Admin || user.Role == SystemRoles.Operator ||
             user.Role == SystemRoles.WarehouseKeeper || user.Role == SystemRoles.SalesManager || user.Role == SystemRoles.Sales));

    public async Task<ProductionRecallDetail> GetAsync(Guid id, CancellationToken ct)
    {
        var header = await Summaries(Cases.AsNoTracking().Where(recall => recall.Id == id)).SingleOrDefaultAsync(ct)
            ?? throw InventoryOperationException.NotFound("Không tìm thấy hồ sơ thu hồi.");
        var targets = await (from target in Targets.AsNoTracking()
            join stock in db.BatchRecords.AsNoTracking() on target.BatchId equals (Guid?)stock.Id into stocks
            from stock in stocks.DefaultIfEmpty()
            join warehouse in db.WarehouseRecords.AsNoTracking() on target.WarehouseId equals (Guid?)warehouse.Id into warehouses
            from warehouse in warehouses.DefaultIfEmpty()
            join order in db.SalesOrderRecords.AsNoTracking() on target.SalesOrderId equals (Guid?)order.Id into orders
            from order in orders.DefaultIfEmpty()
            join staff in db.UserAccountRecords.AsNoTracking() on target.AssignedToUserId equals (Guid?)staff.Id into assignees
            from staff in assignees.DefaultIfEmpty()
            where target.CaseId == id
            orderby target.Superseded, target.Outcome != null, target.RootQrCode, target.QrCode
            select new ProductionRecallTargetView(target.Id, target.RootQrCode, target.QrCode, target.Quantity,
                target.LabelStatus, target.BatchId, stock == null ? null : stock.BatchCode,
                warehouse == null ? null : warehouse.Code, warehouse == null ? null : warehouse.Name, order == null ? null : order.OrderCode,
                order == null ? null : order.RetailerNameSnapshot, target.Superseded, target.AssignedToUserId,
                staff == null ? null : staff.FullName, target.Outcome, target.OutcomeNote, target.EvidenceReference,
                target.DocumentReference, target.ResolvedAt)).ToArrayAsync(ct);
        var staffOptions = header.ClosedAt is not null ? [] : await EligibleStaff().OrderBy(user => user.FullName)
            .Select(user => new ProductionRecallStaff(user.Id, user.FullName, user.Role)).ToArrayAsync(ct);
        return new(header, targets, staffOptions);
    }

    public async Task<ProductionRecallDetail> CreateAsync(OpenProductionRecallRequest request, Guid actor, CancellationToken ct)
    {
        var bid = Required(request.Bid, 80, "Mã BID");
        var reason = Required(request.Reason, 500, "Lý do thu hồi");
        var cachedBatch = await db.Set<FactoryProductionBatch>().AsNoTracking().SingleOrDefaultAsync(batch => batch.Code == bid, ct);
        var source = await ReadFactorySourceAsync(bid, required: cachedBatch is null, ct, useCachedOnFailure: true);
        var id = await InTransactionAsync(async () =>
        {
            var productionId = await db.Set<FactoryProductionBatch>().Where(batch => batch.Code == bid)
                .Select(batch => (Guid?)batch.Id).SingleOrDefaultAsync(ct);
            if (!productionId.HasValue)
            {
                if (source is null) throw InventoryOperationException.NotFound("Không tìm thấy mã BID chính xác.");
                db.Add(source.Batch);
                productionId = source.Batch.Id;
            }
            if (await Cases.AnyAsync(recall => recall.ProductionBatchId == productionId && recall.ClosedAt == null, ct))
                throw InventoryOperationException.Conflict("BID này đã có hồ sơ thu hồi đang mở.");
            var recall = new ProductionRecall
            {
                Id = Guid.NewGuid(), ProductionBatchId = productionId.Value, Reason = reason,
                OpenedByUserId = actor, OpenedAt = clock.GetUtcNow()
            };
            var targets = await RefreshTargetsAsync(recall, actor, ct, source);
            Cases.Add(recall);
            Audit(recall.Id, actor, "Opened", new { Bid = bid, TargetCount = targets.Count }, reason);
            await db.SaveChangesAsync(ct);
            return recall.Id;
        }, ct);
        return await GetAsync(id, ct);
    }

    private async Task<FactorySourceTrace?> ReadFactorySourceAsync(string bid, bool required, CancellationToken ct,
        bool useCachedOnFailure = false)
    {
        try
        {
            var trace = await factory.TraceAsync(bid, ct);
            if (trace.Batch.Code != bid || trace.Carton is not null || trace.Pallet is not null || trace.Unit is not null)
                throw InventoryOperationException.NotFound("Không tìm thấy mã BID chính xác.");
            return trace;
        }
        catch (PickingOperationException e) when (!required &&
            (e.Code == "not_found" || useCachedOnFailure && (e.Code is "service_unavailable" or "bad_gateway")))
        {
            return null;
        }
        catch (PickingOperationException e) when (e.Code == "not_found")
        {
            throw InventoryOperationException.NotFound("Không tìm thấy mã BID chính xác.");
        }
    }

    public Task<ProductionRecallDetail> RefreshAsync(Guid id, int version, Guid actor, CancellationToken ct) =>
        ChangeAsync(id, version, actor, "Refreshed", (_, _, _) => Task.CompletedTask, ct, refreshFactory: true);

    public Task<ProductionRecallDetail> AssignAsync(Guid id, Guid targetId, AssignProductionRecallRequest request,
        Guid actor, CancellationToken ct) =>
        ChangeAsync(id, request.ExpectedVersion, actor, "TargetAssigned", async (targets, _, _) =>
        {
            var target = PendingTarget(targets, targetId);
            if (!await EligibleStaff().AnyAsync(user => user.Id == request.AssigneeId, ct))
                throw InventoryOperationException.Validation("Chọn nhân viên đang hoạt động để phụ trách.");
            target.AssignedToUserId = request.AssigneeId;
        }, ct, targetId, request.AssigneeId);

    public Task<ProductionRecallDetail> ResolveAsync(Guid id, Guid targetId, ResolveProductionRecallRequest request,
        Guid actor, CancellationToken ct) =>
        ChangeAsync(id, request.ExpectedVersion, actor, "TargetResolved", async (targets, _, now) =>
        {
            var target = PendingTarget(targets, targetId);
            if (!target.AssignedToUserId.HasValue)
                throw InventoryOperationException.Conflict("Phân công người phụ trách trước khi ghi kết quả.");
            var note = Required(request.Note, 500, "Kết quả xử lý");
            var evidence = Required(request.EvidenceReference, 500, "Bằng chứng");
            var document = string.IsNullOrWhiteSpace(request.DocumentReference) ? null :
                Required(request.DocumentReference, 120, "Mã chứng từ");

            target.DocumentReference = await VerifyOutcomeAsync(targets, target, request.Outcome, document, ct);
            target.Outcome = request.Outcome;
            target.OutcomeNote = note;
            target.EvidenceReference = evidence;
            target.ResolvedAt = now;
            target.ResolvedByUserId = actor;
        }, ct, targetId);

    public Task<ProductionRecallDetail> CloseAsync(Guid id, int version, Guid actor, CancellationToken ct) =>
        ChangeAsync(id, version, actor, "Closed", (targets, recall, now) =>
        {
            if (targets.All(target => target.Superseded) ||
                targets.Any(target => !target.Superseded && target.Outcome is null))
                throw InventoryOperationException.Conflict("Vẫn còn tem chưa được xử lý. Cập nhật vị trí và hoàn tất trước khi đóng.");
            recall.ClosedAt = now;
            recall.ClosedByUserId = actor;
            return Task.CompletedTask;
        }, ct, refreshFactory: true);

    private async Task<ProductionRecallDetail> ChangeAsync(Guid id, int version, Guid actor, string action,
        Func<List<ProductionRecallTarget>, ProductionRecall, DateTimeOffset, Task> change,
        CancellationToken ct, Guid? targetId = null, Guid? assigneeId = null, bool refreshFactory = false)
    {
        FactorySourceTrace? source = null;
        if (refreshFactory)
        {
            var bid = await Summaries(Cases.AsNoTracking().Where(row => row.Id == id)).Select(row => row.Bid).SingleOrDefaultAsync(ct)
                ?? throw InventoryOperationException.NotFound("Không tìm thấy hồ sơ thu hồi.");
            source = await ReadFactorySourceAsync(bid, required: false, ct);
        }
        await InTransactionAsync(async () =>
        {
            var recall = await Cases.SingleOrDefaultAsync(item => item.Id == id, ct)
                ?? throw InventoryOperationException.NotFound("Không tìm thấy hồ sơ thu hồi.");
            if (recall.ClosedAt is not null || recall.Version != version)
                throw InventoryOperationException.Conflict("Hồ sơ đã đóng hoặc đã thay đổi. Tải lại trước khi thao tác.");
            var targets = await RefreshTargetsAsync(recall, actor, ct, source);
            await RefreshLocksAsync(targets, actor, ct);
            await change(targets, recall, clock.GetUtcNow());
            recall.Version++;
            Audit(id, actor, action, new { TargetId = targetId, AssigneeId = assigneeId, recall.Version }, null);
            await db.SaveChangesAsync(ct);
            return true;
        }, ct);
        return await GetAsync(id, ct);
    }

    private async Task<List<ProductionRecallTarget>> RefreshTargetsAsync(
        ProductionRecall recall, Guid actor, CancellationToken ct, FactorySourceTrace? source = null)
    {
        var roots = from carton in db.Set<FactoryCarton>().AsNoTracking()
            join pallet in db.Set<FactoryPallet>().AsNoTracking() on carton.PalletId equals pallet.Id
            join root in db.BatchQrLabelRecords.AsNoTracking() on carton.Code equals root.QrCode
            where pallet.ProductionBatchId == recall.ProductionBatchId && root.ParentLabelId == null
            select root;
        var labelRows = await (
            from label in db.BatchQrLabelRecords.AsNoTracking()
            join root in roots on label.RootLabelId ?? label.Id equals root.Id
            where label.Status != QrLabelStatuses.Split
            select new
            {
                Label = label, RootQrCode = root.QrCode,
                OrderId = label.Status != QrLabelStatuses.Delivered ? null :
                    (from scan in db.ReceiptConfirmationQrLabelRecords.AsNoTracking()
                     join receipt in db.ReceiptConfirmationRecords.AsNoTracking() on scan.ReceiptConfirmationId equals receipt.Id
                     where scan.BatchQrLabelId == label.Id
                     orderby scan.ScannedAt descending, receipt.ConfirmedAt descending, scan.Id
                     select (Guid?)receipt.SalesOrderId).FirstOrDefault() ??
                    (from audit in db.QrLabelEventRecords.AsNoTracking()
                     join order in db.SalesOrderRecords.AsNoTracking() on audit.ReferenceCode equals order.OrderCode
                     where audit.BatchQrLabelId == label.Id && audit.EventType == QrLabelEventTypes.RetailerReceived
                     orderby audit.OccurredAt descending, audit.Id
                     select (Guid?)order.Id).FirstOrDefault()
            }).ToArrayAsync(ct);

        var targets = await Targets.Where(row => row.CaseId == recall.Id).ToListAsync(ct);
        var byLabel = targets.Where(row => row.LabelId.HasValue).ToDictionary(row => row.LabelId!.Value);
        var pendingFactory = targets.Where(row => !row.LabelId.HasValue).ToDictionary(row => row.QrCode);
        foreach (var row in targets.Where(row => row.LabelId.HasValue)) row.Superseded = true;
        foreach (var row in labelRows)
        {
            var label = row.Label;
            if (!byLabel.TryGetValue(label.Id, out var target))
            {
                if (pendingFactory.TryGetValue(row.RootQrCode, out var pending) && label.Id == (label.RootLabelId ?? label.Id))
                {
                    target = pending;
                    target.LabelId = label.Id;
                    pendingFactory.Remove(row.RootQrCode);
                    if (target.Outcome is not null) ClearOutcome(target, actor, "RecallCustodyChanged");
                }
                else
                {
                    target = new ProductionRecallTarget
                    {
                        Id = Guid.NewGuid(), CaseId = recall.Id, LabelId = label.Id,
                        RootQrCode = row.RootQrCode, QrCode = label.QrCode
                    };
                    Targets.Add(target);
                    targets.Add(target);
                }
            }
            else if (target.Outcome switch
            {
                Unavailable => IsWarehouseStock(label.Status) || target.SalesOrderId != row.OrderId,
                Returned => IsOutsideWarehouse(label.Status),
                Disposed => label.Status != QrLabelStatuses.Invalidated,
                _ => false
            })
            {
                ClearOutcome(target, actor, "RecallCustodyChanged");
            }
            target.Superseded = false;
            target.BatchId = label.BatchId;
            target.WarehouseId = label.CurrentWarehouseId;
            target.LabelStatus = label.Status;
            target.Quantity = label.Quantity;
            target.SalesOrderId = row.OrderId;
        }
        var receivedRoots = labelRows.Select(row => row.RootQrCode).ToHashSet();
        foreach (var pending in pendingFactory.Values)
            pending.Superseded = receivedRoots.Contains(pending.QrCode);

        foreach (var code in (source?.CartonCodes ?? []).Distinct())
        {
            if (receivedRoots.Contains(code) || pendingFactory.ContainsKey(code)) continue;
            var target = new ProductionRecallTarget
            {
                Id = Guid.NewGuid(), CaseId = recall.Id, RootQrCode = code, QrCode = code,
                LabelStatus = FactoryPending, Quantity = 1
            };
            Targets.Add(target);
            targets.Add(target);
        }
        return targets;
    }

    private async Task RefreshLocksAsync(List<ProductionRecallTarget> targets, Guid actor, CancellationToken ct)
    {
        var held = targets.Where(row => !row.Superseded && row.Outcome == Locked)
            .GroupBy(row => Guid.Parse(row.DocumentReference!)).ToArray();
        if (held.Length == 0) return;
        var ids = held.Select(group => group.Key).ToArray();
        var locks = await db.InventoryLockRecords.AsNoTracking().Where(row => ids.Contains(row.Id))
            .ToDictionaryAsync(row => row.Id, ct);
        foreach (var group in held)
        {
            var inventoryLock = locks.GetValueOrDefault(group.Key);
            if (inventoryLock is not null && group.All(row => MatchesRecallLock(inventoryLock, row)) &&
                group.Sum(row => row.Quantity) <= inventoryLock.LockedQuantity) continue;
            foreach (var row in group)
                ClearOutcome(row, actor, "RecallLockNoLongerApplicable");
        }
    }

    private void ClearOutcome(ProductionRecallTarget row, Guid actor, string action)
    {
        Audit(row.CaseId, actor, action,
            new { TargetId = row.Id, row.Outcome, row.OutcomeNote, row.DocumentReference, row.EvidenceReference }, null);
        row.Outcome = null;
        row.OutcomeNote = null;
        row.DocumentReference = null;
        row.EvidenceReference = null;
        row.ResolvedAt = null;
        row.ResolvedByUserId = null;
    }

    private async Task<string?> VerifyOutcomeAsync(List<ProductionRecallTarget> targets, ProductionRecallTarget target,
        string outcome, string? document, CancellationToken ct)
    {
        switch (outcome)
        {
            case FactorySecured:
                if (target.LabelId.HasValue || target.LabelStatus != FactoryPending || document is not null)
                    throw InventoryOperationException.Validation("Chỉ xác nhận giữ tại nguồn cho tem chưa vào kho FSCM.");
                return null;

            case Locked:
                var inventoryLock = Guid.TryParse(document, out var lockId)
                    ? await db.InventoryLockRecords.AsNoTracking().SingleOrDefaultAsync(row => row.Id == lockId, ct) : null;
                if (inventoryLock is null || !MatchesRecallLock(inventoryLock, target) ||
                    target.Quantity + targets.Where(row => !row.Superseded && row.Outcome == Locked &&
                        row.DocumentReference == lockId.ToString()).Sum(row => row.Quantity) > inventoryLock.LockedQuantity)
                    throw InventoryOperationException.Validation("Cần mã khóa Recall đang hiệu lực cho đúng kho, lô và đủ số lượng.");
                return lockId.ToString();

            case Returned:
                if (IsOutsideWarehouse(target.LabelStatus))
                    throw InventoryOperationException.Validation("Tem chưa được nhận về kho hoặc đã rời kho sau khi trả.");
                var returnReceipt = await db.Set<WarehouseReturnReceipt>().AsNoTracking()
                    .SingleOrDefaultAsync(row => row.Code == document &&
                        (row.Status == "Posted" || row.Status == "AwaitingSupplement"), ct);
                if (returnReceipt is null || (JsonSerializer.Deserialize<WarehouseReturnCarton[]>(returnReceipt.CartonsJson) ?? [])
                    .Where(carton => carton.LabelId == target.LabelId && carton.Posted &&
                        carton.Disposition is "Accepted" or "Quarantined" or "Disposed" or "Released")
                    .Sum(carton => carton.InspectedQuantity ?? carton.Quantity) < target.Quantity)
                    throw InventoryOperationException.Validation("Cần phiếu nhận hàng trả đã ghi sổ đủ số lượng của tem này.");
                return document;

            case Disposed:
                var confirmed = target.LabelStatus == QrLabelStatuses.Invalidated &&
                    await (from writeOff in db.WriteOffRecords.AsNoTracking()
                           join entry in db.QrLabelEventRecords.AsNoTracking() on writeOff.WriteOffCode equals entry.ReferenceCode
                           where writeOff.WriteOffCode == document && writeOff.Status == "Disposed" &&
                               entry.BatchQrLabelId == target.LabelId && entry.EventType == QrLabelEventTypes.Invalidated
                           select writeOff.Id).AnyAsync(ct);
                if (!confirmed)
                    throw InventoryOperationException.Validation("Cần phiếu tiêu hủy đã hoàn tất có ghi nhận đúng tem này.");
                return document;

            case Unavailable:
                if (IsWarehouseStock(target.LabelStatus))
                    throw InventoryOperationException.Validation("Tem đang ở kho cần được xử lý qua chứng từ kho.");
                if (document is not null)
                    throw InventoryOperationException.Validation("Ghi mã bằng chứng vào trường Bằng chứng.");
                return null;

            default:
                throw InventoryOperationException.Validation("Kết quả thu hồi không hợp lệ.");
        }
    }

    private static bool MatchesRecallLock(InventoryLock inventoryLock, ProductionRecallTarget target) =>
        !inventoryLock.RequiresResolution && inventoryLock.Status == InventoryLockStatuses.Active &&
        inventoryLock.Reason == InventoryLockReasons.Recall && inventoryLock.BatchId == target.BatchId &&
        inventoryLock.WarehouseId == target.WarehouseId && IsWarehouseStock(target.LabelStatus);

    private static bool IsWarehouseStock(string status) =>
        status is QrLabelStatuses.Available or QrLabelStatuses.Picked or QrLabelStatuses.Quarantined;

    private static bool IsOutsideWarehouse(string status) =>
        status is QrLabelStatuses.Delivered or QrLabelStatuses.InTransit or QrLabelStatuses.Missing;

    private static ProductionRecallTarget PendingTarget(List<ProductionRecallTarget> targets, Guid targetId)
    {
        var target = targets.SingleOrDefault(row => row.Id == targetId && !row.Superseded)
            ?? throw InventoryOperationException.Conflict("Tem đã được thay thế hoặc không thuộc hồ sơ này. Tải lại danh sách.");
        if (target.Outcome is not null)
            throw InventoryOperationException.Conflict("Tem này đã có kết quả xử lý.");
        return target;
    }

    private async Task<TResult> InTransactionAsync<TResult>(Func<Task<TResult>> action, CancellationToken ct)
    {
        try
        {
            return await db.Database.CreateExecutionStrategy().ExecuteAsync(async () =>
            {
                db.ChangeTracker.Clear();
                await using var transaction = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable, ct);
                var result = await action();
                await transaction.CommitAsync(ct);
                return result;
            });
        }
        catch (Exception error) when (error is DbUpdateConcurrencyException ||
            (error is PostgresException || error is DbUpdateException { InnerException: PostgresException }) &&
            (error as PostgresException ?? (PostgresException)error.InnerException!).SqlState is
                PostgresErrorCodes.UniqueViolation or PostgresErrorCodes.SerializationFailure)
        {
            throw InventoryOperationException.Conflict("Hồ sơ thu hồi đã thay đổi, tải lại và thử lại.");
        }
    }

    private void Audit(Guid id, Guid actor, string action, object details, string? reason) =>
        db.AuditLogRecords.Add(new AuditLog
        {
            Id = Guid.NewGuid(), EntityId = id, EntityName = nameof(ProductionRecall), UserAccountId = actor,
            Action = action, NewValues = JsonSerializer.Serialize(details), Reason = reason, CreatedAt = clock.GetUtcNow()
        });

    private static string Required(string? text, int maxLength, string field)
    {
        if (string.IsNullOrWhiteSpace(text) || text.Trim().Length > maxLength)
            throw InventoryOperationException.Validation($"{field} phải có từ 1 đến {maxLength} ký tự.");
        return text.Trim();
    }
}
