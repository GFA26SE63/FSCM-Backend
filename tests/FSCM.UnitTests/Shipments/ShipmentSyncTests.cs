using FSCM.Application.Features.Shipments;
using FSCM.Domain.Authorization;
using static FSCM.UnitTests.Shipments.ShipmentFixture;
namespace FSCM.UnitTests.Shipments;

[Trait("ProductionMethod", "ShipmentService.SyncOrderAsync(Guid orderId, string actorRole, CancellationToken cancellationToken, Guid actorUserId = default)")]
public sealed class ShipmentSyncTests
{
    private static ShipmentFixture Fresh()
    { var f = new ShipmentFixture(); f.Store.View = null; f.Store.Sources.Add(new(PickingId, OrderId, WarehouseId, 10)); return f; }
    private static Task<IReadOnlyCollection<ShipmentResult>> Sync(ShipmentFixture f, Guid? order = null, string role = SystemRoles.Operator)
        => f.Service.SyncOrderAsync(order ?? OrderId, role, f.Token, Actor);
    private static void Created(ShipmentFixture f, ShipmentResult result)
    {
        var row = Assert.Single(f.Store.AddedShipments); Assert.NotEqual(Guid.Empty, row.Id); Assert.Equal(row.Id, result.Id); Assert.Equal(OrderId, row.SalesOrderId); Assert.Equal(WarehouseId, row.WarehouseId); Assert.Equal(PickingId, row.PickingListId);
        Assert.Equal("SHIP-000100", row.ShipmentCode); Assert.Equal(ShipmentStatuses.Ready, row.Status); Assert.Equal(10m, row.TotalQuantity); Assert.Equal(0m, row.ReceivedQuantity); Assert.Equal(0, row.Version); Assert.Equal(Now, row.ReadyAt); Assert.Equal(Now, row.CreatedAt); Assert.Equal(Now, row.UpdatedAt);
        Assert.Equal("SHIP-000100", result.ShipmentCode); Assert.Equal(ShipmentStatuses.Ready, result.Status); Assert.Equal(10m, result.TotalQuantity); Assert.Equal(0, result.Version);
        Assert.Equal(0, f.Store.Transactions); Assert.Equal(0, f.Store.Clears); Assert.Empty(f.Store.History); Assert.Empty(f.Store.InventoryTransactions); f.Tokens();
    }
    [Fact, Trait("CaseId", "SHIPMENT-SYNC-01"), Trait("Classification", "N")]
    public async Task Completed_picking_source_creates_one_ready_part()
    {
        using var f = Fresh(); Created(f, Assert.Single(await Sync(f))); Assert.Equal(1, f.Store.Saves);
    }

    [Fact, Trait("CaseId", "SHIPMENT-SYNC-02"), Trait("Classification", "N")]
    public async Task Two_completed_warehouses_create_distinct_parts_and_codes()
    {
        using var f = Fresh(); var warehouse = Guid.Parse("b3000000-0000-0000-0000-000000000030"); var picking = Guid.NewGuid(); f.Store.Sources.Add(new(picking, OrderId, warehouse, 5));
        var result = await Sync(f); Assert.Equal(2, result.Count); Assert.Equal(new[] { "SHIP-000100", "SHIP-000101" }, result.Select(r => r.ShipmentCode)); Assert.Equal(new[] { 10m, 5m }, result.Select(r => r.TotalQuantity)); Assert.Equal(2, f.Store.AddedShipments.Select(r => r.Id).Distinct().Count()); Assert.Equal(picking, f.Store.AddedShipments[1].PickingListId); Assert.Equal(warehouse, f.Store.AddedShipments[1].WarehouseId); Assert.Equal(1, f.Store.Saves); f.Tokens();
    }

    [Fact, Trait("CaseId", "SHIPMENT-SYNC-03"), Trait("Classification", "N")]
    public async Task Keeper_reconciles_only_the_authorized_completed_source()
    {
        using var f = Fresh(); f.Store.Sources.Add(new(Guid.NewGuid(), OrderId, Guid.NewGuid(), 5)); Created(f, Assert.Single(await Sync(f, role: SystemRoles.WarehouseKeeper))); Assert.Equal(1, f.Store.Saves);
    }

    [Fact, Trait("CaseId", "SHIPMENT-SYNC-04"), Trait("Classification", "A")]
    public async Task Empty_order_id_is_rejected_before_any_dependency()
    {
        using var f = Fresh(); await f.Error(() => Sync(f, Guid.Empty), "validation_error", "Order id is required."); Assert.Empty(f.Store.Calls); Assert.Empty(f.Store.AddedShipments);
    }

    [Fact, Trait("CaseId", "SHIPMENT-SYNC-05"), Trait("Classification", "A")]
    public async Task Retailer_without_order_scope_cannot_reconcile()
    {
        using var f = Fresh(); f.Store.ScopedAccess = false; await f.Error(() => Sync(f, role: SystemRoles.Retailer), "forbidden", "You cannot repair this order deliveries."); Assert.Empty(f.Store.AddedShipments);
    }

    [Fact, Trait("CaseId", "SHIPMENT-SYNC-06"), Trait("Classification", "A")]
    public async Task Pending_source_failure_is_propagated()
    {
        using var f = Fresh(); var error = new IOException("picking source unavailable"); f.Store.FailingMethod = "ListPendingSourcesAsync"; f.Store.Failure = error; Assert.Same(error, await Assert.ThrowsAsync<IOException>(() => Sync(f))); f.NoWrites(); Assert.Empty(f.Store.AddedShipments);
    }

    [Fact, Trait("CaseId", "SHIPMENT-SYNC-07"), Trait("Classification", "A")]
    public async Task Code_sequence_failure_does_not_add_a_part()
    {
        using var f = Fresh(); var error = new IOException("shipment sequence unavailable"); f.Store.FailingMethod = "NextShipmentCodeAsync"; f.Store.Failure = error; Assert.Same(error, await Assert.ThrowsAsync<IOException>(() => Sync(f))); f.NoWrites(); Assert.Empty(f.Store.AddedShipments);
    }

    [Fact, Trait("CaseId", "SHIPMENT-SYNC-08"), Trait("Classification", "B")]
    public async Task No_completed_sources_means_no_save_or_created_part()
    {
        using var f = Fresh(); f.Store.Sources.Clear(); Assert.Empty(await Sync(f)); f.NoWrites(); Assert.Empty(f.Store.AddedShipments);
    }

    [Fact, Trait("CaseId", "SHIPMENT-SYNC-09"), Trait("Classification", "B")]
    public async Task Second_repair_does_not_duplicate_the_existing_warehouse_part()
    {
        using var f = Fresh(); var first = Assert.Single(await Sync(f)); var second = Assert.Single(await Sync(f)); Assert.Equal(first.Id, second.Id); Created(f, second); Assert.Equal(1, f.Store.Saves);
    }

    [Fact, Trait("CaseId", "SHIPMENT-SYNC-10"), Trait("Classification", "B")]
    public async Task Zero_authorized_sources_still_reaches_the_current_save_call()
    {
        using var f = Fresh(); f.Store.AccessibleWarehouses.Clear(); Assert.Empty(await Sync(f, role: SystemRoles.WarehouseKeeper)); Assert.Empty(f.Store.AddedShipments); Assert.Equal(1, f.Store.Saves); Assert.DoesNotContain(f.Store.Calls, c => c.Method == "NextShipmentCodeAsync"); f.Tokens();
    }

}
