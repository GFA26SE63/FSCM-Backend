using FSCM.Application.Features.AllocationRuns;
using FSCM.Application.Features.Inventory;
using FSCM.Domain.Entities;

namespace FSCM.UnitTests.AllocationRuns;

[Trait("ProductionMethod", "AllocationReservationService.ReserveAsync(Guid planVersionId, Guid actorUserId, string referenceCode, int maxAttempts = DefaultMaxAttempts, CancellationToken cancellationToken = default)")]
public sealed class AllocationReservationServiceTests
{
    [Fact, Trait("CaseId", "ALLOCATION-HOLD-01"), Trait("Classification", "N")]
    public async Task A_multi_batch_hold_updates_reserved_stock_and_writes_matching_ledger_rows()
    {
        using var f = new ReservationFixture();
        var first = f.Row(5);
        // Second batch has exactly three issuable units after a seven-unit inventory lock.
        var second = f.Row(3, physical: 12, reserved: 2, locked: 7);
        var result = await f.Service.ReserveAsync(f.Version, f.Actor, "PO-001", cancellationToken: f.Token);
        Assert.Equal(new ReservationOutcome(2, 0, 8m, 1), result);
        Assert.Equal((20m, 7m, 13m, 5, ReservationFixture.Now), State(first));
        Assert.Equal((12m, 5m, 7m, 5, ReservationFixture.Now), State(second));
        Assert.Equal(2, f.Store.Reservations.Count);
        Assert.Equal(2, f.Store.Ledger.Count);
        f.AssertWrites(first);
        f.AssertWrites(second);
        Assert.Equal((1, 1, 0, 1), (f.Store.Transactions, f.Store.Saves, f.Store.Rollbacks, f.Store.Clears));
        f.AssertTokens();
    }

    [Fact, Trait("CaseId", "ALLOCATION-HOLD-02"), Trait("Classification", "N")]
    public async Task Previously_held_rows_are_counted_but_only_new_rows_change_stock()
    {
        using var f = new ReservationFixture();
        var held = f.Row(5, reserved: 7, already: true);
        f.Store.Reservations.Add(new() { Id = Guid.NewGuid(), AllocationRunAllocationId = held.Allocation.Id,
            BatchId = held.Batch.Id, Quantity = 5, Status = ReservationStatuses.Active, ReservedAt = ReservationFixture.Before });
        var before = State(held);
        var fresh = f.Row(3);
        var result = await f.Service.ReserveAsync(f.Version, f.Actor, "PO-001", cancellationToken: f.Token);
        Assert.Equal(new ReservationOutcome(1, 1, 3m, 1), result);
        Assert.Equal(before, State(held));
        Assert.Equal((20m, 5m, 15m, 5, ReservationFixture.Now), State(fresh));
        Assert.Equal(2, f.Store.Reservations.Count);
        Assert.Single(f.Store.Ledger);
        f.AssertWrites(fresh);
        f.AssertTokens();
    }

    [Fact, Trait("CaseId", "ALLOCATION-HOLD-03"), Trait("Classification", "N")]
    public async Task Replaying_the_same_plan_does_not_create_a_second_hold_or_ledger_movement()
    {
        using var f = new ReservationFixture();
        var row = f.Row(5);
        var first = await f.Service.ReserveAsync(f.Version, f.Actor, "PO-001", cancellationToken: f.Token);
        var after = State(row);
        var replay = await f.Service.ReserveAsync(f.Version, f.Actor, "PO-001", cancellationToken: f.Token);
        Assert.Equal(new ReservationOutcome(1, 0, 5m, 1), first);
        Assert.Equal(new ReservationOutcome(0, 1, 0m, 1), replay);
        Assert.Equal(after, State(row));
        Assert.Single(f.Store.Reservations);
        Assert.Single(f.Store.Ledger);
        Assert.Equal((2, 2, 2), (f.Store.Transactions, f.Store.Saves, f.Store.Clears));
        f.AssertTokens();
    }

    [Fact, Trait("CaseId", "ALLOCATION-HOLD-04"), Trait("Classification", "N")]
    public async Task Conflicts_are_reloaded_and_only_the_final_attempt_commits_one_hold()
    {
        using var f = new ReservationFixture();
        var row = f.Row(5);
        f.Store.SaveFailures.Enqueue(AllocationRunOperationException.Conflict("first write conflict"));
        f.Store.SaveFailures.Enqueue(AllocationRunOperationException.Conflict("second write conflict"));
        var result = await f.Service.ReserveAsync(f.Version, f.Actor, "PO-001", cancellationToken: f.Token);
        Assert.Equal(new ReservationOutcome(1, 0, 5m, 3), result);
        Assert.Equal((20m, 7m, 13m, 5, ReservationFixture.Now), State(row));
        Assert.Equal((3, 3, 2, 3), (f.Store.Transactions, f.Store.Saves, f.Store.Rollbacks, f.Store.Clears));
        Assert.Single(f.Store.Reservations);
        Assert.Single(f.Store.Ledger);
        f.AssertWrites(row);
        f.AssertTokens();
    }

    [Fact, Trait("CaseId", "ALLOCATION-HOLD-05"), Trait("Classification", "A")]
    public async Task An_expired_later_batch_aborts_the_whole_hold_including_prior_rows()
    {
        using var f = new ReservationFixture();
        var first = f.Row(5);
        var expired = f.Row(3);
        expired.Batch.ExpiryStatus = BatchExpiryStatuses.Expired;
        expired.Batch.ExpirationDate = new(2027, 1, 9);
        var before = State(first);
        var error = await Assert.ThrowsAsync<AllocationRunOperationException>(() => f.Service.ReserveAsync(
            f.Version, f.Actor, "PO-001", 1, f.Token));
        Assert.Equal("conflict", error.Code);
        Assert.Equal($"Batch {expired.Batch.BatchCode} expired after the plan was built.", error.Message);
        Assert.Equal(before, State(first));
        Assert.Empty(f.Store.Reservations);
        Assert.Empty(f.Store.Ledger);
        Assert.Equal(1, f.Store.ReservationWrites);
        Assert.Equal((1, 0, 1), (f.Store.Transactions, f.Store.Saves, f.Store.Rollbacks));
        f.AssertTokens();
    }

    [Fact, Trait("CaseId", "ALLOCATION-HOLD-06"), Trait("Classification", "A")]
    public async Task Active_inventory_locks_are_deducted_before_the_plan_is_revalidated()
    {
        using var f = new ReservationFixture();
        var row = f.Row(5, locked: 14);
        var before = State(row);
        var error = await Assert.ThrowsAsync<AllocationRunOperationException>(() => f.Service.ReserveAsync(
            f.Version, f.Actor, "PO-001", 1, f.Token));
        Assert.Equal("conflict", error.Code);
        Assert.Equal($"Batch {row.Batch.BatchCode} has 4 issuable but the plan needs 5.", error.Message);
        Assert.Equal(before, State(row));
        Assert.Empty(f.Store.Reservations);
        Assert.Empty(f.Store.Ledger);
        Assert.Equal(0, f.Store.Saves);
        f.AssertTokens();
    }

    [Fact, Trait("CaseId", "ALLOCATION-HOLD-07"), Trait("Classification", "A")]
    public async Task A_non_conflict_write_failure_is_propagated_without_retrying()
    {
        using var f = new ReservationFixture();
        var row = f.Row(5);
        var before = State(row);
        var failure = new InvalidOperationException("write unavailable");
        f.Store.SaveFailures.Enqueue(failure);
        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => f.Service.ReserveAsync(
            f.Version, f.Actor, "PO-001", cancellationToken: f.Token));
        Assert.Same(failure, error);
        Assert.Equal(before, State(row));
        Assert.Empty(f.Store.Reservations);
        Assert.Empty(f.Store.Ledger);
        Assert.Equal((1, 1, 1, 0), (f.Store.Transactions, f.Store.Saves, f.Store.Rollbacks, f.Store.Clears));
        f.AssertTokens();
    }

    [Fact, Trait("CaseId", "ALLOCATION-HOLD-08"), Trait("Classification", "A")]
    public async Task Repeated_conflicts_stop_at_the_attempt_limit_without_persisted_partial_holds()
    {
        using var f = new ReservationFixture();
        var row = f.Row(5);
        var before = State(row);
        var failure = AllocationRunOperationException.Conflict("concurrent write");
        for (var i = 0; i < 3; i++) f.Store.SaveFailures.Enqueue(failure);
        var error = await Assert.ThrowsAsync<AllocationRunOperationException>(() => f.Service.ReserveAsync(
            f.Version, f.Actor, "PO-001", cancellationToken: f.Token));
        Assert.Same(failure, error);
        Assert.Equal(before, State(row));
        Assert.Empty(f.Store.Reservations);
        Assert.Empty(f.Store.Ledger);
        Assert.Equal((3, 3, 3, 2), (f.Store.Transactions, f.Store.Saves, f.Store.Rollbacks, f.Store.Clears));
        f.AssertTokens();
    }

    [Fact, Trait("CaseId", "ALLOCATION-HOLD-09"), Trait("Classification", "B")]
    public async Task An_empty_plan_returns_zero_counts_without_writing_or_saving()
    {
        using var f = new ReservationFixture();
        var result = await f.Service.ReserveAsync(f.Version, f.Actor, "PO-001", cancellationToken: f.Token);
        Assert.Equal(new ReservationOutcome(0, 0, 0m, 1), result);
        Assert.Empty(f.Store.Reservations);
        Assert.Empty(f.Store.Ledger);
        Assert.Equal((1, 0, 0, 1), (f.Store.Transactions, f.Store.Saves, f.Store.Rollbacks, f.Store.Clears));
        f.AssertTokens();
    }

    [Fact, Trait("CaseId", "ALLOCATION-HOLD-10"), Trait("Classification", "B")]
    public async Task Zero_allowed_attempts_are_rejected_before_touching_the_store()
    {
        using var f = new ReservationFixture();
        f.Row(5);
        var error = await Assert.ThrowsAsync<AllocationRunOperationException>(() => f.Service.ReserveAsync(
            f.Version, f.Actor, "PO-001", 0, f.Token));
        Assert.Equal("validation_error", error.Code);
        Assert.Equal("At least one attempt is required.", error.Message);
        Assert.Empty(f.Store.Reads);
        Assert.Empty(f.Store.Reservations);
        Assert.Empty(f.Store.Ledger);
        Assert.Equal((0, 0, 0, 0), (f.Store.Transactions, f.Store.Saves, f.Store.Rollbacks, f.Store.Clears));
    }

    private static (decimal, decimal, decimal, int, DateTimeOffset) State(ReservableAllocation row) =>
        (row.Balance.PhysicalQuantity, row.Balance.ReservedQuantity, row.Balance.AvailableQuantity, row.Balance.Version, row.Balance.UpdatedAt);

    private sealed class ReservationFixture : IDisposable
    {
        internal static readonly DateTimeOffset Now = new(2027, 1, 10, 0, 0, 0, TimeSpan.Zero);
        internal static readonly DateTimeOffset Before = Now.AddHours(-1);
        internal ReservationStore Store { get; } = new();
        internal Guid Version { get; } = Guid.NewGuid();
        internal Guid Actor { get; } = Guid.NewGuid();
        private readonly CancellationTokenSource cancellation = new();
        internal CancellationToken Token => cancellation.Token;
        internal AllocationReservationService Service => new(Store, new FixedClock());
        internal ReservableAllocation Row(decimal quantity, decimal physical = 20, decimal reserved = 2,
            decimal locked = 0, bool already = false)
        {
            var batch = new Batch { Id = Guid.NewGuid(), WarehouseId = Guid.NewGuid(), ProductId = Guid.NewGuid(),
                BatchCode = "LOT-" + (Store.Rows.Count + 1), ExpiryStatus = BatchExpiryStatuses.Valid, ExpirationDate = new(2027, 2, 1) };
            var row = new ReservableAllocation(new AllocationRunAllocation { Id = Guid.NewGuid(), BatchId = batch.Id,
                    WarehouseId = batch.WarehouseId, AllocationPlanVersionId = Version, Quantity = quantity }, batch,
                new InventoryBalance { Id = Guid.NewGuid(), BatchId = batch.Id, PhysicalQuantity = physical,
                    ReservedQuantity = reserved, AvailableQuantity = physical - reserved, Version = 4, UpdatedAt = Before }, already, locked);
            Store.Rows.Add(row);
            return row;
        }

        internal void AssertWrites(ReservableAllocation row)
        {
            var reservation = Assert.Single(Store.Reservations, r => r.AllocationRunAllocationId == row.Allocation.Id);
            Assert.NotEqual(Guid.Empty, reservation.Id);
            Assert.Equal((row.Batch.Id, row.Allocation.Quantity, ReservationStatuses.Active, Now),
                (reservation.BatchId, reservation.Quantity, reservation.Status, reservation.ReservedAt));
            var entry = Assert.Single(Store.Ledger, t => t.SourceId == row.Allocation.Id);
            Assert.NotEqual(Guid.Empty, entry.Id);
            Assert.Equal((row.Batch.Id, row.Batch.WarehouseId, row.Batch.ProductId, Actor),
                (entry.BatchId, entry.WarehouseId, entry.ProductId, entry.CreatedByUserId));
            Assert.Equal(InventoryTransactionTypes.OrderReserve, entry.TransactionType);
            Assert.Equal(InventoryTransactionSourceTypes.Allocation, entry.SourceType);
            Assert.Equal("PO-001", entry.ReferenceCode);
            Assert.Equal(0m, entry.PhysicalQuantityDelta);
            Assert.Equal(row.Allocation.Quantity, entry.ReservedQuantityDelta);
            Assert.Equal(row.Balance.PhysicalQuantity, entry.PhysicalQuantityAfter);
            Assert.Equal(row.Balance.ReservedQuantity, entry.ReservedQuantityAfter);
            Assert.Equal(Now, entry.OccurredAt);
        }

        internal void AssertTokens()
        {
            Assert.All(Store.OuterTokens, token => Assert.Equal(Token, token));
            Assert.Equal(Store.TransactionTokens, Store.Reads.Select(r => r.Token));
            Assert.All(Store.Reads, read => Assert.Equal(Version, read.Version));
            Assert.All(Store.SaveTokens, token => Assert.Contains(token, Store.TransactionTokens));
        }

        public void Dispose() => cancellation.Dispose();
        private sealed class FixedClock : TimeProvider { public override DateTimeOffset GetUtcNow() => Now; }
    }
}
