using FSCM.Application.Features.Picking;
using FSCM.Domain.Entities;
using static FSCM.UnitTests.Picking.PickingFixture;
namespace FSCM.UnitTests.Picking;

[Trait("ProductionMethod", "CurrentPickingService.CompleteAsync(string code, CompleteRunPickingData data, Guid actorId, string role, CancellationToken ct, bool documentWorkflow = false)")]
public sealed class CurrentPickingCompleteTests
{
    private static void Completed(PickingFixture f, CurrentPickingResult result, string status = "Completed")
    {
        Assert.Equal(Id, result.Id); Assert.Equal("PK-0001", result.PickingCode); Assert.Equal(status, result.Status); Assert.Equal(3, result.Version); Assert.Equal(Now, result.ConfirmedAt); Assert.Equal(Now, f.Row.UpdatedAt); Assert.Equal(Actor, f.Row.ConfirmedByUserId);
        Assert.Equal(1, f.Store.Saves); Assert.Equal(1, f.Store.Transactions); Assert.Equal(1, f.Store.Clears); Assert.Empty(f.Store.Events); Assert.Empty(f.Store.History); f.Tokens();
    }
    [Fact, Trait("CaseId", "CURRENT-PICKING-COMPLETE-01"), Trait("Classification", "N")]
    public async Task Completed_carton_items_create_a_ready_shipment()
    {
        using var f = new PickingFixture(); f.Picked(); var result = await f.Complete(); Completed(f, result); var shipment = Assert.Single(f.Store.Shipments); Assert.NotEqual(Guid.Empty, shipment.Id); Assert.Equal(OrderId, shipment.SalesOrderId); Assert.Equal(WarehouseId, shipment.WarehouseId); Assert.Equal(Id, shipment.PickingListId); Assert.Equal("SHIP-001000", shipment.ShipmentCode); Assert.Equal("Ready", shipment.Status); Assert.Equal(1m, shipment.TotalQuantity); Assert.Equal(0m, shipment.ReceivedQuantity); Assert.Equal(1, shipment.Version); Assert.Equal(Now, shipment.ReadyAt); Assert.Equal(Now, shipment.CreatedAt); Assert.Equal(Now, shipment.UpdatedAt);
    }

    [Fact, Trait("CaseId", "CURRENT-PICKING-COMPLETE-02"), Trait("Classification", "N")]
    public async Task Exception_completion_accepts_unpicked_items_without_creating_a_shipment()
    {
        using var f = new PickingFixture(); f.Picked(); f.Item.PickedQuantity = 0; f.Item.Status = "Pending"; f.Item.ScannedAt = null; f.Item.CompletedAt = null; Completed(f, await f.Complete(new(2, "Damaged", "evidence")), "Exception"); Assert.Empty(f.Store.Shipments); Assert.DoesNotContain(f.Store.Calls, c => c.Method == "ShipmentExistsAsync"); Assert.Equal(0m, Assert.Single(f.Store.View!.Items).Item.PickedQuantity);
    }

    [Fact, Trait("CaseId", "CURRENT-PICKING-COMPLETE-03"), Trait("Classification", "N")]
    public async Task Backorder_part_completion_does_not_create_an_extra_shipment()
    {
        using var f = new PickingFixture(); f.Picked(); f.Row.BackorderPart = 1; Completed(f, await f.Complete()); Assert.Empty(f.Store.Shipments); Assert.DoesNotContain(f.Store.Calls, c => c.Method == "ShipmentExistsAsync");
    }

    [Fact, Trait("CaseId", "CURRENT-PICKING-COMPLETE-04"), Trait("Classification", "A")]
    public async Task Unknown_picking_code_is_not_found()
    {
        using var f = new PickingFixture(); f.Picked(); f.Store.View = null; await f.Error(() => f.Complete(), "not_found", "Picking list was not found.", 1);
    }

    [Fact, Trait("CaseId", "CURRENT-PICKING-COMPLETE-05"), Trait("Classification", "A")]
    public async Task Keeper_without_warehouse_scope_cannot_complete()
    {
        using var f = new PickingFixture(); f.Picked(); f.Store.Accessible = false; await f.Error(() => f.Complete(), "forbidden", "User is not assigned to this warehouse.", 1);
    }

    [Fact, Trait("CaseId", "CURRENT-PICKING-COMPLETE-06"), Trait("Classification", "A")]
    public async Task Stale_picking_version_prevents_completion()
    {
        using var f = new PickingFixture(); f.Picked(); await f.Error(() => f.Complete(new(0, null, null)), "conflict", "Picking version is 2; refresh and retry.", 1);
    }

    [Fact, Trait("CaseId", "CURRENT-PICKING-COMPLETE-07"), Trait("Classification", "A")]
    public async Task Unpicked_item_prevents_standard_completion()
    {
        using var f = new PickingFixture(); f.Picked(); f.Item.PickedQuantity = 0; f.Item.Status = "Pending"; await f.Error(() => f.Complete(), "conflict", "Every picking item must be completed.", 1); Assert.Equal("InProgress", f.Row.Status);
    }

    [Fact, Trait("CaseId", "CURRENT-PICKING-COMPLETE-08"), Trait("Classification", "A")]
    public async Task Document_controlled_picking_requires_document_completion()
    {
        using var f = new PickingFixture(); f.Picked(); f.Store.DocumentControlled = true; await f.Error(() => f.Complete(), "conflict", "Hoàn tất soạn trên phiếu xuất tổng của yêu cầu kho.", 1);
    }

    [Fact, Trait("CaseId", "CURRENT-PICKING-COMPLETE-09"), Trait("Classification", "B")]
    public async Task Completed_replay_ignores_stale_version_without_another_save()
    {
        using var f = new PickingFixture(); f.Picked(); f.Row.Status = "Completed"; f.Row.Version = 3; f.Row.ConfirmedAt = Now.AddMinutes(-5); f.Row.ConfirmedByUserId = Actor; var result = await f.Complete(new(0, null, null)); Assert.Equal("Completed", result.Status); Assert.Equal(3, result.Version); Assert.Equal(Now.AddMinutes(-5), result.ConfirmedAt); Assert.Equal(0, f.Store.Saves); Assert.Equal(1, f.Store.Transactions); Assert.Equal(1, f.Store.Clears); Assert.Empty(f.Store.Shipments); f.Tokens();
    }

    [Fact, Trait("CaseId", "CURRENT-PICKING-COMPLETE-10"), Trait("Classification", "B")]
    public async Task Existing_order_warehouse_shipment_is_not_duplicated()
    {
        using var f = new PickingFixture(); f.Picked(); var existing = new Shipment { Id = Guid.NewGuid(), SalesOrderId = OrderId, WarehouseId = WarehouseId, PickingListId = Id, ShipmentCode = "SHIP-001000", Status = "Ready", TotalQuantity = 1, Version = 1, ReadyAt = Now.AddMinutes(-5) }; f.Store.Shipments.Add(existing); Completed(f, await f.Complete()); Assert.Same(existing, Assert.Single(f.Store.Shipments)); Assert.DoesNotContain(f.Store.Calls, c => c.Method == "NextShipmentCodeAsync");
    }

}
