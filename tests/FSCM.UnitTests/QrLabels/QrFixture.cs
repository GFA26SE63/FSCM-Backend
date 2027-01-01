using FSCM.Application.Features.QrLabels;
using FSCM.Domain.Authorization;
using FSCM.Domain.Entities;

namespace FSCM.UnitTests.QrLabels;

internal sealed class QrFixture : IDisposable
{
    internal static readonly DateTimeOffset Now = new(2027, 1, 11, 3, 0, 0, TimeSpan.Zero);
    internal static readonly Guid Id = Guid.Parse("ba000000-0000-0000-0000-000000000001");
    internal static readonly Guid BatchId = Guid.Parse("ba000000-0000-0000-0000-000000000002");
    internal static readonly Guid WarehouseId = Guid.Parse("ba000000-0000-0000-0000-000000000003");
    internal static readonly Guid ProductId = Guid.Parse("ba000000-0000-0000-0000-000000000004");
    internal static readonly Guid Actor = Guid.Parse("ba000000-0000-0000-0000-000000000005");
    internal static readonly Guid ReceiptId = Guid.Parse("ba000000-0000-0000-0000-000000000006");
    private readonly CancellationTokenSource cancellation = new();
    internal CancellationToken Token => cancellation.Token;
    internal QrCaseStore Store { get; } = new();
    internal QrCaseRenderer Renderer { get; } = new();
    internal QrLabelService Service => new(Store, Renderer, new Clock());
    internal BatchQrLabel Row => Store.Labels.Single(l => l.Id == Id);
    internal QrFixture()
    {
        Store.Batch = new() { Id = BatchId, WarehouseId = WarehouseId, ProductId = ProductId, GoodsReceiptLineId = Guid.Parse("ba000000-0000-0000-0000-000000000007"), BatchCode = "B01", Quantity = 10, ProductionDate = new(2027, 1, 1), ExpirationDate = new(2027, 2, 1), ExpiryStatus = "Valid", StockStatus = "InStock", Version = 2 };
        Store.Balance = new() { Id = Guid.Parse("ba000000-0000-0000-0000-000000000008"), BatchId = BatchId, PhysicalQuantity = 10, ReservedQuantity = 0, AvailableQuantity = 10, Version = 2 };
        Store.Warehouse = new() { Id = WarehouseId, Code = "WH-01", Name = "Warehouse", IsActive = true };
        Store.Product = new() { Id = ProductId, Sku = "SKU01", Name = "Milk", Status = "Published", ProductCategoryId = Guid.Parse("ba000000-0000-0000-0000-000000000009") };
        Store.Labels.Add(new() { Id = Id, BatchId = BatchId, CurrentWarehouseId = WarehouseId, GoodsReceiptId = ReceiptId, RootLabelId = Id, QrCode = "TEM-001000", Quantity = 4, Status = "Available", BlobUrl = "blob/original", Version = 2, GeneratedAt = Now.AddDays(-1), UpdatedAt = Now.AddHours(-1) });
    }
    internal Task<QrLabelResult> Generate(GenerateQrLabelData? data = null, string key = " generate-01 ") => Service.GenerateAsync(data ?? new(BatchId, 2, " blob/new "), key, Actor, SystemRoles.WarehouseKeeper, Token);
    internal Task<QrLabelResult> Split(decimal quantity = 1, int version = 2) => Service.SplitAsync(" tem-001000 ", new(quantity, version), " split-01 ", Actor, SystemRoles.WarehouseKeeper, Token);
    internal Task<QrLabelResult> Scan(ScanQrLabelData? data = null, string key = " inspect-01 ") => Service.ScanAsync(" tem-001000 ", data ?? new(" Inspect ", WarehouseId, null, " REF01 ", " inspected ", 2), key, Actor, SystemRoles.WarehouseKeeper, Token);
    internal async Task Error(Func<Task> action, string code, string message)
    { var error = await Assert.ThrowsAsync<QrLabelOperationException>(action); Assert.Equal(code, error.Code); Assert.Equal(message, error.Message); NoWrites(); }
    internal void NoWrites()
    { Assert.Equal(0, Store.Saves); Assert.Empty(Store.AddedLabels); Assert.Empty(Store.AddedEvents); Tokens(); }
    internal void Tokens() => Assert.All(Store.Calls, c => Assert.Equal(Token, c.Token));
    internal QrLabelEvent Existing(string key, string type, string? reference = null, decimal? quantity = null)
    {
        var row = new QrLabelEvent { Id = Guid.Parse("ba000000-0000-0000-0000-000000000010"), BatchQrLabelId = Id, WarehouseId = WarehouseId, PerformedByUserId = Actor, OperationKey = key, EventType = type, FromStatus = "Available", ToStatus = Row.Status, Quantity = quantity ?? Row.Quantity, ReferenceCode = reference, OccurredAt = Now.AddMinutes(-30) }; Store.Events.Add(row); return row;
    }
    internal void Detail(QrLabelResult result, decimal quantity = 4, string status = "Available", int version = 2)
    {
        Assert.Equal(Id, result.Id); Assert.Equal("TEM-001000", result.QrCode); Assert.Equal("TEM-001000", result.QrPayload); Assert.Equal(BatchId, result.BatchId); Assert.Equal("B01", result.BatchCode); Assert.Equal(WarehouseId, result.WarehouseId); Assert.Equal("WH-01", result.WarehouseCode); Assert.Equal(ProductId, result.ProductId); Assert.Equal("SKU01", result.Sku); Assert.Equal("Milk", result.ProductName);
        Assert.Equal(new DateOnly(2027, 1, 1), result.ProductionDate); Assert.Equal(new DateOnly(2027, 2, 1), result.ExpirationDate); Assert.Equal(ReceiptId, result.GoodsReceiptId); Assert.Equal("RCPT01", result.ReceiptCode); Assert.Equal(quantity, result.Quantity); Assert.Equal(status, result.Status); Assert.Equal(version, result.Version); Assert.Null(result.ParentLabelId); Assert.Null(result.ParentQrCode); Assert.Equal(Id, result.RootLabelId); Assert.Equal("TEM-001000", result.RootQrCode); Assert.Equal("blob/original", result.BlobUrl); Assert.Equal(Now.AddDays(-1), result.GeneratedAt); Assert.Null(result.CurrentPalletCode); Assert.Null(result.OriginalPalletCode); Tokens();
    }
    public void Dispose() => cancellation.Dispose();
    private sealed class Clock : TimeProvider { public override DateTimeOffset GetUtcNow() => Now; }
}

internal sealed class QrCaseRenderer : IQrCodeRenderer
{
    internal List<string> Payloads { get; } = [];
    internal Exception? Failure;
    public string RenderSvg(string payload) { Payloads.Add(payload); if (Failure is not null) throw Failure; return "<svg data-test=\"qr\"></svg>"; }
    public byte[] RenderPng(string payload, int pixelsPerModule = 10) => throw new InvalidOperationException("Application printable labels use SVG.");
}

internal sealed class QrCaseStore : IQrLabelStore
{
    internal Batch? Batch;
    internal InventoryBalance? Balance;
    internal Warehouse Warehouse = null!;
    internal Product Product = null!;
    internal bool Accessible = true;
    internal List<BatchQrLabel> Labels { get; } = [];
    internal List<BatchQrLabel> AddedLabels { get; } = [];
    internal List<QrLabelEvent> Events { get; } = [];
    internal List<QrLabelEvent> AddedEvents { get; } = [];
    internal HashSet<Guid> IssuedLabels { get; } = [];
    internal List<(string Method, object? Argument, CancellationToken Token)> Calls { get; } = [];
    internal string? FailingMethod;
    internal Exception? Failure;
    internal int Saves;
    private int nextCode = 1001;
    private void Call(string method, object? arg, CancellationToken ct)
    { Calls.Add((method, arg, ct)); if (method == FailingMethod) throw Failure ?? new IOException("QR store failed"); }
    private QrLabelView? View(BatchQrLabel? label)
    {
        if (label is null || Batch?.Id != label.BatchId || label.CurrentWarehouseId != Warehouse.Id) return null;
        return new(label, Batch, Warehouse, Product, Labels.SingleOrDefault(l => l.Id == label.ParentLabelId)?.QrCode,
            Labels.SingleOrDefault(l => l.Id == label.RootLabelId)?.QrCode ?? label.QrCode, label.GoodsReceiptId == QrFixture.ReceiptId ? "RCPT01" : null);
    }
    public Task<bool> CanAccessWarehouseAsync(Guid actor, string role, Guid warehouse, CancellationToken ct)
    { Call(nameof(CanAccessWarehouseAsync), (actor, role, warehouse), ct); return Task.FromResult(role is SystemRoles.Admin or SystemRoles.Operator || Accessible && warehouse == Warehouse.Id); }
    public Task<QrLabelView?> FindByCodeAsync(string code, CancellationToken ct)
    { Call(nameof(FindByCodeAsync), code, ct); return Task.FromResult(View(Labels.SingleOrDefault(l => l.QrCode == code))); }
    public Task<BatchQrLabel?> FindForUpdateAsync(string code, CancellationToken ct)
    { Call(nameof(FindForUpdateAsync), code, ct); return Task.FromResult(Labels.SingleOrDefault(l => l.QrCode == code)); }
    public Task<QrLabelView?> FindByIdAsync(Guid id, CancellationToken ct)
    { Call(nameof(FindByIdAsync), id, ct); return Task.FromResult(View(Labels.SingleOrDefault(l => l.Id == id))); }
    public Task<IReadOnlyCollection<QrLabelView>> ListAsync(Guid actor, string role, Guid? warehouse, Guid? batch, CancellationToken ct)
    { Call(nameof(ListAsync), (actor, role, warehouse, batch), ct); return Task.FromResult<IReadOnlyCollection<QrLabelView>>(Labels.Where(l => (!warehouse.HasValue || l.CurrentWarehouseId == warehouse) && (!batch.HasValue || l.BatchId == batch) && (role is SystemRoles.Admin or SystemRoles.Operator || Accessible)).OrderBy(l => l.QrCode).Select(View).OfType<QrLabelView>().ToArray()); }
    public Task<IReadOnlyCollection<QrLabelView>> ListLineageAsync(Guid root, CancellationToken ct)
    { Call(nameof(ListLineageAsync), root, ct); return Task.FromResult<IReadOnlyCollection<QrLabelView>>(Labels.Where(l => l.Id == root || l.RootLabelId == root).OrderBy(l => l.GeneratedAt).ThenBy(l => l.QrCode).Select(View).OfType<QrLabelView>().ToArray()); }
    public Task<IReadOnlyCollection<QrLabelEventView>> ListEventsAsync(Guid root, CancellationToken ct)
    { Call(nameof(ListEventsAsync), root, ct); var ids = Labels.Where(l => l.Id == root || l.RootLabelId == root).Select(l => l.Id).ToHashSet(); return Task.FromResult<IReadOnlyCollection<QrLabelEventView>>(Events.Where(e => ids.Contains(e.BatchQrLabelId)).OrderByDescending(e => e.OccurredAt).Select(e => new QrLabelEventView(e, Warehouse.Code)).ToArray()); }
    public Task<QrLabelEvent?> FindEventAsync(string key, CancellationToken ct)
    { Call(nameof(FindEventAsync), key, ct); return Task.FromResult(Events.SingleOrDefault(e => e.OperationKey == key)); }
    public Task<QrLabelEvent?> FindLatestEventAsync(Guid id, CancellationToken ct) => throw new InvalidOperationException("Current Application QR methods do not use latest-event lookup.");
    public Task<Batch?> FindBatchAsync(Guid id, CancellationToken ct)
    { Call(nameof(FindBatchAsync), id, ct); return Task.FromResult(Batch?.Id == id ? Batch : null); }
    public Task<Guid?> FindGoodsReceiptIdForBatchAsync(Guid id, CancellationToken ct)
    { Call(nameof(FindGoodsReceiptIdForBatchAsync), id, ct); return Task.FromResult<Guid?>(Batch?.Id == id && Batch.GoodsReceiptLineId.HasValue ? QrFixture.ReceiptId : null); }
    public Task<InventoryBalance?> FindBalanceAsync(Guid id, CancellationToken ct)
    { Call(nameof(FindBalanceAsync), id, ct); return Task.FromResult(Balance?.BatchId == id ? Balance : null); }
    public Task<decimal> SumActiveQuantityAsync(Guid id, CancellationToken ct)
    { Call(nameof(SumActiveQuantityAsync), id, ct); return Task.FromResult(Labels.Where(l => l.BatchId == id && (l.Status == "Available" || l.Status == "Picked" && !IssuedLabels.Contains(l.Id))).Sum(l => l.Quantity)); }
    public Task<string> NextQrCodeAsync(CancellationToken ct)
    { Call(nameof(NextQrCodeAsync), null, ct); return Task.FromResult($"TEM-{nextCode++:000000}"); }
    public void AddLabel(BatchQrLabel label) { Labels.Add(label); AddedLabels.Add(label); }
    public void AddEvent(QrLabelEvent item) { Events.Add(item); AddedEvents.Add(item); }
    public Task SaveChangesAsync(CancellationToken ct) { Call(nameof(SaveChangesAsync), null, ct); Saves++; return Task.CompletedTask; }
}
