using System.Text.Json;
using FSCM.Application.Features.Inventory;
using FSCM.Application.Features.InventoryLocks;
using FSCM.Domain.Entities;

namespace FSCM.UnitTests.Inventory;

internal sealed class ExpirySweepFixture : IDisposable
{
    // UTC date is Jan 10, Vietnam date is Jan 11. No system clock is consulted.
    internal static readonly DateTimeOffset Now = new(2027, 1, 10, 17, 0, 0, TimeSpan.Zero);
    internal static readonly Guid BatchId = Guid.Parse("d1000000-0000-0000-0000-000000000001");
    internal static readonly Guid WarehouseId = Guid.Parse("d2000000-0000-0000-0000-000000000001");
    internal static readonly Guid ProductId = Guid.Parse("d3000000-0000-0000-0000-000000000001");
    internal Batch Batch { get; } = new() { Id = BatchId, WarehouseId = WarehouseId, ProductId = ProductId,
        BatchCode = "B-EXPIRY", Quantity = 10m, ProductionDate = new(2027, 1, 1), ExpirationDate = new(2027, 1, 10),
        ExpiryStatus = BatchExpiryStatuses.Valid, Version = 5, CreatedAt = Now.AddDays(-10), UpdatedAt = Now.AddDays(-1) };
    internal SweepRecordingStore Store { get; } = new();
    private readonly CancellationTokenSource cancellation = new();
    internal CancellationToken Token => cancellation.Token;
    internal InventoryExpirySweepService Service => new(Store, new Clock());
    internal ExpirySweepFixture() => Store.Candidates = [new(Batch, 24, 10m, 0m, 0m)];
    internal Task<ExpirySweepResult> Run() => Service.RunAsync(Token);
    internal void Cancel() => cancellation.Cancel();
    internal void Completed(int scanned, int changed, int expired)
    {
        var run = Assert.Single(Store.Runs); Assert.NotEqual(Guid.Empty, run.Id);
        Assert.Equal(new DateOnly(2027, 1, 11), run.BusinessDate); Assert.Equal(ExpirySweepStatuses.Completed, run.Status);
        Assert.Equal((scanned, changed, expired), (run.BatchesScanned, run.StatusesUpdated, run.BatchesExpired));
        Assert.Equal(Now, run.StartedAt); Assert.Equal(Now, run.CompletedAt); Assert.Null(run.Error);
        Assert.Equal(new[] { ExpirySweepStatuses.Running, ExpirySweepStatuses.Completed }, Store.SaveStatuses);
        Assert.Equal(Token, Assert.Single(Store.ListTokens)); Assert.Empty(Store.FailedCalls); Tokens();
    }
    internal void Updated(string status)
    { Assert.Equal(status, Batch.ExpiryStatus); Assert.Equal(6, Batch.Version); Assert.Equal(Now, Batch.UpdatedAt); }
    internal void Event()
    {
        var message = Assert.Single(Store.Outbox); Assert.Equal(BatchId, message.Id); Assert.Equal(BatchId, message.AggregateId);
        Assert.Equal(InventoryOutboxEventTypes.BatchExpired, message.EventType); Assert.Equal(OutboxAggregateTypes.Batch, message.AggregateType);
        Assert.Equal(OutboxMessageStatuses.Pending, message.Status); Assert.Equal(0, message.RetryCount); Assert.Equal(Now, message.CreatedAt);
        Assert.Null(message.ProcessedAt); Assert.Null(message.LastError);
        using var json = JsonDocument.Parse(message.Payload);
        Assert.Equal(BatchId, json.RootElement.GetProperty("BatchId").GetGuid()); Assert.Equal("B-EXPIRY", json.RootElement.GetProperty("BatchCode").GetString());
        Assert.Equal(WarehouseId, json.RootElement.GetProperty("WarehouseId").GetGuid()); Assert.Equal(ProductId, json.RootElement.GetProperty("ProductId").GetGuid());
        Assert.Equal("2027-01-10", json.RootElement.GetProperty("ExpirationDate").GetString()); Assert.Equal(10m, json.RootElement.GetProperty("Quantity").GetDecimal());
        Assert.Equal(Now, json.RootElement.GetProperty("DetectedAt").GetDateTimeOffset());
    }
    internal void Locked(decimal quantity, bool resolution)
    {
        var item = Assert.Single(Store.Locks); Assert.NotEqual(Guid.Empty, item.Id);
        Assert.Equal(BatchId, item.BatchId); Assert.Equal(WarehouseId, item.WarehouseId); Assert.Equal(ProductId, item.ProductId);
        Assert.Equal(quantity, item.LockedQuantity); Assert.Equal(resolution, item.RequiresResolution);
        Assert.Equal(InventoryLockStatuses.Active, item.Status); Assert.Equal(InventoryLockReasons.Expired, item.Reason);
        Assert.Null(item.LockedByUserId); Assert.Equal("Khóa tự động do hết hạn (date tracker)", item.Note);
        Assert.Equal(0, item.Version); Assert.Equal(Now, item.CreatedAt); Assert.Equal(Now, item.UpdatedAt);
    }
    internal void Failed(string error)
    {
        var run = Assert.Single(Store.Runs); var call = Assert.Single(Store.FailedCalls); Assert.Same(run, call.Run); Assert.Equal(Token, call.Token);
        Assert.Equal(ExpirySweepStatuses.Failed, run.Status); Assert.Equal(error, run.Error); Assert.Equal(Now, run.CompletedAt);
        Assert.Equal(new DateOnly(2027, 1, 11), run.BusinessDate); Assert.Equal(Now, run.StartedAt); Tokens();
    }
    internal void Tokens()
    {
        Assert.All(Store.SaveTokens, token => Assert.Equal(Token, token));
        Assert.All(Store.ListTokens, token => Assert.Equal(Token, token));
    }
    public void Dispose() => cancellation.Dispose();
    private sealed class Clock : TimeProvider { public override DateTimeOffset GetUtcNow() => Now; }
}

internal sealed class SweepRecordingStore : IBatchExpiryStore
{
    internal IReadOnlyCollection<BatchExpiryCandidate> Candidates { get; set; } = [];
    internal List<ExpirySweepRun> Runs { get; } = [];
    internal List<OutboxMessage> Outbox { get; } = [];
    internal List<InventoryLock> Locks { get; } = [];
    internal List<CancellationToken> ListTokens { get; } = [];
    internal List<CancellationToken> SaveTokens { get; } = [];
    internal List<string> SaveStatuses { get; } = [];
    internal List<(ExpirySweepRun Run, CancellationToken Token)> FailedCalls { get; } = [];
    internal Exception? ListFailure { get; set; }
    internal Exception? SaveFailure { get; set; }
    internal int FailSaveAt { get; set; } = 2;
    internal Action? BeforeList { get; set; }
    public Task<IReadOnlyCollection<BatchExpiryCandidate>> ListBatchesForExpirySweepAsync(CancellationToken cancellationToken)
    { ListTokens.Add(cancellationToken); BeforeList?.Invoke(); if (ListFailure is not null) throw ListFailure; return Task.FromResult(Candidates); }
    public void AddSweepRun(ExpirySweepRun run) => Runs.Add(run);
    public void AddOutboxMessage(OutboxMessage message) => Outbox.Add(message);
    public void AddInventoryLock(InventoryLock inventoryLock) => Locks.Add(inventoryLock);
    public Task SaveChangesAsync(CancellationToken cancellationToken)
    {
        SaveTokens.Add(cancellationToken); SaveStatuses.Add(Assert.Single(Runs).Status);
        if (SaveFailure is not null && SaveTokens.Count == FailSaveAt) throw SaveFailure;
        return Task.CompletedTask;
    }
    public Task SaveFailedSweepAsync(ExpirySweepRun run, CancellationToken cancellationToken)
    {
        // Records the required cleanup/persist-failure boundary. Attempted writes stay
        // visible in this spy; no database commit or relational rollback is simulated.
        FailedCalls.Add((run, cancellationToken)); return Task.CompletedTask;
    }
}
