using FSCM.Application.Features.Orders;
using FSCM.Domain.Entities;

namespace FSCM.UnitTests.Orders;

internal sealed class PurchaseGateFixture : IDisposable
{
    internal static readonly DateTimeOffset Now = new(2027, 1, 11, 3, 0, 0, TimeSpan.Zero);
    internal static readonly Guid OrderId = Guid.Parse("bd000000-0000-0000-0000-000000000001");
    internal static readonly Guid QuoteId = Guid.Parse("bd000000-0000-0000-0000-000000000002");
    internal static readonly Guid Actor = Guid.Parse("bd000000-0000-0000-0000-000000000003");
    internal static readonly Guid WarehouseId = Guid.Parse("bd000000-0000-0000-0000-000000000004");
    internal static readonly Guid AllocationId = Guid.Parse("bd000000-0000-0000-0000-000000000005");
    internal static readonly Guid BatchId = Guid.Parse("bd000000-0000-0000-0000-000000000006");
    internal static readonly Guid LineId = Guid.Parse("bd000000-0000-0000-0000-000000000007");
    private readonly CancellationTokenSource cancellation = new();
    internal CancellationToken Token => cancellation.Token;
    internal PurchaseGateCaseStore Store { get; } = new();
    internal PurchaseOrderGateService Service => new(Store, new Clock());
    internal SalesOrder Order => Store.View!.Order;
    internal SalesOrderQuote Quote => Store.View!.Quote;
    internal PurchaseGateFixture()
    {
        var order = new SalesOrder { Id = OrderId, OrderCode = "DH-0000000001", Status = "PaymentPending", Version = 4, PaymentMethod = "Prepaid", SubtotalAmount = 500, FinalAmount = 500, UpdatedAt = Now.AddHours(-1), AcceptedAt = Now.AddHours(-1) };
        var quote = new SalesOrderQuote { Id = QuoteId, SalesOrderId = OrderId, RevisionNumber = 2, Status = "Accepted", TotalAmount = 500, AcceptedByUserId = Actor, AcceptedAt = Now.AddHours(-1), IssuedAt = Now.AddHours(-2), ExpiresAt = Now.AddHours(1), Version = 3, UpdatedAt = Now.AddHours(-1) };
        var payment = new Payment { Id = Guid.Parse("bd000000-0000-0000-0000-000000000008"), SalesOrderId = OrderId, Method = "Prepaid", Status = "Paid", Amount = 500, AdjustedAmount = 500, ConfirmedAmount = 500, FinalApprovedAt = Now.AddHours(-1), FinalApprovalReference = QuoteId.ToString("N"), Version = 2 };
        var allocation = new FSCM.Domain.Entities.Allocation { Id = AllocationId, SalesOrderLineId = LineId, WarehouseId = WarehouseId, BatchId = BatchId, AllocatedQuantity = 5, AllocationSequence = 1, Status = "Reserved", UnitPrice = 100, GrossAmount = 500, NetAmount = 500 };
        Store.View = new(order, quote, payment, null, [allocation], new Dictionary<Guid, string> { [WarehouseId] = "WH01" });
    }
    internal Task Convert() => Service.TryCreateAsync(OrderId, Token);
    internal void Converted(string method = "Prepaid", string from = "PaymentPending", int warehouseCount = 1, Guid? executionId = null)
    {
        Assert.Equal("ConvertedToPo", Order.Status); Assert.Equal(5, Order.Version); Assert.Equal(Now, Order.UpdatedAt); Assert.Equal(4, Quote.Version); Assert.Equal(Now, Quote.UpdatedAt);
        var po = Store.AddedPurchaseOrders.SingleOrDefault() ?? Store.View!.PurchaseOrder!; Assert.Equal(po.Id, Quote.PurchaseOrderId); Assert.Equal("Issued", po.Status); Assert.Equal(method, po.PaymentMethod);
        Assert.Equal(warehouseCount, Store.PickingLists.Count); Assert.All(Store.PickingLists, list => { Assert.NotEqual(Guid.Empty, list.Id); Assert.Equal(po.Id, list.PurchaseOrderId); Assert.Equal(executionId, list.ExecutionOrderId); Assert.Equal("Pending", list.Status); Assert.Equal(1, list.Version); Assert.Equal(Now, list.CreatedAt); Assert.Equal(Now, list.UpdatedAt); Assert.Null(list.AssignedToUserId); Assert.Null(list.StartedAt); Assert.Null(list.ConfirmedAt); });
        var listOne = Store.PickingLists.Single(l => l.WarehouseId == WarehouseId); Assert.Equal("PK-DH-0000000001-WH01", listOne.PickingCode); var item = Store.PickingItems.Single(i => i.AllocationId == AllocationId); Assert.Equal(listOne.Id, item.PickingListId); Assert.Equal(BatchId, item.SourceBatchId); Assert.Equal(5m, item.RequestedQuantity); Assert.Equal(0m, item.PickedQuantity); Assert.Equal("Pending", item.Status);
        var history = Assert.Single(Store.History); Assert.Equal(OrderId, history.SalesOrderId); Assert.Equal(from, history.FromStatus); Assert.Equal("ConvertedToPo", history.ToStatus); Assert.Equal(Actor, history.ChangedByUserId); Assert.Equal(Now, history.ChangedAt); Assert.Equal(method == "Credit" ? "Retailer accepted quotation with approved credit" : "Prepaid quotation was paid in full", history.Reason);
        Assert.Equal(1, Store.Saves); Assert.Equal(1, Store.Transactions); Assert.Equal(1, Store.Clears); Tokens();
    }
    internal void NoWrites(bool completed = false)
    { Assert.Equal(0, Store.Saves); Assert.Equal(1, Store.Transactions); Assert.Equal(completed ? 1 : 0, Store.Clears); Assert.Empty(Store.AddedPurchaseOrders); Assert.Empty(Store.PickingLists); Assert.Empty(Store.PickingItems); Assert.Empty(Store.History); Tokens(); }
    internal void Tokens() => Assert.All(Store.Calls, c => Assert.Equal(Token, c.Token));
    internal async Task Error(string message)
    { var error = await Assert.ThrowsAsync<InvalidOperationException>(() => Convert()); Assert.Equal(message, error.Message); NoWrites(); }
    public void Dispose() => cancellation.Dispose();
    private sealed class Clock : TimeProvider { public override DateTimeOffset GetUtcNow() => Now; }
}

internal sealed class PurchaseGateCaseStore : IPurchaseOrderGateStore
{
    internal PurchaseOrderGateView? View;
    internal List<PurchaseOrder> AddedPurchaseOrders { get; } = [];
    internal List<PickingList> PickingLists { get; } = [];
    internal List<PickingItem> PickingItems { get; } = [];
    internal List<OrderStatusHistory> History { get; } = [];
    internal List<(string Method, object? Argument, CancellationToken Token)> Calls { get; } = [];
    internal int Saves, Transactions, Clears;
    public Task<PurchaseOrderGateView?> LoadForUpdateAsync(Guid id, CancellationToken ct)
    { Calls.Add((nameof(LoadForUpdateAsync), id, ct)); return Task.FromResult(View?.Order.Id == id ? View : null); }
    public void AddPurchaseOrder(PurchaseOrder po) { AddedPurchaseOrders.Add(po); View = View! with { PurchaseOrder = po }; }
    public void AddPickingList(PickingList list) => PickingLists.Add(list);
    public void AddPickingItem(PickingItem item) => PickingItems.Add(item);
    public void AddHistory(OrderStatusHistory history) => History.Add(history);
    public Task SaveChangesAsync(CancellationToken ct) { Saves++; Calls.Add((nameof(SaveChangesAsync), null, ct)); return Task.CompletedTask; }
    public async Task ExecuteInTransactionAsync(Func<CancellationToken, Task> operation, CancellationToken ct)
    { Transactions++; Calls.Add((nameof(ExecuteInTransactionAsync), null, ct)); await operation(ct); }
    public void ClearTracking() => Clears++;
}
