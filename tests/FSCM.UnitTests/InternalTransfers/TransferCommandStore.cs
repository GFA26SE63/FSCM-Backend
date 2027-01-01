using FSCM.Application.Features.InternalTransfers;
using FSCM.Domain.Entities;

namespace FSCM.UnitTests.InternalTransfers;

internal sealed partial class TransferCaseStore
{
    internal TransferView? View;
    internal List<WarehouseTransferEvent> HistoricalEvents { get; } = [];
    public Task<WarehouseTransferEvent?> FindEventAsync(string key, CancellationToken ct)
    { Call(nameof(FindEventAsync), key, ct); return Task.FromResult(HistoricalEvents.Concat(AddedEvents).SingleOrDefault(e => e.OperationKey == key)); }
    public Task<TransferView?> FindTransferAsync(Guid id, bool tracking, CancellationToken ct)
    { Call(nameof(FindTransferAsync), (id, tracking), ct); ct.ThrowIfCancellationRequested(); if (!tracking) LoadDestinationBatchCodes(); return Task.FromResult(View?.Transfer.Id == id ? View : null); }
    public Task<string> NextTransferCodeAsync(DateOnly businessDate, CancellationToken ct)
    { Call(nameof(NextTransferCodeAsync), businessDate, ct); return Task.FromResult("DC-270111-01"); }
    public void AddTransfer(WarehouseTransfer transfer)
    {
        AddedTransfers.Add(transfer);
        View = new(transfer, Warehouses.Single(w => w.Id == transfer.SourceWarehouseId), Warehouses.Single(w => w.Id == transfer.DestinationWarehouseId), [], []);
    }
    public void AddTransferItem(WarehouseTransferItem item)
    {
        AddedItems.Add(item); var inventory = Inventory.Single(i => i.Batch.Id == item.SourceBatchId);
        View = View! with { Items = View.Items.Append(new(item, inventory.Batch, inventory.Product, null, [])).ToArray() };
    }
    public void AddTransferEvent(WarehouseTransferEvent item)
    { AddedEvents.Add(item); if (View?.Transfer.Id == item.WarehouseTransferId) View = View with { Events = View.Events.Append(item).OrderBy(e => e.OccurredAt).ToArray() }; }
}
