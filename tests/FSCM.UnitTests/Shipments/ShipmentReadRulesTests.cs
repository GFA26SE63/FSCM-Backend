using FSCM.Application.Features.Shipments;
using FSCM.Application.Features.Orders;
using FSCM.Domain.Entities;
using static FSCM.UnitTests.Shipments.ShipmentFixture;
namespace FSCM.UnitTests.Shipments;

[Trait("ProductionMethod", "ShipmentService.ComposeReadiness(SalesOrder order, IReadOnlyCollection<ShipmentReadinessPartResult> existing, IReadOnlyCollection<ExpectedWarehousePart> expected, bool paymentSettled)")]
public sealed class ShipmentComposeReadinessTests
{
    private static ShipmentReadinessPartResult Part(string status = "Ready", string code = "WH01", string? reason = null)
        => new(Id, "GH-00001000", WarehouseId, code, status, reason);
    private static OrderShipmentReadinessResult Compose(IReadOnlyCollection<ShipmentReadinessPartResult> parts, IReadOnlyCollection<ExpectedWarehousePart>? expected = null, bool paid = true)
        => ShipmentService.ComposeReadiness(new() { Id = OrderId, OrderCode = "DH-0000000001" }, parts, expected ?? [], paid);
    private static void Header(OrderShipmentReadinessResult result, bool ready, bool paid = true, bool exception = false)
    { Assert.Equal(OrderId, result.SalesOrderId); Assert.Equal("DH-0000000001", result.OrderCode); Assert.Equal(ready, result.IsReady); Assert.Equal(paid, result.PaymentSettled); Assert.Equal(exception, result.HasException); }
    [Fact, Trait("CaseId", "SHIPMENT-COMPOSE-01"), Trait("Classification", "N")]
    public void Ready_parts_with_settled_payment_have_no_blocking_reasons()
    {
        var part = Part(); var result = Compose([part]); Header(result, true); Assert.Equal(part, Assert.Single(result.Parts)); Assert.Empty(result.BlockingReasons);
    }

    [Fact, Trait("CaseId", "SHIPMENT-COMPOSE-02"), Trait("Classification", "N")]
    public void Covered_warehouse_does_not_get_a_second_pending_part()
    {
        var part = Part(); var result = Compose([part], [new(WarehouseId, "WH01", "PICK01", "Picking")]); Header(result, true); Assert.Equal(part, Assert.Single(result.Parts)); Assert.Empty(result.BlockingReasons);
    }

    [Fact, Trait("CaseId", "SHIPMENT-COMPOSE-03"), Trait("Classification", "N")]
    public void Parts_are_sorted_by_warehouse_code_ordinally()
    {
        var one = Part(code: "WH2"); var two = Part(code: "WH10") with { WarehouseId = Guid.NewGuid(), ShipmentId = Guid.NewGuid() }; var result = Compose([one, two]); Header(result, true); Assert.Equal(new[] { "WH10", "WH2" }, result.Parts.Select(p => p.WarehouseCode)); Assert.Empty(result.BlockingReasons);
    }

    [Fact, Trait("CaseId", "SHIPMENT-COMPOSE-04"), Trait("Classification", "A")]
    public void An_unfinished_expected_warehouse_blocks_readiness()
    {
        var result = Compose([], [new(WarehouseId, "WH01", "PICK01", "Picking")]); Header(result, false); var part = Assert.Single(result.Parts); Assert.Null(part.ShipmentId); Assert.Null(part.ShipmentCode); Assert.Equal("WaitingToPick", part.Status); Assert.Equal(WarehouseId, part.WarehouseId); Assert.Equal(new[] { "Kho WH01 chua soan xong phan hang cua don." }, result.BlockingReasons);
    }

    [Fact, Trait("CaseId", "SHIPMENT-COMPOSE-05"), Trait("Classification", "A")]
    public void Picking_exception_is_rendered_as_a_shipment_exception()
    {
        var result = Compose([], [new(WarehouseId, "WH01", "PICK01", "Exception")]); Header(result, false, exception: true); Assert.Equal("Exception", Assert.Single(result.Parts).Status); Assert.Equal("phieu soan PICK01 dang co ngoai le", result.Parts.Single().ExceptionReason); Assert.Equal(new[] { "Kho WH01 dang co ngoai le: phieu soan PICK01 dang co ngoai le." }, result.BlockingReasons);
    }

    [Fact, Trait("CaseId", "SHIPMENT-COMPOSE-06"), Trait("Classification", "A")]
    public void Shipment_exception_without_a_reason_gets_the_current_fallback()
    {
        var result = Compose([Part("Exception")]); Header(result, false, exception: true); Assert.Equal(new[] { "Kho WH01 dang co ngoai le: chua ghi ly do." }, result.BlockingReasons);
    }

    [Fact, Trait("CaseId", "SHIPMENT-COMPOSE-07"), Trait("Classification", "A")]
    public void Unsettled_prepayment_blocks_an_otherwise_ready_part()
    {
        var result = Compose([Part()], paid: false); Header(result, false, false); Assert.Equal(new[] { "Don tra truoc chua thanh toan du, chua du dieu kien xuat kho." }, result.BlockingReasons);
    }

    [Fact, Trait("CaseId", "SHIPMENT-COMPOSE-08"), Trait("Classification", "B")]
    public void No_parts_and_no_expected_warehouses_is_ready_when_payment_is_settled()
    {
        var result = Compose([]); Header(result, true); Assert.Empty(result.Parts); Assert.Empty(result.BlockingReasons);
    }

    [Fact, Trait("CaseId", "SHIPMENT-COMPOSE-09"), Trait("Classification", "B")]
    public void An_empty_exception_reason_is_preserved_instead_of_using_the_null_fallback()
    {
        var result = Compose([Part("Exception", reason: "")]); Header(result, false, exception: true); Assert.Equal(new[] { "Kho WH01 dang co ngoai le: ." }, result.BlockingReasons);
    }

    [Fact, Trait("CaseId", "SHIPMENT-COMPOSE-10"), Trait("Classification", "N")]
    public void All_blocker_categories_are_emitted_in_exception_waiting_payment_order()
    {
        var result = Compose([Part("Exception", "WH2", "damage")], [new(Guid.NewGuid(), "WH1", "PICK02", "Picking")], false); Header(result, false, false, true); Assert.Equal(new[] { "WH1", "WH2" }, result.Parts.Select(p => p.WarehouseCode)); Assert.Equal(new[] { "Kho WH2 dang co ngoai le: damage.", "Kho WH1 chua soan xong phan hang cua don.", "Don tra truoc chua thanh toan du, chua du dieu kien xuat kho." }, result.BlockingReasons);
    }

}

// Partial: the current predicate has fewer than ten independent supported scenarios.
[Trait("ProductionMethod", "ShipmentService.IsPaymentSettled(SalesOrder order, string? paymentStatus)")]
public sealed class ShipmentPaymentSettlementRuleTests
{
    [Fact, Trait("CaseId", "SHIPMENT-PAYMENT-RULE-01"), Trait("Classification", "N")]
    public void Credit_does_not_require_a_payment_ledger()
    {
        var order = new SalesOrder { PaymentMethod = "Credit" };
        Assert.True(ShipmentService.IsPaymentSettled(order, null));
    }

    [Fact, Trait("CaseId", "SHIPMENT-PAYMENT-RULE-02"), Trait("Classification", "N")]
    public void Paid_prepayment_is_settled()
    {
        var order = new SalesOrder { PaymentMethod = "Prepaid" };
        Assert.True(ShipmentService.IsPaymentSettled(order, "Paid"));
    }

    [Fact, Trait("CaseId", "SHIPMENT-PAYMENT-RULE-03"), Trait("Classification", "A")]
    public void Unpaid_prepayment_is_not_settled()
    {
        var order = new SalesOrder { PaymentMethod = "Prepaid" };
        Assert.False(ShipmentService.IsPaymentSettled(order, "Unpaid"));
    }

    [Fact, Trait("CaseId", "SHIPMENT-PAYMENT-RULE-04"), Trait("Classification", "A")]
    public void Partially_paid_prepayment_is_not_settled()
    {
        var order = new SalesOrder { PaymentMethod = "Prepaid" };
        Assert.False(ShipmentService.IsPaymentSettled(order, "PartiallyPaid"));
    }

    [Fact, Trait("CaseId", "SHIPMENT-PAYMENT-RULE-05"), Trait("Classification", "A")]
    public void Cancelled_prepayment_is_not_settled()
    {
        var order = new SalesOrder { PaymentMethod = "Prepaid" };
        Assert.False(ShipmentService.IsPaymentSettled(order, "Cancelled"));
    }

    [Fact, Trait("CaseId", "SHIPMENT-PAYMENT-RULE-06"), Trait("Classification", "B")]
    public void Prepayment_without_a_payment_status_is_not_settled()
    {
        var order = new SalesOrder { PaymentMethod = "Prepaid" };
        Assert.False(ShipmentService.IsPaymentSettled(order, null));
    }

    [Fact, Trait("CaseId", "SHIPMENT-PAYMENT-RULE-07"), Trait("Classification", "B")]
    public void Unselected_payment_method_does_not_trigger_the_prepayment_guard()
    {
        var order = new SalesOrder { PaymentMethod = null };
        Assert.True(ShipmentService.IsPaymentSettled(order, null));
    }

}
