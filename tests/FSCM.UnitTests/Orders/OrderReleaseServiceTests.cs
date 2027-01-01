using FSCM.Application.Features.Orders;
using static FSCM.UnitTests.Orders.ReleaseFixture;
namespace FSCM.UnitTests.Orders;

[Trait("ProductionMethod", "OrderReleaseService.ReleaseAsync(Guid salesOrderId, Guid actorUserId, string referenceCode, CancellationToken cancellationToken)")]
public sealed class OrderReleaseServiceTests
{
    [Fact, Trait("CaseId", "ORDER-RELEASE-01"), Trait("Classification", "N")]
    public async Task Releasing_one_hold_changes_only_reserved_stock_and_records_the_release()
    {
        using var f = new ReleaseFixture(); var result = await f.Release(); f.Released(result); var tx = Assert.Single(f.Store.Transactions); Assert.Equal(f.Store.Held[0].Allocation.Id, tx.SourceId); Assert.Equal(-5m, tx.ReservedQuantityDelta); Assert.Equal(5m, tx.ReservedQuantityAfter); Assert.Empty(f.Store.Removed);
    }

    [Fact, Trait("CaseId", "ORDER-RELEASE-02"), Trait("Classification", "N")]
    public async Task Two_holds_on_the_same_balance_are_released_cumulatively()
    {
        using var f = new ReleaseFixture(); var first = f.Store.Held[0]; first.Reservation.Quantity = 3; first.Allocation.AllocatedQuantity = 3; first.Allocation.GrossAmount = 300; first.Allocation.NetAmount = 300; var second = f.Hold(Guid.Parse("bc000000-0000-0000-0000-000000000020"), Guid.Parse("bc000000-0000-0000-0000-000000000021"), 2, 2); f.Store.Held.Add(second); f.Released(await f.Release(), 2, 5, version: 4); Assert.Equal(new[] { -3m, -2m }, f.Store.Transactions.Select(t => t.ReservedQuantityDelta)); Assert.Equal(new[] { 7m, 5m }, f.Store.Transactions.Select(t => t.ReservedQuantityAfter)); Assert.Equal(new[] { first.Allocation.Id, second.Allocation.Id }, f.Store.Transactions.Select(t => t.SourceId));
    }

    [Fact, Trait("CaseId", "ORDER-RELEASE-03"), Trait("Classification", "N")]
    public async Task Removing_one_order_share_keeps_a_sheet_used_by_another_order()
    {
        using var f = new ReleaseFixture(); var share = f.Share(2); f.Released(await f.Release(), pickingRows: 1); Assert.Equal("Cancelled", share.Item.Status); Assert.Equal("Pending", share.List.Status); Assert.Same(share.Item, Assert.Single(f.Store.Removed)); Assert.Equal(1, f.Store.Calls.Count(c => c.Method == "CountPickingItemsAsync"));
    }

    [Fact, Trait("CaseId", "ORDER-RELEASE-04"), Trait("Classification", "A")]
    public async Task Started_picking_blocks_release_before_plan_or_stock_changes()
    {
        using var f = new ReleaseFixture(); var share = f.Share(); share.List.Status = "InProgress"; share.Item.PickedQuantity = 1; share.Item.Status = "InProgress"; await f.Error("Warehouse picking has started on sheet PK-0001; this order can no longer be cancelled here."); Assert.Empty(f.Store.Removed); Assert.Equal(10m, f.Balance.ReservedQuantity); Assert.DoesNotContain(f.Store.Calls, c => c.Method == "LeaveTentativePlanAsync");
    }

    [Fact, Trait("CaseId", "ORDER-RELEASE-05"), Trait("Classification", "A")]
    public async Task Reservation_larger_than_reserved_balance_is_rejected()
    {
        using var f = new ReleaseFixture(); f.Balance.ReservedQuantity = 4; f.Balance.AvailableQuantity = 16; await f.Error("Batch B01 holds 4 reserved but this order alone is holding 5."); Assert.Equal("Active", f.Store.Held[0].Reservation.Status); Assert.Equal(4m, f.Balance.ReservedQuantity); Assert.Equal(2, f.Balance.Version);
    }

    [Fact, Trait("CaseId", "ORDER-RELEASE-06"), Trait("Classification", "A")]
    public async Task Held_allocation_lookup_failure_is_propagated_after_tentative_cleanup_call()
    {
        using var f = new ReleaseFixture(); var error = new IOException("held stock unavailable"); f.Store.FailingMethod = "ListHeldAllocationsAsync"; f.Store.Failure = error; Assert.Same(error, await Assert.ThrowsAsync<IOException>(() => f.Release())); Assert.Contains(f.Store.Calls, c => c.Method == "LeaveTentativePlanAsync"); Assert.Empty(f.Store.Transactions); Assert.Equal(10m, f.Balance.ReservedQuantity); f.Tokens();
    }

    [Fact, Trait("CaseId", "ORDER-RELEASE-07"), Trait("Classification", "A")]
    public async Task Picking_lookup_failure_stops_before_tentative_cleanup()
    {
        using var f = new ReleaseFixture(); var error = new IOException("picking shares unavailable"); f.Store.FailingMethod = "ListPickingSharesAsync"; f.Store.Failure = error; Assert.Same(error, await Assert.ThrowsAsync<IOException>(() => f.Release())); Assert.DoesNotContain(f.Store.Calls, c => c.Method == "LeaveTentativePlanAsync"); Assert.Empty(f.Store.Transactions); Assert.Empty(f.Store.Removed); f.Tokens();
    }

    [Fact, Trait("CaseId", "ORDER-RELEASE-08"), Trait("Classification", "B")]
    public async Task Order_without_holds_or_picking_rows_returns_zero_counts()
    {
        using var f = new ReleaseFixture(); f.Store.Held.Clear(); Assert.Equal(new OrderReleaseOutcome(0, 0, 0), await f.Release()); Assert.Empty(f.Store.Transactions); Assert.Empty(f.Store.Removed); Assert.Equal(10m, f.Balance.ReservedQuantity); Assert.Equal(2, f.Balance.Version); Assert.Contains(f.Store.Calls, c => c.Method == "LeaveTentativePlanAsync"); f.Tokens();
    }

    [Fact, Trait("CaseId", "ORDER-RELEASE-09"), Trait("Classification", "B")]
    public async Task Releasing_exactly_the_reserved_amount_reaches_zero_without_negative_stock()
    {
        using var f = new ReleaseFixture(); f.Balance.ReservedQuantity = 5; f.Balance.AvailableQuantity = 15; Assert.Equal(new OrderReleaseOutcome(1, 5, 0), await f.Release()); Assert.Equal(20m, f.Balance.PhysicalQuantity); Assert.Equal(0m, f.Balance.ReservedQuantity); Assert.Equal(20m, f.Balance.AvailableQuantity); Assert.Equal(3, f.Balance.Version); var tx = Assert.Single(f.Store.Transactions); Assert.Equal(-5m, tx.ReservedQuantityDelta); Assert.Equal(0m, tx.ReservedQuantityAfter); Assert.Equal("Released", f.Store.Held[0].Reservation.Status); f.Tokens();
    }

    [Fact, Trait("CaseId", "ORDER-RELEASE-10"), Trait("Classification", "B")]
    public async Task Removing_the_last_owned_item_closes_the_empty_sheet_as_an_exception()
    {
        using var f = new ReleaseFixture(); var share = f.Share(1); f.Released(await f.Release(), pickingRows: 1); Assert.Equal(FSCM.Application.Features.Picking.PickingListStatuses.Exception, share.List.Status); Assert.Equal("Cancelled", share.Item.Status); Assert.Same(share.Item, Assert.Single(f.Store.Removed));
    }

}
