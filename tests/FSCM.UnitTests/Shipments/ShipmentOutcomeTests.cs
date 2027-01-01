using FSCM.Application.Features.Shipments;
using FSCM.Application.Features.Orders;
using FSCM.Domain.Authorization;
using FSCM.Domain.Entities;
using System.Text.Json;
using static FSCM.UnitTests.Shipments.ShipmentFixture;
namespace FSCM.UnitTests.Shipments;

internal static class ShipmentOutcomeFixture
{
    internal static readonly Guid Attempt = Guid.Parse("b3000000-0000-0000-0000-000000000020");
    internal static ShipmentFixture Create()
    {
        var f = new ShipmentFixture(); f.Row.Status = ShipmentStatuses.Delivering; f.Row.DispatchedAt = Now.AddHours(-1); f.Order.Status = OrderStatuses.Delivering;
        f.Store.Labels.Add(new(new() { Id = Guid.Parse("b3000000-0000-0000-0000-000000000012"), BatchId = BatchId, CurrentWarehouseId = WarehouseId, QrCode = "QR01", Quantity = 10, Status = "InTransit", Version = 4, GeneratedAt = Now.AddDays(-1), UpdatedAt = Now.AddHours(-1) }, BatchId)); return f;
    }
    internal static void Recorded(ShipmentFixture f, DateTimeOffset? scheduled = null)
    {
        f.Row.Status = ShipmentStatuses.Exception; f.Row.ExceptionReason = "Shop closed";
        f.Row.DeliveryOutcomeJson = JsonSerializer.Serialize(new { Attempts = new[] { new { Summary = new { AttemptId = Attempt, RecordedAt = Now.AddMinutes(-30), Reason = "Shop closed", OnVehicleQuantity = 10, MissingQuantity = 0 },
            StartedAt = Now.AddHours(-1), PlannedAt = (DateTimeOffset?)null, ActorId = Actor, ActorRole = "Operator", Evidence = "Call log", RequestHash = new string('A', 64),
            Cartons = new[] { new { LabelId = f.Store.Labels[0].Label.Id, OrderLineId = LineId, BatchId = BatchId, QrCode = "QR01", Quantity = 10, Disposition = "OnVehicle" } } } }, ScheduledRetryAt = scheduled });
    }
}

[Trait("ProductionMethod", "ShipmentService.RecordDeliveryOutcomeAsync(Guid id, RecordDeliveryOutcomeData data, Guid actorId, string actorRole, CancellationToken cancellationToken)")]
public sealed class ShipmentOutcomeTests
{
    private static Task<ShipmentResult> Record(ShipmentFixture f, string reason = " Shop closed ", string evidence = " Call log ", string role = SystemRoles.Operator, string[]? accepted = null, string[]? missing = null)
        => f.Service.RecordDeliveryOutcomeAsync(Id, new(ShipmentOutcomeFixture.Attempt, 2, reason, evidence, accepted ?? [], [], missing ?? [], true), Actor, role, f.Token);
    private static void Outcome(ShipmentFixture f, ShipmentResult result, decimal received = 0, decimal onVehicle = 10, decimal missing = 0, string reason = "Shop closed")
    {
        Assert.Equal(ShipmentStatuses.Exception, result.Status); Assert.Equal(3, result.Version); Assert.Equal(received, result.ReceivedQuantity); Assert.Null(result.ReceivedAt); Assert.Equal(reason, result.ExceptionReason);
        var outcome = Assert.IsType<DeliveryOutcomeSummary>(result.DeliveryOutcome); Assert.Equal(ShipmentOutcomeFixture.Attempt, outcome.AttemptId); Assert.Equal(Now, outcome.RecordedAt); Assert.Equal(reason, outcome.Reason); Assert.Equal(onVehicle, outcome.OnVehicleQuantity); Assert.Equal(missing, outcome.MissingQuantity);
        Assert.Equal(OrderStatuses.Delivering, f.Order.Status); Assert.Equal(3, f.Order.Version); Assert.Equal(1, f.Store.Transactions); Assert.Equal(1, f.Store.Saves); Assert.Equal(1, f.Store.Clears); Assert.Empty(f.Store.History); Assert.Empty(f.Store.InventoryTransactions); f.Tokens();
        using var log = JsonDocument.Parse(f.Row.DeliveryOutcomeJson!); var attempt = Assert.Single(log.RootElement.GetProperty("Attempts").EnumerateArray()); Assert.Equal(Actor, attempt.GetProperty("ActorId").GetGuid()); Assert.Equal("Operator", attempt.GetProperty("ActorRole").GetString()); Assert.Equal(Now.AddHours(-1), attempt.GetProperty("StartedAt").GetDateTimeOffset());
    }
    private static async Task Rejected(ShipmentFixture f, Func<Task> action, string code, string message, int transactions = 0)
    {
        await f.Error(action, code, message, transactions); Assert.Null(f.Row.DeliveryOutcomeJson); Assert.Equal(ShipmentStatuses.Delivering, f.Row.Status); Assert.Equal(2, f.Row.Version); Assert.Empty(f.Store.LabelEvents);
    }
    [Fact, Trait("CaseId", "SHIPMENT-OUTCOME-01"), Trait("Classification", "N")]
    public async Task Refusal_keeps_the_cartons_in_transit_and_records_trimmed_evidence()
    {
        using var f = ShipmentOutcomeFixture.Create(); Outcome(f, await Record(f)); Assert.Equal("InTransit", f.Store.Labels[0].Label.Status); Assert.Equal(4, f.Store.Labels[0].Label.Version); Assert.Empty(f.Store.LabelEvents);
        using var log = JsonDocument.Parse(f.Row.DeliveryOutcomeJson!); Assert.Equal("Call log", log.RootElement.GetProperty("Attempts")[0].GetProperty("Evidence").GetString());
    }

    [Fact, Trait("CaseId", "SHIPMENT-OUTCOME-02"), Trait("Classification", "N")]
    public async Task Partial_acceptance_delivers_only_the_accepted_carton()
    {
        using var f = ShipmentOutcomeFixture.Create(); f.Store.Labels[0].Label.Quantity = 6; f.Store.Labels.Add(new(new() { Id = Guid.Parse("b3000000-0000-0000-0000-000000000013"), BatchId = BatchId, CurrentWarehouseId = WarehouseId, QrCode = "QR02", Quantity = 4, Status = "InTransit", Version = 1 }, BatchId));
        Outcome(f, await Record(f, accepted: [" qr01 "]), 6, 4); Assert.Equal("Delivered", f.Store.Labels[0].Label.Status); Assert.Equal("InTransit", f.Store.Labels[1].Label.Status); var ev = Assert.Single(f.Store.LabelEvents); Assert.Equal(6m, ev.Quantity); Assert.Equal("RetailerReceived", ev.EventType); Assert.Equal("Delivered", ev.ToStatus);
    }

    [Fact, Trait("CaseId", "SHIPMENT-OUTCOME-03"), Trait("Classification", "N")]
    public async Task Missing_cartons_get_missing_events_without_a_stock_issue()
    {
        using var f = ShipmentOutcomeFixture.Create(); Outcome(f, await Record(f, missing: ["QR01"]), onVehicle: 0, missing: 10); Assert.Equal("Missing", f.Store.Labels[0].Label.Status); var ev = Assert.Single(f.Store.LabelEvents); Assert.Equal("Missing", ev.EventType); Assert.Equal("Missing", ev.ToStatus); Assert.Equal(10m, ev.Quantity);
    }

    [Fact, Trait("CaseId", "SHIPMENT-OUTCOME-04"), Trait("Classification", "A")]
    public async Task Sales_role_cannot_record_a_delivery_outcome()
    {
        using var f = ShipmentOutcomeFixture.Create(); await Rejected(f, () => Record(f, role: SystemRoles.Sales), "forbidden", "You cannot record this delivery outcome.");
    }

    [Fact, Trait("CaseId", "SHIPMENT-OUTCOME-05"), Trait("Classification", "A")]
    public async Task Keeper_requires_access_to_the_shipment_warehouse()
    {
        using var f = ShipmentOutcomeFixture.Create(); f.Store.AccessibleWarehouses.Clear(); await Rejected(f, () => Record(f, role: SystemRoles.WarehouseKeeper), "forbidden", "You cannot record this delivery outcome.", 1);
    }

    [Fact, Trait("CaseId", "SHIPMENT-OUTCOME-06"), Trait("Classification", "A")]
    public async Task A_carton_cannot_be_both_accepted_and_missing()
    {
        using var f = ShipmentOutcomeFixture.Create(); await Rejected(f, () => Record(f, accepted: ["QR01"], missing: [" qr01 "]), "validation_error", "Specify each carton in exactly one disposition.");
    }

    [Fact, Trait("CaseId", "SHIPMENT-OUTCOME-07"), Trait("Classification", "A")]
    public async Task Complete_acceptance_must_use_standard_receipt()
    {
        using var f = ShipmentOutcomeFixture.Create(); await Rejected(f, () => Record(f, accepted: ["QR01"]), "validation_error", "Confirm a complete delivery using the standard receipt.", 1);
    }

    [Fact, Trait("CaseId", "SHIPMENT-OUTCOME-08"), Trait("Classification", "B")]
    public async Task Five_hundred_character_reason_is_stored_without_truncation()
    {
        using var f = ShipmentOutcomeFixture.Create(); Outcome(f, await Record(f, reason: new string('r', 500)), reason: new string('r', 500));
    }

    [Fact, Trait("CaseId", "SHIPMENT-OUTCOME-09"), Trait("Classification", "B")]
    public async Task Five_hundred_and_one_character_reason_is_rejected()
    {
        using var f = ShipmentOutcomeFixture.Create(); await Rejected(f, () => Record(f, reason: new string('r', 501)), "validation_error", "Exception reason cannot exceed 500 characters.");
    }

    [Fact, Trait("CaseId", "SHIPMENT-OUTCOME-10"), Trait("Classification", "B")]
    public async Task Two_thousand_character_evidence_is_accepted()
    {
        using var f = ShipmentOutcomeFixture.Create(); Outcome(f, await Record(f, evidence: new string('e', 2000))); using var log = JsonDocument.Parse(f.Row.DeliveryOutcomeJson!); Assert.Equal(new string('e', 2000), log.RootElement.GetProperty("Attempts")[0].GetProperty("Evidence").GetString());
    }

}
