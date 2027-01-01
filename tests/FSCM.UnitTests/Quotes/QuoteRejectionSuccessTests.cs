using FSCM.Application.Features.Orders;
using FSCM.Application.Features.Quotes;
using FSCM.Domain.Authorization;
using FSCM.UnitTests.Orders;
using static FSCM.UnitTests.Quotes.QuoteFixture;
namespace FSCM.UnitTests.Quotes;
[Trait("ProductionMethod", "QuoteService.RejectAsync(Guid id, int expectedVersion, string reason, Guid actor, string role, CancellationToken ct)")]
public sealed class QuoteRejectionSuccessTests
{
    private static ReleaseFixture Release()
    {
        var f = new ReleaseFixture(); f.Store.TargetOrderId = OrderId;
        var held = Assert.Single(f.Store.Held); held.Allocation.UnitPrice = 200; held.Allocation.GrossAmount = 1000; held.Allocation.NetAmount = 1000;
        return f;
    }
    private static void Rejected(QuoteFixture f, ReleaseFixture release, SalesOrderQuoteResult result, string reason)
    {
        Assert.Equal(Id, result.Id); Assert.Equal(OrderId, result.SalesOrderId); Assert.Equal("DH-0000000001", result.OrderCode);
        Assert.Equal("Rejected", result.Status); Assert.Equal(3, result.Version); Assert.Equal(reason, result.RejectionReason);
        Assert.Equal(Now, result.AcceptedAt); Assert.Equal(1000m, result.TotalAmount); Assert.Null(result.PurchaseOrderId); Assert.Null(result.PurchaseOrderCode);
        Assert.Equal("Rejected", f.Row.Status); Assert.Equal(Actor, f.Row.AcceptedByUserId); Assert.Equal(Now, f.Row.UpdatedAt);
        Assert.Equal(OrderStatuses.QuoteRejected, f.Order.Status); Assert.Equal(4, f.Order.Version); Assert.Equal(Now, f.Order.UpdatedAt);
        var history = Assert.Single(f.Store.History); Assert.Equal(OrderId, history.SalesOrderId); Assert.Equal("Quoted", history.FromStatus);
        Assert.Equal(OrderStatuses.QuoteRejected, history.ToStatus); Assert.Equal(Actor, history.ChangedByUserId); Assert.Equal(reason, history.Reason); Assert.Equal(Now, history.ChangedAt);
        Assert.Equal(1, f.Store.Saves); Assert.Empty(f.Plans.Calls);
        var held = Assert.Single(release.Store.Held); Assert.Equal("Released", held.Reservation.Status); Assert.Equal(Now, held.Reservation.ReleasedAt); Assert.Equal("Released", held.Allocation.Status);
        Assert.Equal(20m, release.Balance.PhysicalQuantity); Assert.Equal(5m, release.Balance.ReservedQuantity); Assert.Equal(15m, release.Balance.AvailableQuantity);
        var transaction = Assert.Single(release.Store.Transactions); Assert.Equal(-5m, transaction.ReservedQuantityDelta); Assert.Equal(0m, transaction.PhysicalQuantityDelta);
        Assert.Equal(Actor, transaction.CreatedByUserId); Assert.Equal("DH-0000000001", transaction.ReferenceCode);
        Assert.All(release.Store.Calls, call => Assert.Equal(f.Token, call.Token)); f.Tokens();
    }
    [Fact, Trait("CaseId", "QUOTE-REJECT-08"), Trait("Classification", "N")]
    public async Task Retailer_rejection_trims_reason_releases_reservations_and_records_history()
    {
        using var f = new QuoteFixture(); using var release = Release();
        Rejected(f, release, await f.WithRelease(release.Service).RejectAsync(Id, 2, "  Not needed  ", Actor, SystemRoles.Retailer, f.Token), "Not needed");
        Assert.Contains(f.Store.Calls, call => call.Method == "CanRetailerAccessAsync");
    }
    [Fact, Trait("CaseId", "QUOTE-REJECT-09"), Trait("Classification", "N")]
    public async Task Admin_can_reject_an_unreviewed_execution_without_retailer_ownership()
    {
        using var f = new QuoteFixture(); using var release = Release();
        f.Order.ParentSalesOrderId = Guid.NewGuid(); f.Store.View!.Retailer.UserAccountId = Guid.NewGuid();
        Rejected(f, release, await f.WithRelease(release.Service).RejectAsync(Id, 2, "Staff decision", Actor, SystemRoles.Admin, f.Token), "Staff decision");
        Assert.DoesNotContain(f.Store.Calls, call => call.Method == "CanRetailerAccessAsync"); Assert.Null(f.Order.ReviewedAt);
    }
    [Fact, Trait("CaseId", "QUOTE-REJECT-10"), Trait("Classification", "B")]
    public async Task Pending_quote_at_its_expiry_can_still_be_rejected_before_the_expiry_worker_changes_status()
    {
        using var f = new QuoteFixture(); using var release = Release(); f.Row.ExpiresAt = Now;
        Rejected(f, release, await f.WithRelease(release.Service).RejectAsync(Id, 2, "No longer needed", Actor, SystemRoles.Retailer, f.Token), "No longer needed");
        Assert.Equal(Now, f.Row.ExpiresAt);
    }
}
