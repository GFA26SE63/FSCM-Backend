using FSCM.Application.Features.InventoryLocks;
using FSCM.Domain.Authorization;
using FSCM.Domain.Entities;

namespace FSCM.UnitTests.InventoryLocks;

internal sealed class LockFixture : IDisposable
{
    internal static readonly DateTimeOffset Now = new(2027, 1, 11, 3, 0, 0, TimeSpan.Zero);
    internal static readonly Guid Actor = Guid.Parse("a1000000-0000-0000-0000-000000000001");
    internal static readonly Guid BatchId = Guid.Parse("a2000000-0000-0000-0000-000000000001");
    internal static readonly Guid WarehouseId = Guid.Parse("a3000000-0000-0000-0000-000000000001");
    internal static readonly Guid ProductId = Guid.Parse("a4000000-0000-0000-0000-000000000001");
    internal static readonly Guid LockId = Guid.Parse("a5000000-0000-0000-0000-000000000001");
    internal const string Role = SystemRoles.WarehouseKeeper;
    private readonly CancellationTokenSource cancellation = new();
    internal CancellationToken Token => cancellation.Token;
    internal LockStore Store { get; } = new();
    internal RecoverySpy Recovery { get; }
    internal InventoryLockService Service => new(Store, new Clock(), recovery: Recovery);
    internal LockFixture()
    {
        Store.Context = new(new Batch { Id = BatchId, WarehouseId = WarehouseId, ProductId = ProductId,
            BatchCode = "B-001", Quantity = 30m, Version = 5, UpdatedAt = Now.AddDays(-1) },
            "WH-001", "SKU-001", 30m, 15m, 5m);
        Recovery = new(Store);
    }
    internal InventoryLock Seed(string status = "Active")
    {
        var hold = new InventoryLock { Id = LockId, BatchId = BatchId, WarehouseId = WarehouseId,
            ProductId = ProductId, LockedQuantity = 1m, Reason = "Damaged", Status = status,
            Note = "Original note", LockedByUserId = Actor, Version = 2,
            CreatedAt = Now.AddDays(-1), UpdatedAt = Now.AddDays(-1) };
        Store.Locks.Add(hold); return hold;
    }
    internal static BatchQrLabel Label(string status = "Available") => new() {
        Id = Guid.Parse("a6000000-0000-0000-0000-000000000001"), BatchId = BatchId,
        CurrentWarehouseId = WarehouseId, QrCode = "CID-001", Quantity = 1m,
        Status = status, Version = 4, GeneratedAt = Now.AddDays(-1), UpdatedAt = Now.AddDays(-1) };
    internal Task<InventoryLockResult> Create(CreateInventoryLockData? data = null) => Service.CreateAsync(
        Actor, Role, data ?? new(BatchId, 5m, "Damaged", "  Note  "), Token);
    internal Task<InventoryLockResult> Release(ReleaseInventoryLockData? data = null) =>
        Service.ReleaseAsync(LockId, Actor, Role, data ?? new(2, "  Released note  "), Token);
    internal Task<InventoryLockResult> Get() => Service.GetAsync(LockId, Actor, Role, Token);
    internal Task<IReadOnlyCollection<InventoryLockResult>> List(string? status = null,
        Guid? warehouse = null, Guid? batch = null) => Service.ListAsync(Actor, Role, warehouse, batch, status, Token);
    internal async Task Error(Func<Task> act, string code, string message)
    {
        var error = await Assert.ThrowsAsync<InventoryLockOperationException>(act);
        Assert.Equal(code, error.Code); Assert.Equal(message, error.Message); NoWrites();
    }
    internal void NoWrites()
    {
        Assert.Empty(Store.Added); Assert.Empty(Store.Events); Assert.Equal(0, Store.Saves);
        Assert.Empty(Recovery.Calls); Tokens();
    }
    internal void Tokens() => Assert.All(Store.Calls, c => Assert.Equal(Token, c.Token));
    internal void Created(InventoryLockResult result, decimal quantity, bool resolution,
        string? note = "Note", string? target = null)
    {
        var hold = Assert.Single(Store.Added); Assert.NotEqual(Guid.Empty, hold.Id);
        Assert.Equal(quantity, hold.LockedQuantity); Assert.Equal("Active", hold.Status); Assert.Equal("Damaged", hold.Reason);
        Assert.Equal(BatchId, hold.BatchId); Assert.Equal(WarehouseId, hold.WarehouseId); Assert.Equal(ProductId, hold.ProductId);
        Assert.Equal(Actor, hold.LockedByUserId); Assert.Null(hold.ReleasedByUserId); Assert.Null(hold.ReleasedAt);
        Assert.Equal(resolution, hold.RequiresResolution); Assert.Equal(note, hold.Note); Assert.Equal(target, hold.TargetCode);
        Assert.Null(hold.PalletId); Assert.Null(hold.PalletLockGroupId); Assert.Equal(0, hold.Version);
        Assert.Equal(Now, hold.CreatedAt); Assert.Equal(Now, hold.UpdatedAt); Assert.Equal(1, Store.Saves);
        Projected(result, hold); Assert.Equal(30m, Store.Context!.PhysicalQuantity); Assert.Equal(15m, Store.Context.ReservedQuantity);
        Assert.Equal(5m, Store.Context.ActiveLockedQuantity); Assert.Equal(5, Store.Context.Batch.Version);
        if (resolution) Assert.Equal((hold.Id, Actor, Role, Token, 1), Assert.Single(Recovery.Calls));
        else Assert.Empty(Recovery.Calls);
        Tokens();
    }
    internal void Released(InventoryLockResult result, InventoryLock hold, string note = "Released note")
    {
        Assert.Equal("Released", hold.Status); Assert.Equal(Actor, hold.ReleasedByUserId); Assert.Equal(Now, hold.ReleasedAt);
        Assert.Equal(Now, hold.UpdatedAt); Assert.Equal(3, hold.Version); Assert.Equal(note, hold.Note);
        Assert.Equal(1m, hold.LockedQuantity); Assert.Equal("Damaged", hold.Reason);
        Assert.Equal(Now.AddDays(-1), hold.CreatedAt); Assert.Equal(1, Store.Saves);
        Assert.Empty(Store.Added); Assert.Empty(Recovery.Calls); Projected(result, hold); Tokens();
    }
    internal static void Projected(InventoryLockResult result, InventoryLock hold)
    {
        Assert.Equal(new InventoryLockResult(hold.Id, hold.BatchId, "B-001", hold.WarehouseId, "WH-001",
            hold.ProductId, "SKU-001", hold.LockedQuantity, hold.Status, hold.Reason, hold.RequiresResolution,
            hold.LockedByUserId, hold.ReleasedByUserId, hold.ReleasedAt, hold.Note, hold.Version,
            hold.CreatedAt, hold.UpdatedAt, hold.TargetCode, hold.PalletId), result);
    }
    internal void LabelChanged(BatchQrLabel label, Guid lockId, string from, string to)
    {
        Assert.Equal(to, label.Status); Assert.Equal(5, label.Version); Assert.Equal(Now, label.UpdatedAt);
        var movement = Assert.Single(Store.Events); Assert.NotEqual(Guid.Empty, movement.Id);
        Assert.Equal(label.Id, movement.BatchQrLabelId); Assert.Equal(WarehouseId, movement.WarehouseId);
        Assert.Equal(Actor, movement.PerformedByUserId); Assert.Equal(1m, movement.Quantity);
        Assert.Equal(from, movement.FromStatus); Assert.Equal(to, movement.ToStatus); Assert.Equal(Now, movement.OccurredAt);
        var action = to == "Available" ? "InventoryUnlocked" : "InventoryLocked";
        Assert.Equal(action, movement.EventType); Assert.Equal($"{action}:{lockId:N}:{label.Id:N}", movement.OperationKey);
    }
    public void Dispose() => cancellation.Dispose();
    private sealed class Clock : TimeProvider { public override DateTimeOffset GetUtcNow() => Now; }
}

internal sealed class LockStore : IInventoryLockStore
{
    internal BatchLockContext? Context { get; set; }
    internal bool CanAccess { get; set; } = true;
    internal Exception? ReadFailure { get; set; }
    internal Exception? AccessFailure { get; set; }
    internal Exception? ListFailure { get; set; }
    internal InventoryLockTarget? Target { get; set; }
    internal BatchQrLabel[] LockedLabels { get; set; } = [];
    internal List<InventoryLock> Locks { get; } = [];
    internal List<InventoryLock> Added { get; } = [];
    internal List<QrLabelEvent> Events { get; } = [];
    internal List<(string Method, object? Argument, CancellationToken Token)> Calls { get; } = [];
    internal int Saves { get; private set; }
    public Task<bool> CanAccessWarehouseAsync(Guid user, string role, Guid warehouse, CancellationToken ct)
    { Calls.Add((nameof(CanAccessWarehouseAsync), (user, role, warehouse), ct)); if (AccessFailure is not null) throw AccessFailure; return Task.FromResult(CanAccess); }
    public Task<BatchLockContext?> FindBatchContextAsync(Guid id, CancellationToken ct)
    { Calls.Add((nameof(FindBatchContextAsync), id, ct)); return Task.FromResult(Context?.Batch.Id == id ? Context : null); }
    public Task<InventoryLock?> FindForUpdateAsync(Guid id, CancellationToken ct)
    { Calls.Add((nameof(FindForUpdateAsync), id, ct)); return Task.FromResult(Locks.SingleOrDefault(x => x.Id == id)); }
    public Task<InventoryLockTarget?> FindTargetAsync(Guid warehouse, Guid batch, string code, bool pallet, CancellationToken ct)
    { Calls.Add((nameof(FindTargetAsync), (warehouse, batch, code, pallet), ct)); return Task.FromResult(Target); }
    public Task<InventoryLock[]> FindActiveGroupAsync(Guid groupId, CancellationToken ct) =>
        throw new InvalidOperationException("Legacy pallet groups must be arranged explicitly.");
    public Task<BatchQrLabel[]> FindLockedLabelsAsync(Guid id, CancellationToken ct)
    { Calls.Add((nameof(FindLockedLabelsAsync), id, ct)); return Task.FromResult(LockedLabels); }
    public void AddLabelEvent(QrLabelEvent movement) => Events.Add(movement);
    public Task<InventoryLockView?> FindAsync(Guid id, CancellationToken ct)
    { Calls.Add((nameof(FindAsync), id, ct)); if (ReadFailure is not null) throw ReadFailure; var hold = Locks.SingleOrDefault(x => x.Id == id); return Task.FromResult(hold is null ? null : new InventoryLockView(hold, "B-001", "WH-001", "SKU-001")); }
    public Task<IReadOnlyCollection<InventoryLockView>> ListAsync(Guid actor, string role, Guid? warehouse,
        Guid? batch, string? status, CancellationToken ct)
    {
        Calls.Add((nameof(ListAsync), (actor, role, warehouse, batch, status), ct)); if (ListFailure is not null) throw ListFailure;
        return Task.FromResult<IReadOnlyCollection<InventoryLockView>>(Locks.Where(x =>
            (!warehouse.HasValue || x.WarehouseId == warehouse) && (!batch.HasValue || x.BatchId == batch)
            && (status is null || x.Status == status)).Select(x => new InventoryLockView(x, "B-001", "WH-001", "SKU-001")).ToArray());
    }
    public void Add(InventoryLock hold) { Added.Add(hold); Locks.Add(hold); }
    public Task SaveChangesAsync(CancellationToken ct)
    { Calls.Add((nameof(SaveChangesAsync), null, ct)); Saves++; return Task.CompletedTask; }
}

internal sealed class RecoverySpy(LockStore store) : IInventoryAllocationRecovery
{
    internal List<(Guid, Guid, string, CancellationToken, int)> Calls { get; } = [];
    public Task<IReadOnlyList<AllocationRecoveryResult>> RecoverAsync(Guid id, Guid actor, string role, CancellationToken ct)
    { Calls.Add((id, actor, role, ct, store.Saves)); return Task.FromResult<IReadOnlyList<AllocationRecoveryResult>>([]); }
    public Task<IReadOnlyList<AllocationRecoveryResult>> ListAsync(Guid id, Guid actor, string role, CancellationToken ct) =>
        throw new InvalidOperationException("Creating a lock must not read recovery history.");
    public Task SettleCollectedSurplusAsync(Guid id, CancellationToken ct) =>
        throw new InvalidOperationException("Creating a lock must not settle receivables.");
}
