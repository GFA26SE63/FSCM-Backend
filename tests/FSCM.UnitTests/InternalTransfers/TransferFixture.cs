using FSCM.Application.Features.InternalTransfers;
using FSCM.Domain.Authorization;
using FSCM.Domain.Entities;

namespace FSCM.UnitTests.InternalTransfers;

internal sealed class TransferFixture : IDisposable
{
    internal static readonly DateTimeOffset Now = new(2027, 1, 11, 3, 0, 0, TimeSpan.Zero);
    internal static readonly DateOnly Today = new(2027, 1, 11);
    internal static readonly Guid SourceId = Guid.Parse("b7000000-0000-0000-0000-000000000001");
    internal static readonly Guid DestinationId = Guid.Parse("b7000000-0000-0000-0000-000000000002");
    internal static readonly Guid ProductId = Guid.Parse("b7000000-0000-0000-0000-000000000003");
    internal static readonly Guid NearId = Guid.Parse("b7000000-0000-0000-0000-000000000004");
    internal static readonly Guid FarId = Guid.Parse("b7000000-0000-0000-0000-000000000005");
    internal static readonly Guid Actor = Guid.Parse("b7000000-0000-0000-0000-000000000006");
    internal static readonly Guid TransferId = Guid.Parse("b7000000-0000-0000-0000-000000000007");
    private readonly CancellationTokenSource cancellation = new();
    internal CancellationToken Token => cancellation.Token;
    internal TransferCaseStore Store { get; } = new();
    internal InternalTransferService Service => new(Store, new Clock());
    internal Warehouse Source { get; } = new() { Id = SourceId, Code = "SC01", Name = "Source warehouse", IsActive = true };
    internal Warehouse Destination { get; } = new() { Id = DestinationId, Code = "RG01", Name = "Destination warehouse", IsActive = true };
    internal Product Product { get; } = new() { Id = ProductId, Sku = "SKU01", Name = "Milk", Status = "Published", ProductCategoryId = Guid.Parse("b7000000-0000-0000-0000-000000000008") };
    internal TransferFixture()
    {
        Store.Warehouses.AddRange([Source, Destination]); Store.AccessibleWarehouses.Add(SourceId);
        Store.Inventory.Add(Position(NearId, "B01", 10, Today.AddDays(1)));
        Store.Inventory.Add(Position(FarId, "B02", 30, Today.AddDays(5)));
    }
    internal TransferInventoryView Position(Guid id, string code, decimal available, DateOnly expires, Warehouse? warehouse = null, Product? product = null)
    {
        warehouse ??= Source; product ??= Product;
        return new(new() { Id = id, WarehouseId = warehouse.Id, ProductId = product.Id, BatchCode = code, Quantity = available, StockStatus = available == 0 ? "Depleted" : "InStock", ProductionDate = Today.AddDays(-10), ExpirationDate = expires, Version = 2, CreatedAt = Now.AddDays(-2), UpdatedAt = Now.AddDays(-1) },
            new() { Id = Guid.NewGuid(), BatchId = id, PhysicalQuantity = available, ReservedQuantity = 0, AvailableQuantity = available, Version = 2, UpdatedAt = Now.AddDays(-1) }, warehouse, product);
    }
    internal Task<IReadOnlyCollection<InternalTransferSuggestionResult>> Suggestions(Guid? product = null) => Service.GetSuggestionsAsync(DestinationId, product, Token);
    internal WarehouseTransfer Row => Store.View!.Transfer;
    internal WarehouseTransferItem Item => Store.View!.Items.Single().Item;
    internal void Seed(string status = "Requested", int version = 1)
    {
        var row = new WarehouseTransfer { Id = TransferId, TransferCode = "DC-270111-01", SourceWarehouseId = SourceId, DestinationWarehouseId = DestinationId, CreatedByUserId = Actor,
            Status = status, Version = version, RequestedAt = Now.AddHours(-2), CreatedAt = Now.AddHours(-2), UpdatedAt = Now.AddHours(-1) };
        var item = new WarehouseTransferItem { Id = Guid.Parse("b7000000-0000-0000-0000-000000000009"), WarehouseTransferId = TransferId, SourceBatchId = NearId, RequestedQuantity = 5, Status = status, CreatedAt = Now.AddHours(-2), UpdatedAt = Now.AddHours(-1) };
        if (status is "Approved" or "InTransit" or "Received") { row.ApprovedByUserId = Actor; row.ApprovedAt = Now.AddHours(-1); }
        var inventory = Store.Inventory.Single(i => i.Batch.Id == NearId);
        Store.View = new(row, Source, Destination, [new(item, inventory.Batch, Product, null, [])], []);
    }
    internal void Event(string key, string action, string from = "Requested", string to = "Approved")
    {
        var row = new WarehouseTransferEvent { Id = Guid.NewGuid(), WarehouseTransferId = TransferId, PerformedByUserId = Actor, OperationKey = key, Action = action, FromStatus = from, ToStatus = to, OccurredAt = Now.AddMinutes(-30) };
        Store.HistoricalEvents.Add(row); Store.View = Store.View! with { Events = Store.View!.Events.Append(row).ToArray() };
    }
    internal Task<InternalTransferResult> Create(CreateInternalTransferData? data = null, string key = " create-01 ") => Service.CreateAsync(data ?? new(SourceId, DestinationId, [new(NearId, 5, " item note ")], " transfer note "), key, Actor, SystemRoles.Operator, Token);
    internal void NoWrites()
    { Assert.Equal(0, Store.Saves); Assert.Empty(Store.AddedTransfers); Assert.Empty(Store.AddedItems); Assert.Empty(Store.AddedEvents); Tokens(); }
    internal void Tokens() => Assert.All(Store.Calls, c => Assert.Equal(Token, c.Token));
    internal async Task Error(Func<Task> action, string code, string message)
    { var error = await Assert.ThrowsAsync<InternalTransferOperationException>(action); Assert.Equal(code, error.Code); Assert.Equal(message, error.Message); NoWrites(); }
    public void Dispose() => cancellation.Dispose();
    private sealed class Clock : TimeProvider { public override DateTimeOffset GetUtcNow() => Now; }
}

internal sealed partial class TransferCaseStore
{
    internal List<Warehouse> Warehouses { get; } = [];
    internal List<TransferInventoryView> Inventory { get; } = [];
    internal HashSet<Guid> AccessibleWarehouses { get; } = [];
    internal int MinimumStock = 35;
    internal List<WarehouseTransfer> AddedTransfers { get; } = [];
    internal List<WarehouseTransferItem> AddedItems { get; } = [];
    internal List<WarehouseTransferEvent> AddedEvents { get; } = [];
    internal List<(string Method, object? Argument, CancellationToken Token)> Calls { get; } = [];
    internal string? FailingMethod;
    internal Guid? PermissionFailureWarehouse;
    internal Exception? Failure;
    internal int Saves;
    private void Call(string method, object? argument, CancellationToken ct)
    { Calls.Add((method, argument, ct)); if (method == FailingMethod) throw Failure ?? new IOException("transfer store failed"); }
    public Task<int> GetRegionalMinimumStockAsync(CancellationToken ct)
    { Call(nameof(GetRegionalMinimumStockAsync), null, ct); return Task.FromResult(MinimumStock); }
    public Task<IReadOnlyCollection<TransferInventoryView>> ListSuggestionInventoryAsync(CancellationToken ct)
    { Call(nameof(ListSuggestionInventoryAsync), null, ct); return Task.FromResult<IReadOnlyCollection<TransferInventoryView>>(Inventory.ToArray()); }
    public Task<IReadOnlyCollection<Warehouse>> ListActiveRegionalWarehousesAsync(CancellationToken ct)
    { Call(nameof(ListActiveRegionalWarehousesAsync), null, ct); return Task.FromResult<IReadOnlyCollection<Warehouse>>(Warehouses.Where(w => w.IsActive).OrderBy(w => w.Code).ToArray()); }
    public Task<Warehouse?> FindWarehouseAsync(Guid id, CancellationToken ct)
    { Call(nameof(FindWarehouseAsync), id, ct); return Task.FromResult(Warehouses.SingleOrDefault(w => w.Id == id)); }
    public Task<TransferInventoryView?> FindInventoryForUpdateAsync(Guid id, CancellationToken ct)
    { Call(nameof(FindInventoryForUpdateAsync), id, ct); return Task.FromResult(Inventory.SingleOrDefault(i => i.Batch.Id == id)); }
    public Task<bool> CanAccessWarehouseAsync(Guid userId, string role, Guid warehouseId, CancellationToken ct)
    { Call(nameof(CanAccessWarehouseAsync), (userId, role, warehouseId), ct); if (warehouseId == PermissionFailureWarehouse) throw Failure ?? new IOException("permission lookup failed"); return Task.FromResult(role is SystemRoles.Admin or SystemRoles.Operator || AccessibleWarehouses.Contains(warehouseId)); }
    public Task SaveChangesAsync(CancellationToken ct) { Call(nameof(SaveChangesAsync), null, ct); Saves++; return Task.CompletedTask; }
}
