using FSCM.Application.Features.Shipments;
using FSCM.Application.Features.Orders;
using FSCM.Domain.Authorization;
using System.Text.Json;
using static FSCM.UnitTests.Shipments.ShipmentFixture;
namespace FSCM.UnitTests.Shipments;
[Trait("ProductionMethod", "ShipmentService.ScheduleDeliveryRetryAsync(Guid id, ScheduleDeliveryRetryData data, Guid actorId, string actorRole, CancellationToken cancellationToken)")]
public sealed class ShipmentScheduleRetryTests
{
    private static ShipmentFixture Ready(DateTimeOffset? scheduled = null)
    {
        var f = ShipmentOutcomeFixture.Create(); ShipmentOutcomeFixture.Recorded(f, scheduled); ShipmentAssignmentTests.Transport(f);
        f.Row.DriverId = f.Store.Driver!.Id; f.Row.VehicleId = f.Store.Vehicle!.Id; return f;
    }
    private static void Saved(ShipmentFixture f, ShipmentResult result, string reason)
    {
        Assert.Equal(Id, result.Id); Assert.Equal(3, result.Version); Assert.Equal(Now, result.UpdatedAt); Assert.Equal(0m, result.ReceivedQuantity);
        Assert.Equal(1, f.Store.Transactions); Assert.Equal(1, f.Store.Saves); Assert.Equal(1, f.Store.Clears); Assert.Empty(f.Store.LabelEvents); Assert.Empty(f.Store.InventoryTransactions);
        var history = Assert.Single(f.Store.History); Assert.Equal(OrderId, history.SalesOrderId); Assert.Equal(Actor, history.ChangedByUserId); Assert.Equal(OrderStatuses.Delivering, history.FromStatus); Assert.Equal(OrderStatuses.Delivering, history.ToStatus); Assert.Equal(reason, history.Reason); Assert.Equal(Now, history.ChangedAt);
        Assert.Equal(OrderStatuses.Delivering, f.Order.Status); Assert.Equal(3, f.Order.Version); Assert.Equal("InTransit", f.Store.Labels[0].Label.Status); Assert.Equal(4, f.Store.Labels[0].Label.Version); f.Tokens();
    }
    private static Task<ShipmentResult> Schedule(ShipmentFixture f, DateTimeOffset? time = null, int version = 2, string role = SystemRoles.Operator)
        => f.Service.ScheduleDeliveryRetryAsync(Id, new(version, time ?? Now.AddHours(1)), Actor, role, f.Token);
    private static void Scheduled(ShipmentFixture f, ShipmentResult result, DateTimeOffset time, string history)
    {
        Saved(f, result, history); Assert.Equal(ShipmentStatuses.Exception, result.Status); Assert.Equal("Shop closed", result.ExceptionReason); Assert.Equal(Now.AddHours(-1), result.DispatchedAt);
        Assert.Equal(time, Assert.IsType<DeliveryOutcomeSummary>(result.DeliveryOutcome).ScheduledRetryAt);
        using var log = JsonDocument.Parse(f.Row.DeliveryOutcomeJson!); Assert.Equal(time, log.RootElement.GetProperty("ScheduledRetryAt").GetDateTimeOffset()); Assert.Single(log.RootElement.GetProperty("Attempts").EnumerateArray());
    }
    [Fact, Trait("CaseId", "SHIPMENT-SCHEDULE-RETRY-01"), Trait("Classification", "N")]
    public async Task Future_retry_keeps_stock_on_the_original_vehicle()
    {
        using var f = Ready(); Scheduled(f, await Schedule(f), Now.AddHours(1), "GH-00001000: Hẹn giao lại lúc 11/01/2027 11:00");
    }

    [Fact, Trait("CaseId", "SHIPMENT-SCHEDULE-RETRY-02"), Trait("Classification", "N")]
    public async Task Rescheduling_replaces_the_plan_without_appending_an_attempt()
    {
        using var f = Ready(); ShipmentOutcomeFixture.Recorded(f, Now.AddMinutes(30)); Scheduled(f, await Schedule(f), Now.AddHours(1), "GH-00001000: Hẹn giao lại lúc 11/01/2027 11:00");
    }

    [Fact, Trait("CaseId", "SHIPMENT-SCHEDULE-RETRY-03"), Trait("Classification", "A")]
    public async Task Unknown_shipment_cannot_be_scheduled()
    {
        using var f = Ready(); f.Store.View = null; await f.Error(() => Schedule(f), "not_found", "Shipment was not found.", 1);
    }

    [Fact, Trait("CaseId", "SHIPMENT-SCHEDULE-RETRY-04"), Trait("Classification", "A")]
    public async Task Keeper_without_warehouse_access_cannot_schedule()
    {
        using var f = Ready(); f.Store.AccessibleWarehouses.Clear(); await f.Error(() => Schedule(f, role: SystemRoles.WarehouseKeeper), "forbidden", "You cannot retry delivery from this warehouse.", 1);
    }

    [Fact, Trait("CaseId", "SHIPMENT-SCHEDULE-RETRY-05"), Trait("Classification", "A")]
    public async Task An_exception_without_an_attempt_cannot_be_scheduled()
    {
        using var f = Ready(); f.Row.DeliveryOutcomeJson = null; await f.Error(() => Schedule(f), "conflict", "This retry requires every outstanding carton to still be on the original vehicle.", 1);
    }

    [Fact, Trait("CaseId", "SHIPMENT-SCHEDULE-RETRY-06"), Trait("Classification", "A")]
    public async Task A_delivering_shipment_cannot_be_scheduled_as_an_exception()
    {
        using var f = Ready(); f.Row.Status = ShipmentStatuses.Delivering; await f.Error(() => Schedule(f), "conflict", "This retry requires every outstanding carton to still be on the original vehicle.", 1);
    }

    [Fact, Trait("CaseId", "SHIPMENT-SCHEDULE-RETRY-07"), Trait("Classification", "A")]
    public async Task Stale_version_preserves_the_existing_attempt()
    {
        using var f = Ready(); var old = f.Row.DeliveryOutcomeJson; await f.Error(() => Schedule(f, version: 1), "conflict", "Shipment changed. Refresh and retry.", 1); Assert.Equal(old, f.Row.DeliveryOutcomeJson);
    }

    [Fact, Trait("CaseId", "SHIPMENT-SCHEDULE-RETRY-08"), Trait("Classification", "A")]
    public async Task An_existing_warehouse_return_blocks_an_original_vehicle_retry()
    {
        using var f = Ready(); f.Store.WarehouseReturn = true; await f.Error(() => Schedule(f), "conflict", "Đã lập phiếu hàng về kho cho chuyến này.", 1);
    }

    [Fact, Trait("CaseId", "SHIPMENT-SCHEDULE-RETRY-09"), Trait("Classification", "B")]
    public async Task Scheduling_at_the_current_instant_is_accepted()
    {
        using var f = Ready(); Scheduled(f, await Schedule(f, Now), Now, "GH-00001000: Hẹn giao lại lúc 11/01/2027 10:00");
    }

    [Fact, Trait("CaseId", "SHIPMENT-SCHEDULE-RETRY-10"), Trait("Classification", "B")]
    public async Task Scheduling_one_tick_in_the_past_is_rejected()
    {
        using var f = Ready(); await f.Error(() => Schedule(f, Now.AddTicks(-1)), "validation_error", "The scheduled retry time must be in the future.", 1);
    }

}
[Trait("ProductionMethod", "ShipmentService.StartDeliveryRetryAsync(Guid id, int expectedVersion, Guid actorId, string actorRole, CancellationToken cancellationToken)")]
public sealed class ShipmentStartRetryTests
{
    private static ShipmentFixture Ready(DateTimeOffset? scheduled = null)
    {
        var f = ShipmentOutcomeFixture.Create(); ShipmentOutcomeFixture.Recorded(f, scheduled); ShipmentAssignmentTests.Transport(f);
        f.Row.DriverId = f.Store.Driver!.Id; f.Row.VehicleId = f.Store.Vehicle!.Id; return f;
    }
    private static void Saved(ShipmentFixture f, ShipmentResult result, string reason)
    {
        Assert.Equal(Id, result.Id); Assert.Equal(3, result.Version); Assert.Equal(Now, result.UpdatedAt); Assert.Equal(0m, result.ReceivedQuantity);
        Assert.Equal(1, f.Store.Transactions); Assert.Equal(1, f.Store.Saves); Assert.Equal(1, f.Store.Clears); Assert.Empty(f.Store.LabelEvents); Assert.Empty(f.Store.InventoryTransactions);
        var history = Assert.Single(f.Store.History); Assert.Equal(OrderId, history.SalesOrderId); Assert.Equal(Actor, history.ChangedByUserId); Assert.Equal(OrderStatuses.Delivering, history.FromStatus); Assert.Equal(OrderStatuses.Delivering, history.ToStatus); Assert.Equal(reason, history.Reason); Assert.Equal(Now, history.ChangedAt);
        Assert.Equal(OrderStatuses.Delivering, f.Order.Status); Assert.Equal(3, f.Order.Version); Assert.Equal("InTransit", f.Store.Labels[0].Label.Status); Assert.Equal(4, f.Store.Labels[0].Label.Version); f.Tokens();
    }
    private static Task<ShipmentResult> Start(ShipmentFixture f, int version = 2, string role = SystemRoles.Operator)
        => f.Service.StartDeliveryRetryAsync(Id, version, Actor, role, f.Token);
    private static void Started(ShipmentFixture f, ShipmentResult result)
    {
        Saved(f, result, "GH-00001000: Bắt đầu giao lại trên xe đang giữ hàng"); Assert.Equal(ShipmentStatuses.Delivering, result.Status); Assert.Equal(Now, result.DispatchedAt); Assert.Null(result.ExceptionReason); Assert.Null(result.DeliveryOutcome); Assert.Equal(10m, result.RetryQuantity);
    }
    [Fact, Trait("CaseId", "SHIPMENT-START-RETRY-01"), Trait("Classification", "N")]
    public async Task Due_retry_restarts_delivery_without_issuing_stock()
    {
        using var f = Ready(Now); Started(f, await Start(f));
    }

    [Fact, Trait("CaseId", "SHIPMENT-START-RETRY-02"), Trait("Classification", "N")]
    public async Task An_overdue_plan_can_start_and_preserves_its_history()
    {
        using var f = Ready(Now); ShipmentOutcomeFixture.Recorded(f, Now.AddHours(-2)); Started(f, await Start(f)); using var log = JsonDocument.Parse(f.Row.DeliveryOutcomeJson!); Assert.Equal(Now.AddHours(-2), log.RootElement.GetProperty("ScheduledRetryAt").GetDateTimeOffset()); Assert.Single(log.RootElement.GetProperty("Attempts").EnumerateArray());
    }

    [Fact, Trait("CaseId", "SHIPMENT-START-RETRY-03"), Trait("Classification", "A")]
    public async Task Keeper_without_access_cannot_start_retry()
    {
        using var f = Ready(Now); f.Store.AccessibleWarehouses.Clear(); await f.Error(() => Start(f, role: SystemRoles.WarehouseKeeper), "forbidden", "You cannot retry delivery from this warehouse.", 1);
    }

    [Fact, Trait("CaseId", "SHIPMENT-START-RETRY-04"), Trait("Classification", "A")]
    public async Task Stale_version_cannot_start_retry()
    {
        using var f = Ready(Now); await f.Error(() => Start(f, 1), "conflict", "Shipment changed. Refresh and retry.", 1);
    }

    [Fact, Trait("CaseId", "SHIPMENT-START-RETRY-05"), Trait("Classification", "A")]
    public async Task Missing_plan_requires_scheduling_first()
    {
        using var f = Ready(Now); ShipmentOutcomeFixture.Recorded(f); await f.Error(() => Start(f), "conflict", "Schedule the retry and wait for the scheduled time before starting.", 1);
    }

    [Fact, Trait("CaseId", "SHIPMENT-START-RETRY-06"), Trait("Classification", "A")]
    public async Task Busy_original_transport_prevents_start()
    {
        using var f = Ready(Now); f.Store.TransportBusy = true; await f.Error(() => Start(f), "conflict", "The original transport is not available for retry.", 1);
    }

    [Fact, Trait("CaseId", "SHIPMENT-START-RETRY-07"), Trait("Classification", "A")]
    public async Task Inactive_driver_prevents_start()
    {
        using var f = Ready(Now); f.Store.Driver!.IsActive = false; await f.Error(() => Start(f), "conflict", "The original transport is no longer eligible for retry.", 1);
    }

    [Fact, Trait("CaseId", "SHIPMENT-START-RETRY-08"), Trait("Classification", "A")]
    public async Task A_carton_missing_from_the_vehicle_prevents_start()
    {
        using var f = Ready(Now); f.Store.Labels.Clear(); await f.Error(() => Start(f), "conflict", "The cartons are no longer on the original vehicle.", 1);
    }

    [Fact, Trait("CaseId", "SHIPMENT-START-RETRY-09"), Trait("Classification", "B")]
    public async Task Plan_one_tick_in_the_future_cannot_start_yet()
    {
        using var f = Ready(Now); ShipmentOutcomeFixture.Recorded(f, Now.AddTicks(1)); await f.Error(() => Start(f), "conflict", "Schedule the retry and wait for the scheduled time before starting.", 1);
    }

    [Fact, Trait("CaseId", "SHIPMENT-START-RETRY-10"), Trait("Classification", "B")]
    public async Task Vehicle_capacity_equal_to_outstanding_quantity_can_start()
    {
        using var f = Ready(Now); f.Store.Vehicle!.Capacity = 10; Started(f, await Start(f));
    }

}
