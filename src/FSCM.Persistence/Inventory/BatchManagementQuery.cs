using FSCM.Application.Features.Inventory;
using FSCM.Application.Features.InventoryLocks;
using FSCM.Domain.Entities;
using FSCM.Persistence.DbContexts;

namespace FSCM.Persistence.Inventory;

public sealed class ManagedBatchRead
{
    public Guid Id { get; init; }
    public string BatchCode { get; init; } = string.Empty;
    public Guid WarehouseId { get; init; }
    public Guid ProductId { get; init; }
    public DateOnly ProductionDate { get; init; }
    public DateOnly ExpirationDate { get; init; }
    public string ExpiryStatus { get; init; } = string.Empty;
    public string ManagementStatus { get; init; } = string.Empty;
    public string? InventoryStatus { get; init; }
    public string StockStatus { get; init; } = string.Empty;
    public int Version { get; init; }
    public DateTimeOffset CreatedAt { get; init; }
    public DateTimeOffset UpdatedAt { get; init; }
}

public static class BatchManagementQuery
{
    public static IQueryable<ManagedBatchRead> From(IQueryable<Batch> scopedBatches, AppDbContext db, DateOnly today,
        bool issuableOnly = false) =>
        from batch in scopedBatches
        where !issuableOnly || (batch.ExpirationDate >= today && db.InventoryBalanceRecords.Any(balance =>
            balance.BatchId == batch.Id && balance.PhysicalQuantity - balance.ReservedQuantity >
                db.InventoryLockRecords.Where(hold => hold.BatchId == batch.Id && hold.WarehouseId == batch.WarehouseId
                    && hold.Status == InventoryLockStatuses.Active).Sum(hold => hold.LockedQuantity)))
        join product in db.ProductRecords on batch.ProductId equals product.Id
        let expiryStatus = batch.ExpirationDate < today ? BatchExpiryStatuses.Expired
            : batch.ExpirationDate <= today.AddDays((int)Math.Ceiling(product.NearDateThresholdHours / 24m))
                ? BatchExpiryStatuses.NearExpiry : BatchExpiryStatuses.Valid
        let disposed = batch.Quantity == 0 && db.InventoryTransactionRecords
            .Where(transaction => transaction.BatchId == batch.Id && transaction.WarehouseId == batch.WarehouseId
                && transaction.PhysicalQuantityDelta < 0)
            .OrderByDescending(transaction => transaction.OccurredAt).ThenByDescending(transaction => transaction.Id)
            .Select(transaction => transaction.TransactionType == InventoryTransactionTypes.WriteOff && transaction.PhysicalQuantityAfter == 0)
            .FirstOrDefault()
        let locked = db.InventoryLockRecords.Any(hold => hold.BatchId == batch.Id && hold.WarehouseId == batch.WarehouseId
            && hold.Status == InventoryLockStatuses.Active && hold.LockedQuantity > 0)
        select new ManagedBatchRead
        {
            Id = batch.Id,
            BatchCode = batch.BatchCode,
            WarehouseId = batch.WarehouseId,
            ProductId = batch.ProductId,
            ProductionDate = batch.ProductionDate,
            ExpirationDate = batch.ExpirationDate,
            ExpiryStatus = expiryStatus,
            ManagementStatus = disposed ? "Disposed" : expiryStatus == BatchExpiryStatuses.Expired ? expiryStatus : locked ? "Locked" : expiryStatus,
            InventoryStatus = disposed ? "Disposed" : locked ? "Locked" : null,
            StockStatus = batch.StockStatus,
            Version = batch.Version,
            CreatedAt = batch.CreatedAt,
            UpdatedAt = batch.UpdatedAt
        };
}
