using System.Text.Json;
using FSCM.Application.Features.AllocationRuns;
using FSCM.Domain.Entities;
using static FSCM.UnitTests.AllocationRuns.AllocationRunReadFixture;
namespace FSCM.UnitTests.AllocationRuns;

// Approved == Closed == Succeeded: every reachable call either returns idempotently or is refused.
// No test invents a distinct Approved state or expects the unreachable audit/version-update branch.
[Trait("ProductionMethod", "AllocationRunService.CloseAsync(Guid runId, int expectedVersion, Guid actorUserId, string? reason, CancellationToken cancellationToken)")]
public sealed class AllocationRunCloseTests
{
    private sealed class Fixture : IDisposable
    {
        internal readonly AllocationPlanStore Store = new();
        internal readonly CancellationTokenSource Cancellation = new();
        internal readonly AllocationRun Run = new()
        {
            Id = Id, RunCode = "ALT-DH-0000000001-01", SalesOrderId = Actor, AttemptNumber = 1,
            Status = "Succeeded", Version = 4, StartedAt = At.AddMinutes(-5), SnapshotCompletedAt = At.AddMinutes(-4),
            CompletedAt = At.AddMinutes(-1), UpdatedAt = At.AddMinutes(-1),
            AlgorithmSettings = "{\"ShelfLifeWeight\":0.5,\"DistanceWeight\":0.3,\"CoverageWeight\":0.2,\"MaxServingDistanceMeters\":20000}"
        };
        internal Fixture() { Store.LockedRun = Run; Store.View = new(Run, [], [], []); }
        internal async Task<AllocationRunResult> Close(int version = 4)
        {
            try { return await new AllocationRunService(Store, null!, null!, null!, new UnusedClock())
                .CloseAsync(Id, version, Actor, " close run ", Cancellation.Token); }
            finally
            {
                Assert.All(Store.Tokens, ct => Assert.Equal(Cancellation.Token, ct));
                Assert.Equal(0, Store.Saves); Assert.Equal(0, Store.Clears);
                Assert.Empty(Store.Versions); Assert.Empty(Store.Prices); Assert.Empty(Store.Allocations);
                Assert.Equal(4, Run.Version); Assert.Equal(At.AddMinutes(-1), Run.UpdatedAt);
            }
        }
        public void Dispose() => Cancellation.Dispose();
    }
    private sealed class UnusedClock : TimeProvider
    { public override DateTimeOffset GetUtcNow() => throw new InvalidOperationException("No reachable close path reads the clock."); }
    [Fact, Trait("CaseId", "RUN-CLOSE-01"), Trait("Classification", "N")]
    public async Task Succeeded_is_already_closed_and_returns_the_view_without_audit_or_save()
    {
        using var f = new Fixture(); Header(await f.Close()); Assert.Equal("Succeeded", f.Run.Status);
        Assert.Equal(["ExecuteInTransactionAsync", "FindRunForUpdateAsync", "FindViewAsync"], f.Store.Calls);
    }
    [Fact, Trait("CaseId", "RUN-CLOSE-02"), Trait("Classification", "A")]
    public async Task Unknown_run_reports_not_found_inside_the_transaction()
    {
        using var f = new Fixture(); f.Store.LockedRun = null;
        var error = await Assert.ThrowsAsync<AllocationRunOperationException>(() => f.Close());
        Assert.Equal("not_found", error.Code); Assert.Equal("Allocation run was not found.", error.Message);
        Assert.Equal(["ExecuteInTransactionAsync", "FindRunForUpdateAsync"], f.Store.Calls);
    }
    [Fact, Trait("CaseId", "RUN-CLOSE-03"), Trait("Classification", "A")]
    public async Task Processing_cannot_be_closed_and_remains_unchanged()
    {
        using var f = new Fixture(); f.Run.Status = "Processing";
        var error = await Assert.ThrowsAsync<AllocationRunOperationException>(() => f.Close());
        Assert.Equal("conflict", error.Code); Assert.Equal("Only an approved allocation run can be closed.", error.Message);
        Assert.Equal("Processing", f.Run.Status); Assert.Equal(2, f.Store.Calls.Count);
    }
    [Fact, Trait("CaseId", "RUN-CLOSE-04"), Trait("Classification", "A")]
    public async Task Transaction_failure_prevents_lookup_and_readback()
    {
        using var f = new Fixture(); f.Store.FailOn = "ExecuteInTransactionAsync";
        Assert.Same(f.Store.Failure, await Assert.ThrowsAsync<IOException>(() => f.Close())); Assert.Single(f.Store.Calls);
    }
    [Fact, Trait("CaseId", "RUN-CLOSE-05"), Trait("Classification", "A")]
    public async Task Locking_lookup_failure_prevents_readback()
    {
        using var f = new Fixture(); f.Store.FailOn = "FindRunForUpdateAsync";
        Assert.Same(f.Store.Failure, await Assert.ThrowsAsync<IOException>(() => f.Close())); Assert.Equal(2, f.Store.Calls.Count);
    }
    [Fact, Trait("CaseId", "RUN-CLOSE-06"), Trait("Classification", "A")]
    public async Task Readback_failure_propagates_after_the_idempotent_transaction()
    {
        using var f = new Fixture(); f.Store.FailOn = "FindViewAsync";
        Assert.Same(f.Store.Failure, await Assert.ThrowsAsync<IOException>(() => f.Close())); Assert.Equal(3, f.Store.Calls.Count);
    }
    [Fact, Trait("CaseId", "RUN-CLOSE-07"), Trait("Classification", "B")]
    public async Task Stale_version_is_rejected_even_when_the_run_is_already_closed()
    {
        using var f = new Fixture(); var error = await Assert.ThrowsAsync<AllocationRunOperationException>(() => f.Close(3));
        Assert.Equal("conflict", error.Code); Assert.Equal("Allocation run ALT-DH-0000000001-01 changed. Reload it before closing.", error.Message);
        Assert.Equal("Succeeded", f.Run.Status); Assert.Equal(2, f.Store.Calls.Count);
    }
    [Fact, Trait("CaseId", "RUN-CLOSE-08"), Trait("Classification", "A")]
    public async Task Run_deleted_before_readback_reports_not_found_without_recreating_it()
    {
        using var f = new Fixture(); f.Store.View = null;
        var error = await Assert.ThrowsAsync<AllocationRunOperationException>(() => f.Close());
        Assert.Equal("not_found", error.Code); Assert.Equal("Allocation run was not found.", error.Message);
        Assert.Equal(3, f.Store.Calls.Count);
    }
    [Fact, Trait("CaseId", "RUN-CLOSE-09"), Trait("Classification", "A")]
    public async Task Invalid_numeric_setting_in_readback_is_not_hidden_by_idempotency()
    {
        using var f = new Fixture(); f.Run.AlgorithmSettings = "{\"ShelfLifeWeight\":\"invalid\"}";
        await Assert.ThrowsAnyAsync<JsonException>(() => f.Close()); Assert.Equal(3, f.Store.Calls.Count);
    }
    [Fact, Trait("CaseId", "RUN-CLOSE-10"), Trait("Classification", "B")]
    public async Task Cancellation_before_transaction_entry_prevents_lookup_and_readback()
    {
        using var f = new Fixture(); f.Cancellation.Cancel();
        var error = await Assert.ThrowsAnyAsync<OperationCanceledException>(() => f.Close());
        Assert.Equal(f.Cancellation.Token, error.CancellationToken);
        Assert.Equal(["ExecuteInTransactionAsync"], f.Store.Calls);
    }
}
