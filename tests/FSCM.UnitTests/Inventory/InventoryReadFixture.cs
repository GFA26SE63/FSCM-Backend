using System.Globalization;
using FSCM.Application.Features.Inventory;
using FSCM.Domain.Entities;
using static FSCM.UnitTests.Inventory.ReceiptFixture;

namespace FSCM.UnitTests.Inventory;

internal sealed class InventoryReadFixture : IDisposable
{
    internal static readonly Guid BatchId = Guid.Parse("e7000000-0000-0000-0000-000000000001");
    private readonly CancellationTokenSource cancellation = new();
    private readonly CultureInfo previousCulture = CultureInfo.CurrentCulture;
    internal CancellationToken Token => cancellation.Token;
    internal InventoryReadStore Store { get; } = new();
    internal InventoryService Service => new(Store, new Clock());
    internal InventoryReadFixture()
    {
        CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;
        Store.Detail = Row();
    }
    internal static BatchInventoryView Row(int remainingDays = 10, string code = "B-001") => new(
        new Batch { Id = BatchId, WarehouseId = WarehouseId, ProductId = ProductId, BatchCode = code,
            ProductionDate = Today.AddDays(remainingDays - 20), ExpirationDate = Today.AddDays(remainingDays),
            ExpiryStatus = "Valid", StockStatus = "InStock", Quantity = 100m },
        new InventoryBalance { Id = Guid.Parse("e8000000-0000-0000-0000-000000000001"), BatchId = BatchId,
            PhysicalQuantity = 100m, ReservedQuantity = 40m, AvailableQuantity = 60m, Version = 7, UpdatedAt = Now.AddHours(-1) },
        "WH-01", "Kho một", "SKU-01", "Sữa", 48, 20m, false, 480);
    internal static GoodsReceiptView ReceiptView() => new(
        new GoodsReceipt { Id = ReceiptId, ReceiptCode = "PN-OLD", WarehouseId = WarehouseId, CreatedByUserId = Actor,
            Status = "Received", ApprovedByUserId = Actor, ApprovedAt = Now.AddMinutes(-2), ReceivedAt = Now.AddMinutes(-2),
            Version = 1, CreatedAt = Now.AddHours(-1), UpdatedAt = Now.AddMinutes(-2) }, "WH-01", "Kho một",
        [new(new GoodsReceiptLine { Id = Guid.Parse("e9000000-0000-0000-0000-000000000001"), GoodsReceiptId = ReceiptId,
            ProductId = ProductId, SourceLotCode = "LOT-A", ReceivedQuantity = 3m, ProductionDate = new(2027, 1, 1), ExpirationDate = new(2027, 1, 21) }, "SKU-01", "Sữa", BatchId, "B-001")]);
    internal static InventoryHistoryView HistoryView() => new(new InventoryTransaction {
        Id = Guid.Parse("ea000000-0000-0000-0000-000000000001"), BatchId = BatchId, WarehouseId = WarehouseId, ProductId = ProductId,
        GoodsReceiptId = ReceiptId, CreatedByUserId = Actor, TransactionType = "PurchaseReceipt", SourceType = "GoodsReceipt",
        SourceId = ReceiptId, ReferenceCode = "PN-OLD", PhysicalQuantityDelta = 3m, ReservedQuantityDelta = 0m,
        PhysicalQuantityAfter = 13m, ReservedQuantityAfter = 4m, AvailableQuantityAfter = 9m, Note = "Received", OccurredAt = Now }, "B-001", "WH-01", "SKU-01");
    internal Task<BatchInventoryResult> Get() => Service.GetBatchAsync(BatchId, Actor, Role, Token);
    internal Task<IReadOnlyCollection<BatchInventoryResult>> List(bool expired = false) => Service.ListInventoryAsync(Actor, Role, WarehouseId, ProductId, expired, Token);
    internal Task<GoodsReceiptResult> GetReceipt() => Service.GetReceiptAsync(ReceiptId, Actor, Role, Token);
    internal Task<IReadOnlyCollection<GoodsReceiptResult>> Receipts() => Service.ListReceiptsAsync(Actor, Role, WarehouseId, Token);
    internal Task<IReadOnlyCollection<InventoryHistoryResult>> History() => Service.ListHistoryAsync(Actor, Role, WarehouseId, BatchId, Token);
    internal Task<InventoryExpiryHealthResult> Health() => Service.GetExpiryHealthAsync(false, "Asia/Ho_Chi_Minh", "01:30", Token);
    internal async Task Error(Func<Task> act, string code, string message)
    { var error = await Assert.ThrowsAsync<InventoryOperationException>(act); Assert.Equal(code, error.Code); Assert.Equal(message, error.Message); Tokens(); }
    internal void Tokens() => Assert.All(Store.Calls, c => Assert.Equal(Token, c.Token));
    internal static void Result(BatchInventoryResult result, BatchInventoryView row, decimal available,
        string expiry = "Valid", string stock = "InStock")
    {
        Assert.Equal(new BatchInventoryResult(row.Batch.Id, row.Batch.BatchCode, WarehouseId, "WH-01", "Kho một", ProductId,
            "SKU-01", "Sữa", row.Batch.ExpirationDate, expiry, stock, row.Balance.PhysicalQuantity, row.Balance.ReservedQuantity,
            row.ActiveLockedQuantity, available, row.HasLockRequiringResolution, row.Balance.Version, row.Balance.UpdatedAt, 480), result);
    }
    internal static void ReceiptResult(GoodsReceiptResult result, GoodsReceiptView view)
    {
        var header = view.Receipt;
        Assert.Equal(header.Id, result.Id); Assert.Equal(header.ReceiptCode, result.ReceiptCode); Assert.Equal(WarehouseId, result.WarehouseId);
        Assert.Equal("WH-01", result.WarehouseCode); Assert.Equal("Kho một", result.WarehouseName); Assert.Equal(Actor, result.CreatedByUserId);
        Assert.Equal(Actor, result.ApprovedByUserId); Assert.Equal("Received", result.Status); Assert.Equal(Now.AddMinutes(-2), result.ReceivedAt);
        Assert.Equal(Now.AddMinutes(-2), result.ApprovedAt); Assert.Equal(1, result.Version); Assert.Equal(Now.AddHours(-1), result.CreatedAt);
        Assert.Equal(new GoodsReceiptLineResult(Assert.Single(view.Lines).Line.Id, ProductId, "SKU-01", "Sữa", "LOT-A", 3m,
            new(2027, 1, 1), new(2027, 1, 21), BatchId, "B-001"), Assert.Single(result.Lines));
    }
    public void Dispose() { CultureInfo.CurrentCulture = previousCulture; cancellation.Dispose(); }
    private sealed class Clock : TimeProvider { public override DateTimeOffset GetUtcNow() => Now; }
}

internal sealed partial class InventoryReadStore : IInventoryStore
{
    internal BatchInventoryView? Detail { get; set; }
    internal IReadOnlyCollection<BatchInventoryView> Rows { get; set; } = [];
    internal GoodsReceiptView? Receipt { get; set; }
    internal IReadOnlyCollection<GoodsReceiptView> Receipts { get; set; } = [];
    internal IReadOnlyCollection<InventoryHistoryView> History { get; set; } = [];
    internal ExpirySweepRun? Latest { get; set; }
    internal int Pending { get; set; }
    internal int Failed { get; set; }
    internal bool CanAccess { get; set; } = true;
    internal Exception? ReadFailure { get; set; }
    internal Exception? AccessFailure { get; set; }
    internal Exception? ListFailure { get; set; }
    internal Exception? ReceiptFailure { get; set; }
    internal Exception? ReceiptListFailure { get; set; }
    internal Exception? HistoryFailure { get; set; }
    internal Exception? LatestFailure { get; set; }
    internal string? FailingCountStatus { get; set; }
    internal Exception? CountFailure { get; set; }
    internal List<(string Method, object? Argument, CancellationToken Token)> Calls { get; } = [];
    public Task<bool> CanAccessWarehouseAsync(Guid actor, string role, Guid warehouse, CancellationToken ct)
    { Calls.Add((nameof(CanAccessWarehouseAsync), (actor, role, warehouse), ct)); if (AccessFailure is not null) throw AccessFailure; return Task.FromResult(CanAccess); }
    public Task<BatchInventoryView?> FindBatchInventoryAsync(Guid id, CancellationToken ct)
    { Calls.Add((nameof(FindBatchInventoryAsync), id, ct)); if (ReadFailure is not null) throw ReadFailure; return Task.FromResult(Detail?.Batch.Id == id ? Detail : null); }
    public Task<IReadOnlyCollection<BatchInventoryView>> ListInventoryAsync(Guid actor, string role, Guid? warehouse, Guid? product, CancellationToken ct)
    { Calls.Add((nameof(ListInventoryAsync), (actor, role, warehouse, product), ct)); if (ListFailure is not null) throw ListFailure; return Task.FromResult(Rows); }
    public Task<GoodsReceiptView?> FindReceiptAsync(Guid id, CancellationToken ct)
    { Calls.Add((nameof(FindReceiptAsync), id, ct)); if (ReceiptFailure is not null) throw ReceiptFailure; return Task.FromResult(Receipt?.Receipt.Id == id ? Receipt : null); }
    public Task<IReadOnlyCollection<GoodsReceiptView>> ListReceiptsAsync(Guid actor, string role, Guid? warehouse, CancellationToken ct)
    { Calls.Add((nameof(ListReceiptsAsync), (actor, role, warehouse), ct)); if (ReceiptListFailure is not null) throw ReceiptListFailure; return Task.FromResult(Receipts); }
    public Task<IReadOnlyCollection<InventoryHistoryView>> ListHistoryAsync(Guid actor, string role, Guid? warehouse, Guid? batch, CancellationToken ct)
    { Calls.Add((nameof(ListHistoryAsync), (actor, role, warehouse, batch), ct)); if (HistoryFailure is not null) throw HistoryFailure; return Task.FromResult(History); }
    public Task<ExpirySweepRun?> FindLatestExpirySweepRunAsync(CancellationToken ct)
    { Calls.Add((nameof(FindLatestExpirySweepRunAsync), null, ct)); if (LatestFailure is not null) throw LatestFailure; return Task.FromResult(Latest); }
    public Task<int> CountOutboxMessagesAsync(string type, string status, CancellationToken ct)
    { Calls.Add((nameof(CountOutboxMessagesAsync), (type, status), ct)); if (status == FailingCountStatus && CountFailure is not null) throw CountFailure; return Task.FromResult(status == "Pending" ? Pending : Failed); }
}
