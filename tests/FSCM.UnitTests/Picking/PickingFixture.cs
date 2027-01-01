using FSCM.Application.Features.Picking;
using FSCM.Application.Features.Orders;
using FSCM.Domain.Authorization;
using FSCM.Domain.Entities;

namespace FSCM.UnitTests.Picking;

internal sealed class PickingFixture : IDisposable
{
    internal static readonly DateTimeOffset Now = new(2027, 1, 11, 3, 0, 0, TimeSpan.Zero);
    internal static readonly DateOnly Today = new(2027, 1, 11);
    internal static readonly Guid Id = Guid.Parse("b8000000-0000-0000-0000-000000000001");
    internal static readonly Guid Actor = Guid.Parse("b8000000-0000-0000-0000-000000000002");
    internal static readonly Guid WarehouseId = Guid.Parse("b8000000-0000-0000-0000-000000000003");
    internal static readonly Guid OrderId = Guid.Parse("b8000000-0000-0000-0000-000000000004");
    internal static readonly Guid BatchId = Guid.Parse("b8000000-0000-0000-0000-000000000005");
    internal static readonly Guid LineId = Guid.Parse("b8000000-0000-0000-0000-000000000006");
    internal static readonly Guid AllocationId = Guid.Parse("b8000000-0000-0000-0000-000000000007");
    internal static readonly Guid ProductId = Guid.Parse("b8000000-0000-0000-0000-000000000008");
    internal static readonly Guid LabelId = Guid.Parse("b8000000-0000-0000-0000-000000000009");
    private readonly CancellationTokenSource cancellation = new();
    internal CancellationToken Token => cancellation.Token;
    internal PickingCaseStore Store { get; } = new();
    internal CurrentPickingService Service => new(Store, new Clock());
    internal PickingList Row => Store.View!.List;
    internal PickingItem Item => Store.View!.Items.Single().Item;
    internal SalesOrder Order => Store.View!.Order;
    internal PickingFixture()
    {
        var list = new PickingList { Id = Id, PickingCode = "PK-0001", ExecutionOrderId = OrderId, PurchaseOrderId = Guid.Parse("b8000000-0000-0000-0000-000000000010"), WarehouseId = WarehouseId, Status = "Pending", Version = 1, CreatedAt = Now.AddHours(-2), UpdatedAt = Now.AddHours(-1) };
        var order = new SalesOrder { Id = OrderId, OrderCode = "DH-0000000001", Status = OrderStatuses.ConvertedToPo, Version = 2, RetailerCodeSnapshot = "10005000", RetailerNameSnapshot = "Corner shop", CreatedAt = Now.AddDays(-1), UpdatedAt = Now.AddHours(-1) };
        var line = new SalesOrderLine { Id = LineId, SalesOrderId = OrderId, ProductId = ProductId, SkuSnapshot = "SKU01", ProductNameSnapshot = "Milk", LineNumber = 1, OrderedQuantity = 1, UnitPrice = 100, GrossAmount = 100, NetAmount = 100, MlorSourceScope = "Sku", MlorSourceVersion = 1, MlorMinimumLifeRatio = .25m };
        var allocation = new FSCM.Domain.Entities.Allocation { Id = AllocationId, SalesOrderLineId = LineId, WarehouseId = WarehouseId, BatchId = BatchId, AllocatedQuantity = 1, AllocationSequence = 1, Status = "Reserved", UnitPrice = 100, GrossAmount = 100, NetAmount = 100 };
        var batch = new Batch { Id = BatchId, WarehouseId = WarehouseId, ProductId = ProductId, BatchCode = "B01", ProductionDate = Today.AddDays(-5), ExpirationDate = Today.AddDays(5), ExpiryStatus = "Valid", StockStatus = "InStock", Quantity = 10, Version = 1 };
        var item = new PickingItem { Id = Guid.Parse("b8000000-0000-0000-0000-000000000011"), PickingListId = Id, AllocationId = AllocationId, SourceBatchId = BatchId, RequestedQuantity = 1, Status = "Pending" };
        Store.View = new(list, order, new() { Id = WarehouseId, Code = "WH01", Name = "Warehouse", IsActive = true }, [new(item, allocation, line, batch)], [], new Dictionary<Guid, int> { [BatchId] = 1 });
        Store.Label = new() { Id = LabelId, BatchId = BatchId, CurrentWarehouseId = WarehouseId, CurrentPalletId = Guid.Parse("b8000000-0000-0000-0000-000000000012"), QrCode = "QR01", Quantity = 1, Status = "Available", Version = 2, GeneratedAt = Now.AddDays(-1), UpdatedAt = Now.AddHours(-1) };
        Store.BatchState = new("B01", "Valid", Today.AddDays(5), 10, 1, 0, false);
    }
    internal Task<CurrentPickingResult> Scan(ScanPickingLabelData? data = null) => Service.ScanAsync(" PK-0001 ", data ?? new(" QR01 ", null, 1, 2, []), " scan-01 ", Actor, SystemRoles.WarehouseKeeper, Token);
    internal Task<CurrentPickingResult> Complete(CompleteRunPickingData? data = null) => Service.CompleteAsync(" PK-0001 ", data ?? new(2, null, null), Actor, SystemRoles.WarehouseKeeper, Token);
    internal void Picked()
    { Item.PickedQuantity = Item.RequestedQuantity; Item.Status = "Completed"; Item.ScannedAt = Now.AddMinutes(-10); Item.CompletedAt = Now.AddMinutes(-10); Row.Status = "InProgress"; Row.Version = 2; Row.StartedAt = Now.AddMinutes(-10); Row.AssignedToUserId = Actor; Order.Status = OrderStatuses.Picking; Order.Version = 3; }
    internal async Task Error(Func<Task> action, string code, string message, int transactions = 0)
    { var error = await Assert.ThrowsAsync<PickingOperationException>(action); Assert.Equal(code, error.Code); Assert.Equal(message, error.Message); NoWrites(transactions); }
    internal void NoWrites(int transactions = 0)
    { Assert.Equal(0, Store.Saves); Assert.Equal(transactions, Store.Transactions); Assert.Equal(0, Store.Clears); Assert.Empty(Store.Events); Assert.Empty(Store.History); Assert.Empty(Store.Shipments); Tokens(); }
    internal void Tokens() => Assert.All(Store.Calls, c => Assert.Equal(Token, c.Token));
    public void Dispose() => cancellation.Dispose();
    private sealed class Clock : TimeProvider { public override DateTimeOffset GetUtcNow() => Now; }
}

internal sealed partial class PickingCaseStore
{
    internal PickingView? View;
    internal BatchQrLabel? Label;
    internal BatchPickState? BatchState;
    internal bool Accessible = true;
    internal bool DocumentControlled;
    internal List<QrLabelEvent> Events { get; } = [];
    internal List<QrLabelEvent> ExistingEvents { get; } = [];
    internal List<OrderStatusHistory> History { get; } = [];
    internal List<Shipment> Shipments { get; } = [];
    internal List<(string Method, object? Argument, CancellationToken Token)> Calls { get; } = [];
    internal string? FailingMethod;
    internal Exception? Failure;
    internal int Saves, Transactions, Clears;
    private void Call(string method, object? argument, CancellationToken ct)
    { Calls.Add((method, argument, ct)); if (method == FailingMethod) throw Failure ?? new IOException("picking store failed"); }
    public Task<bool> CanAccessWarehouseAsync(Guid userId, string role, Guid warehouseId, CancellationToken ct)
    { Call(nameof(CanAccessWarehouseAsync), (userId, role, warehouseId), ct); return Task.FromResult(role is SystemRoles.Admin or SystemRoles.Operator || Accessible && warehouseId == PickingFixture.WarehouseId); }
    public Task<bool> IsDocumentControlledAsync(Guid id, CancellationToken ct)
    { Call(nameof(IsDocumentControlledAsync), id, ct); return Task.FromResult(DocumentControlled); }
    public Task<PickingView?> FindAsync(string code, bool forUpdate, CancellationToken ct)
    { Call(nameof(FindAsync), (code, forUpdate), ct); return Task.FromResult(View?.List.PickingCode == code ? View : null); }
    public Task<IReadOnlyCollection<PickingView>> ListAsync(Guid actor, string role, Guid? warehouse, string? status, CancellationToken ct)
    {
        Call(nameof(ListAsync), (actor, role, warehouse, status), ct);
        return Task.FromResult<IReadOnlyCollection<PickingView>>(View is not null && (!warehouse.HasValue || View.List.WarehouseId == warehouse) && (string.IsNullOrWhiteSpace(status) || View.List.Status == status) && (role is SystemRoles.Admin or SystemRoles.Operator || Accessible) ? [View] : []);
    }
    public Task<QrLabelEvent?> FindOperationAsync(string key, CancellationToken ct)
    { Call(nameof(FindOperationAsync), key, ct); return Task.FromResult(ExistingEvents.Concat(Events).SingleOrDefault(e => e.OperationKey == key)); }
    public Task<BatchQrLabel?> FindLabelForUpdateAsync(string code, CancellationToken ct)
    { Call(nameof(FindLabelForUpdateAsync), code, ct); return Task.FromResult(Label?.QrCode == code ? Label : null); }
    public Task<BatchQrLabel?> FindLabelByIdAsync(Guid id, CancellationToken ct)
    { Call(nameof(FindLabelByIdAsync), id, ct); return Task.FromResult(Label?.Id == id ? Label : null); }
    public Task<BatchPickState?> FindBatchPickStateAsync(Guid id, CancellationToken ct)
    { Call(nameof(FindBatchPickStateAsync), id, ct); return Task.FromResult(View?.Items.Any(i => i.Batch.Id == id) == true ? BatchState : null); }
    public Task<string> NextShipmentCodeAsync(CancellationToken ct)
    { Call(nameof(NextShipmentCodeAsync), null, ct); return Task.FromResult("SHIP-001000"); }
    public Task<bool> ShipmentExistsAsync(Guid orderId, Guid warehouseId, CancellationToken ct)
    { Call(nameof(ShipmentExistsAsync), (orderId, warehouseId), ct); return Task.FromResult(Shipments.Any(s => s.SalesOrderId == orderId && s.WarehouseId == warehouseId)); }
    public void AddLabelEvent(QrLabelEvent item)
    { Events.Add(item); View = View! with { Scans = View.Scans.Append(new(item, Label!.QrCode, Label.QrCode)).ToArray() }; }
    public void AddOrderHistory(OrderStatusHistory item) => History.Add(item);
    public void AddShipment(Shipment item) => Shipments.Add(item);
    public Task SaveChangesAsync(CancellationToken ct) { Call(nameof(SaveChangesAsync), null, ct); Saves++; return Task.CompletedTask; }
    public async Task ExecuteInTransactionAsync(Func<CancellationToken, Task> operation, CancellationToken ct)
    { Call(nameof(ExecuteInTransactionAsync), null, ct); Transactions++; await operation(ct); }
    public void ClearTracking() => Clears++;
}
