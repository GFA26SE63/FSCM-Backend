using FSCM.Domain.Authorization;
using FSCM.Domain.Entities;
using FSCM.Application.Features.QrLabels;
using FSCM.Application.Features.WarehouseConfiguration;

namespace FSCM.Application.Features.InventoryLocks;

/// <summary>
/// F100 — Controls stock that must not be issued (damaged/expired) before a write-off.
/// Records a locked quantity, status, reason and handler; removes the not-yet-reserved locked
/// portion from the issuable pool WITHOUT decrementing OnHand. If a lock overlaps reserved stock,
/// it is flagged <see cref="InventoryLock.RequiresResolution"/> so a privileged user resolves it
/// (and the order is sent to "needs handling"), avoiding double-counting lock vs reserved.
/// Physical OnHand is only reduced later by a write-off document (F47).
/// </summary>
public sealed class InventoryLockService(IInventoryLockStore store, TimeProvider timeProvider,
    InventoryReasonSettings? reasonSettings = null, IInventoryAllocationRecovery? recovery = null)
{
    public async Task<InventoryLockResult> CreateAsync(
        Guid actorUserId, string actorRole, CreateInventoryLockData data, CancellationToken cancellationToken)
    {
        if (data.BatchId == Guid.Empty)
            throw InventoryLockOperationException.Validation("Batch identifier is required.");
        var carton = NormalizeTarget(data.CartonCode);
        var pallet = NormalizeTarget(data.PalletCode);
        if (carton is not null && pallet is not null)
            throw InventoryLockOperationException.Validation("Chỉ chọn một mã thùng hoặc một mã pallet.");
        var targetCode = carton ?? pallet;
        if (data.WholeBatch && targetCode is not null)
            throw InventoryLockOperationException.Validation("Chọn khóa cả lô hoặc khóa theo mã thùng / pallet.");
        if (!data.WholeBatch && targetCode is null && (data.Quantity <= 0 || decimal.Truncate(data.Quantity) != data.Quantity))
            throw InventoryLockOperationException.Validation("Locked quantity must be a positive whole number of cartons.");
        var reason = NormalizeReason(data.Reason);
        var note = CleanNote(data.Note);

        var context = await store.FindBatchContextAsync(data.BatchId, cancellationToken)
            ?? throw InventoryLockOperationException.NotFound("Batch was not found.");
        await EnsureWarehouseAccessAsync(actorUserId, actorRole, context.Batch.WarehouseId, cancellationToken);
        if (reasonSettings is not null && !(await reasonSettings.LockReasonsAsync(cancellationToken))
                .Any(option => option.Code == reason && option.Enabled))
            throw InventoryLockOperationException.Validation("Lý do khóa hàng đã ngừng sử dụng. Vui lòng chọn lý do khác.");

        InventoryLock primary;
        var recoveryIds = new List<Guid>();
        var now = timeProvider.GetUtcNow();
        if (targetCode is null)
        {
            var quantity = data.WholeBatch ? context.PhysicalQuantity - context.ActiveLockedQuantity : data.Quantity;
            if (quantity <= 0)
                throw InventoryLockOperationException.Conflict("Lô đã khóa toàn bộ hoặc không còn hàng trong kho.");
            primary = AddLock(context, quantity, reason, note, actorUserId, now);
            if (primary.RequiresResolution) recoveryIds.Add(primary.Id);
        }
        else
        {
            var target = await store.FindTargetAsync(context.Batch.WarehouseId, data.BatchId,
                targetCode, pallet is not null, cancellationToken);
            if (target is null || target.Labels.Length == 0)
                throw InventoryLockOperationException.NotFound("Không tìm thấy thùng hoặc pallet trong lô tại kho này.");
            if (target.Labels.Any(label => label.Status != QrLabelStatuses.Available || label.InventoryLockId.HasValue ||
                label.Quantity <= 0 || decimal.Truncate(label.Quantity) != label.Quantity))
                throw InventoryLockOperationException.Conflict("Chỉ khóa thùng còn khả dụng. Kiểm tra hàng đang soạn hoặc đã bị khóa trong pallet.");

            var groupId = target.Pallet is null ? (Guid?)null : Guid.NewGuid();
            if (target.Pallet is not null) target.Pallet.Version++;
            var locks = new List<InventoryLock>();
            foreach (var group in target.Labels.GroupBy(label => label.BatchId))
            {
                var batch = group.Key == data.BatchId ? context : await store.FindBatchContextAsync(group.Key, cancellationToken);
                if (batch is null || batch.Batch.WarehouseId != context.Batch.WarehouseId)
                    throw InventoryLockOperationException.Conflict("Một lô trên pallet không còn thuộc kho.");
                var hold = AddLock(batch, group.Sum(label => label.Quantity), reason, note, actorUserId, now);
                hold.TargetCode = targetCode;
                hold.PalletId = target.Pallet?.Id;
                hold.PalletLockGroupId = groupId;
                locks.Add(hold);
                if (hold.RequiresResolution) recoveryIds.Add(hold.Id);
                foreach (var label in group)
                {
                    label.InventoryLockId = hold.Id;
                    ChangeLabelStatus(label, hold.Id, QrLabelStatuses.Quarantined, actorUserId, now);
                }
            }
            primary = locks.Single(hold => hold.BatchId == data.BatchId);
        }
        await store.SaveChangesAsync(cancellationToken);
        if (recovery is not null)
            foreach (var id in recoveryIds)
                await recovery.RecoverAsync(id, actorUserId, actorRole, cancellationToken);
        return ToResult((await store.FindAsync(primary.Id, cancellationToken))!);
    }

    private InventoryLock AddLock(BatchLockContext context, decimal quantity, string reason, string? note,
        Guid actorUserId, DateTimeOffset now)
    {
        // Total locked (existing active + new) can never exceed the physical OnHand.
        var newActiveLocked = context.ActiveLockedQuantity + quantity;
        if (newActiveLocked > context.PhysicalQuantity)
            throw InventoryLockOperationException.Conflict(
                $"Locked quantity would exceed on-hand stock (on-hand {context.PhysicalQuantity:0.##}, " +
                $"already locked {context.ActiveLockedQuantity:0.##}).");

        // Unreserved stock still free after existing active locks. Anything beyond it overlaps
        // reserved stock, so this lock needs privileged resolution and must not double-count.
        var freeUnreserved = Math.Max(0, context.PhysicalQuantity - context.ReservedQuantity - context.ActiveLockedQuantity);
        var requiresResolution = quantity > freeUnreserved;

        var inventoryLock = new InventoryLock
        {
            Id = Guid.NewGuid(),
            BatchId = context.Batch.Id,
            WarehouseId = context.Batch.WarehouseId,
            ProductId = context.Batch.ProductId,
            LockedQuantity = quantity,
            Status = InventoryLockStatuses.Active,
            Reason = reason,
            RequiresResolution = requiresResolution,
            LockedByUserId = actorUserId,
            Note = note,
            Version = 0,
            CreatedAt = now,
            UpdatedAt = now
        };
        store.Add(inventoryLock);
        return inventoryLock;
    }

    public async Task<InventoryLockResult> ReleaseAsync(
        Guid lockId, Guid actorUserId, string actorRole, ReleaseInventoryLockData data,
        CancellationToken cancellationToken)
    {
        var inventoryLock = await store.FindForUpdateAsync(lockId, cancellationToken)
            ?? throw InventoryLockOperationException.NotFound("Inventory lock was not found.");
        await EnsureWarehouseAccessAsync(actorUserId, actorRole, inventoryLock.WarehouseId, cancellationToken);

        if (inventoryLock.Reason == InventoryLockReasons.PickingQuarantine)
            throw InventoryLockOperationException.Conflict("Xử lý tem cách ly từ chứng từ kho gốc.");
        if (inventoryLock.Status == InventoryLockStatuses.Released)
            return ToResult((await store.FindAsync(inventoryLock.Id, cancellationToken))!);
        if (inventoryLock.Status != InventoryLockStatuses.Active)
            throw InventoryLockOperationException.Conflict("Only an active lock can be released.");
        if (inventoryLock.Version != data.ExpectedVersion)
            throw InventoryLockOperationException.Conflict(
                "Inventory lock was changed by another operation. Refresh and retry.");

        var now = timeProvider.GetUtcNow();
        var note = CleanNote(data.Note);
        var holds = inventoryLock.PalletLockGroupId is { } groupId
            ? await store.FindActiveGroupAsync(groupId, cancellationToken)
            : [inventoryLock];
        foreach (var hold in holds)
        {
            if (hold.TargetCode is not null)
            {
                var labels = await store.FindLockedLabelsAsync(hold.Id, cancellationToken);
                if (labels.Sum(label => label.Quantity) != hold.LockedQuantity ||
                    labels.Any(label => label.Status != QrLabelStatuses.Quarantined || label.CurrentWarehouseId != hold.WarehouseId))
                    throw InventoryLockOperationException.Conflict("Thùng bị khóa đã thay đổi. Kiểm tra lại tồn kho trước khi mở khóa.");
                foreach (var label in labels)
                {
                    label.InventoryLockId = null;
                    ChangeLabelStatus(label, hold.Id, QrLabelStatuses.Available, actorUserId, now);
                }
            }
            hold.Status = InventoryLockStatuses.Released;
            hold.ReleasedByUserId = actorUserId;
            hold.ReleasedAt = now;
            hold.Note = note ?? hold.Note;
            hold.Version++;
            hold.UpdatedAt = now;
        }
        await store.SaveChangesAsync(cancellationToken);
        return ToResult((await store.FindAsync(inventoryLock.Id, cancellationToken))!);
    }

    public async Task<InventoryLockResult> GetAsync(
        Guid lockId, Guid actorUserId, string actorRole, CancellationToken cancellationToken)
    {
        var view = await store.FindAsync(lockId, cancellationToken)
            ?? throw InventoryLockOperationException.NotFound("Inventory lock was not found.");
        await EnsureWarehouseAccessAsync(actorUserId, actorRole, view.Lock.WarehouseId, cancellationToken);
        return ToResult(view);
    }

    public async Task<IReadOnlyCollection<InventoryLockResult>> ListAsync(
        Guid actorUserId, string actorRole, Guid? warehouseId, Guid? batchId, string? status,
        CancellationToken cancellationToken)
    {
        var normalizedStatus = NormalizeStatusFilter(status);
        return (await store.ListAsync(actorUserId, actorRole, warehouseId, batchId, normalizedStatus, cancellationToken))
            .Select(ToResult).ToArray();
    }

    private async Task EnsureWarehouseAccessAsync(Guid userId, string role, Guid warehouseId, CancellationToken cancellationToken)
    {
        if (!await store.CanAccessWarehouseAsync(userId, role, warehouseId, cancellationToken))
            throw InventoryLockOperationException.Forbidden("You cannot manage locks for this warehouse.");
    }

    private static string NormalizeReason(string reason)
    {
        if (string.IsNullOrWhiteSpace(reason))
            throw InventoryLockOperationException.Validation("Lock reason is required.");
        var value = reason.Trim();
        return InventoryLockReasons.All.Contains(value)
            ? value
            : throw InventoryLockOperationException.Validation(
                "Lock reason must be Expired, Damaged, QualityHold, Recall, or Other.");
    }

    private static string? NormalizeStatusFilter(string? status)
    {
        if (string.IsNullOrWhiteSpace(status)) return null;
        var value = status.Trim();
        return InventoryLockStatuses.All.Contains(value)
            ? value
            : throw InventoryLockOperationException.Validation("Status filter is invalid.");
    }

    private static string? CleanNote(string? value)
    {
        value = string.IsNullOrWhiteSpace(value) ? null : value.Trim();
        if (value?.Length > 500) throw InventoryLockOperationException.Validation("Note cannot exceed 500 characters.");
        return value;
    }

    private static string? NormalizeTarget(string? code)
    {
        if (string.IsNullOrWhiteSpace(code)) return null;
        var trimmed = code.Trim();
        if (trimmed.Length > 100) throw InventoryLockOperationException.Validation("Mã thùng hoặc pallet tối đa 100 ký tự.");
        return trimmed;
    }

    private void ChangeLabelStatus(BatchQrLabel label, Guid lockId, string status, Guid actor, DateTimeOffset now)
    {
        var action = status == QrLabelStatuses.Available ? "InventoryUnlocked" : "InventoryLocked";
        store.AddLabelEvent(new QrLabelEvent
        {
            Id = Guid.NewGuid(), BatchQrLabelId = label.Id, WarehouseId = label.CurrentWarehouseId,
            PerformedByUserId = actor, OperationKey = $"{action}:{lockId:N}:{label.Id:N}", EventType = action,
            FromStatus = label.Status, ToStatus = status, Quantity = label.Quantity, OccurredAt = now
        });
        label.Status = status;
        label.Version++;
        label.UpdatedAt = now;
    }

    private static InventoryLockResult ToResult(InventoryLockView view) => new(
        view.Lock.Id, view.Lock.BatchId, view.BatchCode, view.Lock.WarehouseId, view.WarehouseCode,
        view.Lock.ProductId, view.Sku, view.Lock.LockedQuantity, view.Lock.Status, view.Lock.Reason,
        view.Lock.RequiresResolution, view.Lock.LockedByUserId, view.Lock.ReleasedByUserId,
        view.Lock.ReleasedAt, view.Lock.Note, view.Lock.Version, view.Lock.CreatedAt, view.Lock.UpdatedAt,
        view.Lock.TargetCode, view.Lock.PalletId);
}
