using FSCM.Application.Features.Inventory;
using FSCM.Domain.Entities;
using static FSCM.UnitTests.Inventory.ReceiptFixture;
using static FSCM.UnitTests.Inventory.InventoryReadFixture;

namespace FSCM.UnitTests.Inventory;

[Trait("ProductionMethod", "InventoryService.GetBatchAsync(Guid batchId, Guid actorUserId, string actorRole, CancellationToken cancellationToken)")]
public sealed class InventoryReadBatchTests
{
    [Fact, Trait("CaseId", "INV-READ-BATCH-01"), Trait("Classification", "N")]
    public async Task Batch_detail_projects_stock_and_subtracts_only_free_stock_locks()
    {
        using var f = new InventoryReadFixture(); var row = f.Store.Detail!;
        Result(await f.Get(), row, 40m); Assert.Equal(BatchId, f.Store.Calls[0].Argument);
        Assert.Equal((Actor, Role, WarehouseId), Assert.IsType<(Guid, string, Guid)>(f.Store.Calls[1].Argument));
        Assert.Equal(60m, row.Balance.AvailableQuantity); f.Tokens();
    }

    [Fact, Trait("CaseId", "INV-READ-BATCH-02"), Trait("Classification", "N")]
    public async Task Lock_overlapping_reserved_stock_is_capped_at_the_free_unreserved_quantity()
    {
        using var f = new InventoryReadFixture(); var row = Row() with { ActiveLockedQuantity = 30m, HasLockRequiringResolution = true };
        row.Balance.ReservedQuantity = 80m; row.Balance.AvailableQuantity = 20m; f.Store.Detail = row;
        Result(await f.Get(), row, 0m); Assert.Equal(30m, row.ActiveLockedQuantity); Assert.Equal(80m, row.Balance.ReservedQuantity); f.Tokens();
    }

    [Fact, Trait("CaseId", "INV-READ-BATCH-03"), Trait("Classification", "N")]
    public async Task Expired_batch_recalculates_stale_status_and_reports_zero_issuable_stock()
    {
        using var f = new InventoryReadFixture(); var row = Row(-1); f.Store.Detail = row;
        Result(await f.Get(), row, 0m, "Expired"); Assert.Equal("Valid", row.Batch.ExpiryStatus); f.Tokens();
    }

    [Fact, Trait("CaseId", "INV-READ-BATCH-04"), Trait("Classification", "A")]
    public async Task Unknown_batch_returns_not_found_before_access_lookup()
    {
        using var f = new InventoryReadFixture(); f.Store.Detail = null;
        await f.Error(() => f.Get(), "not_found", "Batch was not found."); Assert.Equal("FindBatchInventoryAsync", Assert.Single(f.Store.Calls).Method);
    }

    [Fact, Trait("CaseId", "INV-READ-BATCH-05"), Trait("Classification", "A")]
    public async Task Warehouse_access_denial_prevents_returning_the_batch()
    {
        using var f = new InventoryReadFixture(); f.Store.CanAccess = false;
        await f.Error(() => f.Get(), "forbidden", "User cannot access this warehouse."); Assert.Equal(2, f.Store.Calls.Count);
    }

    [Fact, Trait("CaseId", "INV-READ-BATCH-06"), Trait("Classification", "A")]
    public async Task Batch_store_failure_propagates_before_authorization_lookup()
    {
        using var f = new InventoryReadFixture(); var failure = new IOException("batch read failed"); f.Store.ReadFailure = failure;
        Assert.Same(failure, await Assert.ThrowsAsync<IOException>(() => f.Get())); Assert.Single(f.Store.Calls); f.Tokens();
    }

    [Fact, Trait("CaseId", "INV-READ-BATCH-07"), Trait("Classification", "A")]
    public async Task Access_store_failure_propagates_without_mutating_stock()
    {
        using var f = new InventoryReadFixture(); var row = f.Store.Detail!; var failure = new IOException("scope unavailable"); f.Store.AccessFailure = failure;
        Assert.Same(failure, await Assert.ThrowsAsync<IOException>(() => f.Get())); Assert.Equal(100m, row.Balance.PhysicalQuantity); Assert.Equal(60m, row.Balance.AvailableQuantity); f.Tokens();
    }

    [Fact, Trait("CaseId", "INV-READ-BATCH-08"), Trait("Classification", "B")]
    public async Task Zero_physical_stock_is_depleted_and_has_no_issuable_quantity()
    {
        using var f = new InventoryReadFixture(); var row = Row() with { ActiveLockedQuantity = 0m };
        row.Batch.Quantity = 0m; row.Balance.PhysicalQuantity = 0m; row.Balance.ReservedQuantity = 0m; row.Balance.AvailableQuantity = 0m; f.Store.Detail = row;
        Result(await f.Get(), row, 0m, stock: "Depleted"); f.Tokens();
    }

    [Fact, Trait("CaseId", "INV-READ-BATCH-09"), Trait("Classification", "B")]
    public async Task Batch_expiring_today_is_NearExpiry_and_is_not_yet_Expired()
    {
        using var f = new InventoryReadFixture(); var row = Row(0); f.Store.Detail = row;
        Result(await f.Get(), row, 40m, "NearExpiry"); f.Tokens();
    }

    [Fact, Trait("CaseId", "INV-READ-BATCH-10"), Trait("Classification", "B")]
    public async Task Twenty_five_threshold_hours_round_up_to_two_days_at_the_cutoff()
    {
        using var f = new InventoryReadFixture(); var row = Row(2) with { NearDateThresholdHours = 25 }; f.Store.Detail = row;
        Result(await f.Get(), row, 40m, "NearExpiry"); f.Tokens();
    }

}

[Trait("ProductionMethod", "InventoryService.ListInventoryAsync(Guid actorUserId, string actorRole, Guid? warehouseId, Guid? productId, bool includeExpired, CancellationToken cancellationToken)")]
public sealed class InventoryReadListTests
{
    [Fact, Trait("CaseId", "INV-READ-LIST-01"), Trait("Classification", "N")]
    public async Task Inventory_orders_by_expiry_then_batch_code_and_forwards_resource_scope()
    {
        using var f = new InventoryReadFixture(); var late = Row(10, "Z"); var earlyZ = Row(3, "Z"); var earlyA = Row(3, "A");
        earlyZ.Batch.Id = Guid.Parse("e7000000-0000-0000-0000-000000000002"); earlyZ.Balance.BatchId = earlyZ.Batch.Id; earlyZ.Balance.Id = Guid.NewGuid();
        earlyA.Batch.Id = Guid.Parse("e7000000-0000-0000-0000-000000000003"); earlyA.Balance.BatchId = earlyA.Batch.Id; earlyA.Balance.Id = Guid.NewGuid();
        f.Store.Rows = [late, earlyZ, earlyA]; var result = (await f.List()).ToArray(); Assert.Equal(3, result.Length);
        Result(result[0], earlyA, 40m); Result(result[1], earlyZ, 40m); Result(result[2], late, 40m);
        Assert.Equal((Actor, Role, (Guid?)WarehouseId, (Guid?)ProductId), Assert.IsType<(Guid, string, Guid?, Guid?)>(Assert.Single(f.Store.Calls).Argument)); f.Tokens();
    }

    [Fact, Trait("CaseId", "INV-READ-LIST-02"), Trait("Classification", "N")]
    public async Task Include_expired_keeps_expired_rows_with_zero_available_quantity()
    {
        using var f = new InventoryReadFixture(); var expired = Row(-1); var live = Row();
        live.Batch.Id = Guid.Parse("e7000000-0000-0000-0000-000000000002"); live.Balance.BatchId = live.Batch.Id; live.Balance.Id = Guid.NewGuid();
        f.Store.Rows = [live, expired]; var result = (await f.List(true)).ToArray(); Assert.Equal(2, result.Length);
        Result(result[0], expired, 0m, "Expired"); Result(result[1], live, 40m); f.Tokens();
    }

    [Fact, Trait("CaseId", "INV-READ-LIST-03"), Trait("Classification", "N")]
    public async Task Default_list_excludes_expired_rows_after_recomputing_their_status()
    {
        using var f = new InventoryReadFixture(); var expired = Row(-1); var live = Row();
        live.Batch.Id = Guid.Parse("e7000000-0000-0000-0000-000000000002"); live.Balance.BatchId = live.Batch.Id; live.Balance.Id = Guid.NewGuid();
        f.Store.Rows = [expired, live]; Result(Assert.Single(await f.List()), live, 40m); f.Tokens();
    }

    [Fact, Trait("CaseId", "INV-READ-LIST-04"), Trait("Classification", "A")]
    public async Task Inventory_list_store_failure_propagates()
    {
        using var f = new InventoryReadFixture(); var failure = new IOException("inventory list failed"); f.Store.ListFailure = failure;
        Assert.Same(failure, await Assert.ThrowsAsync<IOException>(() => f.List())); Assert.Single(f.Store.Calls); f.Tokens();
    }

    [Fact, Trait("CaseId", "INV-READ-LIST-05"), Trait("Classification", "B")]
    public async Task No_inventory_rows_returns_an_empty_collection()
    {
        using var f = new InventoryReadFixture(); Assert.Empty(await f.List()); Assert.Single(f.Store.Calls); f.Tokens();
    }

    [Fact, Trait("CaseId", "INV-READ-LIST-06"), Trait("Classification", "B")]
    public async Task Expiry_today_is_kept_by_the_default_nonexpired_filter()
    {
        using var f = new InventoryReadFixture(); var row = Row(0); f.Store.Rows = [row];
        Result(Assert.Single(await f.List()), row, 40m, "NearExpiry"); f.Tokens();
    }

    [Fact, Trait("CaseId", "INV-READ-LIST-07"), Trait("Classification", "B")]
    public async Task Two_days_remaining_is_near_expiry_for_a_twenty_five_hour_threshold()
    {
        using var f = new InventoryReadFixture(); var row = Row(2) with { NearDateThresholdHours = 25 }; f.Store.Rows = [row];
        Result(Assert.Single(await f.List()), row, 40m, "NearExpiry"); f.Tokens();
    }

    [Fact, Trait("CaseId", "INV-READ-LIST-08"), Trait("Classification", "B")]
    public async Task One_day_beyond_the_rounded_threshold_is_Valid()
    {
        using var f = new InventoryReadFixture(); var row = Row(3) with { NearDateThresholdHours = 25 }; f.Store.Rows = [row];
        Result(Assert.Single(await f.List()), row, 40m); f.Tokens();
    }

    [Fact, Trait("CaseId", "INV-READ-LIST-09"), Trait("Classification", "B")]
    public async Task Lock_equal_to_all_free_stock_leaves_zero_available_quantity()
    {
        using var f = new InventoryReadFixture(); var row = Row() with { ActiveLockedQuantity = 60m }; f.Store.Rows = [row];
        Result(Assert.Single(await f.List()), row, 0m); f.Tokens();
    }

    [Fact, Trait("CaseId", "INV-READ-LIST-10"), Trait("Classification", "B")]
    public async Task Fully_reserved_stock_has_no_free_quantity_for_an_overlapping_lock()
    {
        using var f = new InventoryReadFixture(); var row = Row() with { HasLockRequiringResolution = true };
        row.Balance.ReservedQuantity = 100m; row.Balance.AvailableQuantity = 0m; f.Store.Rows = [row];
        Result(Assert.Single(await f.List()), row, 0m); f.Tokens();
    }

}

[Trait("ProductionMethod", "InventoryService.GetReceiptAsync(Guid receiptId, Guid actorUserId, string actorRole, CancellationToken cancellationToken)")]
[Trait("ReviewStatus", "Partial: five independent projection/access/error scenarios; no business boundary or ten distinct cases established")]
public sealed class InventoryReadReceiptTests
{
    [Fact, Trait("CaseId", "INV-READ-RECEIPT-01"), Trait("Classification", "N")]
    public async Task Authorized_receipt_projects_header_and_line_metadata()
    {
        using var f = new InventoryReadFixture(); var view = ReceiptView(); f.Store.Receipt = view;
        ReceiptResult(await f.GetReceipt(), view); Assert.Equal(ReceiptId, f.Store.Calls[0].Argument);
        Assert.Equal((Actor, Role, WarehouseId), Assert.IsType<(Guid, string, Guid)>(f.Store.Calls[1].Argument)); f.Tokens();
    }

    [Fact, Trait("CaseId", "INV-READ-RECEIPT-02"), Trait("Classification", "A")]
    public async Task Missing_receipt_returns_not_found_before_scope_lookup()
    {
        using var f = new InventoryReadFixture(); await f.Error(() => f.GetReceipt(), "not_found", "Goods receipt was not found."); Assert.Single(f.Store.Calls);
    }

    [Fact, Trait("CaseId", "INV-READ-RECEIPT-03"), Trait("Classification", "A")]
    public async Task Receipt_in_an_inaccessible_warehouse_is_forbidden()
    {
        using var f = new InventoryReadFixture(); f.Store.Receipt = ReceiptView(); f.Store.CanAccess = false;
        await f.Error(() => f.GetReceipt(), "forbidden", "User cannot access this warehouse."); Assert.Equal(2, f.Store.Calls.Count);
    }

    [Fact, Trait("CaseId", "INV-READ-RECEIPT-04"), Trait("Classification", "A")]
    public async Task Receipt_view_failure_propagates_before_scope_lookup()
    {
        using var f = new InventoryReadFixture(); var failure = new IOException("receipt read failed"); f.Store.ReceiptFailure = failure;
        Assert.Same(failure, await Assert.ThrowsAsync<IOException>(() => f.GetReceipt())); Assert.Single(f.Store.Calls); f.Tokens();
    }

    [Fact, Trait("CaseId", "INV-READ-RECEIPT-05"), Trait("Classification", "A")]
    public async Task Receipt_authorization_failure_is_propagated()
    {
        using var f = new InventoryReadFixture(); f.Store.Receipt = ReceiptView(); var failure = new IOException("receipt grants unavailable"); f.Store.AccessFailure = failure;
        Assert.Same(failure, await Assert.ThrowsAsync<IOException>(() => f.GetReceipt())); Assert.Equal(2, f.Store.Calls.Count); f.Tokens();
    }

}

[Trait("ProductionMethod", "InventoryService.GetExpiryHealthAsync(bool schedulerEnabled, string scheduleTimeZone, string scheduleLocalTime, CancellationToken cancellationToken)")]
[Trait("ReviewStatus", "Partial: five meaningful aggregation/error/empty-state scenarios; five further independent scenarios not established")]
public sealed class InventoryReadHealthTests
{
    [Fact, Trait("CaseId", "INV-READ-HEALTH-01"), Trait("Classification", "N")]
    public async Task Health_projects_scheduler_metadata_latest_run_and_separate_outbox_counts()
    {
        using var f = new InventoryReadFixture(); var id = Guid.Parse("eb000000-0000-0000-0000-000000000001");
        f.Store.Latest = new ExpirySweepRun { Id = id, BusinessDate = Today.AddDays(-1), Status = "Completed", BatchesScanned = 4,
            StatusesUpdated = 2, BatchesExpired = 1, StartedAt = Now.AddMinutes(-2), CompletedAt = Now.AddMinutes(-1) }; f.Store.Pending = 3; f.Store.Failed = 1;
        var result = await f.Health(); Assert.False(result.SchedulerEnabled); Assert.Equal("Asia/Ho_Chi_Minh", result.ScheduleTimeZone); Assert.Equal("01:30", result.ScheduleLocalTime);
        Assert.Equal(new ExpirySweepRunResult(id, Today.AddDays(-1), "Completed", 4, 2, 1, null, Now.AddMinutes(-2), Now.AddMinutes(-1)), result.LatestRun);
        Assert.Equal(3, result.PendingOutboxMessages); Assert.Equal(1, result.FailedOutboxMessages);
        Assert.Equal(new[] { "FindLatestExpirySweepRunAsync", "CountOutboxMessagesAsync", "CountOutboxMessagesAsync" }, f.Store.Calls.Select(c => c.Method));
        Assert.Equal(("BatchExpired", "Pending"), Assert.IsType<(string, string)>(f.Store.Calls[1].Argument));
        Assert.Equal(("BatchExpired", "Failed"), Assert.IsType<(string, string)>(f.Store.Calls[2].Argument)); f.Tokens();
    }

    [Fact, Trait("CaseId", "INV-READ-HEALTH-02"), Trait("Classification", "A")]
    public async Task Latest_run_failure_propagates_before_count_queries()
    {
        using var f = new InventoryReadFixture(); var failure = new IOException("latest run failed"); f.Store.LatestFailure = failure;
        Assert.Same(failure, await Assert.ThrowsAsync<IOException>(() => f.Health())); Assert.Single(f.Store.Calls); f.Tokens();
    }

    [Fact, Trait("CaseId", "INV-READ-HEALTH-03"), Trait("Classification", "A")]
    public async Task Pending_count_failure_propagates_before_failed_count_query()
    {
        using var f = new InventoryReadFixture(); var failure = new IOException("pending count failed"); f.Store.CountFailure = failure; f.Store.FailingCountStatus = "Pending";
        Assert.Same(failure, await Assert.ThrowsAsync<IOException>(() => f.Health())); Assert.Equal(2, f.Store.Calls.Count); f.Tokens();
    }

    [Fact, Trait("CaseId", "INV-READ-HEALTH-04"), Trait("Classification", "A")]
    public async Task Failed_count_failure_propagates_after_pending_count_query()
    {
        using var f = new InventoryReadFixture(); var failure = new IOException("failed count failed"); f.Store.CountFailure = failure; f.Store.FailingCountStatus = "Failed";
        Assert.Same(failure, await Assert.ThrowsAsync<IOException>(() => f.Health())); Assert.Equal(3, f.Store.Calls.Count); f.Tokens();
    }

    [Fact, Trait("CaseId", "INV-READ-HEALTH-05"), Trait("Classification", "B")]
    public async Task No_previous_run_and_no_messages_return_null_run_and_zero_counts()
    {
        using var f = new InventoryReadFixture(); var result = await f.Health(); Assert.Null(result.LatestRun);
        Assert.Equal(0, result.PendingOutboxMessages); Assert.Equal(0, result.FailedOutboxMessages); Assert.Equal(3, f.Store.Calls.Count); f.Tokens();
    }

}
