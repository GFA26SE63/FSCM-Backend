using FSCM.Application.Features.Orders;
using FSCM.Application.Features.Payments;
using FSCM.Application.Features.Shipments;
using FSCM.Domain.Authorization;
using static FSCM.UnitTests.Shipments.ShipmentFixture;

namespace FSCM.UnitTests.Shipments;

[Trait("ProductionMethod", "ShipmentService.GetOrderReadinessAsync(Guid orderId, Guid actorUserId, string actorRole, CancellationToken cancellationToken)")]
public sealed class ShipmentGetOrderReadinessTests
{
    [Fact, Trait("CaseId", "SHIPMENT-SERVICE-GETORDERREADINESS-01"), Trait("Classification", "N")]
    public async Task Credit_order_with_its_ready_part_does_not_require_a_payment_ledger()
    {
        using var f = new ShipmentFixture(); f.Order.PaymentMethod = OrderPaymentMethods.Credit; f.Store.Expected.Add(new(WarehouseId, "WH01", "PICK01", "Ready")); var result = await f.Readiness();
        Assert.Equal(OrderId, result.SalesOrderId); Assert.Equal("DH-0000000001", result.OrderCode); Assert.True(result.IsReady); Assert.True(result.PaymentSettled); Assert.False(result.HasException); Assert.Empty(result.BlockingReasons); Assert.Equal(Id, Assert.Single(result.Parts).ShipmentId); Assert.Empty(f.Payments.Calls); f.NoWrites();
    }

    [Fact, Trait("CaseId", "SHIPMENT-SERVICE-GETORDERREADINESS-02"), Trait("Classification", "N")]
    public async Task Prepaid_order_with_paid_adjusted_obligation_is_ready()
    {
        using var f = new ShipmentFixture(); f.Payment(PaymentStatuses.Paid, 900, method: OrderPaymentMethods.Prepaid); var result = await f.Readiness(); Assert.True(result.IsReady); Assert.True(result.PaymentSettled); Assert.Empty(result.BlockingReasons); Assert.Equal((OrderId, false, f.Token), Assert.Single(f.Payments.Calls)); f.NoWrites();
    }

    [Fact, Trait("CaseId", "SHIPMENT-SERVICE-GETORDERREADINESS-03"), Trait("Classification", "N")]
    public async Task Warehouse_keeper_readiness_excludes_expected_warehouses_outside_its_scope()
    {
        using var f = new ShipmentFixture(); f.Store.Expected.AddRange([new(WarehouseId, "WH01", "PICK01", "Ready"), new(BatchId, "WH02", "PICK02", "Exception")]); var result = await f.Readiness(SystemRoles.WarehouseKeeper);
        Assert.True(result.IsReady); Assert.False(result.HasException); Assert.Equal(WarehouseId, Assert.Single(result.Parts).WarehouseId); Assert.Equal(2, f.Store.Calls.Count(c => c.Method == "CanAccessWarehouseAsync")); f.NoWrites();
    }

    [Fact, Trait("CaseId", "SHIPMENT-SERVICE-GETORDERREADINESS-04"), Trait("Classification", "A")]
    public async Task Unscoped_retailer_cannot_read_order_readiness()
    {
        using var f = new ShipmentFixture(); f.Store.ScopedAccess = false; await f.Error(() => f.Readiness(SystemRoles.Retailer), "forbidden", "You cannot view this order deliveries."); Assert.Single(f.Store.Calls);
    }

    [Fact, Trait("CaseId", "SHIPMENT-SERVICE-GETORDERREADINESS-05"), Trait("Classification", "A")]
    public async Task Unknown_order_is_reported_when_no_part_or_order_header_exists()
    {
        using var f = new ShipmentFixture(); f.Store.View = null; f.Store.ParentOrder = null; await f.Error(() => f.Readiness(), "not_found", "Order was not found.");
    }

    [Fact, Trait("CaseId", "SHIPMENT-SERVICE-GETORDERREADINESS-06"), Trait("Classification", "A")]
    public async Task Prepaid_ledger_lookup_failure_is_preserved()
    {
        using var f = new ShipmentFixture(); f.Order.PaymentMethod = OrderPaymentMethods.Prepaid; var failure = new IOException("ledger unavailable"); f.Payments.Failure = failure;
        Assert.Same(failure, await Assert.ThrowsAsync<IOException>(() => f.Readiness())); Assert.Single(f.Payments.Calls); f.NoWrites();
    }

    [Fact, Trait("CaseId", "SHIPMENT-SERVICE-GETORDERREADINESS-07"), Trait("Classification", "B")]
    public async Task One_missing_expected_warehouse_adds_a_waiting_part_and_blocks_dispatch()
    {
        using var f = new ShipmentFixture(); f.Store.Expected.AddRange([new(WarehouseId, "WH01", "PICK01", "Ready"), new(BatchId, "WH02", "PICK02", "Ready")]); var result = await f.Readiness();
        Assert.False(result.IsReady); Assert.Equal(new[] { "Kho WH02 chua soan xong phan hang cua don." }, result.BlockingReasons); Assert.Equal(2, result.Parts.Count); var pending = result.Parts.Single(p => p.WarehouseId == BatchId); Assert.Null(pending.ShipmentId); Assert.Equal(ShipmentStatuses.WaitingToPick, pending.Status); f.NoWrites();
    }

    [Fact, Trait("CaseId", "SHIPMENT-SERVICE-GETORDERREADINESS-08"), Trait("Classification", "B")]
    public async Task Missing_shipment_for_an_exception_sheet_is_a_warehouse_exception()
    {
        using var f = new ShipmentFixture(); f.Store.Expected.Add(new(BatchId, "WH02", "PICK02", "Exception")); var result = await f.Readiness(); Assert.False(result.IsReady); Assert.True(result.HasException);
        Assert.Equal(new[] { "Kho WH02 dang co ngoai le: phieu soan PICK02 dang co ngoai le." }, result.BlockingReasons); Assert.Equal(ShipmentStatuses.Exception, result.Parts.Single(p => p.WarehouseId == BatchId).Status); f.NoWrites();
    }

    [Fact, Trait("CaseId", "SHIPMENT-SERVICE-GETORDERREADINESS-09"), Trait("Classification", "B")]
    public async Task Zero_expected_parts_and_zero_shipments_are_currently_reported_ready()
    {
        using var f = new ShipmentFixture(); f.Store.View = null; f.Order.Status = OrderStatuses.Allocating; f.Order.PaymentMethod = OrderPaymentMethods.Credit; var result = await f.Readiness(); Assert.True(result.IsReady); Assert.True(result.PaymentSettled); Assert.Empty(result.Parts); Assert.Empty(result.BlockingReasons); Assert.Equal(OrderId, result.SalesOrderId); Assert.Equal(OrderId, f.Store.Calls.Single(c => c.Method == "FindOrderForUpdateAsync").Argument); f.NoWrites();
    }

    [Fact, Trait("CaseId", "SHIPMENT-SERVICE-GETORDERREADINESS-10"), Trait("Classification", "B")]
    public async Task Prepaid_order_with_zero_payment_ledgers_is_blocked()
    {
        using var f = new ShipmentFixture(); f.Order.PaymentMethod = OrderPaymentMethods.Prepaid; var result = await f.Readiness(); Assert.False(result.IsReady); Assert.False(result.PaymentSettled); Assert.Equal(new[] { "Don tra truoc chua thanh toan du, chua du dieu kien xuat kho." }, result.BlockingReasons); Assert.Single(f.Payments.Calls); f.NoWrites();
    }

}

[Trait("ProductionMethod", "ShipmentService.GetRetailerOrderDeliveryAsync(Guid orderId, Guid actorUserId, string actorRole, CancellationToken cancellationToken)")]
public sealed class ShipmentGetRetailerOrderDeliveryTests
{
    [Fact, Trait("CaseId", "SHIPMENT-SERVICE-GETRETAILERORDERDELIVERY-01"), Trait("Classification", "N")]
    public async Task Retailer_delivery_view_combines_stored_parts_with_the_adjusted_credit_balance()
    {
        using var f = new ShipmentFixture(); f.Payment(); var result = await f.Delivery(); Assert.Equal(OrderId, result.OrderId); Assert.Equal("DH-0000000001", result.OrderCode); f.Detail(Assert.Single(result.Shipments));
        var payment = Assert.IsType<OrderPaymentStatusResult>(result.Payment); Assert.Equal(OrderPaymentMethods.Credit, payment.Method); Assert.Equal(PaymentStatuses.PartiallyPaid, payment.Status); Assert.Equal(1000m, payment.Amount); Assert.Equal(900m, payment.AdjustedAmount); Assert.Equal(400m, payment.ConfirmedAmount); Assert.Equal(500m, payment.OutstandingAmount); Assert.Null(payment.DueDate); Assert.Equal(0, payment.DaysOverdue); f.NoWrites();
    }

    [Fact, Trait("CaseId", "SHIPMENT-SERVICE-GETRETAILERORDERDELIVERY-02"), Trait("Classification", "N")]
    public async Task Order_code_is_taken_from_the_payment_header_when_no_shipments_exist()
    {
        using var f = new ShipmentFixture(); f.Payment(); f.Store.View = null; var result = await f.Delivery(); Assert.Empty(result.Shipments); Assert.Equal("DH-0000000001", result.OrderCode); Assert.Equal(OrderId, result.OrderId); Assert.Equal(500m, result.Payment!.OutstandingAmount); f.NoWrites();
    }

    [Fact, Trait("CaseId", "SHIPMENT-SERVICE-GETRETAILERORDERDELIVERY-03"), Trait("Classification", "N")]
    public async Task Warehouse_return_document_is_attached_to_its_delivery_part()
    {
        using var f = new ShipmentFixture(); f.Payment(); var document = f.Document(); var result = await f.Delivery(); Assert.Same(document, Assert.Single(result.Shipments).WarehouseReturn); Assert.Equal(Id, Assert.Single(result.Shipments).Id); Assert.Equal(500m, result.Payment!.OutstandingAmount); f.NoWrites();
    }

    [Fact, Trait("CaseId", "SHIPMENT-SERVICE-GETRETAILERORDERDELIVERY-04"), Trait("Classification", "A")]
    public async Task Empty_order_identity_is_rejected_before_scope_lookup()
    {
        using var f = new ShipmentFixture(); await f.Error(() => f.Delivery(Guid.Empty), "validation_error", "Order id is required."); Assert.Empty(f.Store.Calls); Assert.Empty(f.Payments.Calls);
    }

    [Fact, Trait("CaseId", "SHIPMENT-SERVICE-GETRETAILERORDERDELIVERY-05"), Trait("Classification", "A")]
    public async Task Unscoped_retailer_cannot_read_the_orders_deliveries()
    {
        using var f = new ShipmentFixture(); f.Store.ScopedAccess = false; await f.Error(() => f.Delivery(), "forbidden", "You cannot view this order's deliveries."); Assert.Single(f.Store.Calls); Assert.Empty(f.Payments.Calls);
    }

    [Fact, Trait("CaseId", "SHIPMENT-SERVICE-GETRETAILERORDERDELIVERY-06"), Trait("Classification", "A")]
    public async Task Payment_read_failure_is_preserved_after_loading_the_delivery_parts()
    {
        using var f = new ShipmentFixture(); var failure = new IOException("payment view unavailable"); f.Payments.Failure = failure; Assert.Same(failure, await Assert.ThrowsAsync<IOException>(() => f.Delivery())); Assert.Single(f.Payments.Calls); f.NoWrites();
    }

    [Fact, Trait("CaseId", "SHIPMENT-SERVICE-GETRETAILERORDERDELIVERY-07"), Trait("Classification", "B")]
    public async Task Zero_payment_ledgers_does_not_hide_an_existing_shipment()
    {
        using var f = new ShipmentFixture(); var result = await f.Delivery(); Assert.Null(result.Payment); Assert.Equal(Id, Assert.Single(result.Shipments).Id); Assert.Equal("DH-0000000001", result.OrderCode); Assert.Single(f.Payments.Calls); f.NoWrites();
    }

    [Fact, Trait("CaseId", "SHIPMENT-SERVICE-GETRETAILERORDERDELIVERY-08"), Trait("Classification", "B")]
    public async Task Credit_due_on_the_current_Vietnam_date_is_not_overdue()
    {
        using var f = new ShipmentFixture(); f.Payment(due: new DateOnly(2027, 1, 11)); var result = await f.Delivery(); Assert.Equal(PaymentStatuses.PartiallyPaid, result.Payment!.Status); Assert.Equal(0, result.Payment.DaysOverdue); Assert.Equal(new DateOnly(2027, 1, 11), result.Payment.DueDate); Assert.Equal(500m, result.Payment.OutstandingAmount); f.NoWrites();
    }

    [Fact, Trait("CaseId", "SHIPMENT-SERVICE-GETRETAILERORDERDELIVERY-09"), Trait("Classification", "B")]
    public async Task Credit_due_one_day_before_the_current_Vietnam_date_is_overdue_by_one_day()
    {
        using var f = new ShipmentFixture(); f.Payment(due: new DateOnly(2027, 1, 10)); var result = await f.Delivery(); Assert.Equal(PaymentStatuses.Overdue, result.Payment!.Status); Assert.Equal(1, result.Payment.DaysOverdue); Assert.Equal(500m, result.Payment.OutstandingAmount); f.NoWrites();
    }

    [Fact, Trait("CaseId", "SHIPMENT-SERVICE-GETRETAILERORDERDELIVERY-10"), Trait("Classification", "B")]
    public async Task Fully_paid_adjusted_balance_does_not_become_overdue_after_its_due_date()
    {
        using var f = new ShipmentFixture(); f.Payment(PaymentStatuses.Paid, 900, new DateOnly(2027, 1, 10)); var result = await f.Delivery(); Assert.Equal(PaymentStatuses.Paid, result.Payment!.Status); Assert.Equal(0, result.Payment.DaysOverdue); Assert.Equal(0m, result.Payment.OutstandingAmount); Assert.Equal(900m, result.Payment.ConfirmedAmount); f.NoWrites();
    }

}
