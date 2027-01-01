using FSCM.Application.Features.AllocationRuns;
using FSCM.Application.Features.DeliveryEta;
using FSCM.Application.Features.TransitTables;
using FSCM.Application.Features.ShelfLifeDiscounts;
using FSCM.Domain.Allocation;
using FSCM.Domain.Entities;
using FSCM.UnitTests.TransitTables;
namespace FSCM.UnitTests.AllocationRuns;

// Source exception to the ten-case goal: a valid schedule contains dispatch_slot_* only.
// Single("allocation_run") therefore fails before cutoff validation, StartAsync or PlanAsync.
// No normal/boundary path is manufactured by replacing the sealed ETA service or its output.
[Trait("ProductionMethod", "AllocationRunService.RunNowAsync(DateTimeOffset? cutoffAt, CancellationToken cancellationToken)")]
public sealed class AllocationRunNowTests
{
    [Fact, Trait("CaseId", "RUN-NOW-01"), Trait("Classification", "A")]
    public async Task Valid_dispatch_schedule_cannot_satisfy_the_allocation_run_milestone_lookup()
    {
        using var f = new Fixture();
        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => f.Run());
        Assert.Equal("Sequence contains no matching element", error.Message);
        Assert.Equal(1, f.Clock.Reads); f.NoRunOperations();
    }
    [Fact, Trait("CaseId", "RUN-NOW-02"), Trait("Classification", "A")]
    public async Task Missing_published_schedule_is_reported_before_any_run_lookup()
    {
        using var f = new Fixture(); f.Schedule.Config = null;
        var error = await Assert.ThrowsAsync<DeliveryEtaOperationException>(() => f.Run());
        Assert.Equal("not_found", error.Code); Assert.Equal("Business configuration 'eta.schedule' has not been published yet.", error.Message);
        Assert.Equal(0, f.Clock.Reads); f.NoRunOperations();
    }
    [Fact, Trait("CaseId", "RUN-NOW-03"), Trait("Classification", "A")]
    public async Task Schedule_provider_failure_is_preserved_without_starting_a_run()
    {
        using var f = new Fixture(); var failure = new IOException("schedule unavailable"); f.Schedule.Failure = failure;
        Assert.Same(failure, await Assert.ThrowsAsync<IOException>(() => f.Run()));
        Assert.Equal(0, f.Clock.Reads); f.NoRunOperations();
    }
    [Fact, Trait("CaseId", "RUN-NOW-04"), Trait("Classification", "A")]
    public async Task Caller_cancellation_is_forwarded_to_schedule_read_before_any_run_operation()
    {
        using var f = new Fixture(); f.Cancellation.Cancel();
        var error = await Assert.ThrowsAnyAsync<OperationCanceledException>(() => f.Run());
        Assert.Equal(f.Cancellation.Token, error.CancellationToken); Assert.Equal(0, f.Clock.Reads); f.NoRunOperations();
    }
    private sealed class Fixture : IDisposable
    {
        internal readonly CancellationTokenSource Cancellation = new();
        internal readonly AllocationPlanStore Store = new();
        internal readonly ScheduleReadStore Schedule = new();
        internal readonly CountingClock Clock = new();
        internal Task<AllocationRunResult> Run() => new AllocationRunService(Store,
            new AllocationPlanner(new AllocationEngine(new AllocationWeights(.5m, .3m, .2m, 20000))),
            new AllocationPricingService(new ShelfLifeDiscountService(new AllocationPricingGuardTests.UnusedPricingDiscountStore(), Clock)),
            new DeliveryEtaService(Schedule, new TransitTableService(new TransitStoreSpy(), Clock), Clock), Clock)
            .RunNowAsync(null, Cancellation.Token);
        internal void NoRunOperations()
        {
            Assert.Equal(Cancellation.Token, Assert.Single(Schedule.Reads)); Assert.Empty(Store.Calls);
            Assert.Null(Store.SnapshotRun); Assert.Empty(Store.SnapshotOrders); Assert.Empty(Store.Versions);
            Assert.Equal(0, Store.Saves); Assert.Equal(0, Store.Clears);
        }
        public void Dispose() => Cancellation.Dispose();
    }
    private sealed class CountingClock : TimeProvider
    { internal int Reads; public override DateTimeOffset GetUtcNow() { Reads++; return AllocationStartFixture.Now; } }
    private sealed class ScheduleReadStore : IDeliveryEtaStore
    {
        internal SystemConfiguration? Config = new() { ConfigKey = "eta.schedule", Version = 1, IsActive = true,
            ConfigValue = "{\"timeZone\":\"Asia/Ho_Chi_Minh\",\"preparationMinutes\":240,\"bufferMinutes\":60,\"dispatchSlotsLocalTime\":[\"12:00\",\"18:00\"]}" };
        internal Exception? Failure; internal List<CancellationToken> Reads = [];
        public Task<SystemConfiguration?> FindScheduleConfigurationAsync(CancellationToken ct)
        { Reads.Add(ct); ct.ThrowIfCancellationRequested(); if (Failure is not null) throw Failure; return Task.FromResult(Config); }
        public Task<MapDistanceCache?> FindDistanceAsync(Guid warehouseId, Guid retailerId, CancellationToken ct) => throw new InvalidOperationException("RunNow must not request a route.");
        public Task<MapLocation?> FindLocationAsync(string entityType, Guid entityId, CancellationToken ct) => throw new InvalidOperationException("RunNow must not request a location.");
    }
}
