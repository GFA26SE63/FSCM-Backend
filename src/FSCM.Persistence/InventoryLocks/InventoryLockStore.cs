using FSCM.Application.Features.InventoryLocks;
using FSCM.Domain.Authorization;
using FSCM.Domain.Entities;
using FSCM.Persistence.DbContexts;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace FSCM.Persistence.InventoryLocks;

public sealed class InventoryLockStore(AppDbContext dbContext) : IInventoryLockStore
{
    public Task<bool> CanAccessWarehouseAsync(Guid userId, string role, Guid warehouseId, CancellationToken cancellationToken) =>
        role is SystemRoles.Admin or SystemRoles.Operator
            ? Task.FromResult(true)
            : ReportingScopeQueries.ManagedWarehouses(dbContext, userId).AnyAsync(item => item.Id == warehouseId, cancellationToken);

    public async Task<BatchLockContext?> FindBatchContextAsync(Guid batchId, CancellationToken cancellationToken)
    {
        var row = await (
            from batch in dbContext.BatchRecords.AsNoTracking()
            join balance in dbContext.InventoryBalanceRecords on batch.Id equals balance.BatchId
            join warehouse in dbContext.WarehouseRecords.AsNoTracking() on batch.WarehouseId equals warehouse.Id
            join product in dbContext.ProductRecords.AsNoTracking() on batch.ProductId equals product.Id
            where batch.Id == batchId
            select new
            {
                Batch = batch,
                warehouse.Code,
                product.Sku,
                Balance = balance,
                balance.PhysicalQuantity,
                balance.ReservedQuantity
            }).AsTracking().SingleOrDefaultAsync(cancellationToken);
        if (row is null) return null;

        var activeLocked = await dbContext.InventoryLockRecords.AsNoTracking()
            .Where(item => item.BatchId == batchId && item.Status == InventoryLockStatuses.Active)
            .SumAsync(item => (decimal?)item.LockedQuantity, cancellationToken) ?? 0m;

        return new BatchLockContext(row.Batch, row.Code, row.Sku, row.PhysicalQuantity, row.ReservedQuantity, activeLocked);
    }

    public Task<InventoryLock?> FindForUpdateAsync(Guid lockId, CancellationToken cancellationToken) =>
        dbContext.InventoryLockRecords.SingleOrDefaultAsync(item => item.Id == lockId, cancellationToken);

    public async Task<InventoryLockTarget?> FindTargetAsync(Guid warehouseId, Guid batchId, string code, bool pallet, CancellationToken ct)
    {
        var labels = dbContext.BatchQrLabelRecords.Where(label => label.CurrentWarehouseId == warehouseId);
        if (!pallet)
            return new(null, await labels.Where(label => label.BatchId == batchId && label.QrCode == code).ToArrayAsync(ct));

        var target = await dbContext.Set<WarehousePallet>()
            .SingleOrDefaultAsync(item => item.WarehouseId == warehouseId && item.Code == code, ct);
        if (target is null) return null;
        var members = await labels.Where(label => label.CurrentPalletId == target.Id).ToArrayAsync(ct);
        return members.Any(label => label.BatchId == batchId) ? new(target, members) : null;
    }

    public Task<InventoryLock[]> FindActiveGroupAsync(Guid groupId, CancellationToken ct) =>
        dbContext.InventoryLockRecords.Where(item => item.PalletLockGroupId == groupId && item.Status == InventoryLockStatuses.Active)
            .ToArrayAsync(ct);

    public Task<BatchQrLabel[]> FindLockedLabelsAsync(Guid lockId, CancellationToken ct) =>
        dbContext.BatchQrLabelRecords.Where(label => label.InventoryLockId == lockId).ToArrayAsync(ct);

    public void AddLabelEvent(QrLabelEvent movement) => dbContext.QrLabelEventRecords.Add(movement);
    public Task<InventoryLockView?> FindAsync(Guid lockId, CancellationToken cancellationToken) =>
        CreateViewQuery(dbContext.InventoryLockRecords.AsNoTracking().Where(item => item.Id == lockId))
            .SingleOrDefaultAsync(cancellationToken);

    public async Task<IReadOnlyCollection<InventoryLockView>> ListAsync(
        Guid actorUserId, string actorRole, Guid? warehouseId, Guid? batchId, string? status,
        CancellationToken cancellationToken)
    {
        var locks = dbContext.InventoryLockRecords.AsNoTracking().AsQueryable();
        if (warehouseId.HasValue) locks = locks.Where(item => item.WarehouseId == warehouseId.Value);
        if (batchId.HasValue) locks = locks.Where(item => item.BatchId == batchId.Value);
        if (!string.IsNullOrWhiteSpace(status)) locks = locks.Where(item => item.Status == status);
        if (actorRole == SystemRoles.WarehouseKeeper)
            locks = locks.Where(item => ReportingScopeQueries.ManagedWarehouses(dbContext, actorUserId).Select(w => w.Id).Contains(item.WarehouseId));
        return await CreateViewQuery(locks.OrderByDescending(item => item.CreatedAt)).ToArrayAsync(cancellationToken);
    }

    public void Add(InventoryLock inventoryLock) => dbContext.InventoryLockRecords.Add(inventoryLock);

    public async Task SaveChangesAsync(CancellationToken cancellationToken)
    {
        try
        {
            // Couple the stock snapshot used to validate a new lock to the insert transaction.
            // A concurrent issue/stocktake or another lock creator must make this request retry.
            foreach (var batchId in dbContext.ChangeTracker.Entries<InventoryLock>()
                .Where(e => e.State == EntityState.Added).Select(e => e.Entity.BatchId).Distinct())
            {
                var balance = dbContext.ChangeTracker.Entries<InventoryBalance>()
                    .SingleOrDefault(e => e.Entity.BatchId == batchId)?.Entity
                    ?? throw InventoryLockOperationException.Conflict("Reload the inventory snapshot before creating a lock.");
                balance.Version++;
            }
            await dbContext.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateConcurrencyException)
        {
            throw InventoryLockOperationException.Conflict("Inventory lock was changed by another operation. Retry the request.");
        }
        catch (DbUpdateException exception) when (exception.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation })
        {
            throw InventoryLockOperationException.Conflict("A concurrent lock operation created the same record. Refresh and retry.");
        }
    }

    private IQueryable<InventoryLockView> CreateViewQuery(IQueryable<InventoryLock> locks) =>
        from inventoryLock in locks
        join batch in dbContext.BatchRecords.AsNoTracking() on inventoryLock.BatchId equals batch.Id
        join warehouse in dbContext.WarehouseRecords.AsNoTracking() on inventoryLock.WarehouseId equals warehouse.Id
        join product in dbContext.ProductRecords.AsNoTracking() on inventoryLock.ProductId equals product.Id
        select new InventoryLockView(inventoryLock, batch.BatchCode, warehouse.Code, product.Sku);
}
