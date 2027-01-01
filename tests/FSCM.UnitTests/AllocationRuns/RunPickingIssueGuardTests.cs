using FSCM.Application.Features.AllocationRuns;
using FSCM.Application.Features.Quotes;
using FSCM.Domain.Entities;
using FSCM.UnitTests.Quotes;
using static FSCM.UnitTests.AllocationRuns.AllocationRunReadFixture;
namespace FSCM.UnitTests.AllocationRuns;
[Trait("ProductionMethod", "RunPickingIssueService.IssueAsync(Guid runId, CancellationToken cancellationToken)")]
public sealed class RunPickingIssueGuardTests
{
    private sealed class Clock : TimeProvider { internal int Calls; public override DateTimeOffset GetUtcNow() { Calls++; return At; } }
    private sealed class Fixture : IDisposable
    {
        internal readonly AllocationPlanStore Store = new(); internal readonly QuoteCaseStore Quotes = new();
        internal readonly Clock Time = new(); internal readonly CancellationTokenSource Cancellation = new();
        internal readonly Guid Warehouse = Guid.NewGuid(), Batch = Guid.NewGuid(), Product = Guid.NewGuid();
        internal Fixture()
        {
            Store.LockedRun = new AllocationRun { Id = Id, RunCode = "ALT-DH-0000000001-01", Status = "Succeeded", Version = 4 };
            Store.ApprovedPlan = new AllocationPlanVersion { Id = Guid.NewGuid(), AllocationRunId = Id, Status = "Approved", VersionNumber = 1 };
            foreach (var (code, quantity) in new[] { ("DH-02", 3m), ("DH-01", 2m) })
            {
                var order = Guid.NewGuid(); var salesLine = Guid.NewGuid(); var line = new AllocationRunLine
                { Id = Guid.NewGuid(), AllocationRunOrderId = Guid.NewGuid(), SalesOrderLineId = salesLine, ProductId = Product, SkuSnapshot = "SKU-A", OrderedQuantity = quantity, AllocatedQuantity = quantity, LineNumber = 1 };
                var allocation = new AllocationRunAllocation { Id = Guid.NewGuid(), AllocationRunId = Id, AllocationPlanVersionId = Store.ApprovedPlan.Id,
                    AllocationRunLineId = line.Id, WarehouseId = Warehouse, BatchId = Batch, Quantity = quantity, Sequence = 1 };
                Store.Pickable.Add(new(allocation, line, Guid.NewGuid(), order, salesLine, code, "B-01"));
                var po = new PurchaseOrder { Id = Guid.NewGuid(), SalesOrderId = order, PurchaseOrderCode = "PO-" + code, Status = "Issued" };
                Quotes.OtherQuotes.Add(new(new SalesOrderQuote { Id = Guid.NewGuid(), SalesOrderId = order, AllocationRunId = Id, Status = "Accepted", PurchaseOrderId = po.Id },
                    new SalesOrder { Id = order, RetailerId = Actor, OrderCode = code, Status = "ConvertedToPo" }, new Retailer { Id = Actor, UserAccountId = Actor }, po));
            }
        }
        internal async Task<IReadOnlyCollection<RunPickingListResult>> Issue()
        {
            try { return await new RunPickingIssueService(Store, Time, Quotes).IssueAsync(Id, Cancellation.Token); }
            finally { Assert.All(Store.Tokens, ct => Assert.Equal(Cancellation.Token, ct)); Assert.All(Quotes.Calls, call => Assert.Equal(Cancellation.Token, call.Token)); }
        }
        internal RunPickingList Existing()
        {
            var list = new RunPickingList { Id = Guid.NewGuid(), AllocationRunId = Id, AllocationPlanVersionId = Store.ApprovedPlan!.Id,
                WarehouseId = Warehouse, PickingCode = "PS-EXISTING", Status = "Picking", Version = 2, IssuedAt = At.AddHours(-1), StartedAt = At.AddMinutes(-5) };
            var gather = new RunPickingGather { Id = Guid.NewGuid(), RunPickingListId = list.Id, ProductId = Product, BatchId = Batch, BatchCodeSnapshot = "B-01", SkuSnapshot = "SKU-A", RequiredQuantity = 5, PickedQuantity = 2, Status = "Pending" };
            Store.PickingLists.Add(list); Store.PickingGathers.Add(gather);
            foreach (var row in Store.Pickable) Store.PickingSplits.Add(new RunPickingSplit { Id = Guid.NewGuid(), RunPickingGatherId = gather.Id,
                AllocationRunAllocationId = row.Allocation.Id, AllocationRunLineId = row.Line.Id, AllocationPlanPriceId = row.AllocationPlanPriceId,
                SalesOrderId = row.SalesOrderId, SalesOrderLineId = row.SalesOrderLineId, OrderCodeSnapshot = row.OrderCode, Quantity = row.Allocation.Quantity, PickedQuantity = row.OrderCode == "DH-01" ? 2 : 0 });
            return list;
        }
        internal void NoWrites()
        { Assert.Empty(Store.PickingLists); Assert.Empty(Store.PickingGathers); Assert.Empty(Store.PickingSplits); Assert.Equal(0, Store.Saves); Assert.Equal(0, Store.Clears); }
        public void Dispose() => Cancellation.Dispose();
    }
    [Fact, Trait("CaseId", "RUN-PICKING-ISSUE-01"), Trait("Classification", "A")]
    public async Task Unknown_run_is_reported_before_picking_reads()
    {
        using var f = new Fixture(); f.Store.LockedRun = null;
        var error = await Assert.ThrowsAsync<AllocationRunOperationException>(() => f.Issue());
        Assert.Equal("not_found", error.Code); Assert.Equal("Allocation run was not found.", error.Message);
        Assert.Equal(["FindRunForUpdateAsync"], f.Store.Calls); Assert.Equal(0, f.Time.Calls); f.NoWrites();
    }
    [Fact, Trait("CaseId", "RUN-PICKING-ISSUE-02"), Trait("Classification", "A")]
    public async Task Unapproved_run_cannot_issue_picking_documents()
    {
        using var f = new Fixture(); f.Store.LockedRun!.Status = "OutOfStock";
        var error = await Assert.ThrowsAsync<AllocationRunOperationException>(() => f.Issue());
        Assert.Equal("conflict", error.Code); Assert.Equal("Run ALT-DH-0000000001-01 is OutOfStock; only an approved run issues picking sheets.", error.Message);
        Assert.Equal(4, f.Store.LockedRun.Version); f.NoWrites();
    }
    [Fact, Trait("CaseId", "RUN-PICKING-ISSUE-03"), Trait("Classification", "A")]
    public async Task Run_lookup_failure_prevents_document_work()
    {
        using var f = new Fixture(); f.Store.FailOn = "FindRunForUpdateAsync";
        Assert.Same(f.Store.Failure, await Assert.ThrowsAsync<IOException>(() => f.Issue())); Assert.Single(f.Store.Calls); f.NoWrites();
    }
    [Fact, Trait("CaseId", "RUN-PICKING-ISSUE-04"), Trait("Classification", "N")]
    public async Task Accepted_orders_share_one_batch_gather_but_keep_independent_price_linked_splits()
    {
        using var f = new Fixture(); var result = Assert.Single(await f.Issue());
        Assert.Equal("PS-ALT-DH-0000000001-01-01", result.PickingCode); Assert.Equal(Id, result.AllocationRunId);
        Assert.Equal(f.Store.ApprovedPlan!.Id, result.AllocationPlanVersionId); Assert.Equal(f.Warehouse, result.WarehouseId);
        Assert.Equal("Issued", result.Status); Assert.Equal(At, result.IssuedAt); Assert.Equal(0, result.Version);
        var gather = Assert.Single(result.Gathers); Assert.Equal(f.Product, gather.ProductId); Assert.Equal(f.Batch, gather.BatchId);
        Assert.Equal("SKU-A", gather.Sku); Assert.Equal("B-01", gather.BatchCode); Assert.Equal(5m, gather.RequiredQuantity); Assert.Equal(0m, gather.PickedQuantity); Assert.Equal("Pending", gather.Status);
        Assert.Equal(["DH-01", "DH-02"], gather.Splits.Select(x => x.OrderCode)); Assert.Equal([2m, 3m], gather.Splits.Select(x => x.Quantity));
        foreach (var split in gather.Splits)
        {
            var input = f.Store.Pickable.Single(x => x.OrderCode == split.OrderCode);
            Assert.Equal(input.Allocation.Id, split.AllocationRunAllocationId); Assert.Equal(input.AllocationPlanPriceId, split.AllocationPlanPriceId);
            Assert.Equal(input.SalesOrderId, split.SalesOrderId); Assert.Equal(0m, split.PickedQuantity);
        }
        Assert.Single(f.Store.PickingLists); Assert.Single(f.Store.PickingGathers); Assert.Equal(2, f.Store.PickingSplits.Count);
        Assert.Equal(1, f.Store.Saves); Assert.Equal(1, f.Store.Clears); Assert.Equal(4, f.Store.LockedRun!.Version);
        Assert.Empty(f.Store.Allocations); Assert.Empty(f.Store.Prices);
    }
    [Fact, Trait("CaseId", "RUN-PICKING-ISSUE-05"), Trait("Classification", "N")]
    public async Task Already_issued_list_is_returned_without_resetting_picked_quantities_or_saving()
    {
        using var f = new Fixture(); var before = f.Existing(); var result = Assert.Single(await f.Issue());
        Assert.Equal(before.Id, result.Id); Assert.Equal("PS-EXISTING", result.PickingCode); Assert.Equal("Picking", result.Status);
        Assert.Equal(2, result.Version); Assert.Equal(2m, Assert.Single(result.Gathers).PickedQuantity);
        Assert.Equal(["FindRunForUpdateAsync", "ListRunPickingListsAsync"], f.Store.Calls); Assert.Equal(0, f.Store.Saves); Assert.Equal(0, f.Time.Calls); Assert.Empty(f.Quotes.Calls);
    }
    [Fact, Trait("CaseId", "RUN-PICKING-ISSUE-06"), Trait("Classification", "A")]
    public async Task Approved_run_without_an_approved_plan_cannot_issue()
    {
        using var f = new Fixture(); f.Store.ApprovedPlan = null;
        var error = await Assert.ThrowsAsync<AllocationRunOperationException>(() => f.Issue());
        Assert.Equal("conflict", error.Code); Assert.Equal("Run ALT-DH-0000000001-01 has no approved plan version.", error.Message); f.NoWrites();
    }
    [Fact, Trait("CaseId", "RUN-PICKING-ISSUE-07"), Trait("Classification", "A")]
    public async Task Missing_accepted_quotes_blocks_all_documents_before_clock_or_save()
    {
        using var f = new Fixture(); f.Quotes.OtherQuotes.Clear();
        var error = await Assert.ThrowsAsync<AllocationRunOperationException>(() => f.Issue());
        Assert.Equal("conflict", error.Code); Assert.Equal("Run ALT-DH-0000000001-01 has orders without a retailer-accepted quote and PO: 2.", error.Message);
        Assert.Equal(0, f.Time.Calls); f.NoWrites();
    }
    [Fact, Trait("CaseId", "RUN-PICKING-ISSUE-08"), Trait("Classification", "B")]
    public async Task Zero_pickable_allocations_is_rejected_without_empty_picking_sheets()
    {
        using var f = new Fixture(); f.Store.Pickable.Clear();
        var error = await Assert.ThrowsAsync<AllocationRunOperationException>(() => f.Issue());
        Assert.Equal("conflict", error.Code); Assert.Equal("Run ALT-DH-0000000001-01 allocated nothing, so there is nothing to pick.", error.Message); f.NoWrites();
    }
    [Fact, Trait("CaseId", "RUN-PICKING-ISSUE-09"), Trait("Classification", "B")]
    public async Task Concurrent_issuance_detected_inside_transaction_is_reloaded_without_duplicate_rows()
    {
        using var f = new Fixture(); f.Store.BeforeTransaction = () => f.Existing();
        var result = Assert.Single(await f.Issue()); Assert.Equal("PS-EXISTING", result.PickingCode);
        Assert.Single(f.Store.PickingLists); Assert.Single(f.Store.PickingGathers); Assert.Equal(2, f.Store.PickingSplits.Count);
        Assert.Equal(0, f.Store.Saves); Assert.Equal(1, f.Store.Clears); Assert.Equal(0, f.Time.Calls); Assert.Empty(f.Quotes.Calls);
    }
    [Fact, Trait("CaseId", "RUN-PICKING-ISSUE-10"), Trait("Classification", "A")]
    public async Task Save_failure_propagates_with_staged_documents_and_no_successful_commit_claim()
    {
        using var f = new Fixture(); f.Store.FailOn = "SaveChangesAsync";
        Assert.Same(f.Store.Failure, await Assert.ThrowsAsync<IOException>(() => f.Issue()));
        Assert.Single(f.Store.PickingLists); Assert.Single(f.Store.PickingGathers); Assert.Equal(2, f.Store.PickingSplits.Count);
        Assert.Equal(0, f.Store.Saves); Assert.Equal(0, f.Store.Clears);
    }
}
