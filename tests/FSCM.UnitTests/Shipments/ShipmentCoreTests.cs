using FSCM.Application.Features.Orders;
using FSCM.Application.Features.Shipments;
using FSCM.Domain.Authorization;
using FSCM.Domain.Entities;
using static FSCM.UnitTests.Shipments.ShipmentFixture;

namespace FSCM.UnitTests.Shipments;

[Trait("ProductionMethod", "ShipmentService.FlagExceptionAsync(Guid id, FlagShipmentExceptionData data, string actorRole, CancellationToken cancellationToken)")]
public sealed class ShipmentFlagExceptionTests
{
    [Fact, Trait("CaseId", "SHIPMENT-SERVICE-FLAGEXCEPTION-01"), Trait("Classification", "N")]
    public async Task Ready_shipment_can_be_flagged_with_a_trimmed_reason()
    {
        using var f = new ShipmentFixture(); f.Flagged(await f.Flag()); Assert.Null(f.Row.DispatchedAt);
    }

    [Fact, Trait("CaseId", "SHIPMENT-SERVICE-FLAGEXCEPTION-02"), Trait("Classification", "N")]
    public async Task Delivering_shipment_keeps_its_dispatch_time_when_flagged()
    {
        using var f = new ShipmentFixture(); f.Row.Status = ShipmentStatuses.Delivering; f.Row.DispatchedAt = Now.AddMinutes(-30); f.Order.Status = OrderStatuses.Delivering; var result = await f.Flag(); f.Flagged(result, orderStatus: OrderStatuses.Delivering); Assert.Equal(Now.AddMinutes(-30), result.DispatchedAt); Assert.Equal(Now.AddMinutes(-30), f.Row.DispatchedAt);
    }

    [Fact, Trait("CaseId", "SHIPMENT-SERVICE-FLAGEXCEPTION-03"), Trait("Classification", "A")]
    public async Task Unknown_shipment_is_reported_before_mutation()
    {
        using var f = new ShipmentFixture(); f.Store.View = null; await f.Error(() => f.Flag(), "not_found", "Shipment was not found.", 0);
    }

    [Fact, Trait("CaseId", "SHIPMENT-SERVICE-FLAGEXCEPTION-04"), Trait("Classification", "A")]
    public async Task Received_shipment_cannot_be_reopened_as_an_exception()
    {
        using var f = new ShipmentFixture(); f.Row.Status = ShipmentStatuses.Received; await f.Error(() => f.Flag(), "conflict", "This shipment already has a recorded delivery outcome.", 0); Assert.Equal(ShipmentStatuses.Received, f.Row.Status);
    }

    [Fact, Trait("CaseId", "SHIPMENT-SERVICE-FLAGEXCEPTION-05"), Trait("Classification", "A")]
    public async Task Closed_undelivered_shipment_cannot_be_reopened_as_an_exception()
    {
        using var f = new ShipmentFixture(); f.Row.Status = ShipmentStatuses.ClosedUndelivered; await f.Error(() => f.Flag(), "conflict", "This shipment already has a recorded delivery outcome.", 0);
    }

    [Fact, Trait("CaseId", "SHIPMENT-SERVICE-FLAGEXCEPTION-06"), Trait("Classification", "A")]
    public async Task Recorded_delivery_outcome_prevents_a_manual_exception_override()
    {
        using var f = new ShipmentFixture(); f.RecordedOutcome(); var original = f.Row.DeliveryOutcomeJson; await f.Error(() => f.Flag(), "conflict", "This shipment already has a recorded delivery outcome.", 0); Assert.Equal(original, f.Row.DeliveryOutcomeJson);
    }

    [Fact, Trait("CaseId", "SHIPMENT-SERVICE-FLAGEXCEPTION-07"), Trait("Classification", "A")]
    public async Task Blank_reason_is_rejected_before_store_lookup()
    {
        using var f = new ShipmentFixture(); await f.Error(() => f.Flag(" "), "validation_error", "Exception reason is required.", 0); Assert.Empty(f.Store.Calls);
    }

    [Fact, Trait("CaseId", "SHIPMENT-SERVICE-FLAGEXCEPTION-08"), Trait("Classification", "B")]
    public async Task Stale_expected_version_is_rejected_before_changing_status()
    {
        using var f = new ShipmentFixture(); await f.Error(() => f.Flag(version: 1), "conflict", "Shipment version is 2; refresh and retry.", 0); Assert.Equal(ShipmentStatuses.Ready, f.Row.Status); Assert.Equal(2, f.Row.Version);
    }

    [Fact, Trait("CaseId", "SHIPMENT-SERVICE-FLAGEXCEPTION-09"), Trait("Classification", "B")]
    public async Task Reason_at_500_characters_is_accepted()
    {
        using var f = new ShipmentFixture(); var reason = new string('r', 500); f.Flagged(await f.Flag(reason), reason);
    }

    [Fact, Trait("CaseId", "SHIPMENT-SERVICE-FLAGEXCEPTION-10"), Trait("Classification", "B")]
    public async Task Reason_at_501_characters_is_rejected_before_store_lookup()
    {
        using var f = new ShipmentFixture(); await f.Error(() => f.Flag(new string('r', 501)), "validation_error", "Exception reason cannot exceed 500 characters.", 0); Assert.Empty(f.Store.Calls);
    }

}

[Trait("ProductionMethod", "ShipmentService.ResolveExceptionAsync(Guid id, ResolveShipmentExceptionData data, Guid actorUserId, string actorRole, CancellationToken cancellationToken)")]
public sealed class ShipmentResolveExceptionTests
{
    [Fact, Trait("CaseId", "SHIPMENT-SERVICE-RESOLVEEXCEPTION-01"), Trait("Classification", "N")]
    public async Task Exception_without_issue_or_dispatch_returns_to_ready()
    {
        using var f = new ShipmentFixture(); f.Exception(); f.Resolved(await f.Resolve(), ShipmentStatuses.Ready); Assert.Equal(OrderStatuses.Picking, f.Order.Status);
    }

    [Fact, Trait("CaseId", "SHIPMENT-SERVICE-RESOLVEEXCEPTION-02"), Trait("Classification", "N")]
    public async Task Issued_exception_returns_to_issued_when_it_has_not_departed()
    {
        using var f = new ShipmentFixture(); f.Exception(); f.Row.IssuedAt = Now.AddMinutes(-40); var result = await f.Resolve(); f.Resolved(result, ShipmentStatuses.Issued); Assert.Equal(Now.AddMinutes(-40), result.IssuedAt); Assert.Null(result.DispatchedAt);
    }

    [Fact, Trait("CaseId", "SHIPMENT-SERVICE-RESOLVEEXCEPTION-03"), Trait("Classification", "N")]
    public async Task Dispatched_exception_returns_to_delivering()
    {
        using var f = new ShipmentFixture(); f.Exception(); f.Row.IssuedAt = Now.AddHours(-1); f.Row.DispatchedAt = Now.AddMinutes(-30); f.Order.Status = OrderStatuses.Delivering; var result = await f.Resolve(); f.Resolved(result, ShipmentStatuses.Delivering); Assert.Equal(Now.AddMinutes(-30), result.DispatchedAt); Assert.Equal(OrderStatuses.Delivering, f.Order.Status);
    }

    [Fact, Trait("CaseId", "SHIPMENT-SERVICE-RESOLVEEXCEPTION-04"), Trait("Classification", "N")]
    public async Task Resolved_partial_receipt_preserves_actual_quantities_and_does_not_finish_an_open_sibling()
    {
        using var f = new ShipmentFixture(); f.Receipt(); var result = await f.Resolve(); f.Resolved(result, ShipmentStatuses.Received); Assert.Equal(8m, f.Row.ReceivedQuantity); Assert.Equal(8m, result.ReceivedQuantity); var receipt = Assert.IsType<ShipmentReceiptResult>(result.Receipt); Assert.Equal(8m, Assert.Single(receipt.Lines).ReceivedQuantity); Assert.Equal(2m, Assert.Single(receipt.Lines).MissingQuantity); Assert.Equal(OrderStatuses.Delivering, f.Order.Status); Assert.Equal(ShipmentStatuses.Delivering, f.Store.Siblings.Single().Status);
    }

    [Fact, Trait("CaseId", "SHIPMENT-SERVICE-RESOLVEEXCEPTION-05"), Trait("Classification", "A")]
    public async Task Missing_shipment_is_reported_inside_the_transaction()
    {
        using var f = new ShipmentFixture(); f.Store.View = null; await f.Error(() => f.Resolve(), "not_found", "Shipment was not found.", 1);
    }

    [Fact, Trait("CaseId", "SHIPMENT-SERVICE-RESOLVEEXCEPTION-06"), Trait("Classification", "A")]
    public async Task Only_an_exception_shipment_can_be_resolved()
    {
        using var f = new ShipmentFixture(); await f.Error(() => f.Resolve(), "conflict", "Only a shipment in Exception can be resolved.", 1); Assert.Equal(ShipmentStatuses.Ready, f.Row.Status);
    }

    [Fact, Trait("CaseId", "SHIPMENT-SERVICE-RESOLVEEXCEPTION-07"), Trait("Classification", "A")]
    public async Task Recorded_delivery_outcome_requires_its_delivery_or_return_workflow()
    {
        using var f = new ShipmentFixture(); f.RecordedOutcome(); await f.Error(() => f.Resolve(), "conflict", "This delivery outcome must be handled through the delivery or return workflow.", 1);
    }

    [Fact, Trait("CaseId", "SHIPMENT-SERVICE-RESOLVEEXCEPTION-08"), Trait("Classification", "B")]
    public async Task Stale_version_is_rejected_before_restoring_the_previous_stage()
    {
        using var f = new ShipmentFixture(); f.Exception(); await f.Error(() => f.Resolve(version: 1), "conflict", "Shipment version is 2; refresh and retry.", 1); Assert.Equal(ShipmentStatuses.Exception, f.Row.Status); Assert.Equal(2, f.Row.Version);
    }

    [Fact, Trait("CaseId", "SHIPMENT-SERVICE-RESOLVEEXCEPTION-09"), Trait("Classification", "B")]
    public async Task Resolution_reason_at_500_characters_is_accepted()
    {
        using var f = new ShipmentFixture(); f.Exception(); f.Resolved(await f.Resolve(new string('r', 500)), ShipmentStatuses.Ready);
    }

    [Fact, Trait("CaseId", "SHIPMENT-SERVICE-RESOLVEEXCEPTION-10"), Trait("Classification", "B")]
    public async Task Resolution_reason_at_501_characters_is_rejected_before_transaction()
    {
        using var f = new ShipmentFixture(); await f.Error(() => f.Resolve(new string('r', 501)), "validation_error", "Exception reason cannot exceed 500 characters.", 0); Assert.Empty(f.Store.Calls);
    }

}

[Trait("ProductionMethod", "ShipmentService.GetAsync(Guid id, Guid actorUserId, string actorRole, CancellationToken cancellationToken)")]
public sealed class ShipmentGetTests
{
    [Fact, Trait("CaseId", "SHIPMENT-SERVICE-GET-01"), Trait("Classification", "N")]
    public async Task Shipment_detail_projects_the_stored_line_and_warehouse_snapshot()
    {
        using var f = new ShipmentFixture(); var result = await f.Read(); f.Detail(result); Assert.Null(result.WarehouseReturn); Assert.Null(result.LossReport); f.NoWrites(); Assert.Equal((Id, false), f.Store.Calls[0].Argument);
    }

    [Fact, Trait("CaseId", "SHIPMENT-SERVICE-GET-02"), Trait("Classification", "N")]
    public async Task Delivery_return_document_is_attached_to_the_shipment()
    {
        using var f = new ShipmentFixture(); var document = f.Document(); var result = await f.Read(); Assert.Same(document, result.WarehouseReturn); Assert.Null(result.LossDocument); Assert.Null(result.LossReport); f.NoWrites();
    }

    [Fact, Trait("CaseId", "SHIPMENT-SERVICE-GET-03"), Trait("Classification", "N")]
    public async Task Operator_loss_document_includes_the_loss_report_and_fallback_return_reference()
    {
        using var f = new ShipmentFixture(); var document = f.Document(kind: "DeliveryLoss"); var result = await f.Read(); Assert.Same(document, result.LossDocument); Assert.Same(document, result.WarehouseReturn); Assert.Same(f.Store.Loss, result.LossReport); Assert.Equal("Truck loss", result.LossReport!.Reason); Assert.Equal(new[] { "QR01" }, result.LossReport.QrCodes); Assert.Equal(document.Id, f.Store.Calls.Single(c => c.Method == "GetLossReportAsync").Argument); f.NoWrites();
    }

    [Fact, Trait("CaseId", "SHIPMENT-SERVICE-GET-04"), Trait("Classification", "A")]
    public async Task Unknown_shipment_is_reported_before_order_authorization()
    {
        using var f = new ShipmentFixture(); f.Store.View = null; await f.Error(() => f.Read(), "not_found", "Shipment was not found.", 0); Assert.Single(f.Store.Calls);
    }

    [Fact, Trait("CaseId", "SHIPMENT-SERVICE-GET-05"), Trait("Classification", "A")]
    public async Task Retailer_outside_the_order_scope_cannot_read_the_shipment()
    {
        using var f = new ShipmentFixture(); f.Store.ScopedAccess = false; await f.Error(() => f.Read(SystemRoles.Retailer), "forbidden", "You cannot view this shipment.", 0); Assert.DoesNotContain(f.Store.Calls, c => c.Method == "ListWarehouseReturnsAsync");
    }

    [Fact, Trait("CaseId", "SHIPMENT-SERVICE-GET-06"), Trait("Classification", "A")]
    public async Task Warehouse_return_query_failure_is_preserved()
    {
        using var f = new ShipmentFixture(); var failure = new IOException("return documents unavailable"); f.Store.Failure = failure; f.Store.FailingMethod = "ListWarehouseReturnsAsync"; Assert.Same(failure, await Assert.ThrowsAsync<IOException>(() => f.Read())); f.NoWrites();
    }

    [Fact, Trait("CaseId", "SHIPMENT-SERVICE-GET-07"), Trait("Classification", "B")]
    public async Task Posted_return_quantity_below_the_outstanding_quantity_does_not_start_redelivery_lookup()
    {
        using var f = new ShipmentFixture(); f.Exception(); f.Row.ReceivedQuantity = 8; f.Document(1); var result = await f.Read(); Assert.Null(result.RedeliveryRemainingQuantity); Assert.False(result.RedeliveryActive); Assert.DoesNotContain(f.Store.Calls, c => c.Method == "ListRedeliveriesAsync"); f.NoWrites();
    }

    [Fact, Trait("CaseId", "SHIPMENT-SERVICE-GET-08"), Trait("Classification", "B")]
    public async Task Exact_posted_return_quantity_with_zero_retries_preserves_the_full_outstanding_amount()
    {
        using var f = new ShipmentFixture(); f.Exception(); f.Row.ReceivedQuantity = 8; f.Document(2); var result = await f.Read(); Assert.Equal(2m, result.RedeliveryRemainingQuantity); Assert.False(result.RedeliveryActive); Assert.Equal(Id, f.Store.Calls.Single(c => c.Method == "ListRedeliveriesAsync").Argument); f.NoWrites();
    }

    [Fact, Trait("CaseId", "SHIPMENT-SERVICE-GET-09"), Trait("Classification", "B")]
    public async Task Fully_received_redelivery_reduces_remaining_quantity_to_zero()
    {
        using var f = new ShipmentFixture(); f.Exception(); f.Row.ReceivedQuantity = 8; f.Document(2); f.Store.Redeliveries.Add(new Shipment { Id = Guid.NewGuid(), RetryOfShipmentId = Id, SalesOrderId = OrderId, TotalQuantity = 2, ReceivedQuantity = 2, Status = ShipmentStatuses.Received }); var result = await f.Read(); Assert.Equal(0m, result.RedeliveryRemainingQuantity); Assert.False(result.RedeliveryActive); f.NoWrites();
    }

    [Fact, Trait("CaseId", "SHIPMENT-SERVICE-GET-10"), Trait("Classification", "B")]
    public async Task Partial_redelivery_leaves_one_carton_and_an_active_retry()
    {
        using var f = new ShipmentFixture(); f.Exception(); f.Row.ReceivedQuantity = 8; f.Document(2); f.Store.Redeliveries.Add(new Shipment { Id = Guid.NewGuid(), RetryOfShipmentId = Id, SalesOrderId = OrderId, TotalQuantity = 2, ReceivedQuantity = 1, Status = ShipmentStatuses.Delivering }); var result = await f.Read(); Assert.Equal(1m, result.RedeliveryRemainingQuantity); Assert.True(result.RedeliveryActive); f.NoWrites();
    }

}
