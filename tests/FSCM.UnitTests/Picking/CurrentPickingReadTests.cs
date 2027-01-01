using FSCM.Application.Features.Picking;
using FSCM.Domain.Authorization;
using static FSCM.UnitTests.Picking.PickingFixture;

namespace FSCM.UnitTests.Picking;

[Trait("ProductionMethod", "CurrentPickingService.GetAsync(string code, Guid actorId, string role, CancellationToken ct)")]
public sealed class CurrentPickingGetTests
{
    private static Task<CurrentPickingResult> Read(PickingFixture f, string code = "PK-0001") => f.Service.GetAsync(code, Actor, SystemRoles.WarehouseKeeper, f.Token);
    private static void Detail(PickingFixture f, CurrentPickingResult result)
    {
        Assert.Equal(Id, result.Id); Assert.Equal("PK-0001", result.PickingCode); Assert.Equal(OrderId, result.OrderId); Assert.Equal("DH-0000000001", result.OrderCode); Assert.Equal(WarehouseId, result.WarehouseId); Assert.Equal("WH01", result.WarehouseCode); Assert.Equal("Warehouse", result.WarehouseName); Assert.Equal("10005000", result.RetailerCode); Assert.Equal("Corner shop", result.RetailerName);
        Assert.Null(result.AssignedToUserId); Assert.Equal("Pending", result.Status); Assert.Equal(1, result.Version); Assert.Null(result.StartedAt); Assert.Null(result.ConfirmedAt); Assert.Empty(result.Scans);
        var item = Assert.Single(result.Items); Assert.Equal(f.Item.Id, item.Id); Assert.Equal(AllocationId, item.AllocationId); Assert.Equal("SKU01", item.Sku); Assert.Equal("Milk", item.ProductName); Assert.Equal(BatchId, item.BatchId); Assert.Equal("B01", item.BatchCode); Assert.Equal(Today.AddDays(5), item.ExpirationDate); Assert.Equal(1m, item.RequestedQuantity); Assert.Equal(0m, item.PickedQuantity); Assert.Equal(1m, item.RemainingQuantity); Assert.Equal("Pending", item.Status); f.NoWrites();
    }
    [Fact, Trait("CaseId", "CURRENT-PICKING-GET-01"), Trait("Classification", "N")]
    public async Task Accessible_picking_list_maps_the_order_and_item_snapshot()
    { using var f = new PickingFixture(); Detail(f, await Read(f)); Assert.Contains(f.Store.Calls, c => c.Method == "FindAsync" && Equals(c.Argument, ("PK-0001", false))); }

    [Fact, Trait("CaseId", "CURRENT-PICKING-GET-02"), Trait("Classification", "A")]
    public async Task Blank_code_is_rejected_before_store_lookup()
    { using var f = new PickingFixture(); await f.Error(() => Read(f, " "), "validation_error", "Picking code is required."); Assert.Empty(f.Store.Calls); }

    [Fact, Trait("CaseId", "CURRENT-PICKING-GET-03"), Trait("Classification", "A")]
    public async Task Unknown_code_is_reported_before_warehouse_access()
    { using var f = new PickingFixture(); await f.Error(() => Read(f, "PK-OTHER"), "not_found", "Picking list was not found."); Assert.DoesNotContain(f.Store.Calls, c => c.Method == "CanAccessWarehouseAsync"); }

    [Fact, Trait("CaseId", "CURRENT-PICKING-GET-04"), Trait("Classification", "A")]
    public async Task Keeper_without_warehouse_scope_cannot_read()
    { using var f = new PickingFixture(); f.Store.Accessible = false; await f.Error(() => Read(f), "forbidden", "User is not assigned to this warehouse."); }

    [Fact, Trait("CaseId", "CURRENT-PICKING-GET-05"), Trait("Classification", "A")]
    public async Task Picking_lookup_failure_is_propagated()
    { using var f = new PickingFixture(); var error = new IOException("picking lookup unavailable"); f.Store.FailingMethod = "FindAsync"; f.Store.Failure = error; Assert.Same(error, await Assert.ThrowsAsync<IOException>(() => Read(f))); f.NoWrites(); }

    [Fact, Trait("CaseId", "CURRENT-PICKING-GET-06"), Trait("Classification", "A")]
    public async Task Warehouse_permission_failure_is_propagated()
    { using var f = new PickingFixture(); var error = new IOException("warehouse permission unavailable"); f.Store.FailingMethod = "CanAccessWarehouseAsync"; f.Store.Failure = error; Assert.Same(error, await Assert.ThrowsAsync<IOException>(() => Read(f))); f.NoWrites(); }

    [Fact, Trait("CaseId", "CURRENT-PICKING-GET-07"), Trait("Classification", "B")]
    public async Task Surrounding_code_whitespace_is_removed_before_lookup()
    { using var f = new PickingFixture(); Detail(f, await Read(f, " PK-0001 ")); Assert.Contains(f.Store.Calls, c => c.Method == "FindAsync" && Equals(c.Argument, ("PK-0001", false))); }

    [Fact, Trait("CaseId", "CURRENT-PICKING-GET-08"), Trait("Classification", "N")]
    public async Task Partially_picked_item_reports_the_unpicked_balance_without_mutation()
    {
        using var f = new PickingFixture(); var source = Assert.Single(f.Store.View!.Items);
        source.Allocation.AllocatedQuantity = 3; source.Allocation.GrossAmount = 300; source.Allocation.NetAmount = 300;
        source.OrderLine.OrderedQuantity = 3; source.OrderLine.GrossAmount = 300; source.OrderLine.NetAmount = 300;
        f.Item.RequestedQuantity = 3; f.Item.PickedQuantity = 1; f.Item.Status = "InProgress";
        f.Row.Status = "InProgress"; f.Row.AssignedToUserId = Actor; f.Row.StartedAt = Now.AddMinutes(-10); f.Row.Version = 2;
        var result = await Read(f); var item = Assert.Single(result.Items);
        Assert.Equal(Id, result.Id); Assert.Equal("InProgress", result.Status); Assert.Equal(Actor, result.AssignedToUserId);
        Assert.Equal(3m, item.RequestedQuantity); Assert.Equal(1m, item.PickedQuantity); Assert.Equal(2m, item.RemainingQuantity);
        Assert.Equal("InProgress", item.Status); Assert.Equal(1m, f.Item.PickedQuantity); f.NoWrites();
    }

    [Fact, Trait("CaseId", "CURRENT-PICKING-GET-09"), Trait("Classification", "N")]
    public async Task Scan_history_keeps_source_and_replacement_label_provenance()
    {
        using var f = new PickingFixture(); f.Picked();
        var scan = new FSCM.Domain.Entities.QrLabelEvent { Id = Guid.NewGuid(), BatchQrLabelId = LabelId,
            WarehouseId = WarehouseId, PerformedByUserId = Actor, OperationKey = "scan-split-01",
            EventType = "Picked", FromStatus = "Available", ToStatus = "Picked",
            Quantity = 1, ReferenceCode = "PK-0001", OccurredAt = Now.AddMinutes(-10) };
        f.Store.Label!.QrCode = "QR-PICKED"; f.Store.Label.Status = "Picked"; f.Store.Label.CurrentPalletId = null;
        f.Store.View = f.Store.View! with { Scans = [new(scan, "QR-PICKED", "QR-SOURCE", "QR-REMAINDER", 2)] };
        var result = await Read(f);
        Assert.Equal(Id, result.Id);
        Assert.Equal(new PickingScanResult("scan-split-01", "QR-PICKED", 1, Actor,
            Now.AddMinutes(-10), "QR-SOURCE", "QR-REMAINDER", 2), Assert.Single(result.Scans));
        Assert.Empty(f.Store.Events); f.NoWrites();
    }

    [Fact, Trait("CaseId", "CURRENT-PICKING-GET-10"), Trait("Classification", "B")]
    public async Task Exactly_fulfilled_item_reports_zero_remaining_cartons()
    {
        using var f = new PickingFixture(); f.Picked();
        var result = await Read(f); var item = Assert.Single(result.Items);
        Assert.Equal(Id, result.Id); Assert.Equal("InProgress", result.Status);
        Assert.Equal(1m, item.RequestedQuantity); Assert.Equal(1m, item.PickedQuantity);
        Assert.Equal(0m, item.RemainingQuantity); Assert.Equal("Completed", item.Status);
        Assert.Equal(1m, f.Item.PickedQuantity); f.NoWrites();
    }
}

[Trait("ProductionMethod", "CurrentPickingService.ListAsync(Guid actorId, string role, Guid? warehouseId, string? status, CancellationToken ct)")]
public sealed class CurrentPickingListTests
{
    private static Task<IReadOnlyCollection<CurrentPickingResult>> List(PickingFixture f, string? status = null, Guid? warehouse = null) => f.Service.ListAsync(Actor, SystemRoles.WarehouseKeeper, warehouse, status, f.Token);

    [Theory, Trait("CaseId", "CURRENT-PICKING-LIST-STATUS"), Trait("Classification", "N")]
    [InlineData("Pending", 0, 1, false, false, "Pending", 1)]
    [InlineData("InProgress", 1, 2, true, false, "Completed", 0)]
    [InlineData("Completed", 1, 3, true, true, "Completed", 0)]
    [InlineData("Exception", 0, 2, false, true, "Pending", 1)]
    public async Task Every_supported_filter_maps_its_matching_picking_state(string status, int picked, int version, bool started, bool confirmed, string itemStatus, int remaining)
    {
        using var f = new PickingFixture(); f.Row.Status = status; f.Row.Version = version; f.Item.PickedQuantity = picked; f.Item.Status = itemStatus;
        f.Row.StartedAt = started ? Now.AddMinutes(-10) : null; f.Row.AssignedToUserId = started ? Actor : null; f.Row.ConfirmedAt = confirmed ? Now : null; f.Row.ConfirmedByUserId = confirmed ? Actor : null;
        var result = Assert.Single(await List(f, status, WarehouseId)); Assert.Equal(Id, result.Id); Assert.Equal(status, result.Status); Assert.Equal(version, result.Version); Assert.Equal(started ? Now.AddMinutes(-10) : (DateTimeOffset?)null, result.StartedAt); Assert.Equal(confirmed ? Now : (DateTimeOffset?)null, result.ConfirmedAt);
        var item = Assert.Single(result.Items); Assert.Equal(1m, item.RequestedQuantity); Assert.Equal((decimal)picked, item.PickedQuantity); Assert.Equal((decimal)remaining, item.RemainingQuantity); Assert.Equal(itemStatus, item.Status); f.NoWrites();
    }

    [Fact, Trait("CaseId", "CURRENT-PICKING-LIST-INVALID"), Trait("Classification", "A")]
    public async Task Unsupported_status_is_rejected_before_store_access()
    { using var f = new PickingFixture(); await f.Error(() => List(f, "Ready"), "validation_error", "Picking status filter is invalid."); Assert.Empty(f.Store.Calls); }

    [Fact, Trait("CaseId", "CURRENT-PICKING-LIST-CASE"), Trait("Classification", "A")]
    public async Task Status_filter_requires_exact_case()
    { using var f = new PickingFixture(); await f.Error(() => List(f, "pending"), "validation_error", "Picking status filter is invalid."); Assert.Empty(f.Store.Calls); }

    [Fact, Trait("CaseId", "CURRENT-PICKING-LIST-FAILURE"), Trait("Classification", "A")]
    public async Task Store_failure_is_propagated_without_writes()
    { using var f = new PickingFixture(); var error = new IOException("picking list unavailable"); f.Store.FailingMethod = "ListAsync"; f.Store.Failure = error; Assert.Same(error, await Assert.ThrowsAsync<IOException>(() => List(f))); f.NoWrites(); }

    [Fact, Trait("CaseId", "CURRENT-PICKING-LIST-EMPTY"), Trait("Classification", "B")]
    public async Task No_picking_lists_returns_an_empty_collection()
    { using var f = new PickingFixture(); f.Store.View = null; Assert.Empty(await List(f)); f.NoWrites(); }

    [Fact, Trait("CaseId", "CURRENT-PICKING-LIST-BLANK"), Trait("Classification", "B")]
    public async Task Whitespace_filter_is_forwarded_as_an_unfiltered_query()
    { using var f = new PickingFixture(); Assert.Equal(Id, Assert.Single(await List(f, " ")).Id); Assert.Contains(f.Store.Calls, c => c.Method == "ListAsync" && Equals(c.Argument, (Actor, SystemRoles.WarehouseKeeper, (Guid?)null, " "))); f.NoWrites(); }

    [Fact, Trait("CaseId", "CURRENT-PICKING-LIST-ZERO-ID"), Trait("Classification", "B")]
    public async Task Empty_warehouse_id_is_forwarded_and_matches_no_warehouse()
    { using var f = new PickingFixture(); Assert.Empty(await List(f, warehouse: Guid.Empty)); f.NoWrites(); }
}
