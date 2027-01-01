using FSCM.Application.Features.InternalTransfers;
using FSCM.Domain.Authorization;
using FSCM.Domain.Entities;
using static FSCM.UnitTests.InternalTransfers.TransferFixture;
using static FSCM.UnitTests.InternalTransfers.TransferStockFixture;
namespace FSCM.UnitTests.InternalTransfers;

[Trait("ProductionMethod", "InternalTransferService.ReceiveAsync(Guid id, ReceiveInternalTransferData data, string operationKey, Guid userId, string role, CancellationToken cancellationToken)")]
public sealed class TransferReceiveTests
{
    private static Task<InternalTransferResult> Receive(TransferFixture f, int version = 3, string role = SystemRoles.Operator, string[]? codes = null)
        => f.Service.ReceiveAsync(TransferId, new(version, codes ?? [" qr01 "]), " receive-01 ", Actor, role, f.Token);
    private static void Received(TransferFixture f, InternalTransferResult result, Batch batch, InventoryBalance balance, decimal physical = 5, decimal available = 5, int version = 2)
    {
        Assert.Equal(TransferId, result.Id); Assert.Equal("Received", result.Status); Assert.Equal(4, result.Version); Assert.Equal(Now, result.ReceivedAt); Assert.Equal(Now.AddMinutes(-30), result.DispatchedAt);
        Assert.Equal(DestinationId, batch.WarehouseId); Assert.Equal(ProductId, batch.ProductId); Assert.Equal(physical, batch.Quantity); Assert.Equal("InStock", batch.StockStatus); Assert.Equal(version, batch.Version); Assert.Equal(Now, batch.UpdatedAt);
        Assert.Equal(batch.Id, balance.BatchId); Assert.Equal(physical, balance.PhysicalQuantity); Assert.Equal(available, balance.AvailableQuantity); Assert.Equal(version, balance.Version); Assert.Equal(Now, balance.UpdatedAt);
        var item = Assert.Single(result.Items); Assert.Equal(batch.Id, item.DestinationBatchId); Assert.Equal(batch.BatchCode, item.DestinationBatchCode); Assert.Equal(5m, item.RequestedQuantity); Assert.Equal(5m, item.DispatchedQuantity); Assert.Equal(5m, item.ReceivedQuantity); Assert.Equal("Received", item.Status);
        var label = Assert.Single(f.Store.Labels); Assert.Equal(batch.Id, label.BatchId); Assert.Equal(DestinationId, label.CurrentWarehouseId); Assert.Equal("Available", label.Status); Assert.Equal(6, label.Version); Assert.Equal(Now, label.UpdatedAt); Assert.Equal(Now, Assert.Single(f.Store.View!.Items.Single().Labels).Link.ReceivedAt);
        var stock = Assert.Single(f.Store.StockTransactions); Assert.Equal("AdjustmentIncrease", stock.TransactionType); Assert.Equal("InternalTransfer", stock.SourceType); Assert.Equal(TransferId, stock.SourceId); Assert.Equal(batch.Id, stock.BatchId); Assert.Equal(DestinationId, stock.WarehouseId); Assert.Equal(5m, stock.PhysicalQuantityDelta); Assert.Equal(physical, stock.PhysicalQuantityAfter); Assert.Equal(available, stock.AvailableQuantityAfter); Assert.Equal(0m, stock.ReservedQuantityDelta); Assert.Equal(balance.ReservedQuantity, stock.ReservedQuantityAfter);
        var qr = Assert.Single(f.Store.QrEvents); Assert.Equal(" receive-01 :QR01", qr.OperationKey); Assert.Equal("Received", qr.EventType); Assert.Equal("InTransit", qr.FromStatus); Assert.Equal("Available", qr.ToStatus); Assert.Equal(DestinationId, qr.WarehouseId); Assert.Equal(Actor, qr.PerformedByUserId); Assert.Equal(Now, qr.OccurredAt);
        var ev = Assert.Single(f.Store.AddedEvents); Assert.Equal("receive-01", ev.OperationKey); Assert.Equal("Received", ev.Action); Assert.Equal("InTransit", ev.FromStatus); Assert.Equal("Received", ev.ToStatus); Assert.Equal(Actor, ev.PerformedByUserId); Assert.Equal(Now, ev.OccurredAt);
        Assert.Equal(5m, f.Store.Inventory[0].Balance.PhysicalQuantity); Assert.Equal(5m, f.Store.Inventory[0].Batch.Quantity); Assert.Equal(1, f.Store.Saves); Assert.Equal(0, f.Store.DispatchTransactions); f.Tokens();
    }
    private static async Task Error(TransferFixture f, Func<Task> action, string code, string message)
    {
        await f.Error(action, code, message); Assert.Empty(f.Store.StockTransactions); Assert.Empty(f.Store.QrEvents); Assert.Empty(f.Store.AddedBatches); Assert.Empty(f.Store.AddedBalances); Assert.Null(f.Row.ReceivedAt);
    }
    [Fact, Trait("CaseId", "TRANSFER-RECEIVE-01"), Trait("Classification", "N")]
    public async Task First_receipt_creates_destination_batch_and_balance_and_preserves_lineage()
    {
        using var f = ForReceipt(); var result = await Receive(f); var batch = Assert.Single(f.Store.AddedBatches); var balance = Assert.Single(f.Store.AddedBalances); Received(f, result, batch, balance);
        Assert.Equal("RG01-SKU01-12012027", batch.BatchCode); Assert.Equal(NearId, batch.ParentBatchId); Assert.Equal(NearId, batch.RootBatchId); Assert.Equal(Today.AddDays(1), batch.ExpirationDate); Assert.Equal(DateOnly.MinValue, batch.ProductionDate); Assert.Equal(Now, batch.CreatedAt); Assert.Equal(0m, balance.ReservedQuantity);
    }

    [Fact, Trait("CaseId", "TRANSFER-RECEIVE-02"), Trait("Classification", "N")]
    public async Task Existing_destination_batch_is_incremented_without_losing_reserved_stock()
    {
        using var f = ForReceipt(); var dest = f.Position(Guid.NewGuid(), "REG-B01", 7, Today.AddDays(1), f.Destination); dest.Batch.Version = 4; dest.Balance.Version = 4; dest.Balance.ReservedQuantity = 2; dest.Balance.AvailableQuantity = 5; f.Store.Inventory.Add(dest);
        var result = await Receive(f); Received(f, result, dest.Batch, dest.Balance, 12, 10, 5); Assert.Equal(2m, dest.Balance.ReservedQuantity); Assert.Equal(Today.AddDays(-10), dest.Batch.ProductionDate); Assert.Empty(f.Store.AddedBatches); Assert.Empty(f.Store.AddedBalances);
    }

    [Fact, Trait("CaseId", "TRANSFER-RECEIVE-03"), Trait("Classification", "A")]
    public async Task Keeper_without_destination_scope_cannot_receive()
    {
        using var f = ForReceipt(); await Error(f, () => Receive(f, role: SystemRoles.WarehouseKeeper), "forbidden", "You are not assigned to this warehouse.");
    }

    [Fact, Trait("CaseId", "TRANSFER-RECEIVE-04"), Trait("Classification", "A")]
    public async Task Stale_version_prevents_destination_stock_changes()
    {
        using var f = ForReceipt(); await Error(f, () => Receive(f, 2), "conflict", "Internal transfer was changed by another operation. Refresh and retry.");
    }

    [Fact, Trait("CaseId", "TRANSFER-RECEIVE-05"), Trait("Classification", "A")]
    public async Task An_approved_transfer_has_not_been_dispatched()
    {
        using var f = ForReceipt(); f.Row.Status = "Approved"; f.Row.DispatchedAt = null; await Error(f, () => Receive(f), "conflict", "Internal transfer must be in InTransit status.");
    }

    [Fact, Trait("CaseId", "TRANSFER-RECEIVE-06"), Trait("Classification", "A")]
    public async Task Foreign_QR_code_cannot_replace_a_dispatched_carton()
    {
        using var f = ForReceipt(); await Error(f, () => Receive(f, codes: ["QR-OTHER"]), "validation_error", "Receipt must scan every dispatched QR label exactly once.");
    }

    [Fact, Trait("CaseId", "TRANSFER-RECEIVE-07"), Trait("Classification", "A")]
    public async Task Destination_lookup_failure_is_propagated_before_stock_is_added()
    {
        using var f = ForReceipt(); var error = new IOException("destination batch unavailable"); f.Store.FailingMethod = "FindDestinationBatchForUpdateAsync"; f.Store.Failure = error; Assert.Same(error, await Assert.ThrowsAsync<IOException>(() => Receive(f))); f.NoWrites(); Assert.Empty(f.Store.StockTransactions); Assert.Empty(f.Store.AddedBatches);
    }

    [Fact, Trait("CaseId", "TRANSFER-RECEIVE-08"), Trait("Classification", "B")]
    public async Task Empty_scan_collection_cannot_confirm_receipt()
    {
        using var f = ForReceipt(); await Error(f, () => Receive(f, codes: []), "validation_error", "Receipt must scan every dispatched QR label exactly once.");
    }

    [Fact, Trait("CaseId", "TRANSFER-RECEIVE-09"), Trait("Classification", "B")]
    public async Task Duplicate_normalized_codes_cannot_cover_two_dispatched_labels()
    {
        using var f = ForReceipt(); var view = f.Store.View!.Items.Single(); var original = view.Labels.Single(); original.Label.Quantity = 2; original.Link.Quantity = 2;
        var label = new BatchQrLabel { Id = Guid.NewGuid(), BatchId = NearId, CurrentWarehouseId = SourceId, QrCode = "QR02", Quantity = 3, Status = "InTransit", Version = 5 }; f.Store.Labels.Add(label);
        var link = new WarehouseTransferLabel { Id = Guid.NewGuid(), WarehouseTransferItemId = f.Item.Id, BatchQrLabelId = label.Id, Quantity = 3, DispatchedAt = Now.AddMinutes(-30) }; f.Store.View = f.Store.View with { Items = [view with { Labels = [original, new(link, label)] }] };
        await Error(f, () => Receive(f, codes: ["QR01", " qr01 "]), "validation_error", "Receipt must scan every dispatched QR label exactly once.");
    }

    [Fact, Trait("CaseId", "TRANSFER-RECEIVE-10"), Trait("Classification", "B")]
    public async Task Matching_receipt_replay_ignores_stale_version_without_adding_stock_twice()
    {
        using var f = ForReceipt(); var dest = f.Position(Guid.NewGuid(), "REG-B01", 5, Today.AddDays(1), f.Destination); f.Store.Inventory.Add(dest); f.Row.Status = "Received"; f.Row.Version = 4; f.Row.ReceivedAt = Now.AddMinutes(-10); f.Item.DestinationBatchId = dest.Batch.Id; f.Item.Status = "Received"; f.Item.ReceivedQuantity = 5;
        var label = f.Store.Labels[0]; label.BatchId = dest.Batch.Id; label.CurrentWarehouseId = DestinationId; label.Status = "Available"; label.Version = 6; f.Store.View!.Items.Single().Labels.Single().Link.ReceivedAt = Now.AddMinutes(-10); f.Event("receive-01", "Received", "InTransit", "Received");
        var result = await Receive(f, 0); Assert.Equal("Received", result.Status); Assert.Equal(4, result.Version); Assert.Equal(Now.AddMinutes(-10), result.ReceivedAt); Assert.Equal(5m, dest.Balance.PhysicalQuantity); Assert.Empty(f.Store.StockTransactions); Assert.Empty(f.Store.QrEvents); f.NoWrites(); Assert.DoesNotContain(f.Store.Calls, c => c.Method == "FindDestinationBatchForUpdateAsync");
    }

}
