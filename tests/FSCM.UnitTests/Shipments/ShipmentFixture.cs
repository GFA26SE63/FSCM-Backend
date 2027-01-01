using FSCM.Application.Features.Loyalty;
using FSCM.Application.Features.Orders;
using FSCM.Application.Features.Payments;
using FSCM.Application.Features.Shipments;
using FSCM.Domain.Authorization;
using FSCM.Domain.Entities;

namespace FSCM.UnitTests.Shipments;

internal sealed class ShipmentFixture : IDisposable
{
    internal static readonly DateTimeOffset Now = new(2027, 1, 11, 3, 0, 0, TimeSpan.Zero);
    internal static readonly Guid Id = Guid.Parse("b3000000-0000-0000-0000-000000000001");
    internal static readonly Guid OrderId = Guid.Parse("b3000000-0000-0000-0000-000000000002");
    internal static readonly Guid Actor = Guid.Parse("b3000000-0000-0000-0000-000000000003");
    internal static readonly Guid WarehouseId = Guid.Parse("b3000000-0000-0000-0000-000000000004");
    internal static readonly Guid LineId = Guid.Parse("b3000000-0000-0000-0000-000000000005");
    internal static readonly Guid ProductId = Guid.Parse("b3000000-0000-0000-0000-000000000006");
    internal static readonly Guid BatchId = Guid.Parse("b3000000-0000-0000-0000-000000000007");
    internal static readonly Guid PickingId = Guid.Parse("b3000000-0000-0000-0000-000000000008");
    private readonly CancellationTokenSource cancellation = new();
    internal CancellationToken Token => cancellation.Token;
    internal ShipmentCaseStore Store { get; } = new();
    internal ShipmentCasePayments Payments { get; } = new();
    internal ShipmentCasePlans Plans { get; } = new();
    internal ShipmentService Service => new(Store, Payments, Plans,
        new OrderCompletionService(new ShipmentUnusedCompletion(), new LoyaltyAccrualService(new ShipmentUnusedAccrual(), new Clock()), new Clock()), new Clock());
    internal Shipment Row { get; } = new() { Id = Id, SalesOrderId = OrderId, WarehouseId = WarehouseId, RunPickingListId = PickingId, PickingListId = PickingId,
        ShipmentCode = "GH-00001000", Status = ShipmentStatuses.Ready, TotalQuantity = 10, ReadyAt = Now.AddHours(-1), Version = 2, CreatedAt = Now.AddHours(-2), UpdatedAt = Now.AddHours(-1) };
    internal SalesOrder Order { get; } = new() { Id = OrderId, OrderCode = "DH-0000000001", CreatedByUserId = Actor, Status = OrderStatuses.Picking, Version = 3,
        RetailerId = Guid.Parse("b3000000-0000-0000-0000-000000000009"), CreatedAt = Now.AddDays(-1), UpdatedAt = Now.AddHours(-1) };
    internal ShipmentFixture()
    {
        Store.View = new(Row, Order, new() { Id = WarehouseId, Code = "WH01", Name = "Warehouse", IsActive = true }, "PICK01",
            [new(LineId, 1, ProductId, "SKU01", "Milk", BatchId, "B01", 10, 100, 1000)]);
        Store.ParentOrder = Order; Store.AccessibleWarehouses.Add(WarehouseId);
    }
    internal Task<ShipmentResult> Read(string role = SystemRoles.Operator) => Service.GetAsync(Id, Actor, role, Token);
    internal Task<ShipmentResult> Flag(string reason = " delayed ", int version = 2) => Service.FlagExceptionAsync(Id, new(reason, version), SystemRoles.Operator, Token);
    internal Task<ShipmentResult> Resolve(string reason = " resolved ", int version = 2) => Service.ResolveExceptionAsync(Id, new(reason, version), Actor, SystemRoles.Operator, Token);
    internal Task<IReadOnlyCollection<ShipmentResult>> List(string? status = null) => Service.ListAsync(Actor, SystemRoles.Operator, null, null, status, Token);
    internal Task<OrderShipmentReadinessResult> Readiness(string role = SystemRoles.Operator) => Service.GetOrderReadinessAsync(OrderId, Actor, role, Token);
    internal Task<RetailerOrderDeliveryResult> Delivery(Guid? order = null) => Service.GetRetailerOrderDeliveryAsync(order ?? OrderId, Actor, SystemRoles.Retailer, Token);
    internal void Payment(string status = PaymentStatuses.PartiallyPaid, decimal confirmed = 400, DateOnly? due = null, string method = OrderPaymentMethods.Credit)
    {
        Order.PaymentMethod = method; Order.SubtotalAmount = 1000; Order.FinalAmount = 1000; Order.FinalPricePendingAllocation = false;
        Payments.Value = new(new() { Id = Guid.NewGuid(), SalesOrderId = OrderId, Method = method, Status = status, Amount = 1000, AdjustedAmount = 900, ConfirmedAmount = confirmed,
            DueDate = due, FinalApprovedAt = Now.AddHours(-2), FinalApprovalReference = "QUOTE01", CreatedAt = Now.AddHours(-2), UpdatedAt = Now.AddHours(-1), Version = 2 },
            Order, new() { Id = Order.RetailerId, Name = "Corner store", Code = "10005000", CreditTermDays = 7 });
    }
    internal DeliveryWarehouseReturnSummary Document(decimal quantity = 2, string kind = "Delivery", string status = "Posted")
    {
        var row = new DeliveryWarehouseReturnSummary(Guid.NewGuid(), Id, "RETURN01", status, quantity, 1, Now.AddMinutes(-10), null, 0, 0, null, kind, quantity);
        Store.Documents.Add(row); return row;
    }
    internal void Exception() { Row.Status = ShipmentStatuses.Exception; Row.ExceptionReason = "Delivery problem"; }
    internal void Receipt()
    {
        Exception(); Row.ReceivedQuantity = 8; Row.ReceivedAt = Now.AddMinutes(-20); Row.IssuedAt = Now.AddHours(-1); Row.DispatchedAt = Now.AddMinutes(-50); Order.Status = OrderStatuses.Delivering;
        var receipt = new ReceiptConfirmation { Id = Guid.NewGuid(), ShipmentId = Id, SalesOrderId = OrderId, Status = "Exception", ConfirmedAt = Now.AddMinutes(-20), Note = "Two missing" };
        Store.View = Store.View! with { Receipt = new(receipt, [new() { Id = Guid.NewGuid(), ReceiptConfirmationId = receipt.Id, SalesOrderLineId = LineId, BatchId = BatchId, ExpectedQuantity = 10, ReceivedQuantity = 8, MissingQuantity = 2 }], ["QR01"]),
            Lines = Store.View.Lines.Select(line => line with { ReceivedQuantity = 8, DamagedQuantity = 0, MissingQuantity = 2 }).ToArray() };
        Store.Siblings.Add(new() { Id = Guid.NewGuid(), SalesOrderId = OrderId, WarehouseId = Guid.NewGuid(), ShipmentCode = "GH-00001001", Status = ShipmentStatuses.Delivering, TotalQuantity = 10, DispatchedAt = Now.AddMinutes(-50) });
    }
    internal void RecordedOutcome()
    {
        Exception(); Order.Status = OrderStatuses.Delivering; Row.DispatchedAt = Now.AddHours(-1);
        Row.DeliveryOutcomeJson = System.Text.Json.JsonSerializer.Serialize(new { Attempts = new[] { new { Summary = new { AttemptId = Guid.NewGuid(), RecordedAt = Now.AddMinutes(-10), Reason = "Delayed", OnVehicleQuantity = 10, MissingQuantity = 0 },
            StartedAt = (DateTimeOffset?)null, PlannedAt = (DateTimeOffset?)null, ActorId = Actor, ActorRole = "Operator", Evidence = (string?)null, RequestHash = new string('A', 64),
            Cartons = new[] { new { LabelId = Guid.NewGuid(), OrderLineId = LineId, BatchId = BatchId, QrCode = "QR01", Quantity = 10, Disposition = "OnVehicle" } } } } });
    }
    internal async Task Error(Func<Task> action, string code, string message, int transactions = 0)
    { var error = await Assert.ThrowsAsync<ShipmentOperationException>(action); Assert.Equal(code, error.Code); Assert.Equal(message, error.Message); NoWrites(transactions); }
    internal void NoWrites(int transactions = 0)
    { Assert.Equal(0, Store.Saves); Assert.Equal(transactions, Store.Transactions); Assert.Equal(0, Store.Clears); Assert.Empty(Store.History); Tokens(); }
    internal void Tokens() { Assert.All(Store.Calls, c => Assert.Equal(Token, c.Token)); Assert.All(Payments.Calls, c => Assert.Equal(Token, c.Token)); }
    internal void Detail(ShipmentResult result, string status = ShipmentStatuses.Ready, int version = 2, bool changed = false)
    {
        Assert.Equal(Id, result.Id); Assert.Equal(OrderId, result.OrderId); Assert.Equal("DH-0000000001", result.OrderCode); Assert.Equal(WarehouseId, result.WarehouseId); Assert.Equal("WH01", result.WarehouseCode); Assert.Equal("Warehouse", result.WarehouseName);
        Assert.Equal(PickingId, result.PickingListId); Assert.Equal("PICK01", result.PickingCode); Assert.Equal("GH-00001000", result.ShipmentCode); Assert.Equal(status, result.Status); Assert.Equal(version, result.Version); Assert.Equal(10m, result.TotalQuantity);
        Assert.Equal(Now.AddHours(-2), result.CreatedAt); Assert.Equal(changed ? Now : Now.AddHours(-1), result.UpdatedAt); Assert.Equal(Now.AddHours(-1), result.ReadyAt);
        Assert.Null(result.ReplacementCaseId); Assert.Null(result.RetryOfShipmentId); Assert.Equal(0, result.BackorderPart); Assert.Null(result.DriverId); Assert.Null(result.VehicleId);
        var line = Assert.Single(result.Lines); Assert.Equal(LineId, line.OrderLineId); Assert.Equal(ProductId, line.ProductId); Assert.Equal("SKU01", line.Sku); Assert.Equal("Milk", line.ProductName); Assert.Equal(BatchId, line.BatchId); Assert.Equal("B01", line.BatchCode); Assert.Equal(10m, line.Quantity); Assert.Equal(100m, line.UnitPrice); Assert.Equal(1000m, line.NetAmount); Tokens();
    }
    internal void Flagged(ShipmentResult result, string reason = "delayed", string orderStatus = OrderStatuses.Picking)
    {
        Detail(result, ShipmentStatuses.Exception, 3, true); Assert.Equal(reason, result.ExceptionReason); Assert.Equal(ShipmentStatuses.Exception, Row.Status); Assert.Equal(reason, Row.ExceptionReason); Assert.Equal(3, Row.Version); Assert.Equal(Now, Row.UpdatedAt);
        Assert.Equal(1, Store.Saves); Assert.Equal(0, Store.Transactions); Assert.Equal(0, Store.Clears); Assert.Empty(Store.History); Assert.Equal(orderStatus, Order.Status); Assert.Equal(3, Order.Version);
        Assert.Equal(new[] { (Id, true), (Id, false) }, Store.Calls.Where(c => c.Method == "FindByIdAsync").Select(c => Assert.IsType<(Guid, bool)>(c.Argument)));
    }
    internal void Resolved(ShipmentResult result, string status)
    {
        Detail(result, status, 3, true); Assert.Equal(status, Row.Status); Assert.Null(Row.ExceptionReason); Assert.Null(result.ExceptionReason); Assert.Equal(3, Row.Version); Assert.Equal(Now, Row.UpdatedAt);
        Assert.Equal(1, Store.Transactions); Assert.Equal(1, Store.Saves); Assert.Equal(1, Store.Clears); Assert.Empty(Store.History); Assert.Equal(3, Order.Version);
        Assert.DoesNotContain(Store.Calls, c => c.Method is "SettleReceiptAsync" or "ListExpectedWarehousesAsync"); Tokens();
    }
    public void Dispose() => cancellation.Dispose();
    private sealed class Clock : TimeProvider { public override DateTimeOffset GetUtcNow() => Now; }
}

internal sealed partial class ShipmentCaseStore : IShipmentStore
{
    internal ShipmentView? View { get; set; }
    internal SalesOrder? ParentOrder { get; set; }
    internal List<ShipmentView> OtherViews { get; } = [];
    internal List<ExpectedWarehousePart> Expected { get; } = [];
    internal HashSet<Guid> AccessibleWarehouses { get; } = [];
    internal List<Shipment> Siblings { get; } = [];
    internal List<DeliveryWarehouseReturnSummary> Documents { get; } = [];
    internal List<Shipment> Redeliveries { get; } = [];
    internal DeliveryLossReport Loss { get; set; } = new("Truck loss", "evidence", ["QR01"]);
    internal bool ScopedAccess { get; set; } = true;
    internal List<(string Method, object? Argument, CancellationToken Token)> Calls { get; } = [];
    internal List<OrderStatusHistory> History { get; } = [];
    internal string? FailingMethod { get; set; }
    internal Exception? Failure { get; set; }
    internal int Saves { get; private set; }
    internal int Transactions { get; private set; }
    internal int Clears { get; private set; }
    private void Call(string method, object? argument, CancellationToken ct)
    { Calls.Add((method, argument, ct)); if (method == FailingMethod) throw Failure ?? new IOException("shipment store failed"); }
    public Task<ShipmentView?> FindByIdAsync(Guid id, bool forUpdate, CancellationToken ct)
    { Call(nameof(FindByIdAsync), (id, forUpdate), ct); if (!forUpdate) LoadStoredReceipt(); return Task.FromResult(View?.Shipment.Id == id ? View : null); }
    public Task<bool> CanViewOrderAsync(Guid order, Guid actor, string role, CancellationToken ct)
    { Call(nameof(CanViewOrderAsync), (order, actor, role), ct); return Task.FromResult(role is SystemRoles.Admin or SystemRoles.Operator || ScopedAccess); }
    public Task<DeliveryWarehouseReturnSummary[]> ListWarehouseReturnsAsync(Guid[] ids, CancellationToken ct)
    { Call(nameof(ListWarehouseReturnsAsync), ids, ct); return Task.FromResult(Documents.Where(d => ids.Contains(d.ShipmentId)).ToArray()); }
    public Task<DeliveryLossReport?> GetLossReportAsync(Guid id, CancellationToken ct)
    { Call(nameof(GetLossReportAsync), id, ct); return Task.FromResult<DeliveryLossReport?>(Documents.Any(d => d.Id == id && d.SourceKind == "DeliveryLoss") ? Loss : null); }
    public Task<Shipment[]> ListRedeliveriesAsync(Guid id, CancellationToken ct)
    { Call(nameof(ListRedeliveriesAsync), id, ct); return Task.FromResult(Redeliveries.Where(s => s.RetryOfShipmentId == id).ToArray()); }
    public Task<IReadOnlyCollection<Shipment>> ListByOrderAsync(Guid id, CancellationToken ct)
    { Call(nameof(ListByOrderAsync), id, ct); return Task.FromResult<IReadOnlyCollection<Shipment>>(View?.Order.Id == id ? new[] { View.Shipment }.Concat(Siblings.Where(s => s.SalesOrderId == id)).ToArray() : []); }
    public Task<SalesOrder?> FindOrderForUpdateAsync(Guid id, CancellationToken ct)
    { Call(nameof(FindOrderForUpdateAsync), id, ct); return Task.FromResult(ParentOrder?.Id == id ? ParentOrder : null); }
    public Task<IReadOnlyCollection<ShipmentView>> ListAsync(Guid actor, string role, Guid? order, Guid? warehouse, string? status, CancellationToken ct)
    {
        Call(nameof(ListAsync), (actor, role, order, warehouse, status), ct);
        IEnumerable<ShipmentView> rows = View is null ? OtherViews : OtherViews.Prepend(View);
        return Task.FromResult<IReadOnlyCollection<ShipmentView>>(rows.Where(v => (!order.HasValue || v.Order.Id == order) && (!warehouse.HasValue || v.Warehouse.Id == warehouse) &&
            (string.IsNullOrWhiteSpace(status) || v.Shipment.Status == status) && (role is SystemRoles.Admin or SystemRoles.Operator || ScopedAccess && (role != SystemRoles.WarehouseKeeper || AccessibleWarehouses.Contains(v.Warehouse.Id))))
            .OrderByDescending(v => v.Shipment.CreatedAt).ToArray());
    }
    public Task<IReadOnlyCollection<ExpectedWarehousePart>> ListExpectedWarehousesAsync(Guid id, CancellationToken ct)
    { Call(nameof(ListExpectedWarehousesAsync), id, ct); return Task.FromResult<IReadOnlyCollection<ExpectedWarehousePart>>(ParentOrder?.Id == id ? Expected.ToArray() : []); }
    public Task<bool> CanAccessWarehouseAsync(Guid actor, string role, Guid warehouse, CancellationToken ct)
    { Call(nameof(CanAccessWarehouseAsync), (actor, role, warehouse), ct); return Task.FromResult(role is SystemRoles.Admin or SystemRoles.Operator || AccessibleWarehouses.Contains(warehouse)); }
    public void AddOrderHistory(OrderStatusHistory history) => History.Add(history);
    public Task SaveChangesAsync(CancellationToken ct) { Saves++; Call(nameof(SaveChangesAsync), null, ct); return Task.CompletedTask; }
    public async Task ExecuteInTransactionAsync(Func<CancellationToken, Task> operation, CancellationToken ct)
    { Transactions++; Call(nameof(ExecuteInTransactionAsync), null, ct); await operation(ct); }
    public void ClearTracking() => Clears++;
}

internal sealed partial class ShipmentCasePayments : IPaymentStore
{
    internal PaymentView? Value { get; set; }
    internal Exception? Failure { get; set; }
    internal List<(Guid Order, bool ForUpdate, CancellationToken Token)> Calls { get; } = [];
    public Task<PaymentView?> FindByOrderAsync(Guid orderId, bool forUpdate, CancellationToken cancellationToken)
    {
        Calls.Add((orderId, forUpdate, cancellationToken)); if (Failure is not null) throw Failure;
        return Task.FromResult(Value?.Order.Id == orderId ? Value : null);
    }
}

internal sealed class ShipmentCasePlans : IPaymentPlanService
{
    public Task CreateForFinalApprovedOrderAsync(SalesOrder order, Guid approvalActorUserId, DateTimeOffset approvedAt, string finalApprovalReference, CancellationToken cancellationToken) => throw new InvalidOperationException("These shipment targets must not activate an approval ledger.");
    public Task CreateForDeliveredOrderAsync(SalesOrder order, Guid receiptActorUserId, DateTimeOffset deliveredAt, CancellationToken cancellationToken) => throw new InvalidOperationException("The tested partial-order resolution must not activate the delivered ledger.");
}
