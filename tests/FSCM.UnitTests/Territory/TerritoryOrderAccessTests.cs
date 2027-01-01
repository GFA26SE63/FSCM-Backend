using FSCM.Application.Features.Territory;
using static FSCM.UnitTests.Territory.TerritoryAssignmentFixture;
namespace FSCM.UnitTests.Territory;

[Trait("ProductionMethod", "TerritoryService.CheckOrderAccessAsync(Guid userId, Guid retailerId, CancellationToken cancellationToken)")]
public sealed class TerritoryOrderAccessTests
{
    private static Task<TerritoryOrderAccessResult> Read(TerritoryAssignmentFixture f) => f.Service.CheckOrderAccessAsync(SalesId, RetailerId, f.Token);
    private static async Task Denied(TerritoryAssignmentFixture f, string reason, params string[] calls)
    { Assert.Equal(new TerritoryOrderAccessResult(SalesId, RetailerId, false, null, null, reason), await Read(f)); Assert.Equal(calls, f.Store.Calls.Select(c => c.Method)); f.NoWrites(); }
    private static async Task Allowed(TerritoryAssignmentFixture f)
    {
        Assert.Equal(new TerritoryOrderAccessResult(SalesId, RetailerId, true, SourceId, "HCM-A", null), await Read(f));
        Assert.Equal(new[] { "FindUserAsync", "FindRetailerAsync", "FindOrderAccessAsync" }, f.Store.Calls.Select(c => c.Method)); Assert.Equal((SalesId, RetailerId), f.Store.Calls[2].Argument); f.NoWrites();
    }
    [Fact, Trait("CaseId", "TERRITORY-ORDER-ACCESS-01"), Trait("Classification", "N")]
    public async Task Active_sales_with_current_group_membership_and_retailer_assignment_can_order()
    { using var f = new TerritoryAssignmentFixture(); f.Member(); f.Assignment(); await Allowed(f); }
    [Fact, Trait("CaseId", "TERRITORY-ORDER-ACCESS-02"), Trait("Classification", "N")]
    public async Task Group_access_is_not_restricted_to_the_assignment_responsible_sales_user()
    { using var f = new TerritoryAssignmentFixture(); f.Member(); f.Assignment().ResponsibleSalesUserId = Guid.Parse("dd000000-0000-0000-0000-000000000002"); await Allowed(f); }
    [Fact, Trait("CaseId", "TERRITORY-ORDER-ACCESS-03"), Trait("Classification", "A")]
    public async Task Unknown_sales_user_is_reported_before_retailer_lookup()
    { using var f = new TerritoryAssignmentFixture(); f.Store.User = null; await f.Error(() => Read(f), "not_found", "Sales user was not found."); Assert.Equal("FindUserAsync", Assert.Single(f.Store.Calls).Method); }
    [Fact, Trait("CaseId", "TERRITORY-ORDER-ACCESS-04"), Trait("Classification", "A")]
    public async Task Active_user_with_a_different_role_receives_an_explicit_denial()
    { using var f = new TerritoryAssignmentFixture(); f.Store.User!.Role = "SalesManager"; await Denied(f, "Only an active Sales user can create a Retailer order.", "FindUserAsync"); }
    [Fact, Trait("CaseId", "TERRITORY-ORDER-ACCESS-05"), Trait("Classification", "A")]
    public async Task Inactive_sales_user_is_denied_before_retailer_lookup()
    { using var f = new TerritoryAssignmentFixture(); f.Store.User!.IsActive = false; await Denied(f, "Only an active Sales user can create a Retailer order.", "FindUserAsync"); }
    [Fact, Trait("CaseId", "TERRITORY-ORDER-ACCESS-06"), Trait("Classification", "A")]
    public async Task Unknown_retailer_is_reported_before_access_lookup()
    { using var f = new TerritoryAssignmentFixture(); f.Store.Retailer = null; await f.Error(() => Read(f), "not_found", "Retailer was not found."); Assert.Equal(new[] { "FindUserAsync", "FindRetailerAsync" }, f.Store.Calls.Select(c => c.Method)); }
    [Fact, Trait("CaseId", "TERRITORY-ORDER-ACCESS-07"), Trait("Classification", "A")]
    public async Task Inactive_retailer_is_denied_before_access_lookup()
    { using var f = new TerritoryAssignmentFixture(); f.Store.Retailer!.Status = "Inactive"; await Denied(f, "Retailer must be approved and active before ordering.", "FindUserAsync", "FindRetailerAsync"); }
    [Fact, Trait("CaseId", "TERRITORY-ORDER-ACCESS-08"), Trait("Classification", "B")]
    public async Task No_memberships_means_no_assigned_territory_access()
    { using var f = new TerritoryAssignmentFixture(); f.Assignment(); await Denied(f, "Retailer is outside the Sales user's assigned territory.", "FindUserAsync", "FindRetailerAsync", "FindOrderAccessAsync"); }
    [Fact, Trait("CaseId", "TERRITORY-ORDER-ACCESS-09"), Trait("Classification", "B")]
    public async Task No_retailer_assignments_means_no_territory_access()
    { using var f = new TerritoryAssignmentFixture(); f.Member(); await Denied(f, "Retailer is outside the Sales user's assigned territory.", "FindUserAsync", "FindRetailerAsync", "FindOrderAccessAsync"); }
    [Fact, Trait("CaseId", "TERRITORY-ORDER-ACCESS-10"), Trait("Classification", "A")]
    public async Task Access_provider_failure_is_propagated_without_writes()
    { using var f = new TerritoryAssignmentFixture(); var error = new IOException("territory access unavailable"); f.Store.AccessReadFailure = error; Assert.Same(error, await Assert.ThrowsAsync<IOException>(() => Read(f))); Assert.Equal(new[] { "FindUserAsync", "FindRetailerAsync", "FindOrderAccessAsync" }, f.Store.Calls.Select(c => c.Method)); f.NoWrites(); }
}

internal sealed partial class AssignmentStoreSpy
{
    internal Exception? AccessReadFailure;
    public Task<TerritoryAccessView?> FindOrderAccessAsync(Guid user, Guid retailer, CancellationToken ct)
    {
        Calls.Add((nameof(FindOrderAccessAsync), (user, retailer), ct)); if (AccessReadFailure is not null) throw AccessReadFailure;
        var access = (from membership in Members
                      join salesGroup in Groups on membership.SalesGroupId equals salesGroup.Id
                      join assignment in Assignments on salesGroup.Id equals assignment.SalesGroupId
                      where membership.UserAccountId == user && membership.IsActive && salesGroup.IsActive && assignment.RetailerId == retailer && assignment.IsActive && Retailer?.Id == retailer && Retailer.RegionId == salesGroup.RegionId
                      select new TerritoryAccessView(salesGroup.Id, salesGroup.Code)).SingleOrDefault();
        return Task.FromResult(access);
    }
}
