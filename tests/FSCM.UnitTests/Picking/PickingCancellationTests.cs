using FSCM.Application.Features.Picking;
using FSCM.Domain.Entities;
namespace FSCM.UnitTests.Picking;

[Trait("ProductionMethod", "PickingPlanService.CancelForOrderAsync(Guid orderId, DateTimeOffset now, CancellationToken cancellationToken)")]
public sealed class PickingCancellationTests
{
    private static readonly Guid Order = Guid.Parse("cd100000-0000-0000-0000-000000000001");
    private static readonly Guid List = Guid.Parse("cd100000-0000-0000-0000-000000000002");
    private static readonly DateTimeOffset At = new(2027, 1, 11, 3, 0, 0, TimeSpan.Zero);
    private static PickingList Seed(PickingCaseStore store, Guid? id = null)
    {
        var po = Guid.Parse("cd100000-0000-0000-0000-000000000004");
        if (store.CancellationPurchaseOrders.Count == 0) store.CancellationPurchaseOrders.Add(new PurchaseOrder { Id = po, SalesOrderId = Order, PurchaseOrderCode = "PO-01", Status = "Issued", Version = 1, IssuedAt = At.AddDays(-1), CreatedAt = At.AddDays(-1), UpdatedAt = At.AddDays(-1) });
        var row = new PickingList { Id = id ?? List, PurchaseOrderId = po, WarehouseId = id.HasValue ? Guid.Parse("cd100000-0000-0000-0000-000000000005") : PickingFixture.WarehouseId, PickingCode = id.HasValue ? "PK-02" : "PK-01", Status = "Pending", Version = 3, CreatedAt = At.AddDays(-1), UpdatedAt = At.AddHours(-1) };
        store.CancellationLists.Add(row); store.CancellationItems.Add(new PickingItem { Id = Guid.NewGuid(), PickingListId = row.Id,
            AllocationId = id.HasValue ? Guid.Parse("cd100000-0000-0000-0000-000000000006") : PickingFixture.AllocationId,
            SourceBatchId = id.HasValue ? Guid.Parse("cd100000-0000-0000-0000-000000000007") : PickingFixture.BatchId, RequestedQuantity = 2, Status = "Pending" }); return row;
    }
    private static Task Cancel(PickingCaseStore store, CancellationToken ct) => new PickingPlanService(store).CancelForOrderAsync(Order, At, ct);
    private static void NoCommit(PickingCaseStore store, CancellationToken ct)
    { Assert.Equal(0, store.Saves); Assert.Equal(0, store.Transactions); Assert.Equal(0, store.Clears); Assert.All(store.Calls, c => Assert.Equal(ct, c.Token)); Assert.Empty(store.Shipments); }
    private static void Unchanged(PickingCaseStore store, string status = "Pending")
    { Assert.All(store.CancellationLists, l => { Assert.Equal(status, l.Status); Assert.Equal(3, l.Version); Assert.Equal(At.AddHours(-1), l.UpdatedAt); }); Assert.All(store.CancellationItems, item => Assert.Equal("Pending", item.Status)); }
    [Fact, Trait("CaseId", "PICKING-CANCEL-01"), Trait("Classification", "N")]
    public async Task Open_list_and_its_items_are_marked_without_saving_the_callers_transaction()
    {
        using var token = new CancellationTokenSource(); var store = new PickingCaseStore(); var row = Seed(store); await Cancel(store, token.Token);
        // Cancelled is currently an alias of Exception for the aggregate list, while items use Cancelled.
        Assert.Equal("Exception", row.Status); Assert.Equal(4, row.Version); Assert.Equal(At, row.UpdatedAt); Assert.Equal(At.AddDays(-1), row.CreatedAt); Assert.Equal("Cancelled", Assert.Single(store.CancellationItems).Status); Assert.Equal(2, Assert.Single(store.CancellationItems).RequestedQuantity);
        Assert.Equal(new[] { "ListByOrderAsync", "IsDocumentControlledAsync", "ListItemsByOrderAsync" }, store.Calls.Select(c => c.Method)); NoCommit(store, token.Token);
    }
    [Fact, Trait("CaseId", "PICKING-CANCEL-02"), Trait("Classification", "N")]
    public async Task Multiple_open_lists_are_all_cancelled_after_document_checks_complete()
    {
        using var token = new CancellationTokenSource(); var store = new PickingCaseStore(); Seed(store); var second = Guid.Parse("cd100000-0000-0000-0000-000000000003"); Seed(store, second); await Cancel(store, token.Token);
        Assert.All(store.CancellationLists, l => { Assert.Equal("Exception", l.Status); Assert.Equal(4, l.Version); Assert.Equal(At, l.UpdatedAt); }); Assert.All(store.CancellationItems, i => Assert.Equal("Cancelled", i.Status));
        Assert.Equal(new[] { "ListByOrderAsync", "IsDocumentControlledAsync", "IsDocumentControlledAsync", "ListItemsByOrderAsync" }, store.Calls.Select(c => c.Method)); Assert.Equal(new[] { List, second }, store.Calls.Where(c => c.Method == "IsDocumentControlledAsync").Select(c => (Guid)c.Argument!)); NoCommit(store, token.Token);
    }
    [Fact, Trait("CaseId", "PICKING-CANCEL-03"), Trait("Classification", "A")]
    public async Task Document_controlled_list_blocks_cancellation_before_item_read()
    {
        using var token = new CancellationTokenSource(); var store = new PickingCaseStore(); Seed(store); store.DocumentControlled = true;
        var error = await Assert.ThrowsAsync<PickingOperationException>(() => Cancel(store, token.Token)); Assert.Equal("conflict", error.Code); Assert.Equal("Hủy yêu cầu kho của admin trước khi hủy đơn.", error.Message); Unchanged(store); Assert.Equal(new[] { "ListByOrderAsync", "IsDocumentControlledAsync" }, store.Calls.Select(c => c.Method)); NoCommit(store, token.Token);
    }
    [Fact, Trait("CaseId", "PICKING-CANCEL-04"), Trait("Classification", "A")]
    public async Task Picking_already_started_blocks_list_and_item_mutation()
    {
        using var token = new CancellationTokenSource(); var store = new PickingCaseStore(); Seed(store).Status = "InProgress";
        var error = await Assert.ThrowsAsync<PickingOperationException>(() => Cancel(store, token.Token)); Assert.Equal("conflict", error.Code); Assert.Equal("Order cannot be cancelled after warehouse picking has started.", error.Message); Unchanged(store, "InProgress"); Assert.Equal(new[] { "ListByOrderAsync", "IsDocumentControlledAsync" }, store.Calls.Select(c => c.Method)); NoCommit(store, token.Token);
    }
    [Theory, InlineData("PICKING-CANCEL-05", "ListByOrderAsync", 1), InlineData("PICKING-CANCEL-06", "IsDocumentControlledAsync", 2), InlineData("PICKING-CANCEL-07", "ListItemsByOrderAsync", 3), Trait("Classification", "A")]
    public async Task Provider_failure_before_mutation_preserves_every_tracked_row(string caseId, string failing, int calls)
    {
        using var token = new CancellationTokenSource(); var store = new PickingCaseStore(); Seed(store); var error = new IOException("cancellation dependency unavailable"); store.FailingMethod = failing; store.Failure = error;
        Assert.Same(error, await Assert.ThrowsAsync<IOException>(() => Cancel(store, token.Token))); Unchanged(store); Assert.Equal(new[] { "ListByOrderAsync", "IsDocumentControlledAsync", "ListItemsByOrderAsync" }.Take(calls), store.Calls.Select(c => c.Method)); NoCommit(store, token.Token);
    }
    [Fact, Trait("CaseId", "PICKING-CANCEL-08"), Trait("Classification", "B")]
    public async Task Order_without_picking_documents_has_no_mutations_or_commit()
    { using var token = new CancellationTokenSource(); var store = new PickingCaseStore(); await Cancel(store, token.Token); Assert.Empty(store.CancellationLists); Assert.Empty(store.CancellationItems); Assert.Equal(new[] { "ListByOrderAsync", "ListItemsByOrderAsync" }, store.Calls.Select(c => c.Method)); NoCommit(store, token.Token); }

    [Fact, Trait("CaseId", "PICKING-CANCEL-09"), Trait("Classification", "A")]
    public async Task A_later_started_list_prevents_partial_cancellation_of_an_earlier_open_list()
    {
        using var token = new CancellationTokenSource(); var store = new PickingCaseStore();
        var open = Seed(store);
        var started = Seed(store, Guid.Parse("cd100000-0000-0000-0000-000000000003"));
        started.Status = "InProgress";
        var error = await Assert.ThrowsAsync<PickingOperationException>(() => Cancel(store, token.Token));
        Assert.Equal("conflict", error.Code);
        Assert.Equal("Order cannot be cancelled after warehouse picking has started.", error.Message);
        Assert.Equal("Pending", open.Status); Assert.Equal("InProgress", started.Status);
        Assert.All(store.CancellationLists, row => { Assert.Equal(3, row.Version); Assert.Equal(At.AddHours(-1), row.UpdatedAt); });
        Assert.All(store.CancellationItems, item => Assert.Equal("Pending", item.Status));
        Assert.Equal(new[] { "ListByOrderAsync", "IsDocumentControlledAsync", "IsDocumentControlledAsync" }, store.Calls.Select(c => c.Method));
        NoCommit(store, token.Token);
    }

    [Fact, Trait("CaseId", "PICKING-CANCEL-10"), Trait("Classification", "A")]
    public async Task Caller_cancellation_prevents_document_checks_and_tracked_mutations()
    {
        using var token = new CancellationTokenSource(); var store = new PickingCaseStore(); Seed(store); token.Cancel();
        var error = await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Cancel(store, token.Token));
        Assert.Equal(token.Token, error.CancellationToken);
        Assert.Equal("ListByOrderAsync", Assert.Single(store.Calls).Method);
        Unchanged(store); NoCommit(store, token.Token);
    }
}

internal sealed partial class PickingCaseStore
{
    internal List<PickingList> CancellationLists { get; } = [];
    internal List<PickingItem> CancellationItems { get; } = [];
    internal List<PurchaseOrder> CancellationPurchaseOrders { get; } = [];
    public Task<IReadOnlyCollection<PickingList>> ListByOrderAsync(Guid id, CancellationToken ct)
    { Call(nameof(ListByOrderAsync), id, ct); ct.ThrowIfCancellationRequested(); return Task.FromResult<IReadOnlyCollection<PickingList>>(CancellationLists.Where(x => CancellationPurchaseOrders.Any(po => po.Id == x.PurchaseOrderId && (x.ExecutionOrderId ?? po.SalesOrderId) == id)).OrderBy(x => x.PickingCode, StringComparer.Ordinal).ToArray()); }
    public Task<IReadOnlyCollection<PickingItem>> ListItemsByOrderAsync(Guid id, CancellationToken ct)
    { Call(nameof(ListItemsByOrderAsync), id, ct); var lists = CancellationLists.Where(x => CancellationPurchaseOrders.Any(po => po.Id == x.PurchaseOrderId && (x.ExecutionOrderId ?? po.SalesOrderId) == id)).Select(x => x.Id).ToHashSet(); return Task.FromResult<IReadOnlyCollection<PickingItem>>(CancellationItems.Where(x => lists.Contains(x.PickingListId)).ToArray()); }
}
