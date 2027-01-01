using FSCM.Domain.Authorization;

namespace FSCM.UnitTests.Roles;

// Reviewed against ApiPermissionCatalog and the initial-mapping contract. These
// assert catalog integrity, not persisted runtime authorization or business-case quota.
[Trait("TestScope", "Initial provisioning/catalog contract integrity; outside business-method quota")]
public sealed class ProductionPlanAuthorizationTests
{
    private static readonly string[] Planning = ["List", "Get", "Orders", "Analysis", "Generate", "Adjust"];
    private static readonly string[] Review = ["Approve", "Reject"];

    [Fact]
    public void Only_admin_and_operator_have_planning_actions_and_only_admin_reviews()
    {
        Assert.Contains("production-plans", SystemScreenKeys.WebScreens);
        var actions = ApiPermissionCatalog.All.Where(x => x.Controller == "ProductionPlans").ToArray();
        Assert.Equal(Planning.Concat(Review).Order(), actions.Select(x => x.Action).Order());
        foreach (var action in actions)
        {
            Assert.Equal(Review.Contains(action.Action) ? ["Admin"] : new[] { "Admin", "Operator" }, action.InitialRoles);
            Assert.Equal(["production-plans"], ScreenOperationDependencies.Rest(action.Controller, action.Action, SystemRoles.Admin)!);
        }
    }

    [Fact]
    public void Provisioning_and_screen_mappings_agree_and_do_not_delegate_review_to_operators()
    {
        var mappings = ScreenOperationDependencies.InitialMappings()
            .Where(x => x.ScreenCode == "production-plans" || x.ApiCode.StartsWith("api:ProductionPlans.", StringComparison.Ordinal))
            .ToArray();
        Assert.All(mappings, x => Assert.Equal("production-plans", x.ScreenCode));
        foreach (var role in SystemRoles.All.Append("CUSTOM_ROLE"))
        {
            string[] allowed = role switch
            {
                SystemRoles.Admin => [.. Planning, .. Review],
                SystemRoles.Operator => Planning,
                _ => []
            };
            var expected = allowed.Select(action => $"api:ProductionPlans.{action}").Order();
            Assert.Equal(expected, mappings.Where(x => x.BusinessRole == role).Select(x => x.ApiCode).Order());
        }
    }
}
