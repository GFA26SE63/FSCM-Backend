using FSCM.Application.Features.Shipments;
using FSCM.Application.Features.Orders;
using FSCM.Domain.Authorization;
using FSCM.Domain.Entities;
using static FSCM.UnitTests.Shipments.ShipmentFixture;
namespace FSCM.UnitTests.Shipments;

[Trait("ProductionMethod", "ShipmentService.AssignAsync(Guid id, AssignShipmentData data, string actorRole, CancellationToken cancellationToken, Guid actorUserId = default)")]
public sealed class ShipmentAssignmentTests
{
    internal static void Transport(ShipmentFixture f, decimal capacity = 20)
    {
        f.Store.Driver = new() { Id = Guid.Parse("b3000000-0000-0000-0000-000000000010"), WarehouseId = WarehouseId, Code = "DR01", FullName = "Driver One", Phone = "0901234567", LicenseNumber = "LIC01", IsActive = true };
        f.Store.Vehicle = new() { Id = Guid.Parse("b3000000-0000-0000-0000-000000000011"), WarehouseId = WarehouseId, PlateNumber = "51C-12345", VehicleType = "Truck", Capacity = capacity, IsActive = true };
    }
    private static Task<ShipmentResult> Assign(ShipmentFixture f, int version = 2, string role = SystemRoles.Operator)
        => f.Service.AssignAsync(Id, new(f.Store.Driver!.Id, f.Store.Vehicle!.Id, version), role, f.Token, Actor);
    private static void Assigned(ShipmentFixture f, ShipmentResult result)
    {
        Assert.Equal(Id, result.Id); Assert.Equal(ShipmentStatuses.Ready, result.Status); Assert.Equal(3, result.Version);
        Assert.Equal(f.Store.Driver!.Id, result.DriverId); Assert.Equal(f.Store.Vehicle!.Id, result.VehicleId);
        Assert.Equal("DR01", f.Row.DriverCodeSnapshot); Assert.Equal("Driver One", f.Row.DriverNameSnapshot);
        Assert.Equal("0901234567", f.Row.DriverPhoneSnapshot); Assert.Equal("LIC01", f.Row.DriverLicenseSnapshot);
        Assert.Equal("51C-12345", f.Row.PlateNumberSnapshot); Assert.Equal("Truck", f.Row.VehicleTypeSnapshot);
        Assert.Equal(Now, f.Row.AssignedAt); Assert.Equal(Now, f.Row.UpdatedAt);
        Assert.Equal(1, f.Store.Saves); Assert.Equal(1, f.Store.Transactions); Assert.Equal(1, f.Store.Clears);
        Assert.Empty(f.Store.History); Assert.Equal(OrderStatuses.Picking, f.Order.Status); Assert.Equal(3, f.Order.Version);
        f.Tokens();
    }
    [Fact, Trait("CaseId", "SHIPMENT-ASSIGN-01"), Trait("Classification", "N")]
    public async Task Assignment_captures_transport_snapshots_without_changing_stock_or_status()
    {
        using var f = new ShipmentFixture(); Transport(f); Assigned(f, await Assign(f));
    }

    [Fact, Trait("CaseId", "SHIPMENT-ASSIGN-02"), Trait("Classification", "N")]
    public async Task Clearing_an_issued_assignment_records_history_and_keeps_issue_state()
    {
        using var f = new ShipmentFixture(); Transport(f); f.Row.Status = ShipmentStatuses.Issued; f.Row.IssuedAt = Now.AddMinutes(-20);
        f.Row.DriverId = f.Store.Driver!.Id; f.Row.VehicleId = f.Store.Vehicle!.Id; f.Row.DriverCodeSnapshot = "DR01"; f.Row.PlateNumberSnapshot = "51C-12345";
        var result = await f.Service.AssignAsync(Id, new(null, null, 2, "  route cancelled  "), SystemRoles.Operator, f.Token, Actor);
        Assert.Equal(ShipmentStatuses.Issued, result.Status); Assert.Equal(Now.AddMinutes(-20), result.IssuedAt); Assert.Equal(3, result.Version);
        Assert.Null(result.DriverId); Assert.Null(result.VehicleId); Assert.Null(f.Row.AssignedAt); Assert.Null(f.Row.DriverCodeSnapshot); Assert.Null(f.Row.PlateNumberSnapshot);
        var history = Assert.Single(f.Store.History); Assert.Equal(OrderId, history.SalesOrderId); Assert.Equal(Actor, history.ChangedByUserId);
        Assert.Equal(OrderStatuses.Picking, history.FromStatus); Assert.Equal(OrderStatuses.Picking, history.ToStatus); Assert.Equal(Now, history.ChangedAt);
        Assert.Equal("GH-00001000: DR01/51C-12345 → bỏ phân công. route cancelled", history.Reason);
        Assert.Equal(1, f.Store.Saves); Assert.Equal(1, f.Store.Transactions); Assert.Equal(1, f.Store.Clears); f.Tokens();
    }

    [Fact, Trait("CaseId", "SHIPMENT-ASSIGN-03"), Trait("Classification", "A")]
    public async Task A_driver_without_a_vehicle_is_rejected_before_lookup()
    {
        using var f = new ShipmentFixture(); Transport(f); await f.Error(() => f.Service.AssignAsync(Id, new(f.Store.Driver!.Id, null, 2), SystemRoles.Operator, f.Token, Actor), "validation_error", "Driver and vehicle must be supplied together.", 1);
        Assert.DoesNotContain(f.Store.Calls, c => c.Method == "FindByIdAsync");
    }

    [Fact, Trait("CaseId", "SHIPMENT-ASSIGN-04"), Trait("Classification", "A")]
    public async Task An_unknown_shipment_cannot_be_assigned()
    {
        using var f = new ShipmentFixture(); Transport(f); f.Store.View = null; await f.Error(() => Assign(f), "not_found", "Shipment was not found.", 1);
    }

    [Fact, Trait("CaseId", "SHIPMENT-ASSIGN-05"), Trait("Classification", "A")]
    public async Task A_keeper_outside_the_warehouse_cannot_assign_transport()
    {
        using var f = new ShipmentFixture(); Transport(f); f.Store.AccessibleWarehouses.Clear(); await f.Error(() => Assign(f, role: SystemRoles.WarehouseKeeper), "forbidden", "You cannot assign transport for this warehouse.", 1);
    }

    [Fact, Trait("CaseId", "SHIPMENT-ASSIGN-06"), Trait("Classification", "A")]
    public async Task A_stale_version_is_rejected_before_transport_lookup()
    {
        using var f = new ShipmentFixture(); Transport(f); await f.Error(() => Assign(f, 1), "conflict", "Shipment version is 2; refresh and retry.", 1); Assert.DoesNotContain(f.Store.Calls, c => c.Method == "FindDriverAsync");
    }

    [Fact, Trait("CaseId", "SHIPMENT-ASSIGN-07"), Trait("Classification", "A")]
    public async Task A_delivering_shipment_cannot_be_assigned()
    {
        using var f = new ShipmentFixture(); Transport(f); f.Row.Status = ShipmentStatuses.Delivering; await f.Error(() => Assign(f), "conflict", "Only a ready or issued shipment can be assigned a driver and vehicle.", 1); Assert.Equal(ShipmentStatuses.Delivering, f.Row.Status);
    }

    [Fact, Trait("CaseId", "SHIPMENT-ASSIGN-08"), Trait("Classification", "A")]
    public async Task Busy_transport_is_rejected_without_saving()
    {
        using var f = new ShipmentFixture(); Transport(f); f.Store.TransportBusy = true; await f.Error(() => Assign(f), "conflict", "Driver or vehicle is already assigned to an active delivery or transfer.", 1); Assert.Null(f.Row.DriverId);
    }

    [Fact, Trait("CaseId", "SHIPMENT-ASSIGN-09"), Trait("Classification", "B")]
    public async Task Vehicle_capacity_equal_to_the_part_quantity_is_accepted()
    {
        using var f = new ShipmentFixture(); Transport(f, 10); Assigned(f, await Assign(f));
    }

    [Fact, Trait("CaseId", "SHIPMENT-ASSIGN-10"), Trait("Classification", "B")]
    public async Task Vehicle_capacity_one_carton_below_the_part_quantity_is_rejected()
    {
        using var f = new ShipmentFixture(); Transport(f, 9); await f.Error(() => Assign(f), "conflict", "Vehicle capacity is 9 cartons but the part requires 10.", 1); Assert.Null(f.Row.VehicleId);
    }

}
