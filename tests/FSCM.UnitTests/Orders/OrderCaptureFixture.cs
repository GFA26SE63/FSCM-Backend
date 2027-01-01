using System.Text.Json;
using FSCM.Application.Features.DeliveryWaves;
using FSCM.Application.Features.Inventory;
using FSCM.Application.Features.Orders;
using FSCM.Application.Features.Picking;
using FSCM.Domain.Authorization;
using FSCM.Domain.Entities;

namespace FSCM.UnitTests.Orders;

internal sealed class OrderCaptureFixture : IDisposable
{
    internal static readonly DateTimeOffset Now = new(2027, 1, 10, 17, 0, 0, TimeSpan.Zero);
    internal static readonly DateOnly Today = new(2027, 1, 11);
    internal static readonly Guid Actor = Guid.Parse("ae000000-0000-0000-0000-000000000001");
    internal static readonly Guid RetailerId = Guid.Parse("ae000000-0000-0000-0000-000000000002");
    internal static readonly Guid ProductId = Guid.Parse("ae000000-0000-0000-0000-000000000003");
    internal static readonly Guid GroupId = Guid.Parse("ae000000-0000-0000-0000-000000000004");
    internal static readonly Guid ClientKey = Guid.Parse("ae000000-0000-0000-0000-000000000005");
    internal static readonly Guid PriceId = Guid.Parse("ae000000-0000-0000-0000-000000000006");
    internal static readonly Guid Responsible = Guid.Parse("ae000000-0000-0000-0000-000000000007");
    internal static readonly Guid RuleId = Guid.Parse("ae000000-0000-0000-0000-000000000008");
    internal static readonly Guid OrderId = Guid.Parse("ae000000-0000-0000-0000-000000000009");
    private readonly CancellationTokenSource cancellation = new();
    internal CancellationToken Token => cancellation.Token;
    internal CaptureOrderStore Store { get; } = new();
    internal CapturePricing Pricing { get; } = new();
    internal CaptureDelivery Delivery { get; }
    internal OrderService Service => new(Store, Pricing, new CaptureUnusedInventory(), new CaptureUnusedPicking(),
        new OrderReleaseService(new CaptureUnusedRelease(), new Clock()), new Clock(), deliveryPlanCapture: Delivery);
    internal OrderCaptureFixture() { Delivery = new(Store); Price(200, 0, 200); }
    internal void Price(decimal gross, decimal discount, decimal net) => Pricing.Value = new(100, gross, 0, discount, net, PriceId,
        Now.AddDays(-10), null, null, null, null, null, null, null, null);
    internal CreateAssistedOrderData Request => new(ClientKey, RetailerId, " credit ", Today, null, " note ", [new(ProductId, 2)]);
    internal SubmitOfflineOrderData Offline => new(ClientKey, RetailerId, " credit ", Today, null, " note ", 200, [new(ProductId, 2)], " snapshot-1 ", false, [new(ProductId, 100, 2, .25m)]);
    internal Task<OrderDetailResult> Create(CreateAssistedOrderData? request = null, string role = SystemRoles.Sales) => Service.CreateAsync(request ?? Request, Actor, Token, role);
    internal Task<OrderDetailResult> Submit(SubmitOfflineOrderData? request = null, string role = SystemRoles.Sales) => Service.SubmitOfflineAsync(request ?? Offline, Actor, Token, role);
    internal async Task<OrderOperationException> Error(Func<Task> act, string code, string message)
    {
        var error = await Assert.ThrowsAsync<OrderOperationException>(act); Assert.Equal(code, error.Code); Assert.Equal(message, error.Message); NoPersistence(); return error;
    }
    internal void NoPersistence()
    {
        Assert.Empty(Store.AddedOrders); Assert.Empty(Store.AddedLines); Assert.Empty(Store.AddedHistory); Assert.Empty(Store.AddedAudits); Assert.Equal(0, Store.Saves);
        Assert.Equal(0, Store.Transactions); Assert.Equal(0, Store.Clears); Assert.Empty(Delivery.Calls); AllTokens();
    }
    internal void AllTokens()
    {
        Assert.All(Store.Calls, c => Assert.Equal(Token, c.Token)); Assert.All(Pricing.Calls, c => Assert.Equal(Token, c.Token)); Assert.All(Delivery.Calls, c => Assert.Equal(Token, c.Token));
    }
    internal SalesOrder Replay(string hash, string source = OrderSources.Assisted)
    {
        var row = new SalesOrder { Id = OrderId, ClientOrderKey = ClientKey, CreatedByUserId = Actor, RetailerId = RetailerId, RetailerCodeSnapshot = "R01", RetailerNameSnapshot = "Corner store",
            SalesGroupId = GroupId, ResponsibleSalesUserIdAtOrder = Actor, ResponsibleSalesGroupIdAtOrder = GroupId, OrderCode = "DH-0000000002", RequestHash = hash,
            IsDemandOrder = true, Source = source, Status = OrderStatuses.Allocating, PaymentMethod = null, CreditTermDays = 7, DeliveryAddress = "Registered address", RequestedDeliveryDate = Today,
            Note = "note", SubtotalAmount = 0, DiscountAmount = 0, FinalAmount = 0, FinalPricePendingAllocation = true, ServerReceivedAt = Now.AddMinutes(-5), AcceptedAt = Now.AddMinutes(-5), CreatedAt = Now.AddMinutes(-5), UpdatedAt = Now.AddMinutes(-5), Version = 1 };
        Delivery.ExistingPlans.Add(row.Id); Store.Orders.Add(row);
        Store.ExistingHistory.Add(new OrderStatusHistory { Id = Guid.NewGuid(), SalesOrderId = row.Id, ToStatus = OrderStatuses.Allocating, ChangedByUserId = Actor,
            ChangedAt = Now.AddMinutes(-5), Reason = source == OrderSources.Offline ? "Sales gửi đơn nháp offline" : "Sales tạo đơn hỗ trợ" });
        Store.Lines.Add(new SalesOrderLine { Id = Guid.NewGuid(), SalesOrderId = row.Id, ProductId = ProductId, LineNumber = 1,
            SkuSnapshot = "SKU01", ProductNameSnapshot = "Milk", OrderedQuantity = 2, UnitPrice = 100, GrossAmount = 200, DiscountPercent = 0, DiscountAmount = 0, NetAmount = 200,
            ProductPriceId = PriceId, ProductPriceEffectiveFrom = Now.AddDays(-10), PricedAt = Now.AddMinutes(-5), FinalPricePendingAllocation = true,
            MlorSourceScope = "Sku", MlorSourceRuleId = RuleId, MlorSourceVersion = 2, MlorMinimumLifeRatio = .25m, MlorResolvedAt = Now.AddMinutes(-5), CreatedAt = Now.AddMinutes(-5) });
        return row;
    }
    internal void Replayed(OrderDetailResult result, string source)
    {
        Assert.Equal(OrderId, result.Id); Assert.Equal("DH-0000000002", result.OrderCode); Assert.Equal(source, result.Source); Assert.Equal(0m, result.FinalAmount); Assert.Equal(Now.AddMinutes(-5), result.CreatedAt);
        Assert.Single(Store.Orders); Assert.Single(Store.Lines); Assert.Empty(Store.AddedOrders); Assert.Empty(Store.AddedLines); Assert.Empty(Store.AddedHistory); Assert.Empty(Store.AddedAudits);
        Assert.Equal(0, Store.Saves); Assert.Equal(0, Store.Transactions); Assert.Equal(0, Store.Clears); Assert.Empty(Pricing.Calls);
        Assert.Equal(OrderId, Assert.Single(Delivery.Calls).Order); Assert.DoesNotContain(Store.Calls, c => c.Method.Contains("RetailerContext")); AllTokens();
    }
    internal void Captured(OrderDetailResult result, int quantity = 2, decimal gross = 200, decimal discount = 0, decimal net = 200, string role = SystemRoles.Sales,
        bool offline = false, decimal? estimate = null, bool difference = false)
    {
        var order = Assert.Single(Store.AddedOrders); Assert.NotEqual(Guid.Empty, order.Id); Assert.Equal(order.Id, result.Id); Assert.Equal("DH-0000000001", order.OrderCode); Assert.Equal(ClientKey, order.ClientOrderKey);
        Assert.Equal(RetailerId, order.RetailerId); Assert.Equal("R01", order.RetailerCodeSnapshot); Assert.Equal("Corner store", order.RetailerNameSnapshot); Assert.Equal(GroupId, order.SalesGroupId); Assert.Equal(Actor, order.CreatedByUserId);
        Assert.Equal(role == SystemRoles.Sales ? Actor : role == SystemRoles.Retailer ? Responsible : (Guid?)null, order.ResponsibleSalesUserIdAtOrder);
        Assert.Equal(role == SystemRoles.Admin ? null : (Guid?)GroupId, order.ResponsibleSalesGroupIdAtOrder); Assert.True(order.IsDemandOrder);
        Assert.Null(order.ParentSalesOrderId); Assert.Null(order.DeliveryWaveId); Assert.Null(order.FulfillmentWarehouseId); Assert.Null(order.ReviewedAt); Assert.Null(order.ReviewedByUserId); Assert.Null(order.RejectionReason);
        Assert.Equal(OrderStatuses.Allocating, order.Status); Assert.Equal(offline ? OrderSources.Offline : OrderSources.Assisted, order.Source); Assert.Null(order.PaymentMethod); Assert.Equal(7, order.CreditTermDays);
        Assert.Equal("Registered address", order.DeliveryAddress); Assert.Equal(Today, order.RequestedDeliveryDate); Assert.Equal("note", order.Note); Assert.Equal(0, order.Version);
        Assert.Equal(Now, order.CreatedAt); Assert.Equal(Now, order.UpdatedAt); Assert.Equal(Now, order.AcceptedAt); Assert.Equal(Now, order.ServerReceivedAt);
        Assert.Equal(0m, order.SubtotalAmount); Assert.Equal(0m, order.DiscountAmount); Assert.Equal(0m, order.FinalAmount); Assert.True(order.FinalPricePendingAllocation);
        Assert.Equal(estimate, order.OfflineEstimatedAmount); Assert.Equal(difference, order.HasOfflineDifference); Assert.Matches("^[A-F0-9]{64}$", order.RequestHash);
        var line = Assert.Single(Store.AddedLines); Assert.NotEqual(Guid.Empty, line.Id); Assert.Equal(order.Id, line.SalesOrderId); Assert.Equal(ProductId, line.ProductId); Assert.Equal(1, line.LineNumber);
        Assert.Equal("SKU01", line.SkuSnapshot); Assert.Equal("Milk", line.ProductNameSnapshot); Assert.Equal(quantity, line.OrderedQuantity); Assert.Equal(100m, line.UnitPrice);
        Assert.Equal(gross, line.GrossAmount); Assert.Equal(discount, line.DiscountAmount); Assert.Equal(0m, line.DiscountPercent); Assert.Equal(net, line.NetAmount); Assert.Equal(PriceId, line.ProductPriceId);
        Assert.Equal(Now.AddDays(-10), line.ProductPriceEffectiveFrom); Assert.Null(line.ProductPriceEffectiveTo); Assert.Equal(Now, line.PricedAt); Assert.True(line.FinalPricePendingAllocation); Assert.Null(line.EstimatedArrivalAt);
        Assert.Equal("Sku", line.MlorSourceScope); Assert.Equal(RuleId, line.MlorSourceRuleId); Assert.Equal(2, line.MlorSourceVersion); Assert.Equal(.25m, line.MlorMinimumLifeRatio); Assert.Null(line.MlorMinimumLifeHours); Assert.Equal(Now, line.MlorResolvedAt); Assert.Equal(Now, line.CreatedAt);
        Assert.Null(line.DiscountSourceType); Assert.Null(line.DiscountSourceCode);
        var history = Assert.Single(Store.AddedHistory); Assert.NotEqual(Guid.Empty, history.Id); Assert.Equal(order.Id, history.SalesOrderId); Assert.Null(history.FromStatus); Assert.Equal(OrderStatuses.Allocating, history.ToStatus);
        Assert.Equal(Actor, history.ChangedByUserId); Assert.Equal(Now, history.ChangedAt); Assert.Equal(offline ? "Sales gửi đơn nháp offline" : "Sales tạo đơn hỗ trợ", history.Reason);
        var audit = Assert.Single(Store.AddedAudits); Assert.NotEqual(Guid.Empty, audit.Id); Assert.Equal(order.Id, audit.EntityId); Assert.Equal("SalesOrder", audit.EntityName); Assert.Equal("OrderCaptured", audit.Action); Assert.Equal(Actor, audit.UserAccountId); Assert.Null(audit.OldValues); Assert.Equal(Now, audit.CreatedAt);
        Assert.Equal("Sales tạo đơn trước phân bổ; chưa chọn lô hoặc thay đổi tồn kho.", audit.Reason);
        using var json = JsonDocument.Parse(audit.NewValues!); var value = json.RootElement;
        Assert.Equal("DH-0000000001", value.GetProperty("orderCode").GetString()); Assert.Equal(RetailerId, value.GetProperty("retailerId").GetGuid()); Assert.Equal(gross, value.GetProperty("subtotalAmount").GetDecimal());
        Assert.Equal(discount, value.GetProperty("discountAmount").GetDecimal()); Assert.Equal(net, value.GetProperty("indicativeAmount").GetDecimal()); Assert.True(value.GetProperty("finalPricePendingAllocation").GetBoolean());
        var snapshot = Assert.Single(value.GetProperty("lines").EnumerateArray()); Assert.Equal(ProductId, snapshot.GetProperty("productId").GetGuid()); Assert.Equal(PriceId, snapshot.GetProperty("productPriceId").GetGuid());
        Assert.Equal(2, snapshot.GetProperty("mlorSourceVersion").GetInt32()); Assert.Equal(.25m, snapshot.GetProperty("mlorMinimumLifeRatio").GetDecimal());
        Assert.Equal(order.Id, Assert.Single(Delivery.Calls).Order);
        Assert.Equal((gross, discount, net, OrderPaymentMethods.Credit), Assert.Single(Delivery.CapturedHeaders));
        Assert.Equal(1, Store.Transactions); Assert.Equal(1, Store.Saves); Assert.Equal(1, Store.Clears);
        var pricing = Assert.Single(Pricing.Calls); Assert.Equal(new[] { (ProductId, quantity) }, pricing.Lines); Assert.Equal(RetailerId, pricing.Retailer); Assert.Equal(Now, pricing.At);
        Assert.Equal(0m, result.FinalAmount); Assert.Equal(0m, result.SubtotalAmount); Assert.Equal(0m, result.DiscountAmount); Assert.Null(result.PaymentMethod); Assert.Equal("Allocating", result.AllocationState); Assert.True(result.IsDemandOrder); Assert.False(result.AwaitingStaffReview); Assert.True(result.FinalPricePendingAllocation);
        Assert.Equal(estimate, result.OfflineEstimatedAmount); Assert.Equal(difference, result.HasOfflineDifference); Assert.Null(result.Payment); Assert.Empty(result.Shipments); Assert.Null(result.AllocationRunId);
        var output = Assert.Single(result.Lines); Assert.Equal(line.Id, output.Id); Assert.Equal(quantity, output.Quantity); Assert.Equal(net, output.NetAmount); Assert.Equal(PriceId, output.ProductPriceId); Assert.Empty(output.Allocations);
        if (role != SystemRoles.Retailer)
        { Assert.Equal("Sku", output.Mlor.SourceScope); Assert.Equal(RuleId, output.Mlor.SourceRuleId); Assert.Equal(2, output.Mlor.SourceVersion); Assert.Equal(.25m, output.Mlor.MinimumLifeRatio); Assert.Equal(Now, output.Mlor.ResolvedAt); }
        var outputHistory = Assert.Single(result.History); Assert.Equal(history.Reason, outputHistory.Reason); Assert.Equal(OrderStatuses.Allocating, outputHistory.ToStatus); AllTokens();
    }
    public void Dispose() => cancellation.Dispose();
    private sealed class Clock : TimeProvider { public override DateTimeOffset GetUtcNow() => Now; }
}

internal sealed partial class CaptureOrderStore : IOrderStore
{
    internal Retailer Retailer { get; } = new() { Id = OrderCaptureFixture.RetailerId, UserAccountId = OrderCaptureFixture.Actor, Code = "R01", Name = "Corner store", Status = "Active", Address = " Registered address ", CreditTermDays = 7 };
    internal Product Product { get; } = new() { Id = OrderCaptureFixture.ProductId, ProductCategoryId = OrderCaptureFixture.GroupId, Unit = "Carton", ShelfLifeHours = 1440, PublishedAt = OrderCaptureFixture.Now.AddDays(-10), Sku = "SKU01", Name = "Milk", Status = "Published" };
    internal bool TerritoryAllowed { get; set; } = true;
    internal List<SalesOrder> Orders { get; } = [];
    internal List<SalesOrderLine> Lines { get; } = [];
    internal List<SalesOrder> AddedOrders { get; } = [];
    internal List<SalesOrderLine> AddedLines { get; } = [];
    internal List<OrderStatusHistory> AddedHistory { get; } = [];
    internal List<OrderStatusHistory> ExistingHistory { get; } = [];
    internal List<AuditLog> AddedAudits { get; } = [];
    internal List<(string Method, object? Argument, CancellationToken Token)> Calls { get; } = [];
    internal string? FailingMethod { get; set; }
    internal Exception? Failure { get; set; }
    internal OrderView? ReadView { get; set; }
    internal Dictionary<string, Guid> PurchaseOrderAliases { get; } = [];
    internal List<OrderView> PageRows { get; } = [];
    internal int PageTotal { get; set; }
    internal HashSet<Guid> ManagedGroups { get; } = [];
    internal HashSet<Guid> WarehouseOrderIds { get; } = [];
    internal Action? AfterLock { get; set; }
    internal bool HasDemandExecution { get; set; }
    internal Dictionary<(Guid Order, Guid Key), AuditLog> Revisions { get; } = [];
    internal int Replacements { get; private set; }
    internal int Saves { get; private set; }
    internal int Transactions { get; private set; }
    internal int Clears { get; private set; }
    private void Call(string method, object? value, CancellationToken ct)
    { Calls.Add((method, value, ct)); ct.ThrowIfCancellationRequested(); if (method == FailingMethod) throw Failure ?? new IOException("order store failed"); }
    public Task<SalesOrder?> FindByClientOrderKeyAsync(Guid key, CancellationToken ct)
    { Call(nameof(FindByClientOrderKeyAsync), key, ct); return Task.FromResult(Orders.SingleOrDefault(o => o.ClientOrderKey == key)); }
    private OrderRetailerContext? Context(Guid id, bool allowed, Guid? responsible = null) => id == Retailer.Id && Retailer.Status == "Active" && allowed ? new(Retailer, OrderCaptureFixture.GroupId, responsible) : null;
    public Task<OrderRetailerContext?> FindRetailerContextAsync(Guid actor, Guid retailer, CancellationToken ct)
    { Call(nameof(FindRetailerContextAsync), (actor, retailer), ct); return Task.FromResult(Context(retailer, actor == OrderCaptureFixture.Actor && TerritoryAllowed)); }
    public Task<OrderRetailerContext?> FindLinkedRetailerContextAsync(Guid actor, Guid retailer, CancellationToken ct)
    { Call(nameof(FindLinkedRetailerContextAsync), (actor, retailer), ct); return Task.FromResult(Context(retailer, Retailer.UserAccountId == actor, OrderCaptureFixture.Responsible)); }
    public Task<OrderRetailerContext?> FindAnyRetailerContextAsync(Guid retailer, CancellationToken ct)
    { Call(nameof(FindAnyRetailerContextAsync), retailer, ct); return Task.FromResult(Context(retailer, true)); }
    public Task<Product?> FindPublishedProductAsync(Guid id, CancellationToken ct)
    { Call(nameof(FindPublishedProductAsync), id, ct); return Task.FromResult(id == Product.Id && Product.Status == "Published" ? Product : null); }
    public Task<string?> FindConfigurationAsync(string key, CancellationToken ct)
    { Call(nameof(FindConfigurationAsync), key, ct); return Task.FromResult<string?>(key == "order.order_step_cartons" ? "1" : key == "allocation.service_radius_meters" ? "20000" : throw new InvalidOperationException("Unexpected configuration query.")); }
    public Task<string> NextOrderCodeAsync(CancellationToken ct) { Call(nameof(NextOrderCodeAsync), null, ct); return Task.FromResult("DH-0000000001"); }
    public Task<OrderMlorSnapshot?> ResolveMlorAsync(Guid retailer, Guid product, DateTimeOffset at, CancellationToken ct)
    { Call(nameof(ResolveMlorAsync), (retailer, product, at), ct); return Task.FromResult<OrderMlorSnapshot?>(retailer == Retailer.Id && product == Product.Id ? new("Sku", OrderCaptureFixture.RuleId, 2, null, .25m, null, at) : null); }
    public Task<IReadOnlyCollection<LoyaltyProgram>> ListEligibleLoyaltyProgramsAsync(Guid retailer, DateTimeOffset at, CancellationToken ct)
    { Call(nameof(ListEligibleLoyaltyProgramsAsync), (retailer, at), ct); return Task.FromResult<IReadOnlyCollection<LoyaltyProgram>>([]); }
    public Task<OrderView?> FindAsync(Guid id, bool forUpdate, CancellationToken ct)
    {
        Call(nameof(FindAsync), (id, forUpdate), ct); var row = Orders.SingleOrDefault(o => o.Id == id);
        if (ReadView?.Order.Id == id) return Task.FromResult<OrderView?>(ReadView with { History = ReadView.History.Concat(AddedHistory).DistinctBy(h => h.Id).ToArray() });
        return Task.FromResult(row is null ? null : new OrderView(row, Lines.Where(l => l.SalesOrderId == id).Select(l => new OrderLineView(l, [], null)).ToArray(), ExistingHistory.Concat(AddedHistory).Where(h => h.SalesOrderId == id).ToArray(), [], new Dictionary<Guid, string>(), new Dictionary<Guid, string>(), new Dictionary<Guid, int>()));
    }
    public Task<bool> CanViewAsync(OrderView view, Guid actor, string role, CancellationToken ct)
    {
        Call(nameof(CanViewAsync), (view.Order.Id, actor, role), ct);
        return Task.FromResult(role is SystemRoles.Admin or SystemRoles.Operator || role == SystemRoles.Sales && view.Order.CreatedByUserId == actor || role == SystemRoles.Retailer && Retailer.Id == view.Order.RetailerId && Retailer.UserAccountId == actor || role == SystemRoles.SalesManager && ManagedGroups.Contains(view.Order.SalesGroupId) || role == SystemRoles.WarehouseKeeper && WarehouseOrderIds.Contains(view.Order.Id));
    }
    public Task<OrderView?> FindByCodeAsync(string code, bool forUpdate, CancellationToken ct)
    {
        Call(nameof(FindByCodeAsync), (code, forUpdate), ct);
        var salesCode = code.StartsWith("YC-", StringComparison.Ordinal) ? "SO-" + code[3..] : null;
        var row = Orders.SingleOrDefault(o => o.OrderCode == code || salesCode is not null && o.OrderCode == salesCode || PurchaseOrderAliases.TryGetValue(code, out var id) && id == o.Id);
        if (row is null) return Task.FromResult<OrderView?>(null);
        if (ReadView?.Order.Id == row.Id) return Task.FromResult<OrderView?>(ReadView);
        throw new InvalidOperationException("Code lookup fixtures must provide the complete read view.");
    }
    public Task<(IReadOnlyCollection<OrderView> Items, int TotalCount)> ListAsync(Guid actorUserId, string actorRole, OrderListQuery query, CancellationToken cancellationToken)
    {
        Call(nameof(ListAsync), (actorUserId, actorRole, query), cancellationToken);
        // Already-scoped, filtered and paginated provider rows; no Application filtering is simulated here.
        return Task.FromResult<(IReadOnlyCollection<OrderView> Items, int TotalCount)>((PageRows.ToArray(), PageTotal));
    }
    public void AddOrder(SalesOrder row) { Orders.Add(row); AddedOrders.Add(row); }
    public void AddLine(SalesOrderLine row)
    {
        Lines.Add(row); AddedLines.Add(row);
        if (ReadView?.Order.Id == row.SalesOrderId) ReadView = ReadView with { Lines = ReadView.Lines.Append(new OrderLineView(row, [], null)).ToArray() };
    }
    public void AddHistory(OrderStatusHistory row) => AddedHistory.Add(row);
    public void AddAuditLog(AuditLog row) => AddedAudits.Add(row);
    public Task SaveChangesAsync(CancellationToken ct) { Saves++; Call(nameof(SaveChangesAsync), null, ct); return Task.CompletedTask; }
    public async Task ExecuteInTransactionAsync(Func<CancellationToken, Task> operation, CancellationToken ct)
    { Transactions++; Call(nameof(ExecuteInTransactionAsync), null, ct); await operation(ct); }
    public void ClearTracking() => Clears++;
    public Task LockOrderAsync(Guid id, CancellationToken ct) { Call(nameof(LockOrderAsync), id, ct); AfterLock?.Invoke(); return Task.CompletedTask; }
    public Task<AuditLog?> FindShortageRevisionAsync(Guid id, Guid key, CancellationToken ct)
    { Call(nameof(FindShortageRevisionAsync), (id, key), ct); return Task.FromResult(Revisions.GetValueOrDefault((id, key))); }
    public Task ReplaceUnallocatedLinesAsync(Guid id, CancellationToken ct)
    {
        Call(nameof(ReplaceUnallocatedLinesAsync), id, ct); Replacements++; Lines.RemoveAll(l => l.SalesOrderId == id);
        if (ReadView?.Order.Id == id) ReadView = ReadView with { Lines = [] };
        return Task.CompletedTask;
    }
    public Task<bool> DemandHasExecutionAsync(Guid id, CancellationToken ct)
    { Call(nameof(DemandHasExecutionAsync), id, ct); return Task.FromResult(HasDemandExecution); }
    public Task<MapLocation?> FindRetailerLocationAsync(Guid id, CancellationToken ct)
    { Call(nameof(FindRetailerLocationAsync), id, ct); return Task.FromResult<MapLocation?>(id == Retailer.Id ? new() { RetailerId = id, Latitude = 10, Longitude = 106, Version = 1 } : null); }
    public Task<IReadOnlyCollection<OrderInventoryCandidate>> ListCandidatesAsync(Guid id, CancellationToken ct)
    {
        Call(nameof(ListCandidatesAsync), id, ct);
        return Task.FromResult<IReadOnlyCollection<OrderInventoryCandidate>>(id == Product.Id ? [new(new Batch { Id = OrderCaptureFixture.RuleId, BatchCode = "B01", ProductId = id, WarehouseId = OrderCaptureFixture.GroupId,
            ProductionDate = new(2027, 1, 1), ExpirationDate = new(2027, 3, 1), StockStatus = "Available", ExpiryStatus = "Fresh", Quantity = 100 },
            new InventoryBalance { BatchId = OrderCaptureFixture.RuleId, PhysicalQuantity = 100, AvailableQuantity = 100 },
            new Warehouse { Id = OrderCaptureFixture.GroupId, Code = "WH01", Name = "Warehouse", IsActive = true }, 10, 106)] : []);
    }
}

internal sealed class CapturePricing : IOrderPricingService
{
    internal OrderPriceSnapshot Value { get; set; } = null!;
    internal List<((Guid ProductId, int Quantity)[] Lines, Guid Retailer, DateTimeOffset At, CancellationToken Token)> Calls { get; } = [];
    public Task<OrderPriceSnapshot> CalculateAsync(Guid productId, int quantity, Guid retailerId, DateTimeOffset pricedAt, CancellationToken cancellationToken) => throw new InvalidOperationException("Order capture uses batch pricing.");
    public Task<IReadOnlyDictionary<Guid, OrderPriceSnapshot>> CalculateAsync(IReadOnlyCollection<(Guid ProductId, int Quantity)> lines, Guid retailerId, DateTimeOffset pricedAt, CancellationToken cancellationToken)
    {
        Calls.Add((lines.ToArray(), retailerId, pricedAt, cancellationToken));
        return Task.FromResult<IReadOnlyDictionary<Guid, OrderPriceSnapshot>>(new Dictionary<Guid, OrderPriceSnapshot> { [OrderCaptureFixture.ProductId] = Value });
    }
}
internal sealed class CaptureDelivery(CaptureOrderStore store) : IDeliveryPlanCapture
{
    internal List<(Guid Order, CancellationToken Token)> Calls { get; } = [];
    internal HashSet<Guid> ExistingPlans { get; } = [];
    internal List<(decimal Subtotal, decimal Discount, decimal Final, string? Payment)> CapturedHeaders { get; } = [];
    public Task CaptureAsync(Guid salesOrderId, CancellationToken cancellationToken)
    {
        Calls.Add((salesOrderId, cancellationToken));
        if (ExistingPlans.Add(salesOrderId))
        {
            var row = store.Orders.Single(o => o.Id == salesOrderId);
            CapturedHeaders.Add((row.SubtotalAmount, row.DiscountAmount, row.FinalAmount, row.PaymentMethod));
            // DeliveryPlanningStore.CaptureAsync clears demand-level money; line snapshots remain indicative.
            row.SubtotalAmount = 0; row.DiscountAmount = 0; row.FinalAmount = 0; row.PaymentMethod = null;
        }
        return Task.CompletedTask;
    }
}
internal sealed class CaptureUnusedPicking : IPickingPlanService
{
    public Task CancelForOrderAsync(Guid orderId, DateTimeOffset now, CancellationToken cancellationToken) => throw new InvalidOperationException("Capture must not cancel picking.");
}
