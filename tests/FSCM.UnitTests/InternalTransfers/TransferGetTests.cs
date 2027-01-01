using FSCM.Application.Features.InternalTransfers;
using FSCM.Domain.Authorization;
using static FSCM.UnitTests.InternalTransfers.TransferFixture;
namespace FSCM.UnitTests.InternalTransfers;

[Trait("ProductionMethod", "InternalTransferService.GetAsync(Guid id, Guid userId, string role, CancellationToken cancellationToken)")]
public sealed class TransferGetTests
{
    private static Task<InternalTransferResult> Read(TransferFixture f, Guid? id = null) => f.Service.GetAsync(id ?? TransferId, Actor, SystemRoles.WarehouseKeeper, f.Token);
    private static void Detail(TransferFixture f, InternalTransferResult result)
    {
        Assert.Equal(TransferId, result.Id); Assert.Equal("DC-270111-01", result.TransferCode); Assert.Equal(SourceId, result.SourceWarehouseId); Assert.Equal("SC01", result.SourceWarehouseCode); Assert.Equal("Source warehouse", result.SourceWarehouseName); Assert.Equal(DestinationId, result.DestinationWarehouseId); Assert.Equal("RG01", result.DestinationWarehouseCode); Assert.Equal("Destination warehouse", result.DestinationWarehouseName);
        Assert.Equal(Actor, result.CreatedByUserId); Assert.Equal(Actor, result.ApprovedByUserId); Assert.Equal("InTransit", result.Status); Assert.Equal(3, result.Version); Assert.Equal(Now.AddHours(-2), result.RequestedAt); Assert.Equal(Now.AddHours(-1), result.ApprovedAt); Assert.Equal(Now.AddMinutes(-30), result.DispatchedAt); Assert.Null(result.ReceivedAt);
        Assert.Equal(TransferStockFixture.DriverId, result.DriverId); Assert.Equal("Transfer driver", result.DriverName); Assert.Equal(TransferStockFixture.VehicleId, result.VehicleId); Assert.Equal("51C-12345", result.PlateNumber);
        var item = Assert.Single(result.Items); Assert.Equal(f.Item.Id, item.Id); Assert.Equal(NearId, item.SourceBatchId); Assert.Equal("B01", item.SourceBatchCode); Assert.Equal(ProductId, item.ProductId); Assert.Equal("SKU01", item.Sku); Assert.Equal("Milk", item.ProductName); Assert.Equal(Today.AddDays(1), item.ExpirationDate); Assert.Equal(5m, item.RequestedQuantity); Assert.Equal(5m, item.DispatchedQuantity); Assert.Equal(0m, item.ReceivedQuantity); Assert.Equal("InTransit", item.Status); Assert.Null(item.DestinationBatchId); Assert.Null(item.DestinationBatchCode);
        var label = Assert.Single(item.Labels); Assert.Equal(TransferStockFixture.LabelId, label.Id); Assert.Equal("QR01", label.QrCode); Assert.Equal(5m, label.Quantity); Assert.Equal(Now.AddMinutes(-30), label.DispatchedAt); Assert.Null(label.ReceivedAt); Assert.Empty(result.Events); f.NoWrites();
    }
    [Fact, Trait("CaseId", "TRANSFER-GET-01"), Trait("Classification", "N")]
    public async Task Source_keeper_can_read_without_querying_destination_permission()
    {
        using var f = TransferStockFixture.ForReceipt(); Detail(f, await Read(f)); Assert.Equal(1, f.Store.Calls.Count(c => c.Method == "CanAccessWarehouseAsync"));
    }

    [Fact, Trait("CaseId", "TRANSFER-GET-02"), Trait("Classification", "N")]
    public async Task Destination_keeper_can_read_when_source_permission_is_false()
    {
        using var f = TransferStockFixture.ForReceipt(); f.Store.AccessibleWarehouses.Clear(); f.Store.AccessibleWarehouses.Add(DestinationId); Detail(f, await Read(f)); Assert.Equal(2, f.Store.Calls.Count(c => c.Method == "CanAccessWarehouseAsync"));
    }

    [Fact, Trait("CaseId", "TRANSFER-GET-03"), Trait("Classification", "A")]
    public async Task Unknown_transfer_is_reported_before_access_checks()
    {
        using var f = TransferStockFixture.ForReceipt(); f.Store.View = null; await f.Error(() => Read(f), "not_found", "Internal transfer was not found."); Assert.DoesNotContain(f.Store.Calls, c => c.Method == "CanAccessWarehouseAsync");
    }

    [Fact, Trait("CaseId", "TRANSFER-GET-04"), Trait("Classification", "A")]
    public async Task Keeper_outside_both_warehouses_cannot_read()
    {
        using var f = TransferStockFixture.ForReceipt(); f.Store.AccessibleWarehouses.Clear(); await f.Error(() => Read(f), "forbidden", "You cannot access this internal transfer."); Assert.Equal(2, f.Store.Calls.Count(c => c.Method == "CanAccessWarehouseAsync"));
    }

    [Fact, Trait("CaseId", "TRANSFER-GET-05"), Trait("Classification", "A")]
    public async Task Transfer_lookup_failure_is_propagated()
    {
        using var f = TransferStockFixture.ForReceipt(); var error = new IOException("transfer lookup unavailable"); f.Store.FailingMethod = "FindTransferAsync"; f.Store.Failure = error; Assert.Same(error, await Assert.ThrowsAsync<IOException>(() => Read(f))); f.NoWrites();
    }

    [Fact, Trait("CaseId", "TRANSFER-GET-06"), Trait("Classification", "A")]
    public async Task Source_permission_failure_is_propagated()
    {
        using var f = TransferStockFixture.ForReceipt(); var error = new IOException("permission lookup unavailable"); f.Store.FailingMethod = "CanAccessWarehouseAsync"; f.Store.Failure = error; Assert.Same(error, await Assert.ThrowsAsync<IOException>(() => Read(f))); Assert.Equal(1, f.Store.Calls.Count(c => c.Method == "CanAccessWarehouseAsync")); f.NoWrites();
    }

    [Fact, Trait("CaseId", "TRANSFER-GET-07"), Trait("Classification", "A")]
    public async Task Destination_permission_failure_is_propagated_after_source_denial()
    {
        using var f = TransferStockFixture.ForReceipt(); f.Store.AccessibleWarehouses.Clear(); f.Store.PermissionFailureWarehouse = DestinationId; var error = new IOException("destination permission unavailable"); f.Store.Failure = error; Assert.Same(error, await Assert.ThrowsAsync<IOException>(() => Read(f))); Assert.Equal(2, f.Store.Calls.Count(c => c.Method == "CanAccessWarehouseAsync")); f.NoWrites();
    }

    [Fact, Trait("CaseId", "TRANSFER-GET-08"), Trait("Classification", "B")]
    public async Task Empty_identifier_is_forwarded_to_lookup_and_is_not_found()
    {
        using var f = TransferStockFixture.ForReceipt(); await f.Error(() => Read(f, Guid.Empty), "not_found", "Internal transfer was not found."); Assert.Contains(f.Store.Calls, c => c.Method == "FindTransferAsync" && Equals(c.Argument, (Guid.Empty, false)));
    }

    [Fact, Trait("CaseId", "TRANSFER-GET-09"), Trait("Classification", "N")]
    public async Task Received_transfer_keeps_destination_batch_label_receipt_and_event_history()
    {
        using var f = TransferStockFixture.ForReceipt();
        var batch = Guid.Parse("b7000000-0000-0000-0000-000000000060");
        f.Store.Inventory.Add(f.Position(batch, "B-DEST", 5, Today.AddDays(1), f.Destination));
        f.Row.Status = "Received"; f.Row.Version = 4; f.Row.ReceivedAt = Now; f.Row.UpdatedAt = Now;
        f.Item.Status = "Received"; f.Item.DestinationBatchId = batch; f.Item.ReceivedQuantity = 5; f.Item.UpdatedAt = Now;
        var source = Assert.Single(f.Store.View!.Items); var label = Assert.Single(source.Labels);
        label.Link.ReceivedAt = Now; label.Label.CurrentWarehouseId = DestinationId; label.Label.BatchId = batch;
        label.Label.Status = "Available"; label.Label.Version = 6;
        f.Event("receive-01", "Received", "InTransit", "Received");
        f.Store.HistoricalEvents[0].OccurredAt = Now;
        var result = await Read(f); var item = Assert.Single(result.Items);
        Assert.Equal(TransferId, result.Id); Assert.Equal("Received", result.Status); Assert.Equal(4, result.Version); Assert.Equal(Now, result.ReceivedAt);
        Assert.Equal(batch, item.DestinationBatchId); Assert.Equal("B-DEST", item.DestinationBatchCode);
        Assert.Equal(5m, item.DispatchedQuantity); Assert.Equal(5m, item.ReceivedQuantity); Assert.Equal("Received", item.Status);
        Assert.Equal(Now, Assert.Single(item.Labels).ReceivedAt);
        var history = Assert.Single(result.Events);
        Assert.Equal("receive-01", history.OperationKey); Assert.Equal("Received", history.Action);
        Assert.Equal("InTransit", history.FromStatus); Assert.Equal("Received", history.ToStatus); Assert.Equal(Actor, history.PerformedByUserId);
        Assert.Equal(Now, history.OccurredAt);
        f.NoWrites();
    }

    [Fact, Trait("CaseId", "TRANSFER-GET-10"), Trait("Classification", "A")]
    public async Task Cancelled_lookup_never_proceeds_to_either_warehouse_permission_check()
    {
        using var f = TransferStockFixture.ForReceipt(); using var cancellation = new CancellationTokenSource(); cancellation.Cancel();
        var error = await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            f.Service.GetAsync(TransferId, Actor, SystemRoles.WarehouseKeeper, cancellation.Token));
        Assert.Equal(cancellation.Token, error.CancellationToken);
        var call = Assert.Single(f.Store.Calls); Assert.Equal("FindTransferAsync", call.Method); Assert.Equal(cancellation.Token, call.Token);
        Assert.Equal("InTransit", f.Row.Status); Assert.Equal(3, f.Row.Version);
        Assert.Equal(0, f.Store.Saves); Assert.Empty(f.Store.AddedEvents);
    }

}
