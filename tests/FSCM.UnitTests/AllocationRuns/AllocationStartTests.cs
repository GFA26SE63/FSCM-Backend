using static FSCM.UnitTests.AllocationRuns.AllocationStartFixture;
namespace FSCM.UnitTests.AllocationRuns;

[Trait("ProductionMethod", "AllocationRunService.StartAsync(DateTimeOffset cutoffAt, CancellationToken cancellationToken)")]
public sealed class AllocationStartTests
{
    [Fact, Trait("CaseId", "RUN-START-01"), Trait("Classification", "N")]
    public async Task Snapshot_freezes_accepted_MLOR_net_price_and_available_pool_without_holding_stock()
    {
        using var f = new AllocationStartFixture(); var r = await f.Start(); f.SnapshotHeader(r);
        Assert.Equal(Cutoff, r.CutoffAt); Assert.Equal(1, r.OrderCount); var order = Assert.Single(r.Orders);
        Assert.Equal(f.First.Order.Id, order.SalesOrderId); Assert.Equal("DH-01", order.OrderCode); Assert.Equal(Retailer, order.RetailerId);
        Assert.Equal(Cutoff.AddMinutes(-5), order.AcceptedAt); Assert.Equal(new DateOnly(2027, 1, 12), order.DeliveryDeadline); Assert.Equal(1, order.PriorityRank); Assert.Equal("Pending", order.Status);
        var line = Assert.Single(f.Store.SnapshotLines); Assert.Equal(order.Id, line.AllocationRunOrderId); Assert.Equal(f.First.Lines.Single().Line.Id, line.SalesOrderLineId);
        Assert.Equal(240, line.TotalShelfLifeHours); Assert.Equal(.4m, line.EffectiveMlorRatio); Assert.Equal("RetailerProduct", line.MlorSource);
        Assert.Equal(100m, line.ListUnitPrice); Assert.Equal(90m, line.BaseNetUnitPrice); Assert.Equal(0m, line.AllocatedQuantity);
        var pool = Assert.Single(r.Pool); Assert.Equal(AllocationLookupFixture.BatchId, pool.BatchId); Assert.Equal(7m, pool.SnapshotQuantity); Assert.Equal(7m, pool.RemainingQuantity); Assert.Equal(5, pool.InventoryVersion);
        Assert.Equal(new[] { (Retailer, Product) }, f.Store.MlorPairs); Assert.Equal(new[] { Product }, f.Store.StockProductIds);
        Assert.Equal(new DateOnly(2027, 1, 11), f.Store.StockBusinessDate); Assert.Empty(f.Store.Allocations); Assert.Empty(f.Store.Versions);
        Assert.Equal("FindViewByBusinessDateAsync", f.Store.Calls.Last()); Assert.True(f.Store.Calls.IndexOf("SaveChangesAsync") < f.Store.Calls.IndexOf("ClearTracking"));
    }
    [Fact, Trait("CaseId", "RUN-START-02"), Trait("Classification", "N")]
    public async Task Priority_uses_acceptance_time_then_ordinal_order_code_and_deduplicates_MLOR_and_stock_reads()
    {
        using var f = new AllocationStartFixture(); f.Store.Eligible.Clear();
        var z = Eligible("DH-0000000003", Cutoff.AddMinutes(-2)); var a = Eligible("DH-0000000002", Cutoff.AddMinutes(-2)); var early = Eligible("DH-0000000009", Cutoff.AddMinutes(-3));
        f.Store.Eligible.AddRange([a, z, early]); var r = await f.Start(); f.SnapshotHeader(r);
        Assert.Equal(new[] { "DH-0000000009", "DH-0000000002", "DH-0000000003" }, r.Orders.Select(o => o.OrderCode)); Assert.Equal(new[] { 1, 2, 3 }, r.Orders.Select(o => o.PriorityRank)); Assert.Equal(3, r.OrderCount);
        Assert.Single(f.Store.MlorPairs!); Assert.Single(f.Store.StockProductIds!); Assert.Equal(1, f.Store.Calls.Count(c => c == "ListAvailableStockAsync"));
    }
    [Fact, Trait("CaseId", "RUN-START-03"), Trait("Classification", "N")]
    public async Task Legacy_line_without_captured_ratio_uses_the_resolved_ratio_and_source()
    {
        using var f = new AllocationStartFixture(); f.First.Lines.Single().Line.MlorMinimumLifeRatio = 0;
        f.Store.ResolvedMlor[(Retailer, Product)] = (.3m, "ProductDefault"); var r = await f.Start(); f.SnapshotHeader(r);
        var line = Assert.Single(f.Store.SnapshotLines); Assert.Equal(.3m, line.EffectiveMlorRatio); Assert.Equal("ProductDefault", line.MlorSource);
        Assert.Equal(90m, line.BaseNetUnitPrice); Assert.Equal(.3m, Assert.Single(Assert.Single(r.Orders).Lines).EffectiveMlorRatio);
    }
    [Fact, Trait("CaseId", "RUN-START-04"), Trait("Classification", "N")]
    public async Task Existing_business_date_is_returned_without_snapshotting_or_rewriting_cutoff()
    {
        using var f = new AllocationStartFixture(); f.Store.SnapshotExisting = f.Existing();
        var r = await f.Start(Cutoff.AddMinutes(30)); Assert.Equal("ALT-EXISTING", r.RunCode); Assert.Equal(Cutoff, r.CutoffAt); Assert.Equal(4, r.Version); Assert.Equal("Succeeded", r.Status);
        Assert.Equal(new[] { "FindViewByBusinessDateAsync" }, f.Store.Calls); Assert.Equal(0, f.Store.Clears); f.NoSnapshotWrites();
    }
    [Fact, Trait("CaseId", "RUN-START-05"), Trait("Classification", "A")]
    public async Task Unresolved_legacy_MLOR_stops_before_order_line_pool_additions_and_save()
    {
        using var f = new AllocationStartFixture(); f.First.Lines.Single().Line.MlorMinimumLifeRatio = 0; f.Store.ResolvedMlor.Clear();
        await AllocationLookupFixture.Error(() => f.Start(), "conflict", "No MLOR could be resolved for order DH-01 line 1.");
        Assert.NotNull(f.Store.SnapshotRun); Assert.Empty(f.Store.SnapshotLines); Assert.Empty(f.Store.SnapshotOrders); Assert.Empty(f.Store.SnapshotPool);
        Assert.DoesNotContain("ListAvailableStockAsync", f.Store.Calls); Assert.Equal(0, f.Store.Saves); Assert.Equal(0, f.Store.Clears); f.Tokens();
    }
    [Fact, Trait("CaseId", "RUN-START-06"), Trait("Classification", "A")]
    public async Task Eligible_order_read_failure_prevents_creation_of_a_run_snapshot()
    {
        using var f = new AllocationStartFixture(); f.Store.FailOn = "ListEligibleOrdersAsync";
        Assert.Same(f.Store.Failure, await Assert.ThrowsAsync<IOException>(() => f.Start())); f.NoSnapshotWrites();
        Assert.DoesNotContain("NextRunCodeAsync", f.Store.Calls); Assert.Equal(0, f.Store.Clears);
    }
    [Fact, Trait("CaseId", "RUN-START-07"), Trait("Classification", "A")]
    public async Task Save_failure_does_not_clear_tracking_or_return_a_readback_result()
    {
        using var f = new AllocationStartFixture(); f.Store.FailOn = "SaveChangesAsync";
        Assert.Same(f.Store.Failure, await Assert.ThrowsAsync<IOException>(() => f.Start()));
        Assert.NotNull(f.Store.SnapshotRun); Assert.Single(f.Store.SnapshotOrders); Assert.Single(f.Store.SnapshotLines); Assert.Single(f.Store.SnapshotPool);
        Assert.Equal(0, f.Store.Saves); Assert.Equal(0, f.Store.Clears); Assert.Equal(1, f.Store.Calls.Count(c => c == "FindViewByBusinessDateAsync"));
        Assert.Equal("SaveChangesAsync", f.Store.Calls.Last()); f.Tokens();
    }
    [Fact, Trait("CaseId", "RUN-START-08"), Trait("Classification", "B")]
    public async Task No_eligible_orders_creates_an_empty_run_without_querying_available_stock()
    {
        using var f = new AllocationStartFixture(); f.Store.Eligible.Clear(); var r = await f.Start(); f.SnapshotHeader(r);
        Assert.Equal(0, r.OrderCount); Assert.Empty(r.Orders); Assert.Empty(r.Pool); Assert.Empty(f.Store.MlorPairs!);
        Assert.DoesNotContain("ListAvailableStockAsync", f.Store.Calls); Assert.Empty(f.Store.SnapshotLines);
    }
    [Fact, Trait("CaseId", "RUN-START-09"), Trait("Classification", "B")]
    public async Task Exact_Vietnam_midnight_uses_the_new_business_date_and_passes_a_UTC_cutoff_to_storage()
    {
        using var f = new AllocationStartFixture(); f.Store.Eligible.Clear();
        var midnight = new DateTimeOffset(2027, 1, 11, 0, 0, 0, TimeSpan.FromHours(7));
        var r = await f.Start(midnight); f.SnapshotHeader(r);
        Assert.Equal(new DateTimeOffset(2027, 1, 10, 17, 0, 0, TimeSpan.Zero), f.Store.EligibleCutoff);
        Assert.Equal(TimeSpan.Zero, f.Store.EligibleCutoff!.Value.Offset); Assert.Equal(midnight.ToUniversalTime(), r.CutoffAt);
        Assert.All(f.Store.SnapshotDateQueries, day => Assert.Equal(new DateOnly(2027, 1, 11), day));
    }
    [Fact, Trait("CaseId", "RUN-START-10"), Trait("Classification", "B")]
    public async Task Another_scheduler_winning_the_transaction_recheck_is_joined_without_new_writes()
    {
        using var f = new AllocationStartFixture(); f.Store.BeforeTransaction = () => f.Store.SnapshotExisting = f.Existing();
        var r = await f.Start(); Assert.Equal("ALT-EXISTING", r.RunCode); Assert.Equal(4, r.Version); f.NoSnapshotWrites(); Assert.Equal(1, f.Store.Clears);
        Assert.Equal(new[] { "FindViewByBusinessDateAsync", "ExecuteInTransactionAsync", "FindByBusinessDateAsync", "ClearTracking", "FindViewByBusinessDateAsync" }, f.Store.Calls);
    }
}
