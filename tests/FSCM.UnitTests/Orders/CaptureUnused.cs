using FSCM.Application.Features.Orders;
using FSCM.Application.Features.Inventory;
using FSCM.Domain.Entities;

namespace FSCM.UnitTests.Orders;

internal sealed partial class CaptureOrderStore : IOrderStore
{
    public Task<OrderLineView[]?> AcceptedBillingLinesAsync(Guid rootId, CancellationToken ct) => throw new InvalidOperationException("Capture targets must not call AcceptedBillingLinesAsync.");
    public void AddAllocation(FSCM.Domain.Entities.Allocation allocation) => throw new InvalidOperationException("Capture targets must not call AddAllocation.");
    public void AddPromotion(OrderPromotion promotion) => throw new InvalidOperationException("Capture targets must not call AddPromotion.");
}

internal sealed partial class CaptureUnusedInventory : IInventoryLifecycleService
{
    public Task<InventoryLifecycleResult> ReserveAsync(Guid allocationId, Guid actorUserId, int expectedVersion, CancellationToken cancellationToken) => throw new InvalidOperationException("Capture targets must not call ReserveAsync.");
    public Task<InventoryLifecycleResult> ReleaseAsync(Guid allocationId, Guid actorUserId, int expectedVersion, CancellationToken cancellationToken) => throw new InvalidOperationException("Capture targets must not call ReleaseAsync.");
    public Task<InventoryLifecycleResult> IssueAsync(Guid allocationId, Guid actorUserId, int expectedVersion, CancellationToken cancellationToken) => throw new InvalidOperationException("Capture targets must not call IssueAsync.");
}

internal sealed partial class CaptureUnusedRelease : IOrderReleaseStore
{
    public Task LeaveTentativePlanAsync(Guid salesOrderId, CancellationToken ct) => throw new InvalidOperationException("Capture targets must not call LeaveTentativePlanAsync.");
    public Task<IReadOnlyCollection<OrderHeldAllocation>> ListHeldAllocationsAsync(
        Guid salesOrderId, CancellationToken cancellationToken) => throw new InvalidOperationException("Capture targets must not call ListHeldAllocationsAsync.");
    public Task<IReadOnlyCollection<OrderPickingShare>> ListPickingSharesAsync(
        Guid salesOrderId, CancellationToken cancellationToken) => throw new InvalidOperationException("Capture targets must not call ListPickingSharesAsync.");
    public Task<int> CountPickingItemsAsync(Guid pickingListId, CancellationToken cancellationToken) => throw new InvalidOperationException("Capture targets must not call CountPickingItemsAsync.");
    public void RemovePickingItem(PickingItem item) => throw new InvalidOperationException("Capture targets must not call RemovePickingItem.");
    public void AddInventoryTransaction(InventoryTransaction transaction) => throw new InvalidOperationException("Capture targets must not call AddInventoryTransaction.");
}
