using System.Globalization;
using FSCM.Application.Features.Inventory;
using FSCM.Domain.Authorization;
using FSCM.Domain.Entities;

namespace FSCM.UnitTests.Inventory;

// Compatibility/manual receipt commands. The factory carton workflow and EF joins need integration checks.
internal sealed class ReceiptFixture : IDisposable
{
    internal static readonly DateTimeOffset Now = new(2027, 1, 10, 17, 0, 0, TimeSpan.Zero);
    internal static readonly DateOnly Today = new(2027, 1, 11);
    internal static readonly Guid Actor = Guid.Parse("e1000000-0000-0000-0000-000000000001");
    internal static readonly Guid WarehouseId = Guid.Parse("e2000000-0000-0000-0000-000000000001");
    internal static readonly Guid ProductId = Guid.Parse("e3000000-0000-0000-0000-000000000001");
    internal static readonly Guid ReceiptId = Guid.Parse("e4000000-0000-0000-0000-000000000001");
    internal const string Role = SystemRoles.WarehouseKeeper;
    internal const string Key = "receipt-key-0001";
    internal const string RequestHash = "71770FB3858A1F548F8A055855725899E75713A25D4449BEDF664610864379CF";
    private readonly CancellationTokenSource cancellation = new();
    private readonly CultureInfo previousCulture = CultureInfo.CurrentCulture;
    internal CancellationToken Token => cancellation.Token;
    internal ReceiptStore Store { get; } = new();
    internal InventoryService Service => new(Store, new Clock());
    internal ReceiptFixture()
    {
        CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;
        Store.Warehouse = new Warehouse { Id = WarehouseId, Code = "WH-01", Name = "Kho một", IsActive = true };
        Store.Product = new Product { Id = ProductId, Sku = "SKU-01", Name = "Sữa", Status = "Published",
            ShelfLifeHours = 480, NearDateThresholdHours = 48 };
    }
    internal static ReceiveGoodsLineData Line() => new(ProductId, "lot-a", 3m, new(2027, 1, 1), new(2027, 1, 21));
    internal Task<GoodsReceiptResult> Create(IReadOnlyCollection<ReceiveGoodsLineData>? lines = null) =>
        Service.CreateReceiptAsync(Actor, Role, WarehouseId, "  " + Key + "  ", lines ?? [Line()], Token);
    internal Task<GoodsReceiptResult> Approve(bool workflow = false) => Service.ApproveReceiptAsync(ReceiptId, Actor, Role, Token, workflow);
    internal GoodsReceipt Seed(string status = "Pending", params ReceiveGoodsLineData[] lines)
    {
        var receipt = new GoodsReceipt { Id = ReceiptId, ReceiptCode = "PN-OLD", WarehouseId = WarehouseId,
            CreatedByUserId = Actor, IdempotencyKey = Key, RequestHash = RequestHash, Status = status,
            CreatedAt = Now.AddHours(-1), UpdatedAt = Now.AddHours(-1), Version = 0 };
        if (status == "Received") { receipt.ApprovedByUserId = Actor; receipt.ApprovedAt = Now.AddMinutes(-1); receipt.ReceivedAt = Now.AddMinutes(-1); receipt.Version = 1; }
        Store.Receipts.Add(receipt);
        var inputs = lines.Length == 0 ? new[] { Line() } : lines;
        foreach (var input in inputs)
            Store.Lines.Add(new GoodsReceiptLine { Id = Guid.NewGuid(), GoodsReceiptId = ReceiptId, ProductId = input.ProductId,
                SourceLotCode = input.SourceLotCode?.Trim().ToUpperInvariant(), ReceivedQuantity = input.Quantity, ProductionDate = input.ProductionDate,
                ExpirationDate = input.ExpirationDate, CreatedAt = Now.AddHours(-1) });
        return receipt;
    }
    internal (Batch Batch, InventoryBalance Balance) SeedStock()
    {
        var batch = new Batch { Id = Guid.Parse("e5000000-0000-0000-0000-000000000001"), WarehouseId = WarehouseId,
            ProductId = ProductId, BatchCode = "B-EXISTING", ProductionDate = new(2027, 1, 1), ExpirationDate = new(2027, 1, 21),
            Quantity = 10m, StockStatus = "InStock", ExpiryStatus = "Valid", Version = 4,
            GoodsReceiptLineId = Guid.Parse("e6000000-0000-0000-0000-000000000001"), CreatedAt = Now.AddDays(-1), UpdatedAt = Now.AddDays(-1) };
        batch.RootBatchId = batch.Id;
        var balance = new InventoryBalance { Id = Guid.NewGuid(), BatchId = batch.Id, PhysicalQuantity = 10m,
            ReservedQuantity = 4m, AvailableQuantity = 6m, Version = 7, UpdatedAt = Now.AddDays(-1) };
        Store.ExistingBatches.Add(batch); Store.ExistingBalances.Add(balance); return (batch, balance);
    }
    internal async Task Error(Func<Task> act, string code, string message)
    { var error = await Assert.ThrowsAsync<InventoryOperationException>(act); Assert.Equal(code, error.Code); Assert.Equal(message, error.Message); NoWrites(); }
    internal void NoWrites()
    {
        Assert.Empty(Store.AddedReceipts); Assert.Empty(Store.AddedLines); Assert.Empty(Store.AddedBatches); Assert.Empty(Store.AddedBalances);
        Assert.Empty(Store.Transactions); Assert.Empty(Store.Labels); Assert.Empty(Store.Events); Assert.Equal(0, Store.Saves); Assert.Equal(0, Store.Clears); Tokens();
    }
    internal void Tokens() => Assert.All(Store.Calls, c => Assert.Equal(Token, c.Token));
    internal void Created(GoodsReceiptResult result, IReadOnlyCollection<ReceiveGoodsLineData> expectedLines, string? hash = null)
    {
        var receipt = Assert.Single(Store.AddedReceipts); Assert.NotEqual(Guid.Empty, receipt.Id); Assert.Equal("PN-20270111-001", receipt.ReceiptCode);
        Assert.Equal(Key, receipt.IdempotencyKey); Assert.Equal(Actor, receipt.CreatedByUserId); Assert.Equal(WarehouseId, receipt.WarehouseId);
        Assert.Equal("Pending", receipt.Status); Assert.Equal(0, receipt.Version); Assert.Null(receipt.ApprovedByUserId); Assert.Null(receipt.ApprovedAt); Assert.Null(receipt.ReceivedAt);
        Assert.Equal(Now, receipt.CreatedAt); Assert.Equal(Now, receipt.UpdatedAt); Assert.NotNull(receipt.RequestHash);
        if (hash is not null) Assert.Equal(hash, receipt.RequestHash);
        Assert.Equal(expectedLines.Count, Store.AddedLines.Count); Assert.Equal(expectedLines.Count, Store.AddedLines.Select(l => l.Id).Distinct().Count());
        foreach (var pair in Store.AddedLines.Zip(expectedLines))
        {
            var line = pair.First; var input = pair.Second;
            Assert.NotEqual(Guid.Empty, line.Id); Assert.Equal(receipt.Id, line.GoodsReceiptId); Assert.Equal(input.ProductId, line.ProductId);
            Assert.Equal(input.SourceLotCode, line.SourceLotCode); Assert.Equal(input.Quantity, line.ReceivedQuantity);
            Assert.Equal(input.ProductionDate, line.ProductionDate); Assert.Equal(input.ExpirationDate, line.ExpirationDate); Assert.Equal(Now, line.CreatedAt);
        }
        Assert.Empty(Store.AddedBatches); Assert.Empty(Store.AddedBalances); Assert.Empty(Store.Transactions); Assert.Empty(Store.Labels); Assert.Empty(Store.Events);
        Assert.Equal(1, Store.Saves); Assert.Equal(Today, Assert.Single(Store.Calls.Where(c => c.Method == "NextReceiptCodeAsync")).Argument);
        Projected(result, receipt); Tokens();
    }
    internal void Projected(GoodsReceiptResult result, GoodsReceipt receipt, int? readRows = null)
    {
        Assert.Equal(receipt.Id, result.Id); Assert.Equal(receipt.ReceiptCode, result.ReceiptCode); Assert.Equal(WarehouseId, result.WarehouseId);
        Assert.Equal("WH-01", result.WarehouseCode); Assert.Equal("Kho một", result.WarehouseName); Assert.Equal(Actor, result.CreatedByUserId);
        Assert.Equal(receipt.ApprovedByUserId, result.ApprovedByUserId); Assert.Equal(receipt.Status, result.Status);
        Assert.Equal(receipt.ReceivedAt, result.ReceivedAt); Assert.Equal(receipt.ApprovedAt, result.ApprovedAt); Assert.Equal(receipt.Version, result.Version); Assert.Equal(receipt.CreatedAt, result.CreatedAt);
        var lines = Store.Lines.Where(l => l.GoodsReceiptId == receipt.Id).ToArray(); Assert.Equal(readRows ?? lines.Length, result.Lines.Count);
        foreach (var row in result.Lines)
        {
            var line = Assert.Single(lines.Where(l => l.Id == row.Id)); Assert.Equal(ProductId, row.ProductId); Assert.Equal("SKU-01", row.Sku); Assert.Equal("Sữa", row.ProductName);
            Assert.Equal(line.SourceLotCode, row.SourceLotCode); Assert.Equal(line.ReceivedQuantity, row.ReceivedQuantity); Assert.Equal(line.ProductionDate, row.ProductionDate); Assert.Equal(line.ExpirationDate, row.ExpirationDate);
        }
    }
    internal void Approved(GoodsReceiptResult result, GoodsReceipt receipt, int? readRows = null)
    {
        Assert.Equal("Received", receipt.Status); Assert.Equal(Actor, receipt.ApprovedByUserId); Assert.Equal(Now, receipt.ApprovedAt);
        Assert.Equal(Now, receipt.ReceivedAt); Assert.Equal(Now, receipt.UpdatedAt); Assert.Equal(1, receipt.Version); Assert.Equal(1, Store.Saves);
        Assert.Empty(Store.AddedReceipts); Assert.Empty(Store.AddedLines); Assert.Equal(0, Store.Clears); Projected(result, receipt, readRows); Tokens();
    }
    internal void Ledger(InventoryTransaction row, Guid batch, Guid line, decimal quantity, decimal physical, decimal reserved, decimal available)
    {
        Assert.NotEqual(Guid.Empty, row.Id); Assert.Equal(batch, row.BatchId); Assert.Equal(WarehouseId, row.WarehouseId); Assert.Equal(ProductId, row.ProductId);
        Assert.Equal(ReceiptId, row.GoodsReceiptId); Assert.Equal(line, row.GoodsReceiptLineId); Assert.Equal(Actor, row.CreatedByUserId);
        Assert.Equal("PurchaseReceipt", row.TransactionType); Assert.Equal("GoodsReceipt", row.SourceType); Assert.Equal(ReceiptId, row.SourceId); Assert.Equal("PN-OLD", row.ReferenceCode);
        Assert.Equal(quantity, row.PhysicalQuantityDelta); Assert.Equal(0m, row.ReservedQuantityDelta); Assert.Equal(physical, row.PhysicalQuantityAfter);
        Assert.Equal(reserved, row.ReservedQuantityAfter); Assert.Equal(available, row.AvailableQuantityAfter); Assert.Equal("Duyệt phiếu nhập kho", row.Note); Assert.Equal(Now, row.OccurredAt);
    }
    internal void Label(Guid batchId, decimal quantity)
    {
        var label = Assert.Single(Store.Labels); Assert.NotEqual(Guid.Empty, label.Id); Assert.Equal(label.Id, label.RootLabelId);
        Assert.Equal(batchId, label.BatchId); Assert.Equal(WarehouseId, label.CurrentWarehouseId); Assert.Equal(ReceiptId, label.GoodsReceiptId);
        Assert.Equal(quantity, label.Quantity); Assert.Equal("TEM-000001", label.QrCode); Assert.Equal("Available", label.Status);
        Assert.Equal(1, label.Version); Assert.Equal(Now, label.GeneratedAt); Assert.Equal(Now, label.UpdatedAt);
        var movement = Assert.Single(Store.Events); Assert.NotEqual(Guid.Empty, movement.Id); Assert.Equal(label.Id, movement.BatchQrLabelId);
        Assert.Equal(WarehouseId, movement.WarehouseId); Assert.Equal(Actor, movement.PerformedByUserId); Assert.Equal($"receipt:{ReceiptId:N}:{batchId:N}", movement.OperationKey);
        Assert.Equal("Generated", movement.EventType); Assert.Equal("", movement.FromStatus); Assert.Equal("Available", movement.ToStatus);
        Assert.Equal(quantity, movement.Quantity); Assert.Equal("PN-OLD", movement.ReferenceCode); Assert.Equal(Now, movement.OccurredAt);
    }
    public void Dispose() { CultureInfo.CurrentCulture = previousCulture; cancellation.Dispose(); }
    private sealed class Clock : TimeProvider { public override DateTimeOffset GetUtcNow() => Now; }
}

internal sealed partial class ReceiptStore : IInventoryStore
{
    internal Warehouse Warehouse { get; set; } = null!;
    internal Product Product { get; set; } = null!;
    internal bool CanAccess { get; set; } = true;
    internal bool DocumentControlled { get; set; }
    internal List<GoodsReceipt> Receipts { get; } = [];
    internal List<GoodsReceiptLine> Lines { get; } = [];
    internal List<GoodsReceipt> AddedReceipts { get; } = [];
    internal List<GoodsReceiptLine> AddedLines { get; } = [];
    internal List<Batch> ExistingBatches { get; } = [];
    internal List<InventoryBalance> ExistingBalances { get; } = [];
    internal List<Batch> AddedBatches { get; } = [];
    internal List<InventoryBalance> AddedBalances { get; } = [];
    internal List<InventoryTransaction> Transactions { get; } = [];
    internal List<BatchQrLabel> Labels { get; } = [];
    internal List<QrLabelEvent> Events { get; } = [];
    internal List<(string Method, object? Argument, CancellationToken Token)> Calls { get; } = [];
    internal int Saves { get; private set; }
    internal int Clears { get; private set; }
    public Task<bool> IsDocumentControlledReceiptAsync(Guid id, CancellationToken ct)
    { Calls.Add((nameof(IsDocumentControlledReceiptAsync), id, ct)); return Task.FromResult(DocumentControlled); }
    public Task<bool> CanAccessWarehouseAsync(Guid actor, string role, Guid warehouse, CancellationToken ct)
    { Calls.Add((nameof(CanAccessWarehouseAsync), (actor, role, warehouse), ct)); return Task.FromResult(CanAccess); }
    public Task<Warehouse?> FindWarehouseAsync(Guid id, CancellationToken ct)
    { Calls.Add((nameof(FindWarehouseAsync), id, ct)); return Task.FromResult<Warehouse?>(Warehouse.Id == id ? Warehouse : null); }
    public Task<Product?> FindProductAsync(Guid id, CancellationToken ct)
    { Calls.Add((nameof(FindProductAsync), id, ct)); return Task.FromResult<Product?>(Product.Id == id ? Product : null); }
    public Task<GoodsReceiptView?> FindReceiptByIdempotencyKeyAsync(string key, CancellationToken ct)
    { Calls.Add((nameof(FindReceiptByIdempotencyKeyAsync), key, ct)); var receipt = Receipts.SingleOrDefault(r => r.IdempotencyKey == key); return Task.FromResult(receipt is null ? null : View(receipt)); }
    public Task<GoodsReceiptView?> FindReceiptAsync(Guid id, CancellationToken ct)
    { Calls.Add((nameof(FindReceiptAsync), id, ct)); var receipt = Receipts.SingleOrDefault(r => r.Id == id); return Task.FromResult(receipt is null ? null : View(receipt)); }
    public Task<GoodsReceiptApprovalView?> FindReceiptForApprovalAsync(Guid id, CancellationToken ct)
    { Calls.Add((nameof(FindReceiptForApprovalAsync), id, ct)); var receipt = Receipts.SingleOrDefault(r => r.Id == id); return Task.FromResult(receipt is null ? null : new GoodsReceiptApprovalView(receipt, Warehouse, Lines.Where(l => l.GoodsReceiptId == id).Select(l => new GoodsReceiptApprovalLine(l, Product)).ToArray())); }
    public Task<Batch?> FindBatchForUpdateAsync(Guid warehouse, Guid product, DateOnly production, DateOnly expiry, CancellationToken ct)
    { Calls.Add((nameof(FindBatchForUpdateAsync), (warehouse, product, production, expiry), ct)); return Task.FromResult(ExistingBatches.Concat(AddedBatches).SingleOrDefault(b => b.WarehouseId == warehouse && b.ProductId == product && b.ProductionDate == production && b.ExpirationDate == expiry)); }
    public Task<InventoryBalance?> FindBalanceForUpdateAsync(Guid id, CancellationToken ct)
    { Calls.Add((nameof(FindBalanceForUpdateAsync), id, ct)); return Task.FromResult(ExistingBalances.Concat(AddedBalances).SingleOrDefault(b => b.BatchId == id)); }
    public Task<string> NextReceiptCodeAsync(DateOnly day, CancellationToken ct)
    { Calls.Add((nameof(NextReceiptCodeAsync), day, ct)); return Task.FromResult("PN-20270111-001"); }
    public Task<string> NextQrLabelCodeAsync(CancellationToken ct)
    { Calls.Add((nameof(NextQrLabelCodeAsync), null, ct)); return Task.FromResult($"TEM-{Labels.Count + 1:D6}"); }
    public void AddReceipt(GoodsReceipt value) { Receipts.Add(value); AddedReceipts.Add(value); }
    public void AddReceiptLine(GoodsReceiptLine value) { Lines.Add(value); AddedLines.Add(value); }
    public void AddBatch(Batch value) => AddedBatches.Add(value);
    public void AddBalance(InventoryBalance value) => AddedBalances.Add(value);
    public void AddTransaction(InventoryTransaction value) => Transactions.Add(value);
    public void AddQrLabel(BatchQrLabel label, QrLabelEvent movement) { Labels.Add(label); Events.Add(movement); }
    public void ClearTracking() => Clears++;
    public Task SaveChangesAsync(CancellationToken ct) { Calls.Add((nameof(SaveChangesAsync), null, ct)); Saves++; return Task.CompletedTask; }
    // Mirrors the current read-model association (warehouse/product/expiry, without production date).
    // This records dependency data shape; it does not verify EF translation or database behavior.
    private GoodsReceiptView View(GoodsReceipt receipt) => new(receipt, Warehouse.Code, Warehouse.Name,
        Lines.Where(l => l.GoodsReceiptId == receipt.Id).SelectMany(l => ExistingBatches.Concat(AddedBatches)
            .Where(b => b.WarehouseId == receipt.WarehouseId && b.ProductId == l.ProductId && b.ExpirationDate == l.ExpirationDate)
            .DefaultIfEmpty().Where(b => b is null || b.FactoryProductionBatchId is null)
            .Select(b => new GoodsReceiptLineView(l, Product.Sku, Product.Name, b?.Id, b?.BatchCode))).ToArray());
}
