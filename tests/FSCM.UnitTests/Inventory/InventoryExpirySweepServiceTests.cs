using FSCM.Application.Features.Inventory;
using FSCM.Domain.Entities;

namespace FSCM.UnitTests.Inventory;

// Replaces all legacy sweep facts and the helper that cleared in-memory operations
// as a stand-in for rollback. Only SaveFailedSweepAsync invocation is verified here;
// discard/transaction behavior belongs to the persistence integration suite.
[Trait("ProductionMethod", "InventoryExpirySweepService.RunAsync(CancellationToken cancellationToken)")]
public sealed class InventoryExpirySweepServiceTests
{
    [Fact, Trait("CaseId", "EXPIRY-SWEEP-01"), Trait("Classification", "N")]
    public async Task A_newly_expired_unreserved_batch_emits_one_event_and_locks_its_stock()
    {
        using var f = new ExpirySweepFixture();
        var result = await f.Run();
        Assert.Equal(new ExpirySweepResult(1, 1, 1), result); f.Updated(BatchExpiryStatuses.Expired);
        f.Event(); f.Locked(10m, resolution: false); f.Completed(1, 1, 1);
        var candidate = Assert.Single(f.Store.Candidates);
        Assert.Equal((10m, 0m, 0m), (candidate.PhysicalQuantity, candidate.ReservedQuantity, candidate.ActiveLockedQuantity));
    }

    [Fact, Trait("CaseId", "EXPIRY-SWEEP-02"), Trait("Classification", "N")]
    public async Task Only_the_unlocked_remainder_is_locked_and_overlap_with_reserved_stock_requires_resolution()
    {
        using var f = new ExpirySweepFixture();
        f.Store.Candidates = [new(f.Batch, 24, 10m, 6m, 2m)];
        var result = await f.Run();
        Assert.Equal(new ExpirySweepResult(1, 1, 1), result); f.Updated(BatchExpiryStatuses.Expired);
        f.Event(); f.Locked(8m, resolution: true); f.Completed(1, 1, 1);
        var candidate = Assert.Single(f.Store.Candidates);
        Assert.Equal((10m, 6m, 2m), (candidate.PhysicalQuantity, candidate.ReservedQuantity, candidate.ActiveLockedQuantity));
    }

    [Fact, Trait("CaseId", "EXPIRY-SWEEP-03"), Trait("Classification", "N")]
    public async Task Repairing_a_stale_status_does_not_duplicate_an_existing_event_or_fully_applied_lock()
    {
        using var f = new ExpirySweepFixture(); f.Batch.ExpiryStatus = BatchExpiryStatuses.NearExpiry;
        f.Store.Candidates = [new(f.Batch, 24, 10m, 0m, 10m, HasExpiryEvent: true)];
        var result = await f.Run();
        Assert.Equal(new ExpirySweepResult(1, 1, 1), result); f.Updated(BatchExpiryStatuses.Expired);
        Assert.Empty(f.Store.Outbox); Assert.Empty(f.Store.Locks); f.Completed(1, 1, 1);
    }

    [Fact, Trait("CaseId", "EXPIRY-SWEEP-04"), Trait("Classification", "N")]
    public async Task An_unchanged_future_batch_keeps_its_version_and_update_time()
    {
        using var f = new ExpirySweepFixture(); f.Batch.ExpirationDate = new(2027, 1, 20);
        var result = await f.Run();
        Assert.Equal(new ExpirySweepResult(1, 0, 0), result);
        Assert.Equal(BatchExpiryStatuses.Valid, f.Batch.ExpiryStatus); Assert.Equal(5, f.Batch.Version);
        Assert.Equal(ExpirySweepFixture.Now.AddDays(-1), f.Batch.UpdatedAt);
        Assert.Empty(f.Store.Outbox); Assert.Empty(f.Store.Locks); f.Completed(1, 0, 0);
    }

    [Fact, Trait("CaseId", "EXPIRY-SWEEP-05"), Trait("Classification", "A")]
    public async Task A_candidate_lookup_failure_records_the_failed_run_and_rethrows_the_original_error()
    {
        using var f = new ExpirySweepFixture();
        var failure = new InvalidOperationException("expiry candidate query unavailable"); f.Store.ListFailure = failure;
        Assert.Same(failure, await Assert.ThrowsAsync<InvalidOperationException>(f.Run));
        f.Failed("expiry candidate query unavailable"); Assert.Equal(new[] { ExpirySweepStatuses.Running }, f.Store.SaveStatuses);
        Assert.Equal(0, Assert.Single(f.Store.Runs).BatchesScanned);
        Assert.Empty(f.Store.Outbox); Assert.Empty(f.Store.Locks); Assert.Equal(5, f.Batch.Version);
    }

    [Fact, Trait("CaseId", "EXPIRY-SWEEP-06"), Trait("Classification", "A")]
    public async Task A_business_save_failure_uses_the_failure_cleanup_boundary_and_bounds_the_error()
    {
        using var f = new ExpirySweepFixture();
        var failure = new InvalidOperationException(new string('E', 2100)); f.Store.SaveFailure = failure;
        Assert.Same(failure, await Assert.ThrowsAsync<InvalidOperationException>(f.Run));
        f.Failed(new string('E', 2000));
        Assert.Equal(new[] { ExpirySweepStatuses.Running, ExpirySweepStatuses.Completed }, f.Store.SaveStatuses);
        var run = Assert.Single(f.Store.Runs); Assert.Equal((1, 1, 1), (run.BatchesScanned, run.StatusesUpdated, run.BatchesExpired));
        Assert.Single(f.Store.Outbox); Assert.Single(f.Store.Locks); // attempted operations, not committed rows
    }

    [Fact, Trait("CaseId", "EXPIRY-SWEEP-07"), Trait("Classification", "A")]
    public async Task Caller_cancellation_is_propagated_without_recording_a_failed_business_run()
    {
        using var f = new ExpirySweepFixture(); f.Store.BeforeList = f.Cancel;
        var failure = new OperationCanceledException(f.Token); f.Store.ListFailure = failure;
        var error = await Assert.ThrowsAsync<OperationCanceledException>(f.Run);
        Assert.Same(failure, error); Assert.Equal(f.Token, error.CancellationToken);
        Assert.Empty(f.Store.FailedCalls); Assert.Equal(new[] { ExpirySweepStatuses.Running }, f.Store.SaveStatuses);
        var run = Assert.Single(f.Store.Runs); Assert.Equal(ExpirySweepStatuses.Running, run.Status); Assert.Null(run.CompletedAt);
        Assert.Empty(f.Store.Outbox); Assert.Empty(f.Store.Locks); Assert.Equal(5, f.Batch.Version); f.Tokens();
    }

    [Fact, Trait("CaseId", "EXPIRY-SWEEP-08"), Trait("Classification", "B")]
    public async Task No_candidates_still_records_one_completed_empty_run()
    {
        using var f = new ExpirySweepFixture(); f.Store.Candidates = [];
        var result = await f.Run();
        Assert.Equal(new ExpirySweepResult(0, 0, 0), result); f.Completed(0, 0, 0);
        Assert.Empty(f.Store.Outbox); Assert.Empty(f.Store.Locks); Assert.Equal(5, f.Batch.Version);
    }

    [Fact, Trait("CaseId", "EXPIRY-SWEEP-09"), Trait("Classification", "B")]
    public async Task A_batch_expiring_today_is_near_expiry_instead_of_already_expired()
    {
        using var f = new ExpirySweepFixture(); f.Batch.ExpirationDate = new(2027, 1, 11);
        f.Store.Candidates = [new(f.Batch, 0, 10m, 0m, 0m)];
        var result = await f.Run();
        Assert.Equal(new ExpirySweepResult(1, 1, 0), result); f.Updated(BatchExpiryStatuses.NearExpiry);
        Assert.Empty(f.Store.Outbox); Assert.Empty(f.Store.Locks); f.Completed(1, 1, 0);
    }

    [Fact, Trait("CaseId", "EXPIRY-SWEEP-10"), Trait("Classification", "B")]
    public async Task A_25_hour_threshold_includes_the_second_calendar_day()
    {
        using var f = new ExpirySweepFixture(); f.Batch.ExpirationDate = new(2027, 1, 13);
        f.Store.Candidates = [new(f.Batch, 25, 10m, 0m, 0m)];
        var result = await f.Run();
        Assert.Equal(new ExpirySweepResult(1, 1, 0), result); f.Updated(BatchExpiryStatuses.NearExpiry);
        Assert.Empty(f.Store.Outbox); Assert.Empty(f.Store.Locks); f.Completed(1, 1, 0);
    }
}
