using FSCM.Application.Features.AllocationRuns;
using FSCM.Domain.Entities;
namespace FSCM.UnitTests.AllocationRuns;

internal sealed partial class AllocationPlanStore
{
    internal AllocationRunView? View;
    internal AllocationRunView? Tracked;
    internal AllocationRun? LockedRun;
    internal AllocationPlanVersion? Live;
    internal int MaximumVersion;
    internal IReadOnlyCollection<PlannerBatch> Batches = [];
    internal IReadOnlyDictionary<(Guid, Guid), decimal> Distances = new Dictionary<(Guid, Guid), decimal>();
    internal IReadOnlyDictionary<Guid, DateTimeOffset> Expiry = new Dictionary<Guid, DateTimeOffset>();
    internal IReadOnlyDictionary<Guid, Guid> Categories = new Dictionary<Guid, Guid>();
    internal string? FailOn;
    internal readonly IOException Failure = new("allocation storage unavailable");
    internal readonly List<string> Calls = [];
    internal readonly List<CancellationToken> Tokens = [];
    internal readonly List<AllocationPlanVersion> Versions = [];
    internal readonly List<AllocationPlanPrice> Prices = [];
    internal readonly List<AllocationRunAllocation> Allocations = [];
    internal readonly List<AllocationLineTrace> Traces = [];
    internal readonly List<AllocationTraceCandidate> Candidates = [];
    internal readonly List<AllocationTraceScore> Scores = [];
    internal int Saves, Clears;
    internal Action? BeforeTransaction;
    private void Read(string name, CancellationToken ct)
    { Calls.Add(name); Tokens.Add(ct); ct.ThrowIfCancellationRequested(); if (FailOn == name) throw Failure; }
    public Task<AllocationRunView?> FindViewAsync(Guid id, CancellationToken ct)
    { Assert.Equal(AllocationRunReadFixture.Id, id); Read(nameof(FindViewAsync), ct); return Task.FromResult(View); }
    public Task<AllocationRunView?> FindViewForUpdateAsync(Guid id, CancellationToken ct)
    { Assert.Equal(AllocationRunReadFixture.Id, id); Read(nameof(FindViewForUpdateAsync), ct); return Task.FromResult(Tracked); }
    public Task<AllocationRun?> FindRunForUpdateAsync(Guid id, CancellationToken ct)
    { Assert.Equal(AllocationRunReadFixture.Id, id); Read(nameof(FindRunForUpdateAsync), ct); return Task.FromResult(LockedRun); }
    public Task<IReadOnlyCollection<PlannerBatch>> ListPlannerBatchesAsync(Guid id, CancellationToken ct)
    { Assert.Equal(AllocationRunReadFixture.Id, id); Read(nameof(ListPlannerBatchesAsync), ct); return Task.FromResult(Batches); }
    public Task<IReadOnlyDictionary<(Guid WarehouseId, Guid RetailerId), decimal>> ListDistancesAsync(
        IReadOnlyCollection<Guid> warehouseIds, IReadOnlyCollection<Guid> retailerIds, CancellationToken ct)
    { Read(nameof(ListDistancesAsync), ct); return Task.FromResult(Distances); }
    public Task<IReadOnlyDictionary<Guid, DateTimeOffset>> ListBatchExpiryAsync(IReadOnlyCollection<Guid> ids, CancellationToken ct)
    { Read(nameof(ListBatchExpiryAsync), ct); Assert.Equal(Expiry.Keys.Order(), ids.Order()); return Task.FromResult(Expiry); }
    public Task<IReadOnlyDictionary<Guid, Guid>> ListProductCategoriesAsync(IReadOnlyCollection<Guid> ids, CancellationToken ct)
    { Read(nameof(ListProductCategoriesAsync), ct); Assert.Equal(Categories.Keys.Order(), ids.Order()); return Task.FromResult(Categories); }
    public Task ExecuteInTransactionAsync(Func<CancellationToken, Task> action, CancellationToken ct)
    { Read(nameof(ExecuteInTransactionAsync), ct); BeforeTransaction?.Invoke(); return action(ct); }
    public Task<AllocationPlanVersion?> FindLivePlanVersionAsync(Guid id, CancellationToken ct)
    { Assert.Equal(AllocationRunReadFixture.Id, id); Read(nameof(FindLivePlanVersionAsync), ct); return Task.FromResult(Live); }
    public Task<int> MaxPlanVersionNumberAsync(Guid id, CancellationToken ct)
    { Assert.Equal(AllocationRunReadFixture.Id, id); Read(nameof(MaxPlanVersionNumberAsync), ct); return Task.FromResult(MaximumVersion); }
    public void AddPlanVersion(AllocationPlanVersion row) { Calls.Add(nameof(AddPlanVersion)); Versions.Add(row); }
    public void AddPlanPrices(IEnumerable<AllocationPlanPrice> rows) { Calls.Add(nameof(AddPlanPrices)); Prices.AddRange(rows); }
    public void AddAllocations(IEnumerable<AllocationRunAllocation> rows) { Calls.Add(nameof(AddAllocations)); Allocations.AddRange(rows); }
    public void AddLineTraces(IEnumerable<AllocationLineTrace> rows) { Calls.Add(nameof(AddLineTraces)); Traces.AddRange(rows); }
    public void AddTraceCandidates(IEnumerable<AllocationTraceCandidate> rows) { Calls.Add(nameof(AddTraceCandidates)); Candidates.AddRange(rows); }
    public void AddTraceScores(IEnumerable<AllocationTraceScore> rows) { Calls.Add(nameof(AddTraceScores)); Scores.AddRange(rows); }
    public Task SaveChangesAsync(CancellationToken ct) { Read(nameof(SaveChangesAsync), ct); Saves++; return Task.CompletedTask; }
    public void ClearTracking() { Calls.Add(nameof(ClearTracking)); Clears++; }
}
