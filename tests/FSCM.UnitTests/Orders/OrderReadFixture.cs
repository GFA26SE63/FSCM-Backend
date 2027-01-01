using FSCM.Application.Features.Orders;
using FSCM.Domain.Authorization;
using FSCM.Domain.Entities;
using AllocationRow = FSCM.Domain.Entities.Allocation;
using static FSCM.UnitTests.Orders.OrderCaptureFixture;

namespace FSCM.UnitTests.Orders;

internal sealed class OrderReadFixture : IDisposable
{
    private readonly OrderCaptureFixture capture = new();
    internal CaptureOrderStore Store => capture.Store;
    internal OrderService Service => capture.Service;
    internal CapturePricing Pricing => capture.Pricing;
    internal CancellationToken Token => capture.Token;
    internal SalesOrder Order { get; }
    internal SalesOrderLine Line => Assert.Single(Store.Lines);
    internal OrderView View { get => Store.ReadView!; set => Store.ReadView = value; }
    internal OrderReadFixture()
    {
        Order = capture.Replay(new string('A', 64));
        View = new(Order, [new(Line, [], null)], Store.ExistingHistory.ToArray(), [], new Dictionary<Guid, string>(), new Dictionary<Guid, string>(), new Dictionary<Guid, int>());
    }
    internal Task<OrderDetailResult> Read(string role = SystemRoles.Sales) => Service.GetAsync(OrderId, Actor, role, Token);
    internal Task<OrderDetailResult> Code(string? code = null, string role = SystemRoles.Sales) => Service.GetByCodeAsync(code ?? " dh-0000000002 ", Actor, role, Token);
    internal Task<OrderTimelineResult> Timeline(string role = SystemRoles.Sales) => Service.GetTimelineAsync(OrderId, Actor, role, Token);
    internal Task<PagedOrderResult> List(OrderListQuery? query = null) => Service.ListAsync(Actor, SystemRoles.Sales, query ?? new(null, null, false, null, 1, 20), Token);
    internal Task Scope(Guid? retailer = null, string role = SystemRoles.Sales) => Service.EnsurePricingScopeAsync(retailer, Actor, role, Token);
    internal Task<OrderOperationException> Error(Func<Task> act, string code, string message) => capture.Error(act, code, message);
    internal void NoWrites() => capture.NoPersistence();
    internal void ScopeChecked(string method, object argument)
    {
        var call = Assert.Single(Store.Calls); Assert.Equal(method, call.Method); Assert.Equal(argument, call.Argument); NoWrites();
    }
    internal void WithPayment(decimal adjusted = 150, decimal confirmed = 100)
    {
        Order.IsDemandOrder = false; Order.Status = OrderStatuses.Delivered; Order.PaymentMethod = OrderPaymentMethods.Credit;
        Order.FinalAmount = 200; Order.SubtotalAmount = 200; Order.FinalPricePendingAllocation = false; Line.FinalPricePendingAllocation = false;
        View = View with { Payment = new Payment { Id = Guid.NewGuid(), SalesOrderId = OrderId, Method = OrderPaymentMethods.Credit,
            Status = confirmed >= adjusted ? "Paid" : "PartiallyPaid", Amount = 200, AdjustedAmount = adjusted, ConfirmedAmount = confirmed, DueDate = null,
            FinalApprovedAt = Now.AddMinutes(-4), FinalApprovalReference = "QUOTE-1", CreatedAt = Now.AddMinutes(-4), UpdatedAt = Now, Version = 1 } };
    }
    internal void WithAllocationContext()
    {
        var fragment = new OrderAllocationFragmentView(Guid.Parse("af000000-0000-0000-0000-000000000001"), PriceId, Line.Id,
            Guid.Parse("af000000-0000-0000-0000-000000000002"), "B01", new DateOnly(2027, 2, 10), GroupId, "WH01", 2, 1, .75m, 1200,
            Now.AddDays(1), 700, 100, 100, 80, RuleId, "Product", "HSD10", 2, "Percentage", 10, 10, 90, 180, "Shelf-life tier");
        var allocation = new AllocationRow { Id = fragment.AllocationId, SalesOrderLineId = Line.Id, BatchId = fragment.BatchId, WarehouseId = GroupId,
            AllocatedQuantity = 2, AllocationSequence = 1, DistanceMeters = 1200, EstimatedArrivalAt = Now.AddDays(1), RemainingLifeHoursAtArrival = 700,
            ShelfLifeScore = .8m, DistanceScore = .9m, CoverageScore = .5m, WeightedScore = .75m, UnitPrice = 90, GrossAmount = 200, DiscountPercent = 10,
            DiscountAmount = 20, NetAmount = 180, Status = "Reserved", PostPromotionUnitPrice = 100, ShelfLifeDiscountPerUnit = 10, RemainingShelfLifePercent = 80,
            PricedAt = Now, CreatedAt = Now };
        View = View with { AllocationContext = new(Responsible, "RUN01", "Completed", "Allocated", null, RuleId, 1, "Committed", Now,
            [fragment], [new(GroupId, "WH01", null, null, null, null, null, null, 2, 0, 0)]), Lines = [new(Line, [allocation], null)],
            BatchCodes = new Dictionary<Guid, string> { [fragment.BatchId] = "B01" }, WarehouseCodes = new Dictionary<Guid, string> { [GroupId] = "WH01" } };
        Order.IsDemandOrder = false; Order.ParentSalesOrderId = ClientKey; Order.ReviewedAt = Now;
        Order.Status = OrderStatuses.Quoted; Order.FinalPricePendingAllocation = false; Order.FinalAmount = 180; Order.SubtotalAmount = 200; Order.DiscountAmount = 20;
        Line.FinalPricePendingAllocation = false; Line.NetAmount = 180; Line.DiscountAmount = 20;
    }
    internal void Detail(OrderDetailResult result, string role = SystemRoles.Sales, bool allocated = false)
    {
        Assert.Equal(OrderId, result.Id); Assert.Equal(Order.OrderCode, result.OrderCode); Assert.Equal(RetailerId, result.RetailerId); Assert.Equal("R01", result.RetailerCode); Assert.Equal("Corner store", result.RetailerName);
        Assert.Equal(GroupId, result.SalesGroupId); Assert.Equal(Actor, result.CreatedByUserId); Assert.Equal(OrderSources.Assisted, result.Source); Assert.Equal(allocated ? OrderStatuses.Quoted : OrderStatuses.Allocating, result.Status);
        Assert.Null(result.PaymentMethod); Assert.Equal(7, result.CreditTermDays); Assert.Equal("Registered address", result.DeliveryAddress); Assert.Equal(Today, result.RequestedDeliveryDate); Assert.Equal("note", result.Note);
        Assert.Equal(allocated ? 200m : 0m, result.SubtotalAmount); Assert.Equal(allocated ? 20m : 0m, result.DiscountAmount); Assert.Equal(allocated ? 180m : 0m, result.FinalAmount);
        Assert.Equal(!allocated, result.FinalPricePendingAllocation); Assert.Equal(allocated ? "Allocated" : "Allocating", result.AllocationState); Assert.Equal(1, result.Version);
        Assert.Equal(Now.AddMinutes(-5), result.CreatedAt); Assert.Equal(Now.AddMinutes(-5), result.UpdatedAt); Assert.Equal(Now.AddMinutes(-5), result.ServerReceivedAt);
        Assert.Equal(!allocated, result.IsDemandOrder); Assert.False(result.AwaitingStaffReview); Assert.Equal(allocated ? ClientKey : (Guid?)null, result.ParentSalesOrderId); Assert.Null(result.DeliveryWaveId); Assert.Null(result.RejectionReason); Assert.Null(result.OfflineEstimatedAmount); Assert.False(result.HasOfflineDifference);
        var line = Assert.Single(result.Lines); Assert.Equal(Line.Id, line.Id); Assert.Equal(ProductId, line.ProductId); Assert.Equal("SKU01", line.Sku); Assert.Equal("Milk", line.ProductName); Assert.Equal(2m, line.Quantity);
        Assert.Equal(100m, line.UnitPrice); Assert.Equal(200m, line.GrossAmount); Assert.Equal(allocated ? 20m : 0m, line.DiscountAmount); Assert.Equal(allocated ? 180m : 200m, line.NetAmount); Assert.Equal(PriceId, line.ProductPriceId);
        if (allocated)
        {
            var allocation = Assert.Single(line.Allocations); Assert.Equal(2m, allocation.Quantity); Assert.Equal("B01", allocation.BatchCode); Assert.Equal("WH01", allocation.WarehouseCode); Assert.Equal(180m, allocation.NetAmount);
            Assert.Equal(role == SystemRoles.Retailer ? 0m : 1200m, allocation.DistanceMeters); Assert.Equal(role == SystemRoles.Retailer ? 0m : .75m, allocation.WeightedScore);
        }
        else Assert.Empty(line.Allocations);
        Assert.Equal(role == SystemRoles.Retailer ? "" : "Sku", line.Mlor.SourceScope); Assert.Equal(role == SystemRoles.Retailer ? null : (Guid?)RuleId, line.Mlor.SourceRuleId); Assert.Equal(role == SystemRoles.Retailer ? 0 : 2, line.Mlor.SourceVersion); Assert.Equal(role == SystemRoles.Retailer ? 0m : .25m, line.Mlor.MinimumLifeRatio);
        var history = Assert.Single(result.History); Assert.Null(history.FromStatus); Assert.Equal(OrderStatuses.Allocating, history.ToStatus); Assert.Equal(Actor, history.ChangedByUserId); Assert.Equal(Now.AddMinutes(-5), history.ChangedAt);
        Assert.Empty(result.Shipments); Assert.Equal(0m, result.QuantityPromotionTotal); Assert.Equal(allocated ? 20m : 0m, result.ShelfLifeDiscountTotal); NoWrites();
        Assert.Equal((OrderId, Actor, role), Store.Calls.Single(c => c.Method == "CanViewAsync").Argument);
    }
    internal void PaymentChecked(OrderDetailResult result, decimal expectedOutstanding, decimal confirmed)
    {
        var payment = Assert.IsType<OrderPaymentSummaryResult>(result.Payment); Assert.Equal(OrderPaymentMethods.Credit, payment.Method); Assert.Equal(confirmed >= 150 ? "Paid" : "PartiallyPaid", payment.Status);
        Assert.Equal(200m, payment.Amount); Assert.Equal(150m, payment.AdjustedAmount); Assert.Equal(confirmed, payment.ConfirmedAmount); Assert.Equal(expectedOutstanding, payment.OutstandingAmount); Assert.Null(payment.DueDate); Assert.False(payment.IsOverdue); NoWrites();
    }
    internal void Listed(PagedOrderResult result, int page = 1, int size = 20, int total = 1)
    {
        Assert.Equal(page, result.Page); Assert.Equal(size, result.PageSize); Assert.Equal(total, result.TotalCount); var item = Assert.Single(result.Items);
        Assert.Equal(OrderId, item.Id); Assert.Equal("DH-0000000002", item.OrderCode); Assert.Equal(RetailerId, item.RetailerId); Assert.Equal("R01", item.RetailerCode); Assert.Equal("Corner store", item.RetailerName);
        Assert.Equal(GroupId, item.SalesGroupId); Assert.Equal(Actor, item.CreatedByUserId); Assert.Equal(Order.Status, item.Status); Assert.Equal(OrderSources.Assisted, item.Source);
        Assert.Equal(0m, item.FinalAmount); Assert.True(item.FinalPricePendingAllocation); Assert.Equal(2, item.TotalCartons); Assert.Equal(1, item.LineCount); Assert.Equal(0, item.ShipmentCount); Assert.Equal(1, item.Version); Assert.True(item.IsDemandOrder); Assert.Equal(Now.AddMinutes(-5), item.CreatedAt); NoWrites();
    }
    internal void Page() { Store.PageRows.Add(View); Store.PageTotal = 1; }
    internal Task<OrderDetailResult> Retry(int version = 1, string role = SystemRoles.Sales) => Service.RetryAllocationAsync(OrderId, version, Actor, role, Token);
    internal Task<OrderDetailResult> Revise(CreateAssistedOrderData? request = null, int version = 1, string role = SystemRoles.Sales) => Service.ReviseShortageAsync(OrderId, version, request ?? Revision, Actor, role, Token);
    internal Task<OrderDetailResult> Withdraw(int version = 1, string role = SystemRoles.Sales, string? reason = " reason ") => Service.CancelAsync(OrderId, version, Actor, role, reason, Token);
    internal static readonly Guid RevisionKey = Guid.Parse("af000000-0000-0000-0000-000000000031");
    internal CreateAssistedOrderData Revision => new(RevisionKey, RetailerId, OrderPaymentMethods.Credit, Today, null, "note", [new(ProductId, 3)]);
    internal void SavedRevision(string hash, decimal quantity = 3, decimal amount = 300)
    {
        Order.IsDemandOrder = false; Order.Status = OrderStatuses.Allocating; Order.Version = 2; Order.SubtotalAmount = amount; Order.FinalAmount = amount;
        Order.UpdatedAt = Now; Order.RejectionReason = null; Line.OrderedQuantity = quantity; Line.GrossAmount = amount; Line.NetAmount = amount;
        var history = new OrderStatusHistory { Id = Guid.NewGuid(), SalesOrderId = OrderId, FromStatus = OrderStatuses.OutOfStock,
            ToStatus = OrderStatuses.Allocating, ChangedByUserId = Actor, ChangedAt = Now, Reason = "Người đặt điều chỉnh giỏ hàng sau khi thiếu hàng." };
        View = View with { History = View.History.Append(history).ToArray() };
        Store.Revisions[(OrderId, RevisionKey)] = new AuditLog { Id = Guid.NewGuid(), EntityId = OrderId, EntityName = "SalesOrder", UserAccountId = Actor,
            Action = "OrderShortageRevised", Reason = "shortage:" + RevisionKey.ToString("N"), CreatedAt = Now,
            NewValues = System.Text.Json.JsonSerializer.Serialize(new { requestHash = hash, expectedVersion = 1 }) };
    }
    internal void Shortage()
    {
        Order.IsDemandOrder = false; Order.Status = OrderStatuses.OutOfStock; Order.PaymentMethod = OrderPaymentMethods.Credit;
        Order.SubtotalAmount = 200; Order.FinalAmount = 200; Order.RejectionReason = "No eligible inventory";
        capture.Price(300, 0, 300);
    }
    internal async Task CommandError(Func<Task> action, string code, string message, int transactions = 1)
    {
        var error = await Assert.ThrowsAsync<OrderOperationException>(action); Assert.Equal(code, error.Code); Assert.Equal(message, error.Message); NoCommandWrites(transactions);
    }
    internal void NoCommandWrites(int transactions = 1, int clears = 0)
    {
        Assert.Empty(Store.AddedOrders); Assert.Empty(Store.AddedLines); Assert.Empty(Store.AddedHistory); Assert.Empty(Store.AddedAudits); Assert.Equal(0, Store.Saves); Assert.Equal(0, Store.Replacements);
        Assert.Equal(transactions, Store.Transactions); Assert.Equal(clears, Store.Clears); capture.AllTokens();
    }
    internal void Retried(OrderDetailResult result, string from = OrderStatuses.AllocationFailed, int version = 2)
    {
        Assert.Equal(OrderId, result.Id); Assert.Equal(Order.OrderCode, result.OrderCode); Assert.Equal(OrderStatuses.Allocating, result.Status); Assert.Equal(version, result.Version); Assert.Equal(Now, result.UpdatedAt);
        Assert.Equal(OrderStatuses.Allocating, Order.Status); Assert.Equal(version, Order.Version); Assert.Equal(Now, Order.UpdatedAt); Assert.Equal(new string('A', 64), Order.RequestHash); Assert.Equal(ClientKey, Order.ClientOrderKey);
        Assert.Equal(1, Store.Transactions); Assert.Equal(1, Store.Saves); Assert.Equal(1, Store.Clears); Assert.Empty(Store.AddedOrders); Assert.Empty(Store.AddedLines); Assert.Empty(Store.AddedAudits); Assert.Equal(0, Store.Replacements); Assert.Empty(Pricing.Calls);
        var history = Assert.Single(Store.AddedHistory); Assert.Equal(OrderId, history.SalesOrderId); Assert.Equal(from, history.FromStatus); Assert.Equal(OrderStatuses.Allocating, history.ToStatus); Assert.Equal(Actor, history.ChangedByUserId); Assert.Equal(Now, history.ChangedAt);
        Assert.Equal("Đưa PO về đợt phân bổ kế tiếp.", history.Reason); Assert.Equal(2, result.History.Count); Assert.Equal(OrderId, Store.Calls.Single(c => c.Method == "LockOrderAsync").Argument); capture.AllTokens();
    }
    internal void Revised(OrderDetailResult result, string address = "Registered address")
    {
        Assert.Equal(OrderId, result.Id); Assert.Equal("DH-0000000002", result.OrderCode); Assert.Equal(OrderStatuses.Allocating, result.Status); Assert.Equal(2, result.Version); Assert.Equal(300m, result.FinalAmount); Assert.Equal(300m, result.SubtotalAmount); Assert.Equal(0m, result.DiscountAmount);
        Assert.False(result.IsDemandOrder); Assert.Equal(Today, result.RequestedDeliveryDate); Assert.Equal(address, result.DeliveryAddress); Assert.Equal("note", result.Note); Assert.Equal(OrderPaymentMethods.Credit, result.PaymentMethod); Assert.Equal(7, result.CreditTermDays); Assert.Null(result.RejectionReason);
        Assert.Equal(ClientKey, Order.ClientOrderKey); Assert.Equal(new string('A', 64), Order.RequestHash); Assert.Equal(Now.AddMinutes(-5), Order.CreatedAt); Assert.Equal(Now.AddMinutes(-5), Order.ServerReceivedAt); Assert.Equal(Now, Order.UpdatedAt); Assert.Equal(Actor, Order.ResponsibleSalesUserIdAtOrder);
        Assert.Empty(Store.AddedOrders); Assert.Equal(1, Store.Replacements); Assert.Equal(1, Store.Saves); Assert.Equal(1, Store.Transactions); Assert.Equal(1, Store.Clears);
        var line = Assert.Single(Store.AddedLines); Assert.Same(line, Assert.Single(Store.Lines)); Assert.Equal(OrderId, line.SalesOrderId); Assert.Equal(ProductId, line.ProductId); Assert.Equal(3m, line.OrderedQuantity); Assert.Equal(300m, line.GrossAmount); Assert.Equal(300m, line.NetAmount); Assert.Equal(PriceId, line.ProductPriceId); Assert.Equal(2, line.MlorSourceVersion); Assert.Equal(.25m, line.MlorMinimumLifeRatio);
        var output = Assert.Single(result.Lines); Assert.Equal(line.Id, output.Id); Assert.Equal(3m, output.Quantity); Assert.Equal(300m, output.NetAmount);
        var history = Assert.Single(Store.AddedHistory); Assert.Equal(OrderStatuses.OutOfStock, history.FromStatus); Assert.Equal(OrderStatuses.Allocating, history.ToStatus); Assert.Equal(Actor, history.ChangedByUserId); Assert.Equal(Now, history.ChangedAt);
        Assert.Equal("Người đặt điều chỉnh giỏ hàng sau khi thiếu hàng.", history.Reason); Assert.Equal(2, result.History.Count);
        var audit = Assert.Single(Store.AddedAudits); Assert.Equal("OrderShortageRevised", audit.Action); Assert.Equal(OrderId, audit.EntityId); Assert.Equal("SalesOrder", audit.EntityName); Assert.Equal(Actor, audit.UserAccountId); Assert.Equal(Now, audit.CreatedAt); Assert.Equal("shortage:" + RevisionKey.ToString("N"), audit.Reason);
        using var old = System.Text.Json.JsonDocument.Parse(audit.OldValues!); var previous = Assert.Single(old.RootElement.EnumerateArray()); Assert.Equal(ProductId, previous.GetProperty("productId").GetGuid()); Assert.Equal(2m, previous.GetProperty("orderedQuantity").GetDecimal()); Assert.Equal(200m, previous.GetProperty("netAmount").GetDecimal());
        var price = Assert.Single(Pricing.Calls); Assert.Equal(new[] { (ProductId, 3) }, price.Lines); Assert.Equal(RetailerId, price.Retailer); Assert.Equal(Now, price.At); capture.AllTokens();
    }
    public void Dispose() => capture.Dispose();
}
