using FSCM.Application.Features.InternalTransfers;
using FSCM.Domain.Entities;

namespace FSCM.UnitTests.InternalTransfers;

internal sealed partial class TransferCaseStore
{
    internal List<BatchQrLabel> Labels { get; } = [];
    internal Driver? Driver;
    internal Vehicle? Vehicle;
    internal bool TransportBusy;
    internal int DispatchTransactions;
    internal List<WarehouseTransferLabel> AddedLinks { get; } = [];
    internal List<QrLabelEvent> QrEvents { get; } = [];
    internal List<InventoryTransaction> StockTransactions { get; } = [];
    internal List<Batch> AddedBatches { get; } = [];
    internal List<InventoryBalance> AddedBalances { get; } = [];
    public async Task<InternalTransferResult> ExecuteDispatchAsync(Func<CancellationToken, Task<InternalTransferResult>> operation, CancellationToken ct)
    { Call(nameof(ExecuteDispatchAsync), null, ct); DispatchTransactions++; return await operation(ct); }
    public Task<Driver?> FindDriverAsync(Guid id, CancellationToken ct)
    { Call(nameof(FindDriverAsync), id, ct); return Task.FromResult(Driver?.Id == id ? Driver : null); }
    public Task<Vehicle?> FindVehicleAsync(Guid id, CancellationToken ct)
    { Call(nameof(FindVehicleAsync), id, ct); return Task.FromResult(Vehicle?.Id == id ? Vehicle : null); }
    public Task<bool> IsTransportResourceBusyAsync(Guid driver, Guid vehicle, Guid? excludeId, CancellationToken ct)
    { Call(nameof(IsTransportResourceBusyAsync), (driver, vehicle, excludeId), ct); return Task.FromResult(TransportBusy); }
    public Task<IReadOnlyCollection<BatchQrLabel>> FindLabelsForUpdateAsync(IReadOnlyCollection<string> qrCodes, CancellationToken ct)
    { Call(nameof(FindLabelsForUpdateAsync), qrCodes, ct); return Task.FromResult<IReadOnlyCollection<BatchQrLabel>>(Labels.Where(l => qrCodes.Contains(l.QrCode)).ToArray()); }
    public Task<Batch?> FindDestinationBatchForUpdateAsync(Guid warehouseId, Guid productId, DateOnly expirationDate, CancellationToken ct)
    { Call(nameof(FindDestinationBatchForUpdateAsync), (warehouseId, productId, expirationDate), ct); return Task.FromResult(Inventory.Select(i => i.Batch).Concat(AddedBatches).SingleOrDefault(b => b.WarehouseId == warehouseId && b.ProductId == productId && b.ExpirationDate == expirationDate)); }
    public Task<InventoryBalance?> FindBalanceForUpdateAsync(Guid batchId, CancellationToken ct)
    { Call(nameof(FindBalanceForUpdateAsync), batchId, ct); return Task.FromResult(Inventory.Select(i => i.Balance).Concat(AddedBalances).SingleOrDefault(b => b.BatchId == batchId)); }
    public void AddTransferLabel(WarehouseTransferLabel link)
    {
        AddedLinks.Add(link); View = View! with { Items = View.Items.Select(i => i.Item.Id == link.WarehouseTransferItemId ? i with { Labels = i.Labels.Append(new(link, Labels.Single(l => l.Id == link.BatchQrLabelId))).ToArray() } : i).ToArray() };
    }
    public void AddQrLabelEvent(QrLabelEvent labelEvent) => QrEvents.Add(labelEvent);
    public void AddInventoryTransaction(InventoryTransaction transaction) => StockTransactions.Add(transaction);
    public void AddBatch(Batch batch) => AddedBatches.Add(batch);
    public void AddBalance(InventoryBalance balance) => AddedBalances.Add(balance);
    private void LoadDestinationBatchCodes()
    {
        if (View is null) return;
        View = View with { Items = View.Items.Select(i => i.Item.DestinationBatchId is { } id ? i with { DestinationBatchCode = Inventory.Select(x => x.Batch).Concat(AddedBatches).Single(b => b.Id == id).BatchCode } : i).ToArray() };
    }
}
