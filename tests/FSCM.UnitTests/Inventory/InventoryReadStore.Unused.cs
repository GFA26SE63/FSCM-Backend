using FSCM.Application.Features.Inventory;
using FSCM.Domain.Entities;

namespace FSCM.UnitTests.Inventory;

internal sealed partial class InventoryReadStore
{
    public Task<bool> IsDocumentControlledReceiptAsync(Guid receiptId, CancellationToken ct) => throw new InvalidOperationException("Inventory reads must not call IsDocumentControlledReceiptAsync.");
    public Task<Warehouse?> FindWarehouseAsync(Guid warehouseId, CancellationToken cancellationToken) => throw new InvalidOperationException("Inventory reads must not call FindWarehouseAsync.");
    public Task<Product?> FindProductAsync(Guid productId, CancellationToken cancellationToken) => throw new InvalidOperationException("Inventory reads must not call FindProductAsync.");
    public Task<GoodsReceiptView?> FindReceiptByIdempotencyKeyAsync(string key, CancellationToken cancellationToken) => throw new InvalidOperationException("Inventory reads must not call FindReceiptByIdempotencyKeyAsync.");
    public Task<GoodsReceiptApprovalView?> FindReceiptForApprovalAsync(Guid receiptId, CancellationToken cancellationToken) => throw new InvalidOperationException("Inventory reads must not call FindReceiptForApprovalAsync.");
    public Task<Batch?> FindBatchForUpdateAsync(Guid warehouseId, Guid productId, DateOnly productionDate,
        DateOnly expirationDate, CancellationToken cancellationToken) => throw new InvalidOperationException("Inventory reads must not call FindBatchForUpdateAsync.");
    public Task<InventoryBalance?> FindBalanceForUpdateAsync(Guid batchId, CancellationToken cancellationToken) => throw new InvalidOperationException("Inventory reads must not call FindBalanceForUpdateAsync.");
    public Task<string> NextReceiptCodeAsync(DateOnly businessDate, CancellationToken cancellationToken) => throw new InvalidOperationException("Inventory reads must not call NextReceiptCodeAsync.");
    public void AddReceipt(GoodsReceipt receipt) => throw new InvalidOperationException("Inventory reads must not call AddReceipt.");
    public void AddReceiptLine(GoodsReceiptLine line) => throw new InvalidOperationException("Inventory reads must not call AddReceiptLine.");
    public void AddBatch(Batch batch) => throw new InvalidOperationException("Inventory reads must not call AddBatch.");
    public void AddBalance(InventoryBalance balance) => throw new InvalidOperationException("Inventory reads must not call AddBalance.");
    public void AddTransaction(InventoryTransaction transaction) => throw new InvalidOperationException("Inventory reads must not call AddTransaction.");
    public Task<string> NextQrLabelCodeAsync(CancellationToken cancellationToken) => throw new InvalidOperationException("Inventory reads must not call NextQrLabelCodeAsync.");
    public void AddQrLabel(BatchQrLabel label, QrLabelEvent generatedEvent) => throw new InvalidOperationException("Inventory reads must not call AddQrLabel.");
    public void ClearTracking() => throw new InvalidOperationException("Inventory reads must not call ClearTracking.");
    public Task SaveChangesAsync(CancellationToken cancellationToken) => throw new InvalidOperationException("Inventory reads must not call SaveChangesAsync.");
}
