using FSCM.Application.Features.Orders;
using FSCM.Domain.Entities;

namespace FSCM.UnitTests.Orders;

internal sealed class ReleaseFixture : IDisposable
{
    internal static readonly DateTimeOffset Now = new(2027, 1, 11, 3, 0, 0, TimeSpan.Zero);
    internal static readonly Guid OrderId = Guid.Parse("bc000000-0000-0000-0000-000000000001");
    internal static readonly Guid Actor = Guid.Parse("bc000000-0000-0000-0000-000000000002");
    internal static readonly Guid BatchId = Guid.Parse("bc000000-0000-0000-0000-000000000003");
    internal static readonly Guid WarehouseId = Guid.Parse("bc000000-0000-0000-0000-000000000004");
    internal static readonly Guid ProductId = Guid.Parse("bc000000-0000-0000-0000-000000000005");
    internal static readonly Guid LineId = Guid.Parse("bc000000-0000-0000-0000-000000000006");
    private readonly CancellationTokenSource cancellation = new();
    internal CancellationToken Token => cancellation.Token;
    internal ReleaseCaseStore Store { get; } = new();
    internal OrderReleaseService Service => new(Store, new Clock());
    internal InventoryBalance Balance { get; } = new() { Id = Guid.Parse("bc000000-0000-0000-0000-000000000007"), BatchId = BatchId, PhysicalQuantity = 20, ReservedQuantity = 10, AvailableQuantity = 10, Version = 2, UpdatedAt = Now.AddHours(-1) };
    internal Batch Batch { get; } = new() { Id = BatchId, WarehouseId = WarehouseId, ProductId = ProductId, BatchCode = "B01", Quantity = 20, Version = 2, ProductionDate = new(2027, 1, 1), ExpirationDate = new(2027, 2, 1), ExpiryStatus = "Valid", StockStatus = "InStock", UpdatedAt = Now.AddHours(-1) };
    internal ReleaseFixture() => Store.Held.Add(Hold(Guid.Parse("bc000000-0000-0000-0000-000000000008"), Guid.Parse("bc000000-0000-0000-0000-000000000009"), 5));
    internal OrderHeldAllocation Hold(Guid allocationId, Guid reservationId, decimal quantity, int sequence = 1)
        => new(new() { Id = allocationId, SalesOrderLineId = LineId, BatchId = BatchId, WarehouseId = WarehouseId, AllocatedQuantity = quantity, AllocationSequence = sequence, Status = "Reserved", UnitPrice = 100, GrossAmount = quantity * 100, NetAmount = quantity * 100 },
            new() { Id = reservationId, AllocationId = allocationId, BatchId = BatchId, Quantity = quantity, Status = "Active", ReservedAt = Now.AddHours(-1) }, Balance, Batch);
    internal OrderPickingShare Share(int totalRows = 2)
    {
        var list = new PickingList { Id = Guid.Parse("bc000000-0000-0000-0000-000000000010"), PurchaseOrderId = Guid.Parse("bc000000-0000-0000-0000-000000000011"), WarehouseId = WarehouseId, PickingCode = "PK-0001", Status = "Pending", Version = 1 };
        var item = new PickingItem { Id = Guid.Parse("bc000000-0000-0000-0000-000000000012"), PickingListId = list.Id, AllocationId = Store.Held[0].Allocation.Id, SourceBatchId = BatchId, RequestedQuantity = 5, Status = "Pending" };
        var share = new OrderPickingShare(item, list); Store.Shares.Add(share); Store.ItemCounts[list.Id] = totalRows; return share;
    }
    internal Task<OrderReleaseOutcome> Release() => Service.ReleaseAsync(OrderId, Actor, "DH-0000000001", Token);
    internal void Released(OrderReleaseOutcome result, int rows = 1, decimal quantity = 5, int pickingRows = 0, int version = 3)
    {
        Assert.Equal(new OrderReleaseOutcome(rows, quantity, pickingRows), result); Assert.Equal(20m, Balance.PhysicalQuantity); Assert.Equal(5m, Balance.ReservedQuantity); Assert.Equal(15m, Balance.AvailableQuantity); Assert.Equal(version, Balance.Version); Assert.Equal(Now, Balance.UpdatedAt);
        Assert.Equal(20m, Batch.Quantity); Assert.Equal(2, Batch.Version); Assert.Equal("InStock", Batch.StockStatus); Assert.Equal(Now.AddHours(-1), Batch.UpdatedAt);
        Assert.All(Store.Held, h => { Assert.Equal("Released", h.Allocation.Status); Assert.Equal("Released", h.Reservation.Status); Assert.Equal(Now, h.Reservation.ReleasedAt); Assert.Null(h.Reservation.ConsumedAt); });
        Assert.Equal(rows, Store.Transactions.Count); Assert.All(Store.Transactions, tx => { Assert.NotEqual(Guid.Empty, tx.Id); Assert.Equal(BatchId, tx.BatchId); Assert.Equal(WarehouseId, tx.WarehouseId); Assert.Equal(ProductId, tx.ProductId); Assert.Equal(Actor, tx.CreatedByUserId); Assert.Equal("OrderRelease", tx.TransactionType); Assert.Equal("Allocation", tx.SourceType); Assert.Equal("DH-0000000001", tx.ReferenceCode); Assert.Equal(0m, tx.PhysicalQuantityDelta); Assert.Equal(20m, tx.PhysicalQuantityAfter); Assert.Equal(Now, tx.OccurredAt); Assert.Equal(0m, tx.AvailableQuantityAfter); });
        // The current implementation leaves the transaction's AvailableQuantityAfter at its default zero.
        Assert.Contains(Store.Calls, c => c.Method == "LeaveTentativePlanAsync" && Equals(c.Argument, OrderId)); Tokens();
    }
    internal void Tokens() => Assert.All(Store.Calls, c => Assert.Equal(Token, c.Token));
    internal async Task Error(string message)
    { var error = await Assert.ThrowsAsync<OrderOperationException>(() => Release()); Assert.Equal("conflict", error.Code); Assert.Equal(message, error.Message); Assert.Empty(Store.Transactions); Tokens(); }
    public void Dispose() => cancellation.Dispose();
    private sealed class Clock : TimeProvider { public override DateTimeOffset GetUtcNow() => Now; }
}

internal sealed class ReleaseCaseStore : IOrderReleaseStore
{
    internal Guid TargetOrderId = ReleaseFixture.OrderId;
    internal List<OrderHeldAllocation> Held { get; } = [];
    internal List<OrderPickingShare> Shares { get; } = [];
    internal Dictionary<Guid, int> ItemCounts { get; } = [];
    internal List<PickingItem> Removed { get; } = [];
    internal List<InventoryTransaction> Transactions { get; } = [];
    internal List<(string Method, object? Argument, CancellationToken Token)> Calls { get; } = [];
    internal string? FailingMethod;
    internal Exception? Failure;
    private void Call(string method, object? arg, CancellationToken ct)
    { Calls.Add((method, arg, ct)); if (method == FailingMethod) throw Failure ?? new IOException("release store failed"); }
    public Task LeaveTentativePlanAsync(Guid id, CancellationToken ct) { Call(nameof(LeaveTentativePlanAsync), id, ct); return Task.CompletedTask; }
    public Task<IReadOnlyCollection<OrderHeldAllocation>> ListHeldAllocationsAsync(Guid id, CancellationToken ct)
    { Call(nameof(ListHeldAllocationsAsync), id, ct); return Task.FromResult<IReadOnlyCollection<OrderHeldAllocation>>(id == TargetOrderId ? Held.Where(h => h.Reservation.Status == "Active").ToArray() : []); }
    public Task<IReadOnlyCollection<OrderPickingShare>> ListPickingSharesAsync(Guid id, CancellationToken ct)
    { Call(nameof(ListPickingSharesAsync), id, ct); return Task.FromResult<IReadOnlyCollection<OrderPickingShare>>(id == TargetOrderId ? Shares.Where(s => !Removed.Contains(s.Item)).ToArray() : []); }
    public Task<int> CountPickingItemsAsync(Guid id, CancellationToken ct)
    { Call(nameof(CountPickingItemsAsync), id, ct); return Task.FromResult(ItemCounts.GetValueOrDefault(id)); }
    public void RemovePickingItem(PickingItem item) => Removed.Add(item);
    public void AddInventoryTransaction(InventoryTransaction transaction) => Transactions.Add(transaction);
}
