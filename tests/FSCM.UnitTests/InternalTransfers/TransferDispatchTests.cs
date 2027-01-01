using FSCM.Application.Features.InternalTransfers;
using FSCM.Domain.Authorization;
using static FSCM.UnitTests.InternalTransfers.TransferFixture;
using static FSCM.UnitTests.InternalTransfers.TransferStockFixture;
namespace FSCM.UnitTests.InternalTransfers;

[Trait("ProductionMethod", "InternalTransferService.DispatchAsync(Guid id, DispatchInternalTransferData data, string operationKey, Guid userId, string role, CancellationToken cancellationToken)")]
public sealed class TransferDispatchTests
{
    private static Task<InternalTransferResult> Dispatch(TransferFixture f, int version = 2, string role = SystemRoles.Operator, bool transport = true, string[]? codes = null)
        => f.Service.DispatchAsync(TransferId, new(transport ? DriverId : Guid.Empty, transport ? VehicleId : Guid.Empty, version, [new(f.Item.Id, codes ?? [" qr01 "])]), " dispatch-01 ", Actor, role, f.Token);
    private static void Dispatched(TransferFixture f, InternalTransferResult result, bool transport = true, decimal physical = 5)
    {
        Assert.Equal("InTransit", result.Status); Assert.Equal(3, result.Version); Assert.Equal(Now, result.DispatchedAt); Assert.Equal(transport ? DriverId : (Guid?)null, result.DriverId); Assert.Equal(transport ? VehicleId : (Guid?)null, result.VehicleId); Assert.Equal(transport ? "Transfer driver" : null, result.DriverName); Assert.Equal(transport ? "51C-12345" : null, result.PlateNumber); Assert.Equal(transport ? Now : (DateTimeOffset?)null, f.Row.AssignedAt);
        var source = f.Store.Inventory[0]; Assert.Equal(physical, source.Batch.Quantity); Assert.Equal(physical == 0 ? "Depleted" : "InStock", source.Batch.StockStatus); Assert.Equal(3, source.Batch.Version); Assert.Equal(Now, source.Batch.UpdatedAt); Assert.Equal(physical, source.Balance.PhysicalQuantity); Assert.Equal(0m, source.Balance.ReservedQuantity); Assert.Equal(physical, source.Balance.AvailableQuantity); Assert.Equal(3, source.Balance.Version); Assert.Equal(Now, source.Balance.UpdatedAt);
        Assert.Equal(5m, f.Item.DispatchedQuantity); Assert.Equal(0m, f.Item.ReceivedQuantity); Assert.Equal("InTransit", f.Item.Status); Assert.Equal(Now, f.Item.UpdatedAt);
        var label = Assert.Single(f.Store.Labels); Assert.Equal("InTransit", label.Status); Assert.Equal(SourceId, label.CurrentWarehouseId); Assert.Equal(NearId, label.BatchId); Assert.Null(label.CurrentPalletId); Assert.Equal(5, label.Version); Assert.Equal(Now, label.UpdatedAt);
        var link = Assert.Single(f.Store.AddedLinks); Assert.Equal(f.Item.Id, link.WarehouseTransferItemId); Assert.Equal(LabelId, link.BatchQrLabelId); Assert.Equal(5m, link.Quantity); Assert.Equal(Now, link.DispatchedAt); Assert.Null(link.ReceivedAt);
        var stock = Assert.Single(f.Store.StockTransactions); Assert.Equal("AdjustmentDecrease", stock.TransactionType); Assert.Equal("InternalTransfer", stock.SourceType); Assert.Equal(TransferId, stock.SourceId); Assert.Equal(Actor, stock.CreatedByUserId); Assert.Equal(-5m, stock.PhysicalQuantityDelta); Assert.Equal(physical, stock.PhysicalQuantityAfter); Assert.Equal(physical, stock.AvailableQuantityAfter); Assert.Equal(0m, stock.ReservedQuantityDelta); Assert.Equal(0m, stock.ReservedQuantityAfter);
        var qr = Assert.Single(f.Store.QrEvents); Assert.Equal(" dispatch-01 :QR01", qr.OperationKey); Assert.Equal("Issued", qr.EventType); Assert.Equal("Available", qr.FromStatus); Assert.Equal("InTransit", qr.ToStatus); Assert.Equal(5m, qr.Quantity); Assert.Equal(SourceId, qr.WarehouseId); Assert.Equal(Actor, qr.PerformedByUserId);
        var ev = Assert.Single(f.Store.AddedEvents); Assert.Equal("dispatch-01", ev.OperationKey); Assert.Equal("Dispatched", ev.Action); Assert.Equal("Approved", ev.FromStatus); Assert.Equal("InTransit", ev.ToStatus); Assert.Equal(Now, ev.OccurredAt);
        Assert.Equal(1, f.Store.Saves); Assert.Equal(1, f.Store.DispatchTransactions); Assert.Equal(5m, Assert.Single(result.Items).DispatchedQuantity); Assert.Equal("QR01", Assert.Single(result.Items.Single().Labels).QrCode); f.Tokens();
    }
    private static async Task Error(TransferFixture f, Func<Task> action, string code, string message)
    {
        await f.Error(action, code, message); Assert.Empty(f.Store.StockTransactions); Assert.Empty(f.Store.QrEvents); Assert.Empty(f.Store.AddedLinks); Assert.Equal("Available", f.Store.Labels[0].Status); Assert.Equal(4, f.Store.Labels[0].Version);
    }
    [Fact, Trait("CaseId", "TRANSFER-DISPATCH-01"), Trait("Classification", "N")]
    public async Task Dispatch_deducts_source_stock_and_records_transport_and_carton_links()
    {
        using var f = ForDispatch(); Dispatched(f, await Dispatch(f));
    }

    [Fact, Trait("CaseId", "TRANSFER-DISPATCH-02"), Trait("Classification", "N")]
    public async Task Current_implementation_allows_dispatch_without_transport_assignment()
    {
        using var f = ForDispatch(); Dispatched(f, await Dispatch(f, transport: false), transport: false); Assert.DoesNotContain(f.Store.Calls, c => c.Method == "FindDriverAsync");
    }

    [Fact, Trait("CaseId", "TRANSFER-DISPATCH-03"), Trait("Classification", "A")]
    public async Task Unassigned_keeper_cannot_dispatch_from_source()
    {
        using var f = ForDispatch(); f.Store.AccessibleWarehouses.Clear(); await Error(f, () => Dispatch(f, role: SystemRoles.WarehouseKeeper), "forbidden", "You are not assigned to this warehouse.");
    }

    [Fact, Trait("CaseId", "TRANSFER-DISPATCH-04"), Trait("Classification", "A")]
    public async Task Stale_version_cannot_dispatch()
    {
        using var f = ForDispatch(); await Error(f, () => Dispatch(f, 1), "conflict", "Internal transfer was changed by another operation. Refresh and retry.");
    }

    [Fact, Trait("CaseId", "TRANSFER-DISPATCH-05"), Trait("Classification", "A")]
    public async Task Requested_transfer_must_be_approved_before_dispatch()
    {
        using var f = ForDispatch(); f.Row.Status = "Requested"; f.Row.ApprovedByUserId = null; f.Row.ApprovedAt = null; f.Item.Status = "Requested"; await Error(f, () => Dispatch(f), "conflict", "Internal transfer must be in Approved status.");
    }

    [Fact, Trait("CaseId", "TRANSFER-DISPATCH-06"), Trait("Classification", "A")]
    public async Task Normalized_duplicate_QR_codes_are_rejected()
    {
        using var f = ForDispatch(); await Error(f, () => Dispatch(f, codes: ["qr01", " QR01 "]), "validation_error", "QR codes are required and cannot be duplicated.");
    }

    [Fact, Trait("CaseId", "TRANSFER-DISPATCH-07"), Trait("Classification", "A")]
    public async Task A_label_on_another_batch_cannot_be_dispatched()
    {
        using var f = ForDispatch(); f.Store.Labels[0].BatchId = FarId; await Error(f, () => Dispatch(f), "conflict", "Every scanned label must be available on the transfer source batch.");
    }

    [Fact, Trait("CaseId", "TRANSFER-DISPATCH-08"), Trait("Classification", "B")]
    public async Task Scanned_quantity_one_carton_below_requested_is_rejected()
    {
        using var f = ForDispatch(); f.Store.Labels[0].Quantity = 4; await Error(f, () => Dispatch(f), "conflict", "Scanned label quantity must equal the requested transfer quantity.");
    }

    [Fact, Trait("CaseId", "TRANSFER-DISPATCH-09"), Trait("Classification", "B")]
    public async Task An_empty_scan_collection_is_rejected()
    {
        using var f = ForDispatch(); await Error(f, () => Dispatch(f, codes: []), "validation_error", "QR codes are required and cannot be duplicated.");
    }

    [Fact, Trait("CaseId", "TRANSFER-DISPATCH-10"), Trait("Classification", "B")]
    public async Task Dispatching_all_available_stock_marks_source_depleted()
    {
        using var f = ForDispatch(); var source = f.Store.Inventory[0]; source.Batch.Quantity = 5; source.Balance.PhysicalQuantity = 5; source.Balance.AvailableQuantity = 5; Dispatched(f, await Dispatch(f), physical: 0);
    }

}
