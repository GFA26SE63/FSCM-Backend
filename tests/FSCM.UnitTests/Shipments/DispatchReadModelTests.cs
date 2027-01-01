using FSCM.Application.Features.Shipments;

namespace FSCM.UnitTests.Shipments;

[Trait("ProductionMethod", "OrderShipmentReadinessResult.get_DispatchStatus()")]
public sealed class DispatchAggregateStatusTests
{
    [Theory, Trait("Classification", "N")]
    [InlineData("DISPATCH-STATUS-01", "Issued,Issued", "AwaitingAssignment")]
    [InlineData("DISPATCH-STATUS-02", "Issued,Delivering", "Delivering")]
    [InlineData("DISPATCH-STATUS-03", "Received,Ready", "Delivering")]
    [InlineData("DISPATCH-STATUS-04", "Received,Received", "Delivered")]
    [InlineData("DISPATCH-STATUS-05", "Received,ClosedUndelivered", "Delivered")]
    [InlineData("DISPATCH-STATUS-06", "WaitingToPick,Ready", "WaitingToPick")]
    [InlineData("DISPATCH-STATUS-07", "Ready,Issued", "Preparing")]
    public void Expected_warehouse_parts_determine_the_order_status(string id, string statuses, string expected) =>
        Check(id, statuses, expected);

    [Theory, Trait("Classification", "A")]
    [InlineData("DISPATCH-STATUS-08", "Exception,Received", "Exception")]
    [InlineData("DISPATCH-STATUS-09", "Exception,Delivering", "Exception")]
    public void An_exception_takes_precedence_over_completed_and_inflight_parts(string id, string statuses, string expected) =>
        Check(id, statuses, expected);

    [Fact, Trait("CaseId", "DISPATCH-STATUS-10"), Trait("Classification", "B")]
    public void No_parts_means_waiting_to_pick_instead_of_delivered() =>
        Assert.Equal("WaitingToPick", DispatchReadModelFixture.Result([]).DispatchStatus);

    private static void Check(string id, string statuses, string expected)
    {
        Assert.StartsWith("DISPATCH-STATUS-", id);
        var parts = statuses.Split(',').Select(s => DispatchReadModelFixture.Part(s)).ToArray();
        var subject = DispatchReadModelFixture.Result(parts);
        Assert.Equal(expected, subject.DispatchStatus);
        Assert.Equal(statuses.Split(','), subject.Parts.Select(p => p.Status));
    }
}

[Trait("ProductionMethod", "OrderShipmentReadinessResult.get_IsHistory()")]
public sealed class DispatchHistoryTests
{
    [Fact, Trait("CaseId", "DISPATCH-HISTORY-01"), Trait("Classification", "N")]
    public void Every_received_trip_moves_a_multiple_warehouse_order_to_history() =>
        Check(true, DispatchReadModelFixture.Part("Received"), DispatchReadModelFixture.Part("Received"));

    [Fact, Trait("CaseId", "DISPATCH-HISTORY-02"), Trait("Classification", "N")]
    public void Closed_undelivered_and_received_trips_are_both_transport_terminal() =>
        Check(true, DispatchReadModelFixture.Part("Received"), DispatchReadModelFixture.Part("ClosedUndelivered"));

    [Fact, Trait("CaseId", "DISPATCH-HISTORY-03"), Trait("Classification", "N")]
    public void A_recorded_trip_exception_without_followup_can_close_transport() =>
        Check(true, DispatchReadModelFixture.Part("Received"), DispatchReadModelFixture.Part("Exception"));

    [Fact, Trait("CaseId", "DISPATCH-HISTORY-04"), Trait("Classification", "N")]
    public void A_remaining_inflight_trip_keeps_the_order_active() =>
        Check(false, DispatchReadModelFixture.Part("Received"), DispatchReadModelFixture.Part("Delivering"));

    [Fact, Trait("CaseId", "DISPATCH-HISTORY-05"), Trait("Classification", "A")]
    public void A_picking_exception_without_a_shipment_keeps_the_order_active() =>
        Check(false, DispatchReadModelFixture.Part("Received"), DispatchReadModelFixture.Part("Exception") with { ShipmentId = null, ShipmentCode = null });

    [Fact, Trait("CaseId", "DISPATCH-HISTORY-06"), Trait("Classification", "A")]
    public void An_exception_requiring_delivery_followup_keeps_the_order_active() =>
        Check(false, DispatchReadModelFixture.Part("Received"), DispatchReadModelFixture.Part("Exception") with { RequiresDeliveryFollowup = true });

    [Fact, Trait("CaseId", "DISPATCH-HISTORY-07"), Trait("Classification", "A")]
    public void An_unrecognized_part_status_does_not_silently_close_transport() =>
        Check(false, DispatchReadModelFixture.Part("Received"), DispatchReadModelFixture.Part("Unknown"));

    [Fact, Trait("CaseId", "DISPATCH-HISTORY-08"), Trait("Classification", "B")]
    public void An_empty_parts_collection_does_not_vacuously_enter_history() => Check(false);

    [Fact, Trait("CaseId", "DISPATCH-HISTORY-09"), Trait("Classification", "B")]
    public void One_received_trip_can_complete_a_single_warehouse_order() => Check(true, DispatchReadModelFixture.Part("Received"));

    [Fact, Trait("CaseId", "DISPATCH-HISTORY-10"), Trait("Classification", "B")]
    public void One_closed_undelivered_trip_can_complete_a_single_warehouse_order() => Check(true, DispatchReadModelFixture.Part("ClosedUndelivered"));

    private static void Check(bool expected, params ShipmentReadinessPartResult[] parts)
    {
        var snapshot = parts.ToArray();
        var subject = DispatchReadModelFixture.Result(parts);
        Assert.Equal(expected, subject.IsHistory);
        Assert.Equal(snapshot, subject.Parts);
    }
}

internal static class DispatchReadModelFixture
{
    internal static ShipmentReadinessPartResult Part(string status) =>
        new(Guid.NewGuid(), "SHIP-1", Guid.NewGuid(), "WH-A", status, status == "Exception" ? "Exception reason" : null);
    internal static OrderShipmentReadinessResult Result(ShipmentReadinessPartResult[] parts) =>
        new(Guid.NewGuid(), "DH-TEST", false, true, parts.Any(p => p.Status == "Exception"), [], parts);
}
