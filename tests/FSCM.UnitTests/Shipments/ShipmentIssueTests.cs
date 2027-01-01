using FSCM.Application.Features.Shipments;
using FSCM.Application.Features.Orders;
using FSCM.Domain.Authorization;
using FSCM.Domain.Entities;
using static FSCM.UnitTests.Shipments.ShipmentFixture;
namespace FSCM.UnitTests.Shipments;

[Trait("ProductionMethod", "ShipmentService.ConfirmIssueAsync(Guid id, ConfirmShipmentIssueData data, Guid actorUserId, string actorRole, CancellationToken cancellationToken, bool documentWorkflow = false)")]
public sealed class ShipmentIssueTests
{
    private static ShipmentFixture Ready(decimal physical = 20, decimal reserved = 10)
    {
        var f = new ShipmentFixture();
        var batch = new Batch { Id = BatchId, WarehouseId = WarehouseId, ProductId = ProductId, BatchCode = "B01", Quantity = physical, StockStatus = "InStock", Version = 7, ProductionDate = new(2027, 1, 1), ExpirationDate = new(2027, 3, 1), UpdatedAt = Now.AddHours(-1) };
        var balance = new InventoryBalance { Id = Guid.NewGuid(), BatchId = BatchId, PhysicalQuantity = physical, ReservedQuantity = reserved, AvailableQuantity = physical - reserved, Version = 5, UpdatedAt = Now.AddHours(-1) };
        var hold = new Reservation { Id = Guid.NewGuid(), AllocationId = Guid.NewGuid(), BatchId = BatchId, Quantity = 10, Status = "Active", ReservedAt = Now.AddHours(-1) };
        f.Store.IssueRows.Add(new(BatchId, 10, batch, balance, [hold])); return f;
    }
    private static Task<ShipmentResult> Issue(ShipmentFixture f, int version = 2, string role = SystemRoles.Operator)
        => f.Service.ConfirmIssueAsync(Id, new(version), Actor, role, f.Token);
    private static void Issued(ShipmentFixture f, ShipmentResult result, decimal physicalAfter = 10)
    {
        Assert.Equal(Id, result.Id); Assert.Equal(ShipmentStatuses.Issued, result.Status); Assert.Equal(3, result.Version); Assert.Equal(Now, result.IssuedAt); Assert.Null(result.DispatchedAt);
        var row = Assert.Single(f.Store.IssueRows); Assert.Equal(physicalAfter, row.Balance.PhysicalQuantity); Assert.Equal(0m, row.Balance.ReservedQuantity); Assert.Equal(physicalAfter, row.Balance.AvailableQuantity); Assert.Equal(6, row.Balance.Version); Assert.Equal(Now, row.Balance.UpdatedAt);
        Assert.Equal(physicalAfter, row.Batch.Quantity); Assert.Equal(8, row.Batch.Version); Assert.Equal(Now, row.Batch.UpdatedAt);
        var hold = Assert.Single(row.Holds); Assert.Equal("Consumed", hold.Status); Assert.Equal(Now, hold.ConsumedAt); Assert.Null(hold.ReleasedAt);
        var tx = Assert.Single(f.Store.InventoryTransactions); Assert.Equal(BatchId, tx.BatchId); Assert.Equal(WarehouseId, tx.WarehouseId); Assert.Equal(ProductId, tx.ProductId); Assert.Equal(Actor, tx.CreatedByUserId); Assert.Equal(Id, tx.SourceId);
        Assert.Equal("SalesIssue", tx.TransactionType); Assert.Equal("Allocation", tx.SourceType); Assert.Equal("GH-00001000", tx.ReferenceCode);
        Assert.Equal(-10m, tx.PhysicalQuantityDelta); Assert.Equal(-10m, tx.ReservedQuantityDelta); Assert.Equal(physicalAfter, tx.PhysicalQuantityAfter); Assert.Equal(0m, tx.ReservedQuantityAfter); Assert.Equal(physicalAfter, tx.AvailableQuantityAfter); Assert.Equal(Now, tx.OccurredAt);
        Assert.Equal(1, f.Store.Saves); Assert.Equal(1, f.Store.Transactions); Assert.Equal(1, f.Store.Clears); f.Tokens();
    }
    private static async Task Rejected(ShipmentFixture f, string code, string message, int version = 2, string role = SystemRoles.Operator)
    {
        var before = f.Store.IssueRows[0].Balance.PhysicalQuantity;
        await f.Error(() => Issue(f, version, role), code, message, 1); Assert.Empty(f.Store.InventoryTransactions); Assert.Equal(before, f.Store.IssueRows[0].Balance.PhysicalQuantity); Assert.Equal("Active", f.Store.IssueRows[0].Holds.Single().Status); Assert.Null(f.Row.IssuedAt);
    }
    [Fact, Trait("CaseId", "SHIPMENT-ISSUE-01"), Trait("Classification", "N")]
    public async Task Issue_consumes_the_hold_and_moves_the_last_warehouse_order()
    {
        using var f = Ready(); Issued(f, await Issue(f)); Assert.Equal("InStock", f.Store.IssueRows[0].Batch.StockStatus); Assert.Equal(OrderStatuses.Issued, f.Order.Status); Assert.Equal(4, f.Order.Version);
        var history = Assert.Single(f.Store.History); Assert.Equal(OrderId, history.SalesOrderId); Assert.Equal(OrderStatuses.Picking, history.FromStatus); Assert.Equal(OrderStatuses.Issued, history.ToStatus); Assert.Equal(Actor, history.ChangedByUserId); Assert.Equal(Now, history.ChangedAt); Assert.Equal("Moi phan giao theo kho da xuat", history.Reason);
    }

    [Fact, Trait("CaseId", "SHIPMENT-ISSUE-02"), Trait("Classification", "N")]
    public async Task Another_ready_part_keeps_the_parent_in_picking()
    {
        using var f = Ready(); f.Store.Siblings.Add(new() { Id = Guid.NewGuid(), SalesOrderId = OrderId, WarehouseId = Guid.NewGuid(), Status = ShipmentStatuses.Ready, ShipmentCode = "GH-00001001", TotalQuantity = 4 }); Issued(f, await Issue(f)); Assert.Equal(OrderStatuses.Picking, f.Order.Status); Assert.Equal(3, f.Order.Version); Assert.Empty(f.Store.History);
    }

    [Fact, Trait("CaseId", "SHIPMENT-ISSUE-03"), Trait("Classification", "A")]
    public async Task Unknown_shipment_cannot_issue_stock()
    {
        using var f = Ready(); f.Store.View = null; await Rejected(f, "not_found", "Shipment was not found.");
    }

    [Fact, Trait("CaseId", "SHIPMENT-ISSUE-04"), Trait("Classification", "A")]
    public async Task Keeper_without_warehouse_access_cannot_issue()
    {
        using var f = Ready(); f.Store.AccessibleWarehouses.Clear(); await Rejected(f, "forbidden", "You cannot issue this warehouse shipments.", role: SystemRoles.WarehouseKeeper);
    }

    [Fact, Trait("CaseId", "SHIPMENT-ISSUE-05"), Trait("Classification", "A")]
    public async Task Exception_state_cannot_issue_stock()
    {
        using var f = Ready(); f.Row.Status = ShipmentStatuses.Exception; await Rejected(f, "conflict", "Shipment is Exception; only a ready part can be issued.");
    }

    [Fact, Trait("CaseId", "SHIPMENT-ISSUE-06"), Trait("Classification", "A")]
    public async Task Document_controlled_picking_requires_the_document_workflow()
    {
        using var f = Ready(); f.Store.DocumentControlled = true; await Rejected(f, "conflict", "Xác nhận xuất trên phiếu xuất tổng thay vì từng đơn hàng.");
    }

    [Fact, Trait("CaseId", "SHIPMENT-ISSUE-07"), Trait("Classification", "A")]
    public async Task Stale_version_is_rejected_before_inventory_mutation()
    {
        using var f = Ready(); await Rejected(f, "conflict", "Shipment version is 2; refresh and retry.", 1);
    }

    [Fact, Trait("CaseId", "SHIPMENT-ISSUE-08"), Trait("Classification", "B")]
    public async Task Issuing_all_remaining_stock_marks_the_batch_depleted()
    {
        using var f = Ready(10); Issued(f, await Issue(f), 0); Assert.Equal("Depleted", f.Store.IssueRows[0].Batch.StockStatus);
    }

    [Fact, Trait("CaseId", "SHIPMENT-ISSUE-09"), Trait("Classification", "B")]
    public async Task One_carton_short_in_reserved_stock_prevents_issue()
    {
        using var f = Ready(20, 9); await Rejected(f, "conflict", "Batch B01 holds 9 of 20 on hand, which cannot cover 10.");
    }

    [Fact, Trait("CaseId", "SHIPMENT-ISSUE-10"), Trait("Classification", "B")]
    public async Task Issued_replay_ignores_stale_version_and_does_not_consume_twice()
    {
        using var f = Ready(); f.Row.Status = ShipmentStatuses.Issued; f.Row.IssuedAt = Now.AddMinutes(-10);
        var result = await Issue(f, 0); Assert.Equal(ShipmentStatuses.Issued, result.Status); Assert.Equal(2, result.Version); Assert.Equal(Now.AddMinutes(-10), result.IssuedAt);
        Assert.Equal(20m, f.Store.IssueRows[0].Balance.PhysicalQuantity); Assert.Equal("Active", f.Store.IssueRows[0].Holds.Single().Status); Assert.Empty(f.Store.InventoryTransactions); Assert.Equal(0, f.Store.Saves); Assert.Equal(1, f.Store.Clears); f.Tokens();
    }

}
