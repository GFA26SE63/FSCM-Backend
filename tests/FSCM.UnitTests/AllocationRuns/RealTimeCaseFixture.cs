using System.Text.Json;
using FSCM.Application.Features.AllocationRuns;
using FSCM.Application.Features.ShelfLifeDiscounts;
using FSCM.Domain.Entities;
using AllocationEntity = FSCM.Domain.Entities.Allocation;
namespace FSCM.UnitTests.AllocationRuns;

internal sealed class RealTimeCaseFixture : IDisposable
{
    internal static readonly Guid OrderId = Guid.Parse("ca100000-0000-0000-0000-000000000001");
    internal static readonly Guid Actor = Guid.Parse("ca100000-0000-0000-0000-000000000002");
    internal static readonly Guid Product = Guid.Parse("ca100000-0000-0000-0000-000000000003");
    internal static readonly Guid LineId = Guid.Parse("ca100000-0000-0000-0000-000000000004");
    internal static readonly DateTimeOffset At = new(2027, 1, 11, 3, 0, 0, TimeSpan.Zero);
    internal readonly CancellationTokenSource Cancellation = new();
    internal CancellationToken Token => Cancellation.Token;
    internal RealTimeCaseStore Store { get; } = new();
    internal GuardPolicy Policy { get; } = new(new DeliveryGuardStore());
    internal RealTimeAllocationService Service => new(Store, new AllocationPricingService(new ShelfLifeDiscountService(new AllocationPricingGuardTests.UnusedPricingDiscountStore(), new Clock())), new Clock(), Policy);
    internal SalesOrder Order { get; } = new() { Id = OrderId, OrderCode = "DH-0000000001", RetailerId = Guid.Parse("ca100000-0000-0000-0000-000000000005"), CreatedByUserId = Actor, ServerReceivedAt = At.AddHours(-1), Status = "Allocating", Version = 4, UpdatedAt = At.AddMinutes(-1) };
    internal RealTimeCaseFixture()
    { Store.Context = new(Order, [new SalesOrderLine { Id = LineId, SalesOrderId = OrderId, ProductId = Product, SkuSnapshot = "SKU001", LineNumber = 1, OrderedQuantity = 2, MlorSourceScope = "ProductDefault", MlorMinimumLifeRatio = .2m }], null, [], 1); }
    internal Task Allocate() => Service.AllocateAsync(OrderId, Actor, Token);
    internal void Shortage(int transactions = 1, int clears = 1, int excluded = 0)
    {
        Assert.Equal("OutOfStock", Order.Status); Assert.Equal(5, Order.Version); Assert.Equal(At, Order.UpdatedAt);
        var run = Assert.Single(Store.Runs); Assert.NotEqual(Guid.Empty, run.Id); Assert.Equal(OrderId, run.SalesOrderId); Assert.Equal("ALT-DH-0000000001-01", run.RunCode); Assert.Equal(1, run.AttemptNumber); Assert.Null(run.BatchCutoffAt); Assert.Equal("OutOfStock", run.Status); Assert.Equal("Không có tồn kho khả dụng cho SKU001", run.FailureReason); Assert.Equal(At, run.StartedAt); Assert.Equal(At, run.CompletedAt); Assert.Equal(At, run.CreatedAt); Assert.Equal(At, run.UpdatedAt); Assert.Equal(1, run.Version);
        using var json = JsonDocument.Parse(run.AlgorithmSettings); var root = json.RootElement; var weights = root.GetProperty("weights");
        Assert.Equal(.5m, weights.GetProperty("shelfLife").GetDecimal()); Assert.Equal(.3m, weights.GetProperty("distance").GetDecimal()); Assert.Equal(.2m, weights.GetProperty("coverage").GetDecimal()); Assert.Equal(20000m, weights.GetProperty("maximumDistanceMeters").GetDecimal());
        var lines = root.GetProperty("lines"); Assert.Equal(1, lines.GetArrayLength()); var line = lines[0]; Assert.Equal(LineId, line.GetProperty("lineId").GetGuid()); Assert.Equal("SKU001", line.GetProperty("sku").GetString()); Assert.Equal(2m, line.GetProperty("orderedQuantity").GetDecimal()); Assert.Equal(2m, line.GetProperty("shortageQuantity").GetDecimal()); Assert.Equal("ProductDefault", line.GetProperty("mlorSource").GetString()); Assert.Equal(.2m, line.GetProperty("mlorRatio").GetDecimal());
        Assert.Equal(0, line.GetProperty("filters").GetArrayLength()); Assert.Equal(0, line.GetProperty("scores").GetArrayLength()); Assert.Equal(excluded, line.GetProperty("excluded").GetArrayLength()); Assert.Equal(JsonValueKind.Null, line.GetProperty("totalShelfLifeHours").ValueKind); Assert.Equal(JsonValueKind.Null, line.GetProperty("requiredShelfLifeHours").ValueKind); Assert.Equal(JsonValueKind.Null, line.GetProperty("minimumLifeHours").ValueKind); Assert.Equal(JsonValueKind.Null, line.GetProperty("deliveryDeadline").ValueKind);
        Assert.Equal(0, root.GetProperty("allocations").GetArrayLength()); Assert.Equal(JsonValueKind.Null, root.GetProperty("queuedAt").ValueKind); Assert.False(root.GetProperty("lockedPricing").GetBoolean());
        var history = Assert.Single(Store.Histories); Assert.NotEqual(Guid.Empty, history.Id); Assert.Equal(OrderId, history.SalesOrderId); Assert.Equal("Allocating", history.FromStatus); Assert.Equal("OutOfStock", history.ToStatus); Assert.Equal(Actor, history.ChangedByUserId); Assert.Equal("Không có tồn kho khả dụng cho SKU001", history.Reason); Assert.Equal(At, history.ChangedAt);
        Assert.Equal(transactions, Store.Trace.Count(x => x == "Transaction")); Assert.Equal(clears, Store.Trace.Count(x => x == "Clear")); Assert.Equal(1, Store.Trace.Count(x => x == "Save")); Assert.Empty(Store.Failures); Assert.Equal(Token, Assert.Single(Policy.WeightCalls)); Assert.Empty(Policy.CandidateCalls); Tokens();
    }
    internal void Marked(string status, string reason)
    {
        Assert.Equal((OrderId, Actor, status, reason, At, Token, (DateTimeOffset?)null), Assert.Single(Store.Failures));
        Assert.Empty(Store.Runs); Assert.Empty(Store.Histories); Assert.DoesNotContain("Save", Store.Trace); Assert.Empty(Policy.WeightCalls); Tokens();
    }
    internal void Skipped()
    { Assert.Equal(new[] { "Transaction", "Load", "Clear" }, Store.Trace); Assert.Empty(Store.Runs); Assert.Empty(Store.Histories); Assert.Empty(Store.Failures); Assert.Empty(Policy.WeightCalls); Assert.Equal(4, Order.Version); Assert.Equal(At.AddMinutes(-1), Order.UpdatedAt); Tokens(); }
    internal void Tokens() => Assert.All(Store.Tokens, token => Assert.Equal(Token, token));
    public void Dispose() => Cancellation.Dispose();
    private sealed class Clock : TimeProvider { public override DateTimeOffset GetUtcNow() => At; }
}

internal sealed class RealTimeCaseStore : IRealTimeAllocationStore
{
    internal RealTimeAllocationContext? Context;
    internal List<string> Trace { get; } = [];
    internal List<CancellationToken> Tokens { get; } = [];
    internal Queue<Exception> TransactionFailures { get; } = new();
    internal Exception? MarkFailure;
    internal List<AllocationRun> Runs { get; } = [];
    internal List<OrderStatusHistory> Histories { get; } = [];
    internal List<(Guid Order, Guid Actor, string Status, string Reason, DateTimeOffset At, CancellationToken Token, DateTimeOffset? Cutoff)> Failures { get; } = [];
    public async Task ExecuteInTransactionAsync(Func<CancellationToken, Task> operation, CancellationToken ct)
    { Trace.Add("Transaction"); Tokens.Add(ct); ct.ThrowIfCancellationRequested(); if (TransactionFailures.TryDequeue(out var error)) throw error; await operation(ct); }
    public Task<RealTimeAllocationContext?> LoadForUpdateAsync(Guid id, CancellationToken ct)
    { Assert.Equal(RealTimeCaseFixture.OrderId, id); Trace.Add("Load"); Tokens.Add(ct); return Task.FromResult(Context); }
    public void ClearTracking() => Trace.Add("Clear");
    public void AddRun(AllocationRun run) { Trace.Add("AddRun"); Runs.Add(run); }
    public void AddHistory(OrderStatusHistory row) { Trace.Add("History"); Histories.Add(row); }
    public Task SaveChangesAsync(CancellationToken ct) { Trace.Add("Save"); Tokens.Add(ct); return Task.CompletedTask; }
    public Task MarkFailedAsync(Guid id, Guid actor, string status, string reason, DateTimeOffset now, CancellationToken ct, DateTimeOffset? cutoff = null)
    { Trace.Add("MarkFailed"); Tokens.Add(ct); Failures.Add((id, actor, status, reason, now, ct, cutoff)); if (MarkFailure is not null) throw MarkFailure; return Task.CompletedTask; }
    public Task<(string OrderCode, string Status)> ReadOrderStateAsync(Guid id, CancellationToken ct) => throw new InvalidOperationException("Notifications are not configured for this unit.");
    public void AddAllocation(AllocationEntity row) => throw new InvalidOperationException("Shortage must not allocate.");
    public void AddReservation(Reservation row) => throw new InvalidOperationException("Shortage must not reserve.");
    public void AddTransaction(InventoryTransaction row) => throw new InvalidOperationException("Shortage must not move stock.");
    public void AddQuote(SalesOrderQuote row) => throw new InvalidOperationException("Shortage must not quote.");
}
