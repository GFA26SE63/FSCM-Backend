using FSCM.Application.Features.Shipments;
using FSCM.Application.Features.Orders;
using FSCM.Domain.Authorization;
using FSCM.Domain.Entities;
using static FSCM.UnitTests.Shipments.ShipmentFixture;
namespace FSCM.UnitTests.Shipments;

[Trait("ProductionMethod", "ShipmentService.DispatchAsync(Guid id, DispatchShipmentData data, Guid actorUserId, string actorRole, CancellationToken cancellationToken)")]
public sealed class ShipmentDispatchTests
{
    private static ShipmentFixture Ready(decimal capacity = 20)
    {
        var f = new ShipmentFixture(); ShipmentAssignmentTests.Transport(f, capacity);
        f.Row.DriverId = f.Store.Driver!.Id; f.Row.VehicleId = f.Store.Vehicle!.Id;
        f.Row.Status = ShipmentStatuses.Issued; f.Row.IssuedAt = Now.AddMinutes(-20); f.Order.Status = OrderStatuses.Issued;
        f.Store.Labels.Add(new(new() { Id = Guid.Parse("b3000000-0000-0000-0000-000000000012"), BatchId = BatchId, CurrentWarehouseId = WarehouseId, QrCode = "QR01", Quantity = 10, Status = "Picked", Version = 4, GeneratedAt = Now.AddDays(-1), UpdatedAt = Now.AddMinutes(-20) }, BatchId));
        return f;
    }
    private static Task<ShipmentResult> Dispatch(ShipmentFixture f, int version = 2, string role = SystemRoles.Operator)
        => f.Service.DispatchAsync(Id, new(version), Actor, role, f.Token);
    private static void Dispatched(ShipmentFixture f, ShipmentResult result)
    {
        Assert.Equal(Id, result.Id); Assert.Equal(ShipmentStatuses.Delivering, result.Status); Assert.Equal(3, result.Version);
        Assert.Equal(Now, result.DispatchedAt); Assert.Equal(Now.AddMinutes(-20), result.IssuedAt);
        Assert.Equal(10m, result.TotalQuantity); Assert.Equal(0m, result.ReceivedQuantity);
        var label = Assert.Single(f.Store.Labels).Label; Assert.Equal("InTransit", label.Status); Assert.Equal(5, label.Version); Assert.Equal(Now, label.UpdatedAt); Assert.Equal(WarehouseId, label.CurrentWarehouseId);
        var ev = Assert.Single(f.Store.LabelEvents); Assert.Equal(label.Id, ev.BatchQrLabelId); Assert.Equal(WarehouseId, ev.WarehouseId); Assert.Equal(Actor, ev.PerformedByUserId);
        Assert.Equal($"shipment-dispatch:{Id:N}:1", ev.OperationKey); Assert.Equal("Dispatched", ev.EventType); Assert.Equal("Picked", ev.FromStatus); Assert.Equal("InTransit", ev.ToStatus); Assert.Equal(10m, ev.Quantity);
        Assert.Equal("DH-0000000001", ev.ReferenceCode); Assert.Equal("Dispatched with GH-00001000", ev.Note); Assert.Equal(Now, ev.OccurredAt);
        Assert.Equal(1, f.Store.Transactions); Assert.Equal(1, f.Store.Saves); Assert.Equal(1, f.Store.Clears); f.Tokens();
        Assert.Empty(f.Store.InventoryTransactions);
    }
    private static async Task Rejected(ShipmentFixture f, string code, string message, int version = 2, string role = SystemRoles.Operator)
    {
        await f.Error(() => Dispatch(f, version, role), code, message, 1);
        var label = Assert.Single(f.Store.Labels).Label; Assert.Equal("Picked", label.Status); Assert.Equal(4, label.Version); Assert.Empty(f.Store.LabelEvents); Assert.Null(f.Row.DispatchedAt);
    }
    [Fact, Trait("CaseId", "SHIPMENT-DISPATCH-01"), Trait("Classification", "N")]
    public async Task Last_warehouse_dispatch_moves_the_order_and_records_history()
    {
        using var f = Ready(20); var result = await Dispatch(f); Dispatched(f, result); Assert.Equal(OrderStatuses.Delivering, f.Order.Status); Assert.Equal(4, f.Order.Version); Assert.Equal(Now, f.Order.UpdatedAt);
        var history = Assert.Single(f.Store.History); Assert.Equal(OrderId, history.SalesOrderId); Assert.Equal(OrderStatuses.Issued, history.FromStatus); Assert.Equal(OrderStatuses.Delivering, history.ToStatus); Assert.Equal(Actor, history.ChangedByUserId); Assert.Equal(Now, history.ChangedAt); Assert.Equal("All warehouse shipments were handed to transport", history.Reason);
    }

    [Fact, Trait("CaseId", "SHIPMENT-DISPATCH-02"), Trait("Classification", "N")]
    public async Task An_undispatched_sibling_keeps_the_order_issued()
    {
        using var f = Ready(20); f.Store.Siblings.Add(new() { Id = Guid.NewGuid(), SalesOrderId = OrderId, WarehouseId = Guid.NewGuid(), Status = ShipmentStatuses.Issued, ShipmentCode = "GH-00001001", TotalQuantity = 5 });
        Dispatched(f, await Dispatch(f)); Assert.Equal(OrderStatuses.Issued, f.Order.Status); Assert.Equal(3, f.Order.Version); Assert.Empty(f.Store.History);
    }

    [Fact, Trait("CaseId", "SHIPMENT-DISPATCH-03"), Trait("Classification", "A")]
    public async Task Unknown_shipment_has_no_label_or_stock_side_effects()
    {
        using var f = Ready(20); f.Store.View = null; await Rejected(f, "not_found", "Shipment was not found.");
    }

    [Fact, Trait("CaseId", "SHIPMENT-DISPATCH-04"), Trait("Classification", "A")]
    public async Task Keeper_without_warehouse_access_cannot_dispatch()
    {
        using var f = Ready(20); f.Store.AccessibleWarehouses.Clear(); await Rejected(f, "forbidden", "You cannot dispatch this warehouse shipments.", role: SystemRoles.WarehouseKeeper);
    }

    [Fact, Trait("CaseId", "SHIPMENT-DISPATCH-05"), Trait("Classification", "A")]
    public async Task Ready_part_must_be_issued_before_dispatch()
    {
        using var f = Ready(20); f.Row.Status = ShipmentStatuses.Ready; await Rejected(f, "conflict", "Only an issued shipment can start delivery.");
    }

    [Fact, Trait("CaseId", "SHIPMENT-DISPATCH-06"), Trait("Classification", "A")]
    public async Task Stale_version_prevents_dispatch()
    {
        using var f = Ready(20); await Rejected(f, "conflict", "Shipment version is 2; refresh and retry.", 1);
    }

    [Fact, Trait("CaseId", "SHIPMENT-DISPATCH-07"), Trait("Classification", "A")]
    public async Task Missing_transport_assignment_prevents_dispatch()
    {
        using var f = Ready(20); f.Row.DriverId = null; f.Row.VehicleId = null; await Rejected(f, "conflict", "Assign a driver and vehicle before dispatching the shipment.");
    }

    [Fact, Trait("CaseId", "SHIPMENT-DISPATCH-08"), Trait("Classification", "A")]
    public async Task Labels_for_a_different_batch_cannot_dispatch()
    {
        using var f = Ready(20); f.Store.Labels[0] = f.Store.Labels[0] with { BatchId = Guid.NewGuid() }; await Rejected(f, "conflict", "QR labels do not match the batch quantities for this shipment.");
    }

    [Fact, Trait("CaseId", "SHIPMENT-DISPATCH-09"), Trait("Classification", "B")]
    public async Task Delivering_replay_bypasses_stale_version_without_writing_again()
    {
        using var f = Ready(20); f.Row.Status = ShipmentStatuses.Delivering; f.Row.DispatchedAt = Now.AddMinutes(-10); f.Store.Labels[0].Label.Status = "InTransit";
        var result = await Dispatch(f, 0); Assert.Equal(ShipmentStatuses.Delivering, result.Status); Assert.Equal(2, result.Version); Assert.Equal(Now.AddMinutes(-10), result.DispatchedAt);
        Assert.Equal(0, f.Store.Saves); Assert.Equal(1, f.Store.Clears); Assert.Empty(f.Store.LabelEvents); Assert.Empty(f.Store.History); Assert.DoesNotContain(f.Store.Calls, c => c.Method == "FindDriverAsync"); f.Tokens();
    }

    [Fact, Trait("CaseId", "SHIPMENT-DISPATCH-10"), Trait("Classification", "B")]
    public async Task Transport_with_exact_capacity_can_dispatch()
    {
        using var f = Ready(10); Dispatched(f, await Dispatch(f)); Assert.Equal(OrderStatuses.Delivering, f.Order.Status);
    }

}
