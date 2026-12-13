using FSCM.Application.Features.Picking;
using FSCM.Application.Features.QrLabels;
using FSCM.Domain.Authorization;
using FSCM.Domain.Entities;

namespace FSCM.UnitTests.Picking;

public sealed class CartonOnlyPickingTests
{
    [Theory]
    [InlineData(null)]
    [InlineData(1)]
    [InlineData(4)]
    public async Task Grouped_labels_cannot_infer_physical_carton_picks(int? requested)
    {
        var store = new PickingStore(required: 4, labelQuantity: 4);
        var service = new CurrentPickingService(store, TimeProvider.System);
        await Assert.ThrowsAsync<PickingOperationException>(() => service.ScanAsync("PK-TEST",
            new("C1", requested, 1, 1, []), "grouped-attempt", store.Actor, SystemRoles.WarehouseKeeper, default));
        Assert.Equal(0, store.Item.PickedQuantity);
        Assert.Empty(store.Events);
        Assert.Single(store.Labels);
        Assert.Equal(QrLabelStatuses.Available, store.Labels[0].Status);
    }

    [Fact]
    public async Task A_scan_without_quantity_records_only_the_one_physical_carton()
    {
        var store = new PickingStore(required: 2, labelQuantity: 1);
        var service = new CurrentPickingService(store, TimeProvider.System);
        var result = await service.ScanAsync("PK-TEST", new("C1", null, 1, 1, []),
            "physical-C1", store.Actor, SystemRoles.WarehouseKeeper, default);
        Assert.Equal(1, Assert.Single(result.Items).PickedQuantity);
        Assert.Equal(1, Assert.Single(store.Events).Quantity);
        Assert.Equal(QrLabelStatuses.Available, store.Labels.Single(x => x.QrCode == "C2").Status);
    }

    [Fact]
    public async Task Picking_needs_each_correct_carton_and_replays_cannot_pick_unscanned_stock()
    {
        var store = new PickingStore(required: 2, labelQuantity: 1);
        var service = new CurrentPickingService(store, TimeProvider.System);
        store.Labels.Add(new() { Id = Guid.NewGuid(), BatchId = Guid.NewGuid(), QrCode = "WRONG-BATCH",
            CurrentWarehouseId = store.Warehouse.Id, Quantity = 1, Version = 1, Status = QrLabelStatuses.Available });
        await Assert.ThrowsAsync<PickingOperationException>(() => service.ScanAsync("PK-TEST",
            new("WRONG-BATCH", 1, 1, 1, []), "wrong-batch", store.Actor, SystemRoles.WarehouseKeeper, default));
        Assert.Equal(0, store.Item.PickedQuantity);
        Assert.Empty(store.Events);

        var request = new ScanPickingLabelData("C1", 1, 1, 1, []);
        await service.ScanAsync("PK-TEST", request, "physical-C1", store.Actor, SystemRoles.WarehouseKeeper, default);
        await service.ScanAsync("PK-TEST", request, "physical-C1", store.Actor, SystemRoles.WarehouseKeeper, default);
        Assert.Equal(1, store.Item.PickedQuantity);
        Assert.Single(store.Events);
        await Assert.ThrowsAsync<PickingOperationException>(() => service.ScanAsync("PK-TEST",
            request with { ExpectedPickingVersion = 2, ExpectedLabelVersion = 2 },
            "duplicate-C1", store.Actor, SystemRoles.WarehouseKeeper, default));
        await Assert.ThrowsAsync<PickingOperationException>(() => service.CompleteAsync("PK-TEST",
            new(2, null, null), store.Actor, SystemRoles.WarehouseKeeper, default));
        Assert.Empty(store.Shipments);
        Assert.Equal(QrLabelStatuses.Available, store.Labels.Single(x => x.QrCode == "C2").Status);

        await service.ScanAsync("PK-TEST", new("C2", 1, 2, 1, []), "physical-C2",
            store.Actor, SystemRoles.WarehouseKeeper, default);
        var result = await service.CompleteAsync("PK-TEST", new(3, null, null),
            store.Actor, SystemRoles.WarehouseKeeper, default);
        Assert.Equal(PickingListStatuses.Completed, result.Status);
        Assert.Equal(2, Assert.Single(store.Shipments).TotalQuantity);
        Assert.Equal(new[] { "C1", "C2" }, store.Events.Select(e => store.Labels.Single(l => l.Id == e.BatchQrLabelId).QrCode));
        Assert.All(store.Events, e => Assert.Equal(1, e.Quantity));
    }

    private sealed class PickingStore : IPickingStore
    {
        public Guid Actor { get; } = Guid.NewGuid();
        public Warehouse Warehouse { get; } = new() { Id = Guid.NewGuid(), Code = "WH1", Name = "Warehouse" };
        public Batch Batch { get; } = new() { Id = Guid.NewGuid(), BatchCode = "B1", ExpirationDate = DateOnly.FromDateTime(DateTime.UtcNow).AddDays(30) };
        public PickingList List { get; } = new() { Id = Guid.NewGuid(), PickingCode = "PK-TEST", Status = PickingListStatuses.Pending, Version = 1 };
        public PickingItem Item { get; }
        public SalesOrder Order { get; } = new() { Id = Guid.NewGuid(), OrderCode = "DO-TEST", Status = "ConvertedToPo" };
        public FSCM.Domain.Entities.Allocation Allocation { get; }
        public List<BatchQrLabel> Labels { get; } = [];
        public List<QrLabelEvent> Events { get; } = [];
        public List<Shipment> Shipments { get; } = [];
        public PickingStore(int required, decimal labelQuantity)
        {
            List.WarehouseId = Warehouse.Id;
            Item = new() { Id = Guid.NewGuid(), PickingListId = List.Id, SourceBatchId = Batch.Id,
                RequestedQuantity = required, Status = PickingItemStatuses.Pending };
            Allocation = new() { Id = Guid.NewGuid(), BatchId = Batch.Id, WarehouseId = Warehouse.Id };
            Item.AllocationId = Allocation.Id;
            for (var n = 1; n <= (labelQuantity == 1 ? required : 1); n++)
                Labels.Add(new() { Id = Guid.NewGuid(), BatchId = Batch.Id, QrCode = "C" + n,
                    CurrentWarehouseId = Warehouse.Id, Quantity = labelQuantity, Version = 1, Status = QrLabelStatuses.Available });
        }
        private PickingView View => new(List, Order, Warehouse,
            [new(Item, Allocation, new() { SkuSnapshot = "SKU1", ProductNameSnapshot = "Milk" }, Batch)],
            Events.Select(e => new PickingScanView(e, Labels.Single(l => l.Id == e.BatchQrLabelId).QrCode)).ToArray(),
            new Dictionary<Guid, int>());
        public Task<bool> CanAccessWarehouseAsync(Guid userId, string role, Guid warehouseId, CancellationToken ct) => Task.FromResult(userId == Actor && warehouseId == Warehouse.Id);
        public Task<IReadOnlyCollection<PickingView>> ListAsync(Guid userId, string role, Guid? warehouseId, string? status, CancellationToken ct) => Task.FromResult<IReadOnlyCollection<PickingView>>([View]);
        public Task<PickingView?> FindAsync(string code, bool update, CancellationToken ct) => Task.FromResult<PickingView?>(code == List.PickingCode ? View : null);
        public Task<IReadOnlyCollection<PickingList>> ListByOrderAsync(Guid orderId, CancellationToken ct) => Task.FromResult<IReadOnlyCollection<PickingList>>([List]);
        public Task<IReadOnlyCollection<PickingItem>> ListItemsByOrderAsync(Guid orderId, CancellationToken ct) => Task.FromResult<IReadOnlyCollection<PickingItem>>([Item]);
        public Task<QrLabelEvent?> FindOperationAsync(string key, CancellationToken ct) => Task.FromResult(Events.SingleOrDefault(e => e.OperationKey == key));
        public Task<BatchQrLabel?> FindLabelForUpdateAsync(string code, CancellationToken ct) => Task.FromResult(Labels.SingleOrDefault(l => l.QrCode == code));
        public Task<BatchQrLabel?> FindLabelByIdAsync(Guid id, CancellationToken ct) => Task.FromResult(Labels.SingleOrDefault(l => l.Id == id));
        public Task<BatchPickState?> FindBatchPickStateAsync(Guid id, CancellationToken ct) => Task.FromResult<BatchPickState?>(new("B1", "Valid", Batch.ExpirationDate, 100, 10, 0, false));
        public Task<string> NextQrCodeAsync(CancellationToken ct) => Task.FromResult("SPLIT-" + Guid.NewGuid());
        public Task<string> NextShipmentCodeAsync(CancellationToken ct) => Task.FromResult("SHIP-TEST");
        public Task<bool> ShipmentExistsAsync(Guid id, Guid warehouse, CancellationToken ct) => Task.FromResult(Shipments.Any());
        public void AddList(PickingList list) => throw new NotSupportedException();
        public void AddItem(PickingItem item) => throw new NotSupportedException();
        public void AddLabel(BatchQrLabel label) => Labels.Add(label);
        public void AddLabelEvent(QrLabelEvent e) => Events.Add(e);
        public void AddOrderHistory(OrderStatusHistory history) { }
        public void AddShipment(Shipment shipment) => Shipments.Add(shipment);
        public Task SaveChangesAsync(CancellationToken ct) => Task.CompletedTask;
        public Task ExecuteInTransactionAsync(Func<CancellationToken, Task> action, CancellationToken ct) => action(ct);
        public void ClearTracking() { }
    }
}
