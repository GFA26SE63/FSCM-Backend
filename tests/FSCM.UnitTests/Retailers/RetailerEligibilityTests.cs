using FSCM.Application.Features.Retailers;
using static FSCM.UnitTests.Retailers.RetailerFixture;

namespace FSCM.UnitTests.Retailers;

[Trait("ProductionMethod", "RetailerService.CheckOrderEligibilityAsync(Guid salesUserId, Guid retailerId, CancellationToken cancellationToken)")]
public sealed class RetailerEligibilityTests
{
    [Fact, Trait("CaseId", "RETAILER-ELIGIBILITY-01"), Trait("Classification", "N")]
    public async Task Active_sales_and_approved_store_in_the_same_territory_are_eligible()
    {
        using var f = new RetailerFixture(RetailerStatuses.Active); var result = await f.Eligibility();
        Assert.True(result.IsEligible); Assert.Empty(result.Reasons); Assert.Equal(Actor, result.SalesUserId); Assert.Equal(Id, result.RetailerId);
        Assert.Equal(Group, result.SalesGroupId); Assert.Equal("SG01", result.SalesGroupCode); Assert.Equal(RetailerStatuses.Active, result.RetailerStatus); Assert.Equal(7, result.CreditTermDays);
        Assert.Equal(new[] { "FindViewAsync", "IsActiveSalesUserAsync", "FindTerritoryAccessAsync" }, f.Store.Calls.Select(c => c.Method)); f.NoWrites();
    }
    [Fact, Trait("CaseId", "RETAILER-ELIGIBILITY-02"), Trait("Classification", "A")]
    public async Task Missing_retailer_is_reported_before_sales_validation()
    {
        using var f = new RetailerFixture(); f.Store.Row = null; await f.Error(() => f.Eligibility(), "not_found", "Retailer was not found."); Assert.Single(f.Store.Calls);
    }
    [Fact, Trait("CaseId", "RETAILER-ELIGIBILITY-03"), Trait("Classification", "A")]
    public async Task Inactive_sales_user_gets_a_specific_reason_without_territory_lookup()
    {
        using var f = new RetailerFixture(RetailerStatuses.Active); f.Store.ActiveSales = false; Denied(f, await f.Eligibility(), "Only an active Sales user can create a Retailer order.");
        Assert.DoesNotContain(f.Store.Calls, c => c.Method == "FindTerritoryAccessAsync");
    }
    [Fact, Trait("CaseId", "RETAILER-ELIGIBILITY-04"), Trait("Classification", "A")]
    public async Task Inactive_retailer_gets_an_approval_reason_without_territory_lookup()
    {
        using var f = new RetailerFixture(RetailerStatuses.Inactive); Denied(f, await f.Eligibility(), "Retailer must be approved and active before ordering.");
        Assert.DoesNotContain(f.Store.Calls, c => c.Method == "FindTerritoryAccessAsync");
    }
    [Fact, Trait("CaseId", "RETAILER-ELIGIBILITY-05"), Trait("Classification", "A")]
    public async Task Missing_territory_access_is_returned_as_an_ineligibility_reason()
    {
        using var f = new RetailerFixture(RetailerStatuses.Active); f.Store.Territory = false; Denied(f, await f.Eligibility(), "Retailer is outside the Sales user's assigned territory.");
        Assert.Equal((Actor, Id), f.Store.Calls.Last().Argument);
    }
    [Fact, Trait("CaseId", "RETAILER-ELIGIBILITY-06"), Trait("Classification", "A")]
    public async Task Retailer_lookup_failure_propagates_without_state_changes()
    {
        using var f = new RetailerFixture(RetailerStatuses.Active); var failure = new IOException("retailer lookup failed"); f.Store.Failure = failure; f.Store.FailingMethod = "FindViewAsync";
        Assert.Same(failure, await Assert.ThrowsAsync<IOException>(() => f.Eligibility())); Assert.Equal(RetailerStatuses.Active, f.Row.Status); f.NoWrites();
    }
    [Fact, Trait("CaseId", "RETAILER-ELIGIBILITY-07"), Trait("Classification", "B")]
    public async Task Zero_credit_days_does_not_make_an_otherwise_eligible_retailer_ineligible()
    {
        using var f = new RetailerFixture(RetailerStatuses.Active); f.Row.CreditTermDays = 0; var result = await f.Eligibility();
        Assert.True(result.IsEligible); Assert.Empty(result.Reasons); Assert.Equal(0, result.CreditTermDays); Assert.Equal(Group, result.SalesGroupId); Assert.Equal("SG01", result.SalesGroupCode); f.NoWrites();
    }
    [Fact, Trait("CaseId", "RETAILER-ELIGIBILITY-08"), Trait("Classification", "A")]
    public async Task Multiple_failed_prerequisites_accumulate_reasons_in_order_without_territory_lookup()
    {
        using var f = new RetailerFixture(RetailerStatuses.Inactive); f.Store.ActiveSales = false;
        var result = await f.Eligibility(); Assert.False(result.IsEligible);
        Assert.Equal(new[] { "Only an active Sales user can create a Retailer order.", "Retailer must be approved and active before ordering." }, result.Reasons);
        Assert.Null(result.SalesGroupId); Assert.Null(result.SalesGroupCode); Assert.Equal(Actor, result.SalesUserId); Assert.Equal(Id, result.RetailerId);
        Assert.DoesNotContain(f.Store.Calls, c => c.Method == "FindTerritoryAccessAsync"); f.NoWrites();
    }
    [Fact, Trait("CaseId", "RETAILER-ELIGIBILITY-09"), Trait("Classification", "A")]
    public async Task Sales_status_provider_failure_does_not_return_a_partially_assessed_eligibility()
    {
        using var f = new RetailerFixture(RetailerStatuses.Active); var error = new IOException("sales status unavailable");
        f.Store.FailingMethod = "IsActiveSalesUserAsync"; f.Store.Failure = error;
        Assert.Same(error, await Assert.ThrowsAsync<IOException>(() => f.Eligibility()));
        Assert.Equal(new[] { "FindViewAsync", "IsActiveSalesUserAsync" }, f.Store.Calls.Select(c => c.Method)); f.NoWrites();
    }
    [Fact, Trait("CaseId", "RETAILER-ELIGIBILITY-10"), Trait("Classification", "A")]
    public async Task Territory_provider_failure_is_not_reported_as_an_outside_territory_business_result()
    {
        using var f = new RetailerFixture(RetailerStatuses.Active); var error = new IOException("territory unavailable");
        f.Store.FailingMethod = "FindTerritoryAccessAsync"; f.Store.Failure = error;
        Assert.Same(error, await Assert.ThrowsAsync<IOException>(() => f.Eligibility()));
        Assert.Equal(new[] { "FindViewAsync", "IsActiveSalesUserAsync", "FindTerritoryAccessAsync" }, f.Store.Calls.Select(c => c.Method)); f.NoWrites();
    }
    private static void Denied(RetailerFixture f, RetailerOrderEligibility result, string reason)
    {
        Assert.False(result.IsEligible); Assert.Equal(new[] { reason }, result.Reasons); Assert.Null(result.SalesGroupId); Assert.Null(result.SalesGroupCode);
        Assert.Equal(Actor, result.SalesUserId); Assert.Equal(Id, result.RetailerId); Assert.Equal(f.Row.Status, result.RetailerStatus); Assert.Equal(7, result.CreditTermDays); f.NoWrites();
    }
}
