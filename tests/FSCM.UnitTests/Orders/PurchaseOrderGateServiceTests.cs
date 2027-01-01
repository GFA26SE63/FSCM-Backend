using FSCM.Application.Features.Orders;
using FSCM.Domain.Entities;
using static FSCM.UnitTests.Orders.PurchaseGateFixture;
namespace FSCM.UnitTests.Orders;

[Trait("ProductionMethod", "PurchaseOrderGateService.TryCreateAsync(Guid orderId, CancellationToken cancellationToken)")]
public sealed class PurchaseOrderGateServiceTests
{
    [Fact, Trait("CaseId", "PURCHASE-ORDER-GATE-01"), Trait("Classification", "N")]
    public async Task Paid_prepaid_order_creates_an_issued_PO_and_pending_picking_rows()
    {
        using var f = new PurchaseGateFixture(); await f.Convert(); f.Converted(); var po = Assert.Single(f.Store.AddedPurchaseOrders); Assert.Equal("PO-DH-0000000001-02", po.PurchaseOrderCode); Assert.Equal(OrderId, po.SalesOrderId); Assert.Equal(QuoteId, po.SalesOrderQuoteId); Assert.Equal(Actor, po.IssuedByUserId); Assert.Equal(Now, po.IssuedAt); Assert.Equal(1, po.Version); Assert.Equal(Now, po.CreatedAt); Assert.Equal(Now, po.UpdatedAt); Assert.Single(f.Store.PickingItems);
    }

    [Fact, Trait("CaseId", "PURCHASE-ORDER-GATE-02"), Trait("Classification", "N")]
    public async Task Credit_order_groups_reserved_allocations_into_one_picking_list_per_warehouse()
    {
        using var f = new PurchaseGateFixture(); f.Order.PaymentMethod = "Credit"; f.Order.Status = "Quoted"; f.Order.CreditTermDays = 7; f.Order.SubtotalAmount = 800; f.Order.FinalAmount = 800; f.Quote.TotalAmount = 800;
        var warehouse = Guid.Parse("bd000000-0000-0000-0000-000000000020"); var allocationId = Guid.Parse("bd000000-0000-0000-0000-000000000021"); var batch = Guid.Parse("bd000000-0000-0000-0000-000000000022");
        var allocation = new FSCM.Domain.Entities.Allocation { Id = allocationId, SalesOrderLineId = Guid.Parse("bd000000-0000-0000-0000-000000000023"), WarehouseId = warehouse, BatchId = batch, AllocatedQuantity = 3, AllocationSequence = 1, Status = "Reserved", UnitPrice = 100, GrossAmount = 300, NetAmount = 300 };
        f.Store.View = f.Store.View! with { Payment = null, Allocations = f.Store.View.Allocations.Append(allocation).ToArray(), WarehouseCodes = new Dictionary<Guid, string> { [WarehouseId] = "WH01", [warehouse] = "WH02" } };
        await f.Convert(); f.Converted("Credit", "Quoted", 2); var list = f.Store.PickingLists.Single(l => l.WarehouseId == warehouse); Assert.Equal("PK-DH-0000000001-WH02", list.PickingCode); var item = f.Store.PickingItems.Single(i => i.AllocationId == allocationId); Assert.Equal(list.Id, item.PickingListId); Assert.Equal(batch, item.SourceBatchId); Assert.Equal(3m, item.RequestedQuantity); Assert.Equal(0m, item.PickedQuantity); Assert.Equal("Credit", Assert.Single(f.Store.AddedPurchaseOrders).PaymentMethod);
    }

    [Fact, Trait("CaseId", "PURCHASE-ORDER-GATE-03"), Trait("Classification", "N")]
    public async Task Shared_issued_PO_is_reused_and_picking_is_linked_to_the_execution_order()
    {
        using var f = new PurchaseGateFixture(); var root = Guid.Parse("bd000000-0000-0000-0000-000000000024"); f.Order.ParentSalesOrderId = root; var po = new PurchaseOrder { Id = Guid.Parse("bd000000-0000-0000-0000-000000000025"), SalesOrderId = root, PurchaseOrderCode = "PO-ROOT01", Status = "Issued", PaymentMethod = "Prepaid", Version = 2, IssuedAt = Now.AddDays(-1), IssuedByUserId = Actor, CreatedAt = Now.AddDays(-1), UpdatedAt = Now.AddDays(-1) }; f.Store.View = f.Store.View! with { PurchaseOrder = po };
        await f.Convert(); f.Converted(executionId: OrderId); Assert.Empty(f.Store.AddedPurchaseOrders); Assert.Equal(po.Id, Assert.Single(f.Store.PickingLists).PurchaseOrderId); Assert.Equal(2, po.Version); Assert.Equal(Now.AddDays(-1), po.UpdatedAt); Assert.Equal(Now.AddDays(-1), po.IssuedAt);
    }

    [Fact, Trait("CaseId", "PURCHASE-ORDER-GATE-04"), Trait("Classification", "A")]
    public async Task Unknown_order_cannot_be_converted()
    {
        using var f = new PurchaseGateFixture(); f.Store.View = null; await f.Error("Sales order was not found for PO conversion.");
    }

    [Fact, Trait("CaseId", "PURCHASE-ORDER-GATE-05"), Trait("Classification", "A")]
    public async Task Unaccepted_quote_prevents_PO_conversion()
    {
        using var f = new PurchaseGateFixture(); f.Quote.Status = "Issued"; f.Quote.AcceptedByUserId = null; f.Quote.AcceptedAt = null; await f.Error("An accepted quotation is required before PO conversion.");
    }

    [Fact, Trait("CaseId", "PURCHASE-ORDER-GATE-06"), Trait("Classification", "A")]
    public async Task Unselected_payment_method_prevents_PO_conversion()
    {
        using var f = new PurchaseGateFixture(); f.Order.PaymentMethod = null; await f.Error("Retailer payment method has not been selected.");
    }

    [Fact, Trait("CaseId", "PURCHASE-ORDER-GATE-07"), Trait("Classification", "A")]
    public async Task Missing_allocations_prevent_picking_creation_even_after_payment()
    {
        using var f = new PurchaseGateFixture(); f.Store.View = f.Store.View! with { Allocations = [] }; await f.Error("Reserved allocations are required before PO conversion.");
    }

    [Fact, Trait("CaseId", "PURCHASE-ORDER-GATE-08"), Trait("Classification", "A")]
    public async Task Accepted_quote_without_actor_is_rejected_before_any_PO_is_added()
    {
        using var f = new PurchaseGateFixture(); f.Quote.AcceptedByUserId = null; await f.Error("Accepted quotation has no retailer actor.");
    }

    [Fact, Trait("CaseId", "PURCHASE-ORDER-GATE-09"), Trait("Classification", "B")]
    public async Task Unpaid_prepaid_order_waits_without_creating_any_records()
    {
        using var f = new PurchaseGateFixture(); f.Store.View!.Payment!.Status = "Unpaid"; f.Store.View.Payment.ConfirmedAmount = 0; await f.Convert(); f.NoWrites(true); Assert.Equal("PaymentPending", f.Order.Status); Assert.Equal(4, f.Order.Version); Assert.Null(f.Quote.PurchaseOrderId);
    }

    [Fact, Trait("CaseId", "PURCHASE-ORDER-GATE-10"), Trait("Classification", "B")]
    public async Task Already_converted_order_with_issued_PO_returns_without_duplicate_picking()
    {
        using var f = new PurchaseGateFixture(); var po = new PurchaseOrder { Id = Guid.Parse("bd000000-0000-0000-0000-000000000025"), SalesOrderId = OrderId, SalesOrderQuoteId = QuoteId, PurchaseOrderCode = "PO-DH-0000000001-02", Status = "Issued", PaymentMethod = "Prepaid", IssuedAt = Now.AddMinutes(-10), IssuedByUserId = Actor, Version = 1 }; f.Store.View = f.Store.View! with { PurchaseOrder = po }; f.Quote.PurchaseOrderId = po.Id; f.Order.Status = "ConvertedToPo"; f.Order.Version = 5; await f.Convert(); f.NoWrites(true); Assert.Equal(5, f.Order.Version); Assert.Equal(1, po.Version);
    }

}
