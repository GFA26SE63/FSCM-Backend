using FSCM.Application.Features.Deliveries;
using FSCM.Application.Features.Orders;
using FSCM.Domain.Authorization;
using FSCM.Domain.Entities;
using static FSCM.UnitTests.Deliveries.TransportFixture;

namespace FSCM.UnitTests.Deliveries;

internal sealed class DeliveryReadFixture : IDisposable
{
    internal static readonly Guid Id = Guid.Parse("b6000000-0000-0000-0000-000000000001");
    internal static readonly Guid OrderId = Guid.Parse("b6000000-0000-0000-0000-000000000002");
    internal static readonly Guid RetailerId = Guid.Parse("b6000000-0000-0000-0000-000000000003");
    internal static readonly Guid Actor = Guid.Parse("b6000000-0000-0000-0000-000000000004");
    private readonly TransportFixture transport = new();
    internal TransportStore Store => transport.Store;
    internal CancellationToken Token => transport.Token;
    internal DeliveryService Service => transport.Service;
    internal DeliveryReadFixture()
    {
        Store.DeliveryView = new(new() { Id = Id, SalesOrderId = OrderId, DriverId = DriverId, VehicleId = VehicleId, OperationKey = "dispatch-01", Status = "Delivering", Version = 2, AssignedAt = Now.AddHours(-2), DispatchedAt = Now.AddHours(-1), DriverCodeSnapshot = "DRV-10", DriverNameSnapshot = "Original driver", DriverPhoneSnapshot = "0901234567", DriverLicenseSnapshot = "LIC01", PlateNumberSnapshot = "51C-12345", VehicleTypeSnapshot = "Original truck", Note = "Delivery note" },
            new() { Id = OrderId, OrderCode = "DH-0000000001", RetailerId = RetailerId, RetailerCodeSnapshot = "10005000", RetailerNameSnapshot = "Original shop", CreatedByUserId = Actor, Status = OrderStatuses.Delivering, Version = 3 },
            new() { Id = RetailerId, Code = "10005000", Name = "Current shop", UserAccountId = Actor }, null, []);
    }
    internal void Receipt()
    {
        var view = Store.DeliveryView!; var receipt = new ReceiptConfirmation { Id = Guid.Parse("b6000000-0000-0000-0000-000000000005"), SalesOrderId = OrderId, ConfirmedByRetailerUserId = Actor, OperationKey = "receipt-01", RequestHash = new string('a', 64), Status = "Confirmed", ConfirmedAt = Now, Note = "Received", CreatedAt = Now };
        view.Delivery.Status = "Delivered"; view.Delivery.DeliveredAt = Now; view.Order.Status = OrderStatuses.Delivered;
        Store.DeliveryView = view with { Receipt = receipt, ReceiptItems = [new(new() { Id = Guid.Parse("b6000000-0000-0000-0000-000000000006"), ReceiptConfirmationId = receipt.Id, BatchId = Guid.Parse("b6000000-0000-0000-0000-000000000007"), BatchQrLabelId = Guid.Parse("b6000000-0000-0000-0000-000000000008"), ExpectedQuantity = 10, ReceivedQuantity = 10, ScannedAt = Now }, "QR01")] };
    }
    internal Task<DeliveryResult> Read() => Service.GetByOrderAsync(OrderId, Actor, SystemRoles.Retailer, Token);
    internal Task<IReadOnlyCollection<DeliveryResult>> List(string? status = null) => Service.ListAsync(Actor, SystemRoles.Operator, status, Token);
    internal void Header(DeliveryResult result, bool received = false)
    {
        Assert.Equal(Id, result.Id); Assert.Equal(OrderId, result.OrderId); Assert.Equal("DH-0000000001", result.OrderCode); Assert.Equal(RetailerId, result.RetailerId); Assert.Equal("10005000", result.RetailerCode); Assert.Equal("Original shop", result.RetailerName);
        Assert.Equal(received ? OrderStatuses.Delivered : OrderStatuses.Delivering, result.OrderStatus); Assert.Equal(3, result.OrderVersion); Assert.Equal(DriverId, result.DriverId); Assert.Equal("DRV-10", result.DriverCode); Assert.Equal("Original driver", result.DriverName); Assert.Equal("0901234567", result.DriverPhone); Assert.Equal("LIC01", result.DriverLicenseNumber);
        Assert.Equal(VehicleId, result.VehicleId); Assert.Equal("51C-12345", result.PlateNumber); Assert.Equal("Original truck", result.VehicleType); Assert.Equal(received ? "Delivered" : "Delivering", result.Status); Assert.Equal(2, result.Version); Assert.Equal(Now.AddHours(-2), result.AssignedAt); Assert.Equal(Now.AddHours(-1), result.DispatchedAt); Assert.Equal(received ? Now : (DateTimeOffset?)null, result.DeliveredAt); Assert.Equal("Delivery note", result.Note); NoWrites();
    }
    internal void ReceiptResult(DeliveryResult result)
    {
        Header(result, true); var receipt = Assert.IsType<ReceiptConfirmationResult>(result.Receipt); Assert.Equal(Guid.Parse("b6000000-0000-0000-0000-000000000005"), receipt.Id); Assert.Equal(Actor, receipt.ConfirmedByRetailerUserId); Assert.Equal("Confirmed", receipt.Status); Assert.Equal(Now, receipt.ConfirmedAt); Assert.Equal("Received", receipt.Note);
        Assert.Equal(new ReceiptItemResult(Guid.Parse("b6000000-0000-0000-0000-000000000006"), Guid.Parse("b6000000-0000-0000-0000-000000000007"), Guid.Parse("b6000000-0000-0000-0000-000000000008"), "QR01", 10, 10, Now), Assert.Single(receipt.Items));
    }
    internal void NoWrites(CancellationToken? expectedToken = null) { Assert.Equal(0, Store.Saves); Assert.Empty(Store.AddedDrivers); Assert.Empty(Store.AddedVehicles); transport.Tokens(expectedToken); }
    internal async Task Error(Func<Task> action, string code, string message) { await transport.Error(action, code, message); NoWrites(); }
    public void Dispose() => transport.Dispose();
}

internal sealed partial class TransportStore
{
    internal DeliveryView? DeliveryView;
    internal List<DeliveryView> OtherDeliveries { get; } = [];
    public Task<DeliveryView?> FindByOrderAsync(Guid orderId, bool forUpdate, CancellationToken ct)
    { Call(nameof(FindByOrderAsync), (orderId, forUpdate), ct); return Task.FromResult(DeliveryView?.Order.Id == orderId ? DeliveryView : null); }
    public Task<bool> CanViewAsync(DeliveryView view, Guid actor, string role, CancellationToken ct)
    {
        Call(nameof(CanViewAsync), (view.Delivery.Id, actor, role), ct);
        return Task.FromResult(role is SystemRoles.Admin or SystemRoles.Operator || role == SystemRoles.Sales && view.Order.CreatedByUserId == actor || role == SystemRoles.Retailer && view.Retailer.UserAccountId == actor);
    }
    public Task<IReadOnlyCollection<DeliveryView>> ListAsync(Guid actor, string role, string? status, CancellationToken ct)
    {
        Call(nameof(ListAsync), (actor, role, status), ct);
        ct.ThrowIfCancellationRequested();
        var rows = DeliveryView is null ? OtherDeliveries : OtherDeliveries.Prepend(DeliveryView);
        return Task.FromResult<IReadOnlyCollection<DeliveryView>>(rows.Where(v => (string.IsNullOrWhiteSpace(status) || v.Delivery.Status == status) && (role is SystemRoles.Admin or SystemRoles.Operator || role == SystemRoles.Sales && v.Order.CreatedByUserId == actor || role == SystemRoles.Retailer && v.Retailer.UserAccountId == actor)).OrderByDescending(v => v.Delivery.AssignedAt).ToArray());
    }
}
