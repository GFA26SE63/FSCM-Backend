using FSCM.Application.Features.Orders;
using FSCM.Domain.Entities;
using AllocationEntity = FSCM.Domain.Entities.Allocation;

namespace FSCM.UnitTests.AllocationRuns;

// Every operation except configuration reads is forbidden for the weights target.
internal sealed partial class AllocationPolicyReadStore
{
    public Task<bool> DemandHasExecutionAsync(Guid orderId, CancellationToken ct) => throw new InvalidOperationException("Unexpected order-store operation: DemandHasExecutionAsync");
    public Task<OrderLineView[]?> AcceptedBillingLinesAsync(Guid rootId, CancellationToken ct) => throw new InvalidOperationException("Unexpected order-store operation: AcceptedBillingLinesAsync");
    public Task<IReadOnlyCollection<LoyaltyProgram>> ListEligibleLoyaltyProgramsAsync(Guid retailerId, DateTimeOffset at, CancellationToken cancellationToken) => throw new InvalidOperationException("Unexpected order-store operation: ListEligibleLoyaltyProgramsAsync");
    public Task<SalesOrder?> FindByClientOrderKeyAsync(Guid clientOrderKey, CancellationToken cancellationToken) => throw new InvalidOperationException("Unexpected order-store operation: FindByClientOrderKeyAsync");
    public Task<OrderRetailerContext?> FindLinkedRetailerContextAsync(Guid userId, Guid retailerId, CancellationToken cancellationToken) => throw new InvalidOperationException("Unexpected order-store operation: FindLinkedRetailerContextAsync");
    public Task<OrderRetailerContext?> FindAnyRetailerContextAsync(Guid retailerId, CancellationToken cancellationToken) => throw new InvalidOperationException("Unexpected order-store operation: FindAnyRetailerContextAsync");
    public Task<OrderRetailerContext?> FindRetailerContextAsync(Guid salesUserId, Guid retailerId, CancellationToken cancellationToken) => throw new InvalidOperationException("Unexpected order-store operation: FindRetailerContextAsync");
    public Task<Product?> FindPublishedProductAsync(Guid productId, CancellationToken cancellationToken) => throw new InvalidOperationException("Unexpected order-store operation: FindPublishedProductAsync");
    public Task<IReadOnlyCollection<OrderInventoryCandidate>> ListCandidatesAsync(Guid productId, CancellationToken cancellationToken) => throw new InvalidOperationException("Unexpected order-store operation: ListCandidatesAsync");
    public Task<MapLocation?> FindRetailerLocationAsync(Guid retailerId, CancellationToken cancellationToken) => throw new InvalidOperationException("Unexpected order-store operation: FindRetailerLocationAsync");
    public Task<OrderMlorSnapshot?> ResolveMlorAsync(
        Guid retailerId, Guid productId, DateTimeOffset at, CancellationToken cancellationToken) => throw new InvalidOperationException("Unexpected order-store operation: ResolveMlorAsync");
    public Task<string> NextOrderCodeAsync(CancellationToken cancellationToken) => throw new InvalidOperationException("Unexpected order-store operation: NextOrderCodeAsync");
    public Task<OrderView?> FindAsync(Guid orderId, bool forUpdate, CancellationToken cancellationToken) => throw new InvalidOperationException("Unexpected order-store operation: FindAsync");
    public Task<OrderView?> FindByCodeAsync(string orderCode, bool forUpdate, CancellationToken cancellationToken) => throw new InvalidOperationException("Unexpected order-store operation: FindByCodeAsync");
    public Task<(IReadOnlyCollection<OrderView> Items, int TotalCount)> ListAsync(
        Guid actorUserId, string actorRole, OrderListQuery query, CancellationToken cancellationToken) => throw new InvalidOperationException("Unexpected order-store operation: ListAsync");
    public Task<bool> CanViewAsync(OrderView order, Guid actorUserId, string actorRole, CancellationToken cancellationToken) => throw new InvalidOperationException("Unexpected order-store operation: CanViewAsync");
    public void AddOrder(SalesOrder order) => throw new InvalidOperationException("Unexpected order-store operation: AddOrder");
    public void AddLine(SalesOrderLine line) => throw new InvalidOperationException("Unexpected order-store operation: AddLine");
    public void AddAllocation(AllocationEntity allocation) => throw new InvalidOperationException("Unexpected order-store operation: AddAllocation");
    public void AddPromotion(OrderPromotion promotion) => throw new InvalidOperationException("Unexpected order-store operation: AddPromotion");
    public void AddHistory(OrderStatusHistory history) => throw new InvalidOperationException("Unexpected order-store operation: AddHistory");
    public void AddAuditLog(AuditLog auditLog) => throw new InvalidOperationException("Unexpected order-store operation: AddAuditLog");
    public Task SaveChangesAsync(CancellationToken cancellationToken) => throw new InvalidOperationException("Unexpected order-store operation: SaveChangesAsync");
    public Task ExecuteInTransactionAsync(
        Func<CancellationToken, Task> operation,
        CancellationToken cancellationToken) => throw new InvalidOperationException("Unexpected order-store operation: ExecuteInTransactionAsync");
    public void ClearTracking() => throw new InvalidOperationException("Unexpected order-store operation: ClearTracking");
    public Task LockOrderAsync(Guid orderId, CancellationToken ct) => throw new InvalidOperationException("Unexpected order-store operation: LockOrderAsync");
    public Task<AuditLog?> FindShortageRevisionAsync(Guid orderId, Guid revisionKey, CancellationToken ct) => throw new InvalidOperationException("Unexpected order-store operation: FindShortageRevisionAsync");
    public Task ReplaceUnallocatedLinesAsync(Guid orderId, CancellationToken ct) => throw new InvalidOperationException("Unexpected order-store operation: ReplaceUnallocatedLinesAsync");
}
