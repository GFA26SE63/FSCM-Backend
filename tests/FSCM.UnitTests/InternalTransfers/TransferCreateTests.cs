using FSCM.Application.Features.InternalTransfers;
using static FSCM.UnitTests.InternalTransfers.TransferFixture;
namespace FSCM.UnitTests.InternalTransfers;

[Trait("ProductionMethod", "InternalTransferService.CreateAsync(CreateInternalTransferData data, string operationKey, Guid userId, string role, CancellationToken cancellationToken)")]
public sealed class TransferCreateTests
{
    private static void Created(TransferFixture f, InternalTransferResult result, decimal quantity = 5)
    {
        var row = Assert.Single(f.Store.AddedTransfers); Assert.NotEqual(Guid.Empty, row.Id); Assert.Equal(row.Id, result.Id); Assert.Equal("DC-270111-01", result.TransferCode); Assert.Equal(SourceId, result.SourceWarehouseId); Assert.Equal("SC01", result.SourceWarehouseCode); Assert.Equal(DestinationId, result.DestinationWarehouseId); Assert.Equal("RG01", result.DestinationWarehouseCode); Assert.Equal(Actor, result.CreatedByUserId);
        Assert.Equal("Requested", row.Status); Assert.Equal("Requested", result.Status); Assert.Equal(1, row.Version); Assert.Equal(1, result.Version); Assert.Equal("transfer note", result.Note); Assert.Equal(Now, result.RequestedAt); Assert.Null(result.ApprovedAt); Assert.Null(result.ApprovedByUserId); Assert.Null(result.DriverId); Assert.Null(result.VehicleId);
        Assert.Equal(Now, row.CreatedAt); Assert.Equal(Now, row.UpdatedAt); var item = Assert.Single(f.Store.AddedItems); Assert.Equal(row.Id, item.WarehouseTransferId); Assert.Equal(NearId, item.SourceBatchId); Assert.Equal(quantity, item.RequestedQuantity); Assert.Equal("Requested", item.Status); Assert.Equal("item note", item.Note); Assert.Equal(Now, item.CreatedAt); Assert.Equal(Now, item.UpdatedAt); Assert.Equal(0m, item.DispatchedQuantity); Assert.Equal(0m, item.ReceivedQuantity);
        var returned = Assert.Single(result.Items); Assert.Equal(item.Id, returned.Id); Assert.Equal(NearId, returned.SourceBatchId); Assert.Equal("B01", returned.SourceBatchCode); Assert.Equal(ProductId, returned.ProductId); Assert.Equal("SKU01", returned.Sku); Assert.Equal(quantity, returned.RequestedQuantity); Assert.Empty(returned.Labels);
        var ev = Assert.Single(f.Store.AddedEvents); Assert.Equal(row.Id, ev.WarehouseTransferId); Assert.Equal(Actor, ev.PerformedByUserId); Assert.Equal("create-01", ev.OperationKey); Assert.Equal("Created", ev.Action); Assert.Equal("", ev.FromStatus); Assert.Equal("Requested", ev.ToStatus); Assert.Equal("Tạo phiếu điều chuyển nội bộ", ev.Note); Assert.Equal(Now, ev.OccurredAt);
        Assert.Equal(1, f.Store.Saves); Assert.Equal(10m, f.Store.Inventory[0].Balance.AvailableQuantity); Assert.Equal(0m, f.Store.Inventory[0].Balance.ReservedQuantity); f.Tokens();
    }
    [Fact, Trait("CaseId", "TRANSFER-CREATE-01"), Trait("Classification", "N")]
    public async Task Valid_FEFO_request_creates_items_and_an_event_without_reserving_stock()
    {
        using var f = new TransferFixture(); Created(f, await f.Create());
    }

    [Fact, Trait("CaseId", "TRANSFER-CREATE-02"), Trait("Classification", "N")]
    public async Task Identical_operation_replay_returns_the_existing_request_without_save()
    {
        using var f = new TransferFixture(); f.Seed(); f.Row.Note = "transfer note"; f.Item.Note = "item note"; f.Event("create-01", "Created", "", "Requested"); var result = await f.Create(); Assert.Equal(TransferId, result.Id); Assert.Equal("Requested", result.Status); Assert.Equal(5m, Assert.Single(result.Items).RequestedQuantity); f.NoWrites(); Assert.DoesNotContain(f.Store.Calls, c => c.Method == "FindWarehouseAsync");
    }

    [Fact, Trait("CaseId", "TRANSFER-CREATE-03"), Trait("Classification", "A")]
    public async Task Source_and_destination_must_differ()
    {
        using var f = new TransferFixture(); await f.Error(() => f.Create(new(SourceId, SourceId, [new(NearId, 5, null)], null)), "validation_error", "Source and destination warehouses must be different.");
    }

    [Fact, Trait("CaseId", "TRANSFER-CREATE-04"), Trait("Classification", "A")]
    public async Task Duplicate_source_batch_lines_are_rejected()
    {
        using var f = new TransferFixture(); await f.Error(() => f.Create(new(SourceId, DestinationId, [new(NearId, 2, null), new(NearId, 3, null)], null)), "validation_error", "A source batch may appear only once in a transfer.");
    }

    [Fact, Trait("CaseId", "TRANSFER-CREATE-05"), Trait("Classification", "A")]
    public async Task Inactive_destination_cannot_receive_a_new_transfer()
    {
        using var f = new TransferFixture(); f.Destination.IsActive = false; await f.Error(() => f.Create(), "validation_error", "Both warehouses must be active.");
    }

    [Fact, Trait("CaseId", "TRANSFER-CREATE-06"), Trait("Classification", "A")]
    public async Task A_later_batch_cannot_skip_available_FEFO_stock()
    {
        using var f = new TransferFixture(); await f.Error(() => f.Create(new(SourceId, DestinationId, [new(FarId, 5, null)], null)), "conflict", "Transfer lines must select available source batches in FEFO order.");
    }

    [Fact, Trait("CaseId", "TRANSFER-CREATE-07"), Trait("Classification", "A")]
    public async Task Changed_request_cannot_reuse_the_creation_operation_key()
    {
        using var f = new TransferFixture(); f.Seed(); f.Row.Note = "transfer note"; f.Item.Note = "item note"; f.Event("create-01", "Created", "", "Requested"); await f.Error(() => f.Create(new(SourceId, DestinationId, [new(NearId, 6, "item note")], "transfer note")), "conflict", "Operation key was already used with a different transfer request.");
    }

    [Fact, Trait("CaseId", "TRANSFER-CREATE-08"), Trait("Classification", "B")]
    public async Task Empty_lines_are_rejected()
    {
        using var f = new TransferFixture(); await f.Error(() => f.Create(new(SourceId, DestinationId, [], null)), "validation_error", "At least one transfer line is required.");
    }

    [Fact, Trait("CaseId", "TRANSFER-CREATE-09"), Trait("Classification", "B")]
    public async Task Request_equal_to_available_batch_quantity_is_accepted()
    {
        using var f = new TransferFixture(); Created(f, await f.Create(new(SourceId, DestinationId, [new(NearId, 10, "item note")], "transfer note")), 10);
    }

    [Fact, Trait("CaseId", "TRANSFER-CREATE-10"), Trait("Classification", "B")]
    public async Task Zero_requested_quantity_is_rejected()
    {
        using var f = new TransferFixture(); await f.Error(() => f.Create(new(SourceId, DestinationId, [new(NearId, 0, null)], null)), "validation_error", "Transfer quantities must be greater than zero.");
    }

}
