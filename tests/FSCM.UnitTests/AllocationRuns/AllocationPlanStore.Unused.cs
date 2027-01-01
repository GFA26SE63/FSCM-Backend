using FSCM.Application.Features.AllocationRuns;
using FSCM.Domain.Entities;
namespace FSCM.UnitTests.AllocationRuns;
internal sealed partial class AllocationPlanStore : IAllocationRunStore
{
    public Task<AllocationPlanVersion?> FindPlanVersionForUpdateAsync(Guid versionId, CancellationToken cancellationToken) => throw new InvalidOperationException("Unexpected allocation store operation: FindPlanVersionForUpdateAsync.");
    public Task<AllocationPlanVersionView?> FindPlanVersionViewAsync(Guid versionId, CancellationToken cancellationToken) => throw new InvalidOperationException("Unexpected allocation store operation: FindPlanVersionViewAsync.");
    public Task<IReadOnlyCollection<AllocationPlanVersionView>> ListPlanVersionsAsync(
        Guid runId, CancellationToken cancellationToken) => throw new InvalidOperationException("Unexpected allocation store operation: ListPlanVersionsAsync.");
    public Task<IReadOnlyCollection<ReservableAllocation>> ListReservableAsync(
        Guid planVersionId, CancellationToken cancellationToken) => throw new InvalidOperationException("Unexpected allocation store operation: ListReservableAsync.");
    public Task<IReadOnlyCollection<RunPickingListView>> ListRunPickingListsForWarehouseAsync(
        Guid warehouseId, CancellationToken cancellationToken) => throw new InvalidOperationException("Unexpected allocation store operation: ListRunPickingListsForWarehouseAsync.");
    public Task<RunPickingListView?> FindRunPickingListAsync(Guid pickingListId, CancellationToken cancellationToken) => throw new InvalidOperationException("Unexpected allocation store operation: FindRunPickingListAsync.");
    public void AddReservation(Reservation reservation) => throw new InvalidOperationException("Unexpected allocation store operation: AddReservation.");
    public void AddInventoryTransaction(InventoryTransaction transaction) => throw new InvalidOperationException("Unexpected allocation store operation: AddInventoryTransaction.");
    public void AddAuditLog(AuditLog auditLog) => throw new InvalidOperationException("Unexpected allocation store operation: AddAuditLog.");
}
