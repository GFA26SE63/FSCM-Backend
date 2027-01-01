using FSCM.Application.Features.Inventory;
using FSCM.Domain.Entities;

namespace FSCM.UnitTests.Inventory;

internal sealed partial class ReceiptStore
{
    public Task<IReadOnlyCollection<GoodsReceiptView>> ListReceiptsAsync(Guid actorUserId, string actorRole, Guid? warehouseId, CancellationToken cancellationToken) => throw new InvalidOperationException("Receipt command must not call ListReceiptsAsync.");
    public Task<IReadOnlyCollection<BatchInventoryView>> ListInventoryAsync(Guid actorUserId, string actorRole, Guid? warehouseId, Guid? productId, CancellationToken cancellationToken) => throw new InvalidOperationException("Receipt command must not call ListInventoryAsync.");
    public Task<BatchInventoryView?> FindBatchInventoryAsync(Guid batchId, CancellationToken cancellationToken) => throw new InvalidOperationException("Receipt command must not call FindBatchInventoryAsync.");
    public Task<IReadOnlyCollection<InventoryHistoryView>> ListHistoryAsync(Guid actorUserId, string actorRole, Guid? warehouseId, Guid? batchId, CancellationToken cancellationToken) => throw new InvalidOperationException("Receipt command must not call ListHistoryAsync.");
    public Task<ExpirySweepRun?> FindLatestExpirySweepRunAsync(CancellationToken cancellationToken) => throw new InvalidOperationException("Receipt command must not call FindLatestExpirySweepRunAsync.");
    public Task<int> CountOutboxMessagesAsync(string eventType, string status, CancellationToken cancellationToken) => throw new InvalidOperationException("Receipt command must not call CountOutboxMessagesAsync.");
}
