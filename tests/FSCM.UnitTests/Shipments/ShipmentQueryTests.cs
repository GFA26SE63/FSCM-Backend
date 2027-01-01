using FSCM.Application.Features.Shipments;
using FSCM.Domain.Authorization;
using static FSCM.UnitTests.Shipments.ShipmentFixture;
namespace FSCM.UnitTests.Shipments;
[Trait("ProductionMethod", "ShipmentService.ReceiptOptionsAsync(Guid id, Guid actor, string role, CancellationToken ct)")]
public sealed class ShipmentReceiptOptionsTests
{
    private static Task<ReceiptInspectionOptions> Read(ShipmentFixture f) => f.Service.ReceiptOptionsAsync(Id, Actor, SystemRoles.Retailer, f.Token);
    [Fact, Trait("CaseId", "SHIPMENT-RECEIPT-OPTIONS-01"), Trait("Classification", "N")]
    public async Task Carton_options_are_sorted_and_mapped_to_the_sales_line()
    {
        using var f = ShipmentOutcomeFixture.Create(); f.Store.ReceiptInvoice = true; f.Store.Labels.Insert(0, new(new() { Id = Guid.NewGuid(), BatchId = BatchId, QrCode = "QR02", Quantity = 4 }, BatchId)); f.Store.Labels[1].Label.Quantity = 6;
        var result = await Read(f); Assert.True(result.UsesReceiptInvoice); Assert.Equal(new[] { new ReceiptCartonOption("QR01", LineId, BatchId, "SKU01", 6), new ReceiptCartonOption("QR02", LineId, BatchId, "SKU01", 4) }, result.Cartons); f.NoWrites();
    }

    [Fact, Trait("CaseId", "SHIPMENT-RECEIPT-OPTIONS-02"), Trait("Classification", "N")]
    public async Task Replacement_shipment_keeps_the_separate_outcome_workflow()
    {
        using var f = ShipmentOutcomeFixture.Create(); f.Store.ReceiptInvoice = true; f.Row.ReplacementCaseId = Guid.NewGuid(); var result = await Read(f); Assert.False(result.UsesReceiptInvoice); Assert.Equal(new ReceiptCartonOption("QR01", LineId, BatchId, "SKU01", 10), Assert.Single(result.Cartons)); f.NoWrites();
    }

    [Fact, Trait("CaseId", "SHIPMENT-RECEIPT-OPTIONS-03"), Trait("Classification", "N")]
    public async Task Redelivery_shipment_keeps_the_separate_outcome_workflow()
    {
        using var f = ShipmentOutcomeFixture.Create(); f.Store.ReceiptInvoice = true; f.Row.RetryOfShipmentId = Guid.NewGuid(); var result = await Read(f); Assert.False(result.UsesReceiptInvoice); Assert.Single(result.Cartons); f.NoWrites();
    }

    [Fact, Trait("CaseId", "SHIPMENT-RECEIPT-OPTIONS-04"), Trait("Classification", "N")]
    public async Task Recorded_outcome_disables_receipt_invoice_options()
    {
        using var f = ShipmentOutcomeFixture.Create(); f.Store.ReceiptInvoice = true; ShipmentOutcomeFixture.Recorded(f); var result = await Read(f); Assert.False(result.UsesReceiptInvoice); Assert.Single(result.Cartons); f.NoWrites();
    }

    [Fact, Trait("CaseId", "SHIPMENT-RECEIPT-OPTIONS-05"), Trait("Classification", "A")]
    public async Task Unknown_shipment_does_not_query_labels()
    {
        using var f = ShipmentOutcomeFixture.Create(); f.Store.ReceiptInvoice = true; f.Store.View = null; await f.Error(() => Read(f), "not_found", "Không tìm thấy chuyến giao."); Assert.DoesNotContain(f.Store.Calls, c => c.Method == "ListLabelsAsync");
    }

    [Fact, Trait("CaseId", "SHIPMENT-RECEIPT-OPTIONS-06"), Trait("Classification", "A")]
    public async Task Retailer_outside_order_scope_cannot_read_cartons()
    {
        using var f = ShipmentOutcomeFixture.Create(); f.Store.ReceiptInvoice = true; f.Store.ScopedAccess = false; await f.Error(() => Read(f), "forbidden", "Bạn không có quyền kiểm hàng của chuyến này.");
    }

    [Fact, Trait("CaseId", "SHIPMENT-RECEIPT-OPTIONS-07"), Trait("Classification", "A")]
    public async Task A_label_from_an_unmapped_batch_is_rejected()
    {
        using var f = ShipmentOutcomeFixture.Create(); f.Store.ReceiptInvoice = true; f.Store.Labels[0] = f.Store.Labels[0] with { BatchId = Guid.NewGuid() }; await f.Error(() => Read(f), "conflict", "Chưa đối chiếu được thùng với sản phẩm của chuyến giao.");
    }

    [Fact, Trait("CaseId", "SHIPMENT-RECEIPT-OPTIONS-08"), Trait("Classification", "A")]
    public async Task A_batch_shared_by_distinct_order_lines_is_ambiguous()
    {
        using var f = ShipmentOutcomeFixture.Create(); f.Store.ReceiptInvoice = true; var line = f.Store.View!.Lines.Single(); f.Store.View = f.Store.View with { Lines = [line, line with { OrderLineId = Guid.NewGuid(), LineNumber = 2 }] }; await f.Error(() => Read(f), "conflict", "Chưa đối chiếu được thùng với sản phẩm của chuyến giao.");
    }

    [Fact, Trait("CaseId", "SHIPMENT-RECEIPT-OPTIONS-09"), Trait("Classification", "B")]
    public async Task No_QR_labels_produces_an_empty_carton_collection()
    {
        using var f = ShipmentOutcomeFixture.Create(); f.Store.ReceiptInvoice = true; f.Store.Labels.Clear(); var result = await Read(f); Assert.True(result.UsesReceiptInvoice); Assert.Empty(result.Cartons); f.NoWrites();
    }

    [Fact, Trait("CaseId", "SHIPMENT-RECEIPT-OPTIONS-10"), Trait("Classification", "B")]
    public async Task One_carton_is_mapped_when_receipt_invoice_is_disabled()
    {
        using var f = ShipmentOutcomeFixture.Create(); f.Store.ReceiptInvoice = true; f.Store.ReceiptInvoice = false; var result = await Read(f); Assert.False(result.UsesReceiptInvoice); Assert.Equal(new ReceiptCartonOption("QR01", LineId, BatchId, "SKU01", 10), Assert.Single(result.Cartons)); f.NoWrites();
    }

}
[Trait("ProductionMethod", "ShipmentService.ListAsync(Guid actorUserId, string actorRole, Guid? orderId, Guid? warehouseId, string? status, CancellationToken cancellationToken)")]
public sealed class ShipmentListTests
{
    [Fact, Trait("CaseId", "SHIPMENT-LIST-01"), Trait("Classification", "N")]
    public async Task List_maps_the_ready_shipment_without_creating_another_part()
    {
        using var f = new ShipmentFixture(); var result = await f.List(); f.Detail(Assert.Single(result)); f.NoWrites(); Assert.DoesNotContain(f.Store.Calls, c => c.Method == "ListPendingSourcesAsync");
    }

    [Fact, Trait("CaseId", "SHIPMENT-LIST-02"), Trait("Classification", "N")]
    public async Task A_known_status_filters_the_store_query()
    {
        using var f = new ShipmentFixture(); f.Receipt(); var result = await f.List("Exception"); var item = Assert.Single(result); Assert.Equal("Exception", item.Status); Assert.Equal(8m, item.ReceivedQuantity); Assert.Equal(2m, Assert.Single(item.Receipt!.Lines).MissingQuantity); f.NoWrites();
    }

    [Fact, Trait("CaseId", "SHIPMENT-LIST-03"), Trait("Classification", "N")]
    public async Task Order_and_warehouse_filters_are_forwarded_with_actor_scope()
    {
        using var f = new ShipmentFixture(); var result = await f.Service.ListAsync(Actor, SystemRoles.WarehouseKeeper, OrderId, WarehouseId, "Ready", f.Token); f.Detail(Assert.Single(result)); Assert.Contains(f.Store.Calls, c => c.Method == "ListAsync" && Equals(c.Argument, (Actor, SystemRoles.WarehouseKeeper, (Guid?)OrderId, (Guid?)WarehouseId, "Ready"))); f.NoWrites();
    }

    [Fact, Trait("CaseId", "SHIPMENT-LIST-04"), Trait("Classification", "A")]
    public async Task Unknown_status_is_rejected_before_the_store()
    {
        using var f = new ShipmentFixture(); await f.Error(() => f.List("Lost"), "validation_error", "Shipment status filter is invalid."); Assert.Empty(f.Store.Calls);
    }

    [Fact, Trait("CaseId", "SHIPMENT-LIST-05"), Trait("Classification", "A")]
    public async Task Status_filter_is_case_sensitive()
    {
        using var f = new ShipmentFixture(); await f.Error(() => f.List("ready"), "validation_error", "Shipment status filter is invalid."); Assert.Empty(f.Store.Calls);
    }

    [Fact, Trait("CaseId", "SHIPMENT-LIST-06"), Trait("Classification", "A")]
    public async Task Status_filter_is_not_trimmed_to_a_known_status()
    {
        using var f = new ShipmentFixture(); await f.Error(() => f.List(" Ready "), "validation_error", "Shipment status filter is invalid."); Assert.Empty(f.Store.Calls);
    }

    [Fact, Trait("CaseId", "SHIPMENT-LIST-07"), Trait("Classification", "A")]
    public async Task Store_failure_is_propagated_without_writes()
    {
        using var f = new ShipmentFixture(); var error = new IOException("shipment list unavailable"); f.Store.FailingMethod = "ListAsync"; f.Store.Failure = error; Assert.Same(error, await Assert.ThrowsAsync<IOException>(() => f.List())); f.NoWrites();
    }

    [Fact, Trait("CaseId", "SHIPMENT-LIST-08"), Trait("Classification", "B")]
    public async Task An_order_without_shipments_returns_an_empty_collection()
    {
        using var f = new ShipmentFixture(); f.Store.View = null; Assert.Empty(await f.List()); f.NoWrites();
    }

    [Fact, Trait("CaseId", "SHIPMENT-LIST-09"), Trait("Classification", "B")]
    public async Task Whitespace_status_is_forwarded_as_an_unfiltered_query()
    {
        using var f = new ShipmentFixture(); f.Detail(Assert.Single(await f.List(" "))); Assert.Contains(f.Store.Calls, c => c.Method == "ListAsync" && Equals(c.Argument, (Actor, SystemRoles.Operator, (Guid?)null, (Guid?)null, " "))); f.NoWrites();
    }

    [Fact, Trait("CaseId", "SHIPMENT-LIST-10"), Trait("Classification", "B")]
    public async Task Empty_warehouse_identifier_is_passed_through_and_matches_no_warehouse()
    {
        using var f = new ShipmentFixture(); Assert.Empty(await f.Service.ListAsync(Actor, SystemRoles.Operator, null, Guid.Empty, null, f.Token)); f.NoWrites();
    }

}
