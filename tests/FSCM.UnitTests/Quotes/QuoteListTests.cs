using FSCM.Application.Features.Quotes;
using FSCM.Application.Features.Orders;
using FSCM.Domain.Authorization;
using FSCM.Domain.Entities;
using static FSCM.UnitTests.Quotes.QuoteFixture;
namespace FSCM.UnitTests.Quotes;

[Trait("ProductionMethod", "QuoteService.ListForOrderAsync(Guid orderId, Guid actor, string role, CancellationToken ct)")]
public sealed class QuoteListForOrderTests
{
    [Fact, Trait("CaseId", "QUOTE-LIST-ORDER-01"), Trait("Classification", "N")]
    public async Task Visible_quote_revisions_keep_provider_order_and_snapshot_values()
    {
        using var f = new QuoteFixture(); var old = new SalesOrderQuote { Id = Guid.Parse("bb000000-0000-0000-0000-000000000020"), SalesOrderId = OrderId, AllocationRunId = RunId, RevisionNumber = 1, Status = "Expired", TotalAmount = 900, Version = 2, IssuedAt = Now.AddHours(-3), ExpiresAt = Now.AddHours(-2), CreatedAt = Now.AddHours(-3), UpdatedAt = Now.AddHours(-1) }; f.Store.OtherQuotes.Add(new(old, f.Order, f.Store.View!.Retailer, null));
        var result = (await f.List()).ToArray(); Assert.Equal(2, result.Length); f.Detail(result[0]); Assert.Equal(old.Id, result[1].Id); Assert.Equal(1, result[1].RevisionNumber); Assert.Equal("Expired", result[1].Status); Assert.Equal(900m, result[1].TotalAmount); Assert.Equal(Now.AddHours(-3), result[1].IssuedAt); Assert.Equal(Now.AddHours(-2), result[1].ExpiresAt); Assert.Equal(2, result[1].Version); f.NoWrites();
    }

    [Fact, Trait("CaseId", "QUOTE-LIST-ORDER-02"), Trait("Classification", "N")]
    public async Task Accepted_quote_exposes_its_purchase_order_identity()
    {
        using var f = new QuoteFixture(); var po = new PurchaseOrder { Id = Guid.Parse("bb000000-0000-0000-0000-000000000021"), SalesOrderId = OrderId, SalesOrderQuoteId = Id, PurchaseOrderCode = "PO-0000000001", Status = "Issued", PaymentMethod = "Prepaid", Version = 1, IssuedAt = Now.AddMinutes(-20), IssuedByUserId = Actor }; f.Row.Status = "Accepted"; f.Row.Version = 3; f.Row.AcceptedAt = Now.AddMinutes(-30); f.Row.AcceptedByUserId = Actor; f.Row.PurchaseOrderId = po.Id; f.Order.Status = OrderStatuses.ConvertedToPo; f.Order.PaymentMethod = "Prepaid"; f.Order.Version = 5; f.Store.View = f.Store.View! with { PurchaseOrder = po };
        var result = Assert.Single(await f.List()); f.Detail(result, "Accepted", 3); Assert.Equal(po.Id, result.PurchaseOrderId); Assert.Equal("PO-0000000001", result.PurchaseOrderCode); Assert.Equal(Now.AddMinutes(-30), result.AcceptedAt); f.NoWrites();
    }

    [Fact, Trait("CaseId", "QUOTE-LIST-ORDER-03"), Trait("Classification", "N")]
    public async Task Operator_bypasses_retailer_visibility_and_ownership_filtering()
    {
        using var f = new QuoteFixture(); f.Order.ParentSalesOrderId = Guid.Parse("bb000000-0000-0000-0000-000000000010"); f.Order.ReviewedAt = null; f.Store.View!.Retailer.UserAccountId = Guid.Parse("bb000000-0000-0000-0000-000000000011"); f.Detail(Assert.Single(await f.List(SystemRoles.Operator))); Assert.DoesNotContain(f.Store.Calls, c => c.Method == "CanRetailerAccessAsync"); f.NoWrites();
    }

    [Fact, Trait("CaseId", "QUOTE-LIST-ORDER-04"), Trait("Classification", "N")]
    public async Task Pending_request_hides_the_requested_purchase_order_until_acceptance()
    {
        using var f = new QuoteFixture(); f.Request(); var po = new PurchaseOrder { Id = Guid.Parse("bb000000-0000-0000-0000-000000000021"), SalesOrderId = OrderId, PurchaseOrderCode = "PO-0000000001", Status = "Requested", PaymentMethod = "Prepaid", Version = 1 }; f.Row.PurchaseOrderId = po.Id; f.Store.View = f.Store.View! with { PurchaseOrder = po }; var result = Assert.Single(await f.List()); Assert.Equal("YC-0000000001", result.OrderCode); Assert.Equal("Issued", result.Status); Assert.Null(result.PurchaseOrderId); Assert.Null(result.PurchaseOrderCode); f.NoWrites();
    }

    [Fact, Trait("CaseId", "QUOTE-LIST-ORDER-05"), Trait("Classification", "N")]
    public async Task Reviewed_delivery_execution_is_visible_to_its_retailer()
    {
        using var f = new QuoteFixture(); f.Order.ParentSalesOrderId = Guid.Parse("bb000000-0000-0000-0000-000000000010"); f.Order.ReviewedAt = Now.AddMinutes(-30); f.Detail(Assert.Single(await f.List())); Assert.Equal(1, f.Store.Calls.Count(c => c.Method == "CanRetailerAccessAsync")); f.NoWrites();
    }

    [Fact, Trait("CaseId", "QUOTE-LIST-ORDER-06"), Trait("Classification", "A")]
    public async Task Quote_list_store_failure_is_propagated()
    {
        using var f = new QuoteFixture(); var error = new IOException("quote list unavailable"); f.Store.FailingMethod = "ListForOrderAsync"; f.Store.Failure = error; Assert.Same(error, await Assert.ThrowsAsync<IOException>(() => f.List())); f.NoWrites();
    }

    [Fact, Trait("CaseId", "QUOTE-LIST-ORDER-07"), Trait("Classification", "A")]
    public async Task Ownership_lookup_failure_is_propagated()
    {
        using var f = new QuoteFixture(); var error = new IOException("quote access unavailable"); f.Store.FailingMethod = "CanRetailerAccessAsync"; f.Store.Failure = error; Assert.Same(error, await Assert.ThrowsAsync<IOException>(() => f.List())); f.NoWrites();
    }

    [Fact, Trait("CaseId", "QUOTE-LIST-ORDER-08"), Trait("Classification", "B")]
    public async Task Order_without_quotes_returns_an_empty_collection()
    {
        using var f = new QuoteFixture(); f.Store.View = null; Assert.Empty(await f.List()); Assert.DoesNotContain(f.Store.Calls, c => c.Method == "CanRetailerAccessAsync"); f.NoWrites();
    }

    [Fact, Trait("CaseId", "QUOTE-LIST-ORDER-09"), Trait("Classification", "B")]
    public async Task Retailer_with_no_owned_quotes_gets_an_empty_collection()
    {
        using var f = new QuoteFixture(); f.Store.View!.Retailer.UserAccountId = Guid.Parse("bb000000-0000-0000-0000-000000000011"); Assert.Empty(await f.List()); Assert.Equal(1, f.Store.Calls.Count(c => c.Method == "CanRetailerAccessAsync")); f.NoWrites();
    }

    [Fact, Trait("CaseId", "QUOTE-LIST-ORDER-10"), Trait("Classification", "B")]
    public async Task Unreviewed_delivery_execution_is_filtered_before_ownership_queries()
    {
        using var f = new QuoteFixture(); f.Order.ParentSalesOrderId = Guid.Parse("bb000000-0000-0000-0000-000000000010"); f.Order.ReviewedAt = null; Assert.Empty(await f.List()); Assert.DoesNotContain(f.Store.Calls, c => c.Method == "CanRetailerAccessAsync"); f.NoWrites();
    }

}
