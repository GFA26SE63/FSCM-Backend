using FSCM.Application.Features.InventoryLocks;
using FSCM.Domain.Entities;
using static FSCM.UnitTests.InventoryLocks.LockFixture;

namespace FSCM.UnitTests.InventoryLocks;

[Trait("ProductionMethod", "InventoryLockService.CreateAsync(Guid actorUserId, string actorRole, CreateInventoryLockData data, CancellationToken cancellationToken)")]
public sealed class InventoryLockCreateTests
{
    [Fact, Trait("CaseId", "INV-LOCK-CREATE-01"), Trait("Classification", "N")]
    public async Task Whole_batch_locks_only_the_unlocked_remainder_and_requests_reserved_stock_recovery()
    {
        using var f = new LockFixture();
        var result = await f.Create(new(BatchId, 0, "Damaged", "  Note  ", WholeBatch: true));
        f.Created(result, 25m, true); Assert.Empty(f.Store.Events);
        Assert.DoesNotContain(f.Store.Calls, c => c.Method == "FindTargetAsync");
    }

    [Fact, Trait("CaseId", "INV-LOCK-CREATE-02"), Trait("Classification", "N")]
    public async Task An_individual_available_carton_is_quarantined_with_an_idempotent_label_event()
    {
        using var f = new LockFixture(); var label = Label(); f.Store.Target = new(null, [label]);
        var result = await f.Create(new(BatchId, 0, "Damaged", "  Note  ", CartonCode: "  CID-001  "));
        f.Created(result, 1m, false, target: "CID-001"); Assert.Equal(result.Id, label.InventoryLockId);
        f.LabelChanged(label, result.Id, "Available", "Quarantined");
        var query = Assert.Single(f.Store.Calls.Where(c => c.Method == "FindTargetAsync"));
        Assert.Equal((WarehouseId, BatchId, "CID-001", false), Assert.IsType<(Guid, Guid, string, bool)>(query.Argument));
    }

    [Fact, Trait("CaseId", "INV-LOCK-CREATE-03"), Trait("Classification", "A")]
    public async Task Pallet_target_is_rejected_before_stock_access()
    {
        using var f = new LockFixture();
        await f.Error(() => f.Create(new(BatchId, 1, "Damaged", null, PalletCode: "P-001")), "validation_error", "Pallet operations have been retired. Select an individual carton.");
        Assert.Empty(f.Store.Calls);
    }

    [Fact, Trait("CaseId", "INV-LOCK-CREATE-04"), Trait("Classification", "A")]
    public async Task Missing_batch_cannot_create_a_lock()
    {
        using var f = new LockFixture(); f.Store.Context = null;
        await f.Error(() => f.Create(), "not_found", "Batch was not found.");
        Assert.Equal("FindBatchContextAsync", Assert.Single(f.Store.Calls).Method);
    }

    [Fact, Trait("CaseId", "INV-LOCK-CREATE-05"), Trait("Classification", "A")]
    public async Task Warehouse_access_denial_prevents_lock_creation()
    {
        using var f = new LockFixture(); f.Store.CanAccess = false;
        await f.Error(() => f.Create(), "forbidden", "You cannot manage locks for this warehouse.");
        var access = Assert.Single(f.Store.Calls.Where(c => c.Method == "CanAccessWarehouseAsync"));
        Assert.Equal((Actor, Role, WarehouseId), Assert.IsType<(Guid, string, Guid)>(access.Argument));
    }

    [Fact, Trait("CaseId", "INV-LOCK-CREATE-06"), Trait("Classification", "A")]
    public async Task Unknown_reason_is_rejected_before_reading_stock()
    {
        using var f = new LockFixture();
        await f.Error(() => f.Create(new(BatchId, 1, "NotAReason", null)), "validation_error", "Lock reason is not a recognised reason code.");
        Assert.Empty(f.Store.Calls);
    }

    [Fact, Trait("CaseId", "INV-LOCK-CREATE-07"), Trait("Classification", "B")]
    public async Task Lock_equal_to_free_unreserved_stock_does_not_require_recovery()
    {
        using var f = new LockFixture();
        var result = await f.Create(new(BatchId, 10, "Damaged", "Note"));
        f.Created(result, 10m, false); Assert.Empty(f.Store.Events);
    }

    [Fact, Trait("CaseId", "INV-LOCK-CREATE-08"), Trait("Classification", "B")]
    public async Task One_carton_above_free_stock_marks_the_overlap_and_requests_recovery_after_save()
    {
        using var f = new LockFixture();
        var result = await f.Create(new(BatchId, 11, "Damaged", "Note"));
        f.Created(result, 11m, true); Assert.Empty(f.Store.Events);
    }

    [Fact, Trait("CaseId", "INV-LOCK-CREATE-09"), Trait("Classification", "B")]
    public async Task New_lock_plus_existing_locks_cannot_exceed_physical_stock()
    {
        using var f = new LockFixture();
        await f.Error(() => f.Create(new(BatchId, 26, "Damaged", null)), "conflict", "Locked quantity would exceed on-hand stock (on-hand 30, already locked 5).");
        Assert.Equal(30m, f.Store.Context!.PhysicalQuantity); Assert.Equal(5m, f.Store.Context.ActiveLockedQuantity);
    }

    [Fact, Trait("CaseId", "INV-LOCK-CREATE-10"), Trait("Classification", "B")]
    public async Task Fractional_carton_quantity_is_rejected_before_store_access()
    {
        using var f = new LockFixture();
        await f.Error(() => f.Create(new(BatchId, 0.5m, "Damaged", null)), "validation_error", "Locked quantity must be a positive whole number of cartons.");
        Assert.Empty(f.Store.Calls);
    }

}

[Trait("ProductionMethod", "InventoryLockService.ReleaseAsync(Guid lockId, Guid actorUserId, string actorRole, ReleaseInventoryLockData data, CancellationToken cancellationToken)")]
public sealed class InventoryLockReleaseTests
{
    [Fact, Trait("CaseId", "INV-LOCK-RELEASE-01"), Trait("Classification", "N")]
    public async Task Batch_release_preserves_existing_note_when_replacement_is_blank()
    {
        using var f = new LockFixture(); var hold = f.Seed();
        var result = await f.Release(new(2, "  "));
        f.Released(result, hold, "Original note"); Assert.Empty(f.Store.Events);
    }

    [Fact, Trait("CaseId", "INV-LOCK-RELEASE-02"), Trait("Classification", "N")]
    public async Task Carton_release_clears_its_lock_and_records_available_status_transition()
    {
        using var f = new LockFixture(); var hold = f.Seed(); hold.TargetCode = "CID-001";
        var label = Label("Quarantined"); label.InventoryLockId = LockId; f.Store.LockedLabels = [label];
        var result = await f.Release(); f.Released(result, hold); Assert.Null(label.InventoryLockId);
        f.LabelChanged(label, LockId, "Quarantined", "Available");
        Assert.Equal(LockId, Assert.Single(f.Store.Calls.Where(c => c.Method == "FindLockedLabelsAsync")).Argument);
    }

    [Fact, Trait("CaseId", "INV-LOCK-RELEASE-03"), Trait("Classification", "N")]
    public async Task Already_released_lock_replays_without_save_or_version_increment()
    {
        using var f = new LockFixture(); var hold = f.Seed("Released"); hold.ReleasedByUserId = Actor; hold.ReleasedAt = Now.AddHours(-1);
        var result = await f.Release(new(2, "Ignored replay note"));
        Projected(result, hold); Assert.Equal(2, hold.Version); Assert.Equal("Original note", hold.Note);
        Assert.Equal(Now.AddHours(-1), hold.ReleasedAt); f.NoWrites();
    }

    [Fact, Trait("CaseId", "INV-LOCK-RELEASE-04"), Trait("Classification", "A")]
    public async Task Warehouse_access_denial_prevents_release()
    {
        using var f = new LockFixture(); var hold = f.Seed(); f.Store.CanAccess = false;
        await f.Error(() => f.Release(), "forbidden", "You cannot manage locks for this warehouse.");
        Assert.Equal("Active", hold.Status); Assert.Equal(2, hold.Version); Assert.Null(hold.ReleasedAt);
    }

    [Fact, Trait("CaseId", "INV-LOCK-RELEASE-05"), Trait("Classification", "A")]
    public async Task Written_off_stock_cannot_be_released_back_into_available_inventory()
    {
        using var f = new LockFixture(); var hold = f.Seed("WrittenOff");
        await f.Error(() => f.Release(), "conflict", "Only an active lock can be released.");
        Assert.Equal("WrittenOff", hold.Status); Assert.Equal(2, hold.Version); Assert.Null(hold.ReleasedAt);
    }

    [Fact, Trait("CaseId", "INV-LOCK-RELEASE-06"), Trait("Classification", "A")]
    public async Task Stale_expected_version_is_rejected_before_any_mutation()
    {
        using var f = new LockFixture(); var hold = f.Seed();
        await f.Error(() => f.Release(new(1, "New note")), "conflict", "Inventory lock was changed by another operation. Refresh and retry.");
        Assert.Equal("Active", hold.Status); Assert.Equal(2, hold.Version); Assert.Equal("Original note", hold.Note);
    }

    [Fact, Trait("CaseId", "INV-LOCK-RELEASE-07"), Trait("Classification", "A")]
    public async Task Picking_quarantine_must_be_resolved_through_the_original_warehouse_document()
    {
        using var f = new LockFixture(); var hold = f.Seed(); hold.Reason = "PickingQuarantine";
        await f.Error(() => f.Release(), "conflict", "Xử lý tem cách ly từ chứng từ kho gốc.");
        Assert.Equal("Active", hold.Status); Assert.Null(hold.ReleasedAt);
    }

    [Fact, Trait("CaseId", "INV-LOCK-RELEASE-08"), Trait("Classification", "A")]
    public async Task Changed_carton_quantities_block_release_without_changing_the_label()
    {
        using var f = new LockFixture(); var hold = f.Seed(); hold.TargetCode = "CID-001";
        var label = Label("Quarantined"); label.InventoryLockId = LockId; label.Quantity = 2m; f.Store.LockedLabels = [label];
        await f.Error(() => f.Release(), "conflict", "Thùng bị khóa đã thay đổi. Kiểm tra lại tồn kho trước khi mở khóa.");
        Assert.Equal("Quarantined", label.Status); Assert.Equal(LockId, label.InventoryLockId); Assert.Equal(4, label.Version);
        Assert.Equal("Active", hold.Status); Assert.Equal(2, hold.Version);
    }

    [Fact, Trait("CaseId", "INV-LOCK-RELEASE-09"), Trait("Classification", "B")]
    public async Task Five_hundred_characters_after_trimming_are_kept_as_release_note()
    {
        using var f = new LockFixture(); var hold = f.Seed(); var note = new string('n', 500);
        var result = await f.Release(new(2, "  " + note + "  "));
        f.Released(result, hold, note); Assert.Empty(f.Store.Events);
    }

    [Fact, Trait("CaseId", "INV-LOCK-RELEASE-10"), Trait("Classification", "B")]
    public async Task Five_hundred_and_one_note_characters_are_rejected_without_mutation()
    {
        using var f = new LockFixture(); var hold = f.Seed();
        await f.Error(() => f.Release(new(2, new string('n', 501))), "validation_error", "Note cannot exceed 500 characters.");
        Assert.Equal("Active", hold.Status); Assert.Equal("Original note", hold.Note); Assert.Equal(2, hold.Version);
    }

}

[Trait("ProductionMethod", "InventoryLockService.GetAsync(Guid lockId, Guid actorUserId, string actorRole, CancellationToken cancellationToken)")]
[Trait("ReviewStatus", "Partial: six independent projection/access scenarios; no business boundary or ten distinct partitions established")]
public sealed class InventoryLockGetTests
{
    [Fact, Trait("CaseId", "INV-LOCK-GET-01"), Trait("Classification", "N")]
    public async Task Active_lock_projects_optional_release_and_target_fields_as_null()
    {
        using var f = new LockFixture(); var hold = f.Seed();
        var result = await f.Get(); Projected(result, hold); Assert.Null(result.ReleasedAt); Assert.Null(result.TargetCode);
        Assert.Equal((Actor, Role, WarehouseId), Assert.IsType<(Guid, string, Guid)>(f.Store.Calls[1].Argument)); f.NoWrites();
    }

    [Fact, Trait("CaseId", "INV-LOCK-GET-02"), Trait("Classification", "N")]
    public async Task Historical_released_target_retains_its_handler_time_and_pallet_identity()
    {
        using var f = new LockFixture(); var hold = f.Seed("Released"); hold.ReleasedByUserId = Actor;
        hold.ReleasedAt = Now.AddHours(-1); hold.TargetCode = "OLD-PALLET"; hold.PalletId = Guid.Parse("a7000000-0000-0000-0000-000000000001"); hold.RequiresResolution = true;
        var result = await f.Get(); Projected(result, hold); Assert.Equal(hold.PalletId, result.PalletId);
        Assert.Equal(Now.AddHours(-1), result.ReleasedAt); f.NoWrites();
    }

    [Fact, Trait("CaseId", "INV-LOCK-GET-03"), Trait("Classification", "A")]
    public async Task Missing_lock_returns_not_found_before_authorization_lookup()
    {
        using var f = new LockFixture();
        await f.Error(() => f.Get(), "not_found", "Inventory lock was not found.");
        Assert.Equal("FindAsync", Assert.Single(f.Store.Calls).Method);
    }

    [Fact, Trait("CaseId", "INV-LOCK-GET-04"), Trait("Classification", "A")]
    public async Task Access_denial_prevents_reading_another_warehouse_lock()
    {
        using var f = new LockFixture(); f.Seed(); f.Store.CanAccess = false;
        await f.Error(() => f.Get(), "forbidden", "You cannot manage locks for this warehouse.");
        Assert.Equal(2, f.Store.Calls.Count);
    }

    [Fact, Trait("CaseId", "INV-LOCK-GET-05"), Trait("Classification", "A")]
    public async Task Store_read_failure_propagates_without_an_access_call()
    {
        using var f = new LockFixture(); var failure = new IOException("read failed"); f.Store.ReadFailure = failure;
        Assert.Same(failure, await Assert.ThrowsAsync<IOException>(() => f.Get()));
        Assert.Equal("FindAsync", Assert.Single(f.Store.Calls).Method); f.NoWrites();
    }

    [Fact, Trait("CaseId", "INV-LOCK-GET-06"), Trait("Classification", "A")]
    public async Task Authorization_dependency_failure_propagates_without_writes()
    {
        using var f = new LockFixture(); f.Seed(); var failure = new IOException("grants unavailable"); f.Store.AccessFailure = failure;
        Assert.Same(failure, await Assert.ThrowsAsync<IOException>(() => f.Get())); Assert.Equal(2, f.Store.Calls.Count); f.NoWrites();
    }

}

[Trait("ProductionMethod", "InventoryLockService.ListAsync(Guid actorUserId, string actorRole, Guid? warehouseId, Guid? batchId, string? status, CancellationToken cancellationToken)")]
[Trait("ReviewStatus", "Partial: seven meaningful filter/projection/error cases; three additional distinct scenarios not established")]
public sealed class InventoryLockListTests
{
    [Fact, Trait("CaseId", "INV-LOCK-LIST-01"), Trait("Classification", "N")]
    public async Task Trimmed_active_filter_and_actor_resource_scope_are_forwarded_together()
    {
        using var f = new LockFixture(); var hold = f.Seed(); f.Seed("WrittenOff").Id = Guid.NewGuid();
        var result = await f.List("  Active  ", WarehouseId, BatchId); Projected(Assert.Single(result), hold);
        var query = Assert.Single(f.Store.Calls);
        Assert.Equal((Actor, Role, (Guid?)WarehouseId, (Guid?)BatchId, "Active"), Assert.IsType<(Guid, string, Guid?, Guid?, string?)>(query.Argument)); f.NoWrites();
    }

    [Fact, Trait("CaseId", "INV-LOCK-LIST-02"), Trait("Classification", "N")]
    public async Task Released_filter_projects_historical_locks()
    {
        using var f = new LockFixture(); var hold = f.Seed("Released"); hold.ReleasedByUserId = Actor; hold.ReleasedAt = Now.AddHours(-1);
        Projected(Assert.Single(await f.List("Released")), hold);
        Assert.Equal("Released", Assert.IsType<(Guid, string, Guid?, Guid?, string?)>(Assert.Single(f.Store.Calls).Argument).Item5); f.NoWrites();
    }

    [Fact, Trait("CaseId", "INV-LOCK-LIST-03"), Trait("Classification", "N")]
    public async Task Written_off_filter_keeps_the_resolved_status_in_the_result()
    {
        using var f = new LockFixture(); var hold = f.Seed("WrittenOff");
        Projected(Assert.Single(await f.List("WrittenOff")), hold);
        Assert.Equal("WrittenOff", Assert.IsType<(Guid, string, Guid?, Guid?, string?)>(Assert.Single(f.Store.Calls).Argument).Item5); f.NoWrites();
    }

    [Fact, Trait("CaseId", "INV-LOCK-LIST-04"), Trait("Classification", "A")]
    public async Task Wrong_case_status_is_rejected_before_the_store_query()
    {
        using var f = new LockFixture();
        await f.Error(() => f.List("active"), "validation_error", "Status filter is invalid."); Assert.Empty(f.Store.Calls);
    }

    [Fact, Trait("CaseId", "INV-LOCK-LIST-05"), Trait("Classification", "A")]
    public async Task List_store_failure_propagates_without_writes()
    {
        using var f = new LockFixture(); var failure = new IOException("list unavailable"); f.Store.ListFailure = failure;
        Assert.Same(failure, await Assert.ThrowsAsync<IOException>(() => f.List())); Assert.Single(f.Store.Calls); f.NoWrites();
    }

    [Fact, Trait("CaseId", "INV-LOCK-LIST-06"), Trait("Classification", "B")]
    public async Task No_matching_locks_returns_an_empty_collection()
    {
        using var f = new LockFixture(); Assert.Empty(await f.List()); Assert.Single(f.Store.Calls); f.NoWrites();
    }

    [Fact, Trait("CaseId", "INV-LOCK-LIST-07"), Trait("Classification", "B")]
    public async Task Whitespace_only_status_has_no_filter_and_keeps_all_returned_states()
    {
        using var f = new LockFixture(); var first = f.Seed(); var second = f.Seed("Released"); second.Id = Guid.NewGuid();
        var result = (await f.List("  ")).ToArray(); Assert.Equal(2, result.Length); Projected(result[0], first); Projected(result[1], second);
        Assert.Null(Assert.IsType<(Guid, string, Guid?, Guid?, string?)>(Assert.Single(f.Store.Calls).Argument).Item5); f.NoWrites();
    }

}
