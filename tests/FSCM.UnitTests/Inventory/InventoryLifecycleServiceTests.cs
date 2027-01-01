using System.Text.Json;
using FSCM.Application.Features.Inventory;
using FSCM.Domain.Entities;
using InventoryAllocation = FSCM.Domain.Entities.Allocation;

namespace FSCM.UnitTests.Inventory;

[Trait("ProductionMethod", "InventoryLifecycleService.ReserveAsync(Guid allocationId, Guid actorUserId, int expectedVersion, CancellationToken cancellationToken)")]
public sealed class InventoryReservationTests
{
    // Ten cases for reservation behavior. Shared lookup validation/failure is exercised by release.
    [Fact, Trait("CaseId", "INV-RESERVE-01"), Trait("Classification", "N")]
    public async Task Reservation_updates_only_reserved_and_available_stock_and_records_one_history_row()
    {
        using var f = new LifecycleFixture();
        var result = await f.Service.ReserveAsync(f.Allocation.Id, LifecycleFixture.Actor, 0, f.Token);
        f.AssertResult(result, "Reserved", 20m, 5m, 15m, 1);
        Assert.Equal(20m, f.Batch.Quantity);
        var reservation = Assert.IsType<Reservation>(f.Store.View.Reservation);
        Assert.NotEqual(Guid.Empty, reservation.Id);
        Assert.Equal(f.Allocation.Id, reservation.AllocationId);
        Assert.Equal(f.Batch.Id, reservation.BatchId);
        Assert.Equal(5m, reservation.Quantity);
        Assert.Equal("Active", reservation.Status);
        Assert.Equal(LifecycleFixture.Now, reservation.ReservedAt);
        Assert.Null(reservation.ReleasedAt);
        Assert.Null(reservation.ConsumedAt);
        Assert.Equal(1, f.Store.AddReservationCalls);
        f.AssertHistory(InventoryTransactionTypes.OrderReserve, 0m, 5m);
    }

    [Fact, Trait("CaseId", "INV-RESERVE-02"), Trait("Classification", "N")]
    public async Task Replaying_a_reservation_returns_the_existing_result_without_new_history_or_a_version_increment()
    {
        using var f = new LifecycleFixture();
        var first = await f.Service.ReserveAsync(f.Allocation.Id, LifecycleFixture.Actor, 0, f.Token);
        var before = f.Snapshot();
        var repeated = await f.Service.ReserveAsync(f.Allocation.Id, LifecycleFixture.Actor, 0, f.Token);
        Assert.Equal(first, repeated);
        Assert.Equal(before, f.Snapshot());
        Assert.Equal(1, f.Store.Saves);
        Assert.Equal(1, f.Store.AddReservationCalls);
        Assert.Single(f.Store.Transactions);
    }

    [Fact, Trait("CaseId", "INV-RESERVE-03"), Trait("Classification", "A")]
    public async Task An_unknown_allocation_does_not_write_inventory()
    {
        using var f = new LifecycleFixture();
        await f.RejectReserve("not_found", id: LifecycleFixture.Unknown);
    }

    [Fact, Trait("CaseId", "INV-RESERVE-04"), Trait("Classification", "A")]
    public async Task A_stale_balance_version_does_not_create_a_reservation()
    {
        using var f = new LifecycleFixture();
        f.Balance.Version = 1;
        await f.RejectReserve("conflict");
    }

    [Fact, Trait("CaseId", "INV-RESERVE-05"), Trait("Classification", "A")]
    public async Task An_allocation_for_another_batch_is_rejected_without_writes()
    {
        using var f = new LifecycleFixture();
        f.Allocation.BatchId = LifecycleFixture.Unknown;
        await f.RejectReserve("conflict");
    }

    [Fact, Trait("CaseId", "INV-RESERVE-06"), Trait("Classification", "A")]
    public async Task An_allocation_for_another_warehouse_is_rejected_without_writes()
    {
        using var f = new LifecycleFixture();
        f.Allocation.WarehouseId = LifecycleFixture.Unknown;
        await f.RejectReserve("conflict");
    }

    [Fact, Trait("CaseId", "INV-RESERVE-07"), Trait("Classification", "A")]
    public async Task Fractional_cartons_cannot_be_reserved()
    {
        using var f = new LifecycleFixture();
        f.Allocation.AllocatedQuantity = 1.5m;
        await f.RejectReserve("conflict");
    }

    [Fact, Trait("CaseId", "INV-RESERVE-10"), Trait("Classification", "B")]
    public async Task Zero_cartons_is_below_the_positive_reservation_threshold()
    {
        using var f = new LifecycleFixture();
        f.Allocation.AllocatedQuantity = 0m;
        await f.RejectReserve("conflict");
    }

    [Fact, Trait("CaseId", "INV-RESERVE-11"), Trait("Classification", "B")]
    public async Task Exactly_all_available_cartons_can_be_reserved()
    {
        using var f = new LifecycleFixture();
        f.Allocation.AllocatedQuantity = 20m;
        var result = await f.Service.ReserveAsync(f.Allocation.Id, LifecycleFixture.Actor, 0, f.Token);
        f.AssertResult(result, "Reserved", 20m, 20m, 0m, 1);
        f.AssertHistory(InventoryTransactionTypes.OrderReserve, 0m, 20m);
    }

    [Fact, Trait("CaseId", "INV-RESERVE-12"), Trait("Classification", "B")]
    public async Task One_carton_above_available_stock_is_rejected_without_mutation()
    {
        using var f = new LifecycleFixture();
        f.Allocation.AllocatedQuantity = 21m;
        await f.RejectReserve("conflict");
    }
}

[Trait("ProductionMethod", "InventoryLifecycleService.ReleaseAsync(Guid allocationId, Guid actorUserId, int expectedVersion, CancellationToken cancellationToken)")]
public sealed class InventoryReleaseTests
{
    // Ten cases retain release, replay, lookup validation/failure and rejected transitions.
    [Fact, Trait("CaseId", "INV-RELEASE-01"), Trait("Classification", "N")]
    public async Task Releasing_an_active_reservation_restores_availability_without_changing_physical_stock()
    {
        using var f = new LifecycleFixture();
        f.SeedReservation();
        f.Balance.ReservedQuantity = 8m;
        f.Balance.AvailableQuantity = 12m;
        var result = await f.Service.ReleaseAsync(f.Allocation.Id, LifecycleFixture.Actor, 1, f.Token);
        f.AssertResult(result, "Released", 20m, 3m, 17m, 2);
        Assert.Equal(20m, f.Batch.Quantity);
        Assert.Equal("Released", f.Store.View.Reservation!.Status);
        Assert.Equal(LifecycleFixture.Now, f.Store.View.Reservation.ReleasedAt);
        Assert.Null(f.Store.View.Reservation.ConsumedAt);
        Assert.Equal(0, f.Store.AddReservationCalls);
        f.AssertHistory(InventoryTransactionTypes.OrderRelease, 0m, -5m);
    }

    [Fact, Trait("CaseId", "INV-RELEASE-02"), Trait("Classification", "N")]
    public async Task Releasing_before_reservation_keeps_all_stock_and_creates_no_history()
    {
        using var f = new LifecycleFixture();
        var result = await f.Service.ReleaseAsync(f.Allocation.Id, LifecycleFixture.Actor, 0, f.Token);
        f.AssertResult(result, "Released", 20m, 0m, 20m, 0);
        Assert.Null(f.Store.View.Reservation);
        f.AssertNoWrites();
    }

    [Fact, Trait("CaseId", "INV-RELEASE-03"), Trait("Classification", "N")]
    public async Task Replaying_a_release_does_not_release_stock_twice()
    {
        using var f = new LifecycleFixture();
        f.SeedReservation();
        var first = await f.Service.ReleaseAsync(f.Allocation.Id, LifecycleFixture.Actor, 1, f.Token);
        var before = f.Snapshot();
        var repeated = await f.Service.ReleaseAsync(f.Allocation.Id, LifecycleFixture.Actor, 1, f.Token);
        Assert.Equal(first, repeated);
        Assert.Equal(before, f.Snapshot());
        Assert.Equal(1, f.Store.Saves);
        Assert.Single(f.Store.Transactions);
    }

    [Fact, Trait("CaseId", "INV-RELEASE-04"), Trait("Classification", "A")]
    public async Task Consumed_stock_cannot_be_released()
    {
        using var f = new LifecycleFixture();
        f.SeedReservation("Consumed");
        await f.RejectRelease("conflict");
    }

    [Fact, Trait("CaseId", "INV-RELEASE-05"), Trait("Classification", "A")]
    public async Task A_stale_version_cannot_release_an_active_reservation()
    {
        using var f = new LifecycleFixture();
        f.SeedReservation();
        await f.RejectRelease("conflict", version: 0);
    }

    [Fact, Trait("CaseId", "INV-RELEASE-06"), Trait("Classification", "A")]
    public async Task A_balance_below_the_reservation_quantity_is_rejected_before_mutation()
    {
        using var f = new LifecycleFixture();
        f.SeedReservation();
        f.Balance.ReservedQuantity = 4m;
        f.Balance.AvailableQuantity = 16m;
        await f.RejectRelease("conflict");
    }

    [Fact, Trait("CaseId", "INV-RELEASE-08"), Trait("Classification", "A")]
    public async Task A_lookup_failure_propagates_without_releasing_stock()
    {
        using var f = new LifecycleFixture();
        await f.AssertLookupFailure(() => f.Service.ReleaseAsync(f.Allocation.Id, LifecycleFixture.Actor, 0, f.Token));
    }

    [Fact, Trait("CaseId", "INV-RELEASE-09"), Trait("Classification", "B")]
    public async Task An_empty_allocation_identifier_is_rejected_before_lookup()
    {
        using var f = new LifecycleFixture();
        await f.RejectRelease("validation_error", id: Guid.Empty);
        Assert.Equal(0, f.Store.Lookups);
    }

    [Fact, Trait("CaseId", "INV-RELEASE-10"), Trait("Classification", "B")]
    public async Task Releasing_a_reservation_at_the_exact_reserved_balance_leaves_zero_reserved_stock()
    {
        using var f = new LifecycleFixture();
        f.SeedReservation();
        var result = await f.Service.ReleaseAsync(f.Allocation.Id, LifecycleFixture.Actor, 1, f.Token);
        f.AssertResult(result, "Released", 20m, 0m, 20m, 2);
        f.AssertHistory(InventoryTransactionTypes.OrderRelease, 0m, -5m);
    }

    [Fact, Trait("CaseId", "INV-RELEASE-11"), Trait("Classification", "A")]
    public async Task A_release_save_failure_is_propagated_after_one_attempt()
    {
        using var f = new LifecycleFixture();
        f.SeedReservation();
        await f.AssertSaveFailure(() => f.Service.ReleaseAsync(f.Allocation.Id, LifecycleFixture.Actor, 1, f.Token));
    }
}

[Trait("ProductionMethod", "InventoryLifecycleService.IssueAsync(Guid allocationId, Guid actorUserId, int expectedVersion, CancellationToken cancellationToken)")]
public sealed class InventoryIssueTests
{
    // Ten cases keep the independent physical, reserved and batch-stock constraints observable.
    [Fact, Trait("CaseId", "INV-ISSUE-01"), Trait("Classification", "N")]
    public async Task Issue_consumes_one_reservation_and_decrements_physical_and_batch_stock()
    {
        using var f = new LifecycleFixture();
        f.SeedReservation();
        var result = await f.Service.IssueAsync(f.Allocation.Id, LifecycleFixture.Actor, 1, f.Token);
        f.AssertResult(result, "Issued", 15m, 0m, 15m, 2);
        Assert.Equal(15m, f.Batch.Quantity);
        Assert.Equal(BatchStockStatuses.InStock, f.Batch.StockStatus);
        Assert.Equal(1, f.Batch.Version);
        Assert.Equal(LifecycleFixture.Now, f.Batch.UpdatedAt);
        Assert.Equal("Consumed", f.Store.View.Reservation!.Status);
        Assert.Equal(LifecycleFixture.Now, f.Store.View.Reservation.ConsumedAt);
        Assert.Null(f.Store.View.Reservation.ReleasedAt);
        f.AssertHistory(InventoryTransactionTypes.OrderIssue, -5m, -5m);
    }

    [Fact, Trait("CaseId", "INV-ISSUE-02"), Trait("Classification", "N")]
    public async Task Replaying_an_issue_does_not_consume_stock_twice()
    {
        using var f = new LifecycleFixture();
        f.SeedReservation();
        var first = await f.Service.IssueAsync(f.Allocation.Id, LifecycleFixture.Actor, 1, f.Token);
        var before = f.Snapshot();
        var repeated = await f.Service.IssueAsync(f.Allocation.Id, LifecycleFixture.Actor, 1, f.Token);
        Assert.Equal(first, repeated);
        Assert.Equal(before, f.Snapshot());
        Assert.Single(f.Store.Transactions);
        Assert.Equal(1, f.Store.Saves);
    }

    [Fact, Trait("CaseId", "INV-ISSUE-03"), Trait("Classification", "A")]
    public async Task An_allocation_without_a_reservation_cannot_be_issued()
    {
        using var f = new LifecycleFixture();
        await f.RejectIssue("conflict", version: 0);
    }

    [Fact, Trait("CaseId", "INV-ISSUE-04"), Trait("Classification", "A")]
    public async Task A_released_reservation_cannot_be_issued()
    {
        using var f = new LifecycleFixture();
        f.SeedReservation("Released");
        await f.RejectIssue("conflict");
    }

    [Fact, Trait("CaseId", "INV-ISSUE-05"), Trait("Classification", "A")]
    public async Task A_stale_version_cannot_issue_stock()
    {
        using var f = new LifecycleFixture();
        f.SeedReservation();
        await f.RejectIssue("conflict", version: 0);
    }

    [Fact, Trait("CaseId", "INV-ISSUE-06"), Trait("Classification", "A")]
    public async Task Physical_stock_below_the_reservation_is_rejected_independently()
    {
        using var f = new LifecycleFixture();
        f.SeedReservation();
        f.Balance.PhysicalQuantity = 4m;
        await f.RejectIssue("conflict");
    }

    [Fact, Trait("CaseId", "INV-ISSUE-07"), Trait("Classification", "A")]
    public async Task Reserved_stock_below_the_reservation_is_rejected_independently()
    {
        using var f = new LifecycleFixture();
        f.SeedReservation();
        f.Balance.ReservedQuantity = 4m;
        await f.RejectIssue("conflict");
    }

    [Fact, Trait("CaseId", "INV-ISSUE-08"), Trait("Classification", "A")]
    public async Task Batch_stock_below_the_reservation_is_rejected_independently()
    {
        using var f = new LifecycleFixture();
        f.SeedReservation();
        f.Batch.Quantity = 4m;
        await f.RejectIssue("conflict");
    }

    [Fact, Trait("CaseId", "INV-ISSUE-12"), Trait("Classification", "B")]
    public async Task Issuing_exactly_the_last_cartons_marks_the_batch_depleted()
    {
        using var f = new LifecycleFixture();
        f.Allocation.AllocatedQuantity = 20m;
        f.SeedReservation();
        var result = await f.Service.IssueAsync(f.Allocation.Id, LifecycleFixture.Actor, 1, f.Token);
        f.AssertResult(result, "Issued", 0m, 0m, 0m, 2);
        Assert.Equal(0m, f.Batch.Quantity);
        Assert.Equal(BatchStockStatuses.Depleted, f.Batch.StockStatus);
        f.AssertHistory(InventoryTransactionTypes.OrderIssue, -20m, -20m);
    }

    [Fact, Trait("CaseId", "INV-ISSUE-13"), Trait("Classification", "A")]
    public async Task An_issue_save_failure_is_propagated_after_one_attempt()
    {
        using var f = new LifecycleFixture();
        f.SeedReservation();
        await f.AssertSaveFailure(() => f.Service.IssueAsync(f.Allocation.Id, LifecycleFixture.Actor, 1, f.Token));
    }
}

internal sealed class LifecycleFixture : IDisposable
{
    internal static readonly DateTimeOffset Now = new(2026, 10, 14, 3, 0, 0, TimeSpan.Zero);
    internal static readonly Guid Actor = Guid.Parse("11111111-1111-1111-1111-111111111111");
    internal static readonly Guid Unknown = Guid.Parse("99999999-9999-9999-9999-999999999999");
    private readonly CancellationTokenSource cancellation = new();
    internal CancellationToken Token => cancellation.Token;
    internal InventoryAllocation Allocation { get; }
    internal Batch Batch { get; }
    internal InventoryBalance Balance { get; }
    internal LifecycleStore Store { get; }
    internal InventoryLifecycleService Service { get; }

    internal LifecycleFixture()
    {
        var warehouse = Guid.Parse("22222222-2222-2222-2222-222222222222");
        var batchId = Guid.Parse("33333333-3333-3333-3333-333333333333");
        Batch = new() { Id = batchId, WarehouseId = warehouse, ProductId = Guid.Parse("44444444-4444-4444-4444-444444444444"),
            Quantity = 20m, StockStatus = BatchStockStatuses.InStock };
        Allocation = new() { Id = Guid.Parse("55555555-5555-5555-5555-555555555555"), BatchId = batchId,
            WarehouseId = warehouse, AllocatedQuantity = 5m, Status = AllocationInventoryStatuses.Tentative };
        Balance = new() { BatchId = batchId, PhysicalQuantity = 20m, AvailableQuantity = 20m };
        Store = new(new(Allocation, Batch, Balance, null));
        Service = new(Store, new Clock());
    }

    internal void SeedReservation(string status = "Active")
    {
        Balance.ReservedQuantity = Allocation.AllocatedQuantity;
        Balance.AvailableQuantity = Balance.PhysicalQuantity - Allocation.AllocatedQuantity;
        Balance.Version = 1;
        Allocation.Status = "Reserved";
        Store.View.Reservation = new() { Id = Guid.Parse("66666666-6666-6666-6666-666666666666"),
            AllocationId = Allocation.Id, BatchId = Batch.Id, Quantity = Allocation.AllocatedQuantity,
            Status = status, ReservedAt = Now.AddHours(-1) };
        if (status == ReservationStatuses.Released)
        {
            Balance.ReservedQuantity = 0m;
            Balance.AvailableQuantity = Balance.PhysicalQuantity;
            Allocation.Status = AllocationInventoryStatuses.Released;
            Store.View.Reservation.ReleasedAt = Now.AddMinutes(-30);
        }
        else if (status == ReservationStatuses.Consumed)
        {
            Balance.PhysicalQuantity -= Allocation.AllocatedQuantity;
            Balance.ReservedQuantity = 0m;
            Balance.AvailableQuantity = Balance.PhysicalQuantity;
            Batch.Quantity -= Allocation.AllocatedQuantity;
            Batch.Version = 1;
            Allocation.Status = AllocationInventoryStatuses.Issued;
            Store.View.Reservation.ConsumedAt = Now.AddMinutes(-30);
        }
    }

    internal string Snapshot() => JsonSerializer.Serialize(new { Allocation, Batch, Balance, Store.View.Reservation });
    internal void AssertResult(InventoryLifecycleResult result, string status, decimal physical, decimal reserved, decimal available, int version)
    {
        Assert.Equal(new InventoryLifecycleResult(Allocation.Id, Batch.Id, Batch.WarehouseId, Allocation.AllocatedQuantity,
            status, physical, reserved, available, version), result);
        Assert.Equal((physical, reserved, available, version),
            (Balance.PhysicalQuantity, Balance.ReservedQuantity, Balance.AvailableQuantity, Balance.Version));
        Assert.Equal(status, Allocation.Status);
    }
    internal void AssertHistory(string type, decimal physicalDelta, decimal reservedDelta)
    {
        var row = Assert.Single(Store.Transactions);
        Assert.NotEqual(Guid.Empty, row.Id);
        Assert.Equal(type, row.TransactionType);
        Assert.Equal(InventoryTransactionSourceTypes.Allocation, row.SourceType);
        Assert.Equal(Allocation.Id, row.SourceId);
        Assert.Equal(Allocation.Id.ToString("N"), row.ReferenceCode);
        Assert.Equal(Batch.Id, row.BatchId);
        Assert.Equal(Batch.WarehouseId, row.WarehouseId);
        Assert.Equal(Batch.ProductId, row.ProductId);
        Assert.Equal(Actor, row.CreatedByUserId);
        Assert.Equal(physicalDelta, row.PhysicalQuantityDelta);
        Assert.Equal(reservedDelta, row.ReservedQuantityDelta);
        Assert.Equal(Balance.PhysicalQuantity, row.PhysicalQuantityAfter);
        Assert.Equal(Balance.ReservedQuantity, row.ReservedQuantityAfter);
        Assert.Equal(Balance.AvailableQuantity, row.AvailableQuantityAfter);
        Assert.Equal(Now, row.OccurredAt);
        Assert.Equal(Now, Balance.UpdatedAt);
        Assert.Equal(1, Store.Saves);
        Assert.Equal(Token, Store.LastToken);
        Assert.Equal(Allocation.Id, Store.LookupId);
    }
    internal void AssertNoWrites()
    {
        Assert.Equal(0, Store.Saves);
        Assert.Equal(0, Store.AddReservationCalls);
        Assert.Empty(Store.Transactions);
    }
    internal Task RejectReserve(string code, Guid? id = null, int version = 0) =>
        Reject(() => Service.ReserveAsync(id ?? Allocation.Id, Actor, version, Token), code);
    internal Task RejectRelease(string code, Guid? id = null, int version = 1) =>
        Reject(() => Service.ReleaseAsync(id ?? Allocation.Id, Actor, version, Token), code);
    internal Task RejectIssue(string code, Guid? id = null, int version = 1) =>
        Reject(() => Service.IssueAsync(id ?? Allocation.Id, Actor, version, Token), code);
    private async Task Reject(Func<Task<InventoryLifecycleResult>> action, string code)
    {
        var before = Snapshot();
        var error = await Assert.ThrowsAsync<InventoryOperationException>(action);
        Assert.Equal(code, error.Code);
        Assert.Equal(before, Snapshot());
        AssertNoWrites();
    }
    internal async Task AssertLookupFailure(Func<Task<InventoryLifecycleResult>> action)
    {
        Store.ReadFailure = new InvalidOperationException("lookup-unavailable");
        var before = Snapshot();
        var error = await Assert.ThrowsAsync<InvalidOperationException>(action);
        Assert.Same(Store.ReadFailure, error);
        Assert.Equal(before, Snapshot());
        AssertNoWrites();
    }
    internal async Task AssertSaveFailure(Func<Task<InventoryLifecycleResult>> action)
    {
        Store.SaveFailure = new InvalidOperationException("save-unavailable");
        var error = await Assert.ThrowsAsync<InvalidOperationException>(action);
        Assert.Same(Store.SaveFailure, error);
        Assert.Equal(1, Store.Saves);
        Assert.Equal(Token, Store.LastToken);
        // A unit fake supplies no transaction rollback; relational atomicity needs an integration test.
    }
    public void Dispose() => cancellation.Dispose();
    private sealed class Clock : TimeProvider { public override DateTimeOffset GetUtcNow() => Now; }
}

internal sealed class LifecycleStore(InventoryLifecycleView view) : IInventoryLifecycleStore
{
    internal InventoryLifecycleView View { get; } = view;
    internal List<InventoryTransaction> Transactions { get; } = [];
    internal int Saves { get; private set; }
    internal int Lookups { get; private set; }
    internal int AddReservationCalls { get; private set; }
    internal Guid LookupId { get; private set; }
    internal CancellationToken LastToken { get; private set; }
    internal Exception? ReadFailure { get; set; }
    internal Exception? SaveFailure { get; set; }
    public Task<InventoryLifecycleView?> FindForUpdateAsync(Guid id, CancellationToken ct)
    {
        Lookups++; LookupId = id; LastToken = ct;
        return ReadFailure is not null ? Task.FromException<InventoryLifecycleView?>(ReadFailure)
            : Task.FromResult(id == View.Allocation.Id ? View : null);
    }
    public void AddReservation(Reservation reservation) { AddReservationCalls++; View.Reservation = reservation; }
    public void AddTransaction(InventoryTransaction transaction) => Transactions.Add(transaction);
    public Task SaveChangesAsync(CancellationToken ct)
    {
        Saves++; LastToken = ct;
        return SaveFailure is null ? Task.CompletedTask : Task.FromException(SaveFailure);
    }
}
