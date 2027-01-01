using FSCM.Application.Features.Picking;
using FSCM.Application.Features.Orders;
using static FSCM.UnitTests.Picking.PickingFixture;
namespace FSCM.UnitTests.Picking;

[Trait("ProductionMethod", "CurrentPickingService.ScanAsync(string code, ScanPickingLabelData data, string operationKey, Guid actorId, string role, CancellationToken ct, bool documentWorkflow = false)")]
public sealed class CurrentPickingScanTests
{
    private static void Scanned(PickingFixture f, CurrentPickingResult result, bool orderStarted = true)
    {
        Assert.Equal(Id, result.Id); Assert.Equal("PK-0001", result.PickingCode); Assert.Equal(OrderId, result.OrderId); Assert.Equal("InProgress", result.Status); Assert.Equal(2, result.Version); Assert.Equal(Actor, result.AssignedToUserId); Assert.Equal(Now, result.StartedAt); Assert.Null(result.ConfirmedAt);
        var item = Assert.Single(result.Items); Assert.Equal(AllocationId, item.AllocationId); Assert.Equal(BatchId, item.BatchId); Assert.Equal("SKU01", item.Sku); Assert.Equal(1m, item.RequestedQuantity); Assert.Equal(1m, item.PickedQuantity); Assert.Equal(0m, item.RemainingQuantity); Assert.Equal("Completed", item.Status);
        Assert.Equal(Now, f.Item.ScannedAt); Assert.Equal(Now, f.Item.CompletedAt); Assert.Equal("Picked", f.Store.Label!.Status); Assert.Equal(3, f.Store.Label.Version); Assert.Equal(Now, f.Store.Label.UpdatedAt); Assert.Null(f.Store.Label.CurrentPalletId);
        var ev = Assert.Single(f.Store.Events); Assert.Equal("scan-01", ev.OperationKey); Assert.Equal("Picked", ev.EventType); Assert.Equal(LabelId, ev.BatchQrLabelId); Assert.Equal(Actor, ev.PerformedByUserId); Assert.Equal(WarehouseId, ev.WarehouseId); Assert.Equal("Available", ev.FromStatus); Assert.Equal("Picked", ev.ToStatus); Assert.Equal(1m, ev.Quantity); Assert.Equal("PK-0001", ev.ReferenceCode); Assert.Equal(Now, ev.OccurredAt);
        Assert.Equal(new PickingScanResult("scan-01", "QR01", 1, Actor, Now, "QR01"), Assert.Single(result.Scans));
        Assert.Equal(OrderStatuses.Picking, f.Order.Status); Assert.Equal(orderStarted ? 3 : 2, f.Order.Version);
        if (orderStarted) { var history = Assert.Single(f.Store.History); Assert.Equal(OrderId, history.SalesOrderId); Assert.Equal(OrderStatuses.ConvertedToPo, history.FromStatus); Assert.Equal(OrderStatuses.Picking, history.ToStatus); Assert.Equal(Actor, history.ChangedByUserId); Assert.Equal("Warehouse started picking", history.Reason); Assert.Equal(Now, history.ChangedAt); } else Assert.Empty(f.Store.History);
        Assert.Equal(1, f.Store.Saves); Assert.Equal(1, f.Store.Transactions); Assert.Equal(1, f.Store.Clears); Assert.Empty(f.Store.Shipments); f.Tokens();
    }
    [Fact, Trait("CaseId", "CURRENT-PICKING-SCAN-01"), Trait("Classification", "N")]
    public async Task A_carton_scan_completes_the_item_and_starts_order_picking()
    {
        using var f = new PickingFixture(); Scanned(f, await f.Scan());
    }

    [Fact, Trait("CaseId", "CURRENT-PICKING-SCAN-02"), Trait("Classification", "N")]
    public async Task Matching_scan_replay_returns_the_existing_carton_without_picking_twice()
    {
        using var f = new PickingFixture(); f.Picked(); f.Store.Label!.Status = "Picked"; f.Store.Label.Version = 3; f.Store.Label.CurrentPalletId = null;
        var prior = new FSCM.Domain.Entities.QrLabelEvent { Id = Guid.NewGuid(), BatchQrLabelId = LabelId, WarehouseId = WarehouseId, PerformedByUserId = Actor, OperationKey = "scan-01", EventType = "Picked", ReferenceCode = "PK-0001", FromStatus = "Available", ToStatus = "Picked", Quantity = 1, OccurredAt = Now.AddMinutes(-10) };
        f.Store.ExistingEvents.Add(prior); f.Store.View = f.Store.View! with { Scans = [new(prior, "QR01", "QR01")] };
        var result = await f.Scan(); Assert.Equal(2, result.Version); Assert.Equal("InProgress", result.Status); Assert.Equal(1m, Assert.Single(result.Items).PickedQuantity); Assert.Equal(3, f.Store.Label.Version);
        Assert.Equal(new PickingScanResult("scan-01", "QR01", 1, Actor, Now.AddMinutes(-10), "QR01"), Assert.Single(result.Scans)); f.NoWrites();
        Assert.DoesNotContain(f.Store.Calls, c => c.Method == "FindLabelForUpdateAsync");
    }

    [Fact, Trait("CaseId", "CURRENT-PICKING-SCAN-03"), Trait("Classification", "A")]
    public async Task Closed_picking_list_rejects_further_scans()
    {
        using var f = new PickingFixture(); f.Row.Status = "Completed"; f.Item.PickedQuantity = 1; f.Item.Status = "Completed"; await f.Error(() => f.Scan(), "conflict", "Closed picking list cannot accept scans.", 1);
    }

    [Fact, Trait("CaseId", "CURRENT-PICKING-SCAN-04"), Trait("Classification", "A")]
    public async Task Document_controlled_list_requires_document_scanning()
    {
        using var f = new PickingFixture(); f.Store.DocumentControlled = true; await f.Error(() => f.Scan(), "conflict", "Thực hiện quét trên phiếu xuất tổng của yêu cầu kho.", 1); Assert.Equal(0m, f.Item.PickedQuantity);
    }

    [Fact, Trait("CaseId", "CURRENT-PICKING-SCAN-05"), Trait("Classification", "A")]
    public async Task Stale_label_version_prevents_picking()
    {
        using var f = new PickingFixture(); await f.Error(() => f.Scan(new("QR01", null, 1, 1, [])), "conflict", "QR label version is 2; refresh and retry.", 1); Assert.Equal(0m, f.Item.PickedQuantity);
    }

    [Fact, Trait("CaseId", "CURRENT-PICKING-SCAN-06"), Trait("Classification", "A")]
    public async Task Locked_stock_overlapping_reserved_cartons_blocks_picking()
    {
        using var f = new PickingFixture(); f.Store.BatchState = new("B01", "Valid", Today.AddDays(5), 10, 1, 10, false); await f.Error(() => f.Scan(), "conflict", "Batch B01 has 10 cartons locked that overlap reserved stock; resolve the lock before picking.", 1); Assert.Equal("Available", f.Store.Label!.Status);
    }

    [Fact, Trait("CaseId", "CURRENT-PICKING-SCAN-07"), Trait("Classification", "A")]
    public async Task Implicit_multi_allocation_scan_reaches_the_current_zero_take_conflict()
    {
        using var f = new PickingFixture(); var old = f.Store.View!.Items.Single(); var line = old.OrderLine; line.OrderedQuantity = 2; line.GrossAmount = 200; line.NetAmount = 200;
        var allocation = new FSCM.Domain.Entities.Allocation { Id = Guid.Parse("b8000000-0000-0000-0000-000000000014"), SalesOrderLineId = line.Id, BatchId = BatchId, WarehouseId = WarehouseId, AllocatedQuantity = 1, AllocationSequence = 2, Status = "Reserved", UnitPrice = 100, GrossAmount = 100, NetAmount = 100 }; var item = new FSCM.Domain.Entities.PickingItem { Id = Guid.Parse("b8000000-0000-0000-0000-000000000013"), PickingListId = Id, AllocationId = allocation.Id, SourceBatchId = BatchId, RequestedQuantity = 1, Status = "Pending" };
        f.Store.View = f.Store.View with { Items = [old, new(item, allocation, line, old.Batch)] }; f.Store.BatchState = f.Store.BatchState! with { ReservedQuantity = 2 };
        await f.Error(() => f.Scan(), "conflict", "Scanned quantity exceeds the allocation remainder.", 1); Assert.Equal(1m, old.Item.PickedQuantity); Assert.Equal(0m, item.PickedQuantity); Assert.Equal("Available", f.Store.Label!.Status); Assert.Equal("Pending", f.Row.Status);
    }

    [Fact, Trait("CaseId", "CURRENT-PICKING-SCAN-08"), Trait("Classification", "B")]
    public async Task Grouped_label_quantity_two_cannot_record_a_carton_scan()
    {
        using var f = new PickingFixture(); f.Store.Label!.Quantity = 2; await f.Error(() => f.Scan(), "conflict", "Scan the individual carton QR; grouped labels cannot record physical picking.", 1); Assert.Equal(0m, f.Item.PickedQuantity);
    }

    [Fact, Trait("CaseId", "CURRENT-PICKING-SCAN-09"), Trait("Classification", "B")]
    public async Task Carton_expiring_today_can_still_be_picked()
    {
        using var f = new PickingFixture(); f.Store.View!.Items.Single().Batch.ExpirationDate = Today; f.Store.BatchState = f.Store.BatchState! with { ExpirationDate = Today }; Scanned(f, await f.Scan());
    }

    [Fact, Trait("CaseId", "CURRENT-PICKING-SCAN-10"), Trait("Classification", "B")]
    public async Task Explicit_zero_quantity_is_rejected_before_operation_lookup()
    {
        using var f = new PickingFixture(); await f.Error(() => f.Scan(new("QR01", 0, 1, 2, [])), "validation_error", "Each scan must identify exactly one physical carton and one allocation."); Assert.Empty(f.Store.Calls);
    }

}
