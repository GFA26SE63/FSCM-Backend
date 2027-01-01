using FSCM.Application.Features.AllocationRuns;
using FSCM.Application.Features.Inventory;
using FSCM.Domain.Entities;

namespace FSCM.UnitTests.AllocationRuns;

// Dependency double: checks that the service uses one transaction boundary and forwards its token.
// Its rollback is simulated; these assertions are not evidence of PostgreSQL isolation/rollback.
internal sealed class ReservationStore : IAllocationRunStore
{
    internal List<ReservableAllocation> Rows { get; } = [];
    internal List<Reservation> Reservations { get; } = [];
    internal List<InventoryTransaction> Ledger { get; } = [];
    internal Queue<Exception> SaveFailures { get; } = new();
    internal List<(Guid Version, CancellationToken Token)> Reads { get; } = [];
    internal List<CancellationToken> TransactionTokens { get; } = [];
    internal List<CancellationToken> OuterTokens { get; } = [];
    internal List<CancellationToken> SaveTokens { get; } = [];
    internal int Transactions { get; private set; }
    internal int Rollbacks { get; private set; }
    internal int Saves { get; private set; }
    internal int Clears { get; private set; }
    internal int ReservationWrites { get; private set; }
    private bool inTransaction;

    public Task<IReadOnlyCollection<ReservableAllocation>> ListReservableAsync(Guid planVersionId, CancellationToken cancellationToken)
    {
        Assert.True(inTransaction);
        Reads.Add((planVersionId, cancellationToken));
        cancellationToken.ThrowIfCancellationRequested();
        return Task.FromResult<IReadOnlyCollection<ReservableAllocation>>(Rows.Select(row => row with
        {
            AlreadyReserved = row.AlreadyReserved || Reservations.Any(r => r.AllocationRunAllocationId == row.Allocation.Id && r.Status == ReservationStatuses.Active)
        }).ToArray());
    }

    public void AddReservation(Reservation reservation)
    {
        Assert.True(inTransaction);
        ReservationWrites++;
        Reservations.Add(reservation);
    }

    public void AddInventoryTransaction(InventoryTransaction transaction)
    {
        Assert.True(inTransaction);
        Ledger.Add(transaction);
    }

    public Task SaveChangesAsync(CancellationToken cancellationToken)
    {
        Assert.True(inTransaction);
        Saves++;
        SaveTokens.Add(cancellationToken);
        cancellationToken.ThrowIfCancellationRequested();
        if (SaveFailures.TryDequeue(out var failure)) throw failure;
        return Task.CompletedTask;
    }

    public async Task ExecuteInTransactionAsync(Func<CancellationToken, Task> action, CancellationToken cancellationToken)
    {
        Transactions++;
        OuterTokens.Add(cancellationToken);
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        TransactionTokens.Add(linked.Token);
        var balances = Rows.Select(r => r.Balance).Distinct().Select(b =>
            (Row: b, Physical: b.PhysicalQuantity, Reserved: b.ReservedQuantity, Available: b.AvailableQuantity, b.Version, b.UpdatedAt)).ToArray();
        int reservations = Reservations.Count, ledger = Ledger.Count;
        inTransaction = true;
        try { await action(linked.Token); }
        catch
        {
            Rollbacks++;
            foreach (var saved in balances)
            {
                saved.Row.PhysicalQuantity = saved.Physical;
                saved.Row.ReservedQuantity = saved.Reserved;
                saved.Row.AvailableQuantity = saved.Available;
                saved.Row.Version = saved.Version;
                saved.Row.UpdatedAt = saved.UpdatedAt;
            }
            Reservations.RemoveRange(reservations, Reservations.Count - reservations);
            Ledger.RemoveRange(ledger, Ledger.Count - ledger);
            throw;
        }
        finally { inTransaction = false; }
    }

    public void ClearTracking() { Assert.False(inTransaction); Clears++; }

    public Task<AllocationRun?> FindByBusinessDateAsync(DateOnly businessDate, CancellationToken cancellationToken) =>
        throw new InvalidOperationException("Unexpected reservation dependency call: FindByBusinessDateAsync.");
    public Task<AllocationRunView?> FindViewAsync(Guid runId, CancellationToken cancellationToken) =>
        throw new InvalidOperationException("Unexpected reservation dependency call: FindViewAsync.");
    public Task<AllocationRunView?> FindViewForUpdateAsync(Guid runId, CancellationToken cancellationToken) =>
        throw new InvalidOperationException("Unexpected reservation dependency call: FindViewForUpdateAsync.");
    public Task<AllocationRunView?> FindViewByBusinessDateAsync(DateOnly businessDate, CancellationToken cancellationToken) =>
        throw new InvalidOperationException("Unexpected reservation dependency call: FindViewByBusinessDateAsync.");
    public Task<IReadOnlyCollection<EligibleOrderView>> ListEligibleOrdersAsync(
        DateTimeOffset cutoffAt, CancellationToken cancellationToken) =>
        throw new InvalidOperationException("Unexpected reservation dependency call: ListEligibleOrdersAsync.");
    public Task<IReadOnlyCollection<AvailableBatchView>> ListAvailableStockAsync(
        IReadOnlyCollection<Guid> productIds, DateOnly businessDate, CancellationToken cancellationToken) =>
        throw new InvalidOperationException("Unexpected reservation dependency call: ListAvailableStockAsync.");
    public Task<IReadOnlyDictionary<(Guid RetailerId, Guid ProductId), (decimal Ratio, string Source)>> ResolveMlorAsync(
        IReadOnlyCollection<(Guid RetailerId, Guid ProductId)> pairs, CancellationToken cancellationToken) =>
        throw new InvalidOperationException("Unexpected reservation dependency call: ResolveMlorAsync.");
    public Task<IReadOnlyCollection<PlannerBatch>> ListPlannerBatchesAsync(Guid runId, CancellationToken cancellationToken) =>
        throw new InvalidOperationException("Unexpected reservation dependency call: ListPlannerBatchesAsync.");
    public Task<IReadOnlyDictionary<(Guid WarehouseId, Guid RetailerId), decimal>> ListDistancesAsync(
        IReadOnlyCollection<Guid> warehouseIds,
        IReadOnlyCollection<Guid> retailerIds,
        CancellationToken cancellationToken) =>
        throw new InvalidOperationException("Unexpected reservation dependency call: ListDistancesAsync.");
    public Task<IReadOnlyDictionary<Guid, Guid>> ListProductCategoriesAsync(
        IReadOnlyCollection<Guid> productIds, CancellationToken cancellationToken) =>
        throw new InvalidOperationException("Unexpected reservation dependency call: ListProductCategoriesAsync.");
    public Task<IReadOnlyDictionary<Guid, DateTimeOffset>> ListBatchExpiryAsync(
        IReadOnlyCollection<Guid> batchIds, CancellationToken cancellationToken) =>
        throw new InvalidOperationException("Unexpected reservation dependency call: ListBatchExpiryAsync.");
    public void AddAllocations(IEnumerable<AllocationRunAllocation> allocations) =>
        throw new InvalidOperationException("Unexpected reservation dependency call: AddAllocations.");
    public void AddPlanVersion(AllocationPlanVersion version) =>
        throw new InvalidOperationException("Unexpected reservation dependency call: AddPlanVersion.");
    public void AddPlanPrices(IEnumerable<AllocationPlanPrice> prices) =>
        throw new InvalidOperationException("Unexpected reservation dependency call: AddPlanPrices.");
    public Task<int> MaxPlanVersionNumberAsync(Guid runId, CancellationToken cancellationToken) =>
        throw new InvalidOperationException("Unexpected reservation dependency call: MaxPlanVersionNumberAsync.");
    public Task<AllocationPlanVersion?> FindLivePlanVersionAsync(Guid runId, CancellationToken cancellationToken) =>
        throw new InvalidOperationException("Unexpected reservation dependency call: FindLivePlanVersionAsync.");
    public Task<AllocationPlanVersion?> FindPlanVersionForUpdateAsync(Guid versionId, CancellationToken cancellationToken) =>
        throw new InvalidOperationException("Unexpected reservation dependency call: FindPlanVersionForUpdateAsync.");
    public Task<AllocationPlanVersionView?> FindPlanVersionViewAsync(Guid versionId, CancellationToken cancellationToken) =>
        throw new InvalidOperationException("Unexpected reservation dependency call: FindPlanVersionViewAsync.");
    public Task<IReadOnlyCollection<AllocationPlanVersionView>> ListPlanVersionsAsync(
        Guid runId, CancellationToken cancellationToken) =>
        throw new InvalidOperationException("Unexpected reservation dependency call: ListPlanVersionsAsync.");
    public Task<AllocationRun?> FindRunForUpdateAsync(Guid runId, CancellationToken cancellationToken) =>
        throw new InvalidOperationException("Unexpected reservation dependency call: FindRunForUpdateAsync.");
    public Task<AllocationPlanVersion?> FindApprovedPlanVersionAsync(Guid runId, CancellationToken cancellationToken) =>
        throw new InvalidOperationException("Unexpected reservation dependency call: FindApprovedPlanVersionAsync.");
    public Task<IReadOnlyCollection<PickableAllocation>> ListPickableAsync(
        Guid planVersionId, CancellationToken cancellationToken) =>
        throw new InvalidOperationException("Unexpected reservation dependency call: ListPickableAsync.");
    public Task<IReadOnlyCollection<RunPickingListView>> ListRunPickingListsAsync(
        Guid runId, CancellationToken cancellationToken) =>
        throw new InvalidOperationException("Unexpected reservation dependency call: ListRunPickingListsAsync.");
    public Task<IReadOnlyCollection<RunPickingListView>> ListRunPickingListsForWarehouseAsync(
        Guid warehouseId, CancellationToken cancellationToken) =>
        throw new InvalidOperationException("Unexpected reservation dependency call: ListRunPickingListsForWarehouseAsync.");
    public Task<RunPickingListView?> FindRunPickingListAsync(Guid pickingListId, CancellationToken cancellationToken) =>
        throw new InvalidOperationException("Unexpected reservation dependency call: FindRunPickingListAsync.");
    public Task<OrderRunResultView?> FindOrderRunResultAsync(Guid salesOrderId, CancellationToken cancellationToken) =>
        throw new InvalidOperationException("Unexpected reservation dependency call: FindOrderRunResultAsync.");
    public Task<OrderPriceView?> FindOrderPriceAsync(Guid salesOrderId, CancellationToken cancellationToken) =>
        throw new InvalidOperationException("Unexpected reservation dependency call: FindOrderPriceAsync.");
    public Task<AllocationOrderTraceView?> FindOrderTraceAsync(Guid salesOrderId, CancellationToken cancellationToken) =>
        throw new InvalidOperationException("Unexpected reservation dependency call: FindOrderTraceAsync.");
    public Task<Guid?> FindOrderIdForLineAsync(Guid salesOrderLineId, CancellationToken cancellationToken) =>
        throw new InvalidOperationException("Unexpected reservation dependency call: FindOrderIdForLineAsync.");
    public void AddLineTraces(IEnumerable<AllocationLineTrace> traces) =>
        throw new InvalidOperationException("Unexpected reservation dependency call: AddLineTraces.");
    public void AddTraceCandidates(IEnumerable<AllocationTraceCandidate> candidates) =>
        throw new InvalidOperationException("Unexpected reservation dependency call: AddTraceCandidates.");
    public void AddTraceScores(IEnumerable<AllocationTraceScore> scores) =>
        throw new InvalidOperationException("Unexpected reservation dependency call: AddTraceScores.");
    public void AddRunPickingLists(IEnumerable<RunPickingList> lists) =>
        throw new InvalidOperationException("Unexpected reservation dependency call: AddRunPickingLists.");
    public void AddRunPickingGathers(IEnumerable<RunPickingGather> gathers) =>
        throw new InvalidOperationException("Unexpected reservation dependency call: AddRunPickingGathers.");
    public void AddRunPickingSplits(IEnumerable<RunPickingSplit> splits) =>
        throw new InvalidOperationException("Unexpected reservation dependency call: AddRunPickingSplits.");
    public void AddAuditLog(AuditLog auditLog) =>
        throw new InvalidOperationException("Unexpected reservation dependency call: AddAuditLog.");
    public Task<AllocationSettings> GetSettingsAsync(CancellationToken cancellationToken) =>
        throw new InvalidOperationException("Unexpected reservation dependency call: GetSettingsAsync.");
    public Task<string> NextRunCodeAsync(DateOnly businessDate, CancellationToken cancellationToken) =>
        throw new InvalidOperationException("Unexpected reservation dependency call: NextRunCodeAsync.");
    public void AddRun(AllocationRun run) =>
        throw new InvalidOperationException("Unexpected reservation dependency call: AddRun.");
    public void AddOrders(IEnumerable<AllocationRunOrder> orders) =>
        throw new InvalidOperationException("Unexpected reservation dependency call: AddOrders.");
    public void AddLines(IEnumerable<AllocationRunLine> lines) =>
        throw new InvalidOperationException("Unexpected reservation dependency call: AddLines.");
    public void AddPool(IEnumerable<AllocationRunStock> pool) =>
        throw new InvalidOperationException("Unexpected reservation dependency call: AddPool.");
}
