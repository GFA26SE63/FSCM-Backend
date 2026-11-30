using FSCM.Domain.Authorization;

namespace FSCM.UnitTests.Roles;

public sealed class StocktakeAuthorizationTests
{
    private static readonly string[] CountingActions =
        ["List", "Warehouses", "Candidates", "Get", "Create", "SaveCounts", "Submit", "Refresh", "Cancel"];
    private static readonly string[] ReviewActions = ["Approve", "Reject"];

    [Fact]
    public void Stocktake_operations_are_recognized_with_precise_initial_grants()
    {
        var operations = ApiPermissionCatalog.All.Where(operation => operation.Controller == "Stocktakes").ToArray();
        Assert.Equal(CountingActions.Concat(ReviewActions).Order(), operations.Select(operation => operation.Action).Order());
        foreach (var operation in operations)
        {
            Assert.Equal(ReviewActions.Contains(operation.Action) ? ["Admin"] : new[] { "Admin", "WarehouseKeeper" },
                operation.InitialRoles);
            Assert.Equal(["stocktakes"], ScreenOperationDependencies.Rest("Stocktakes", operation.Action, SystemRoles.WarehouseKeeper)!);
        }
        Assert.Empty(ScreenOperationDependencies.Rest("Stocktakes", "UnknownFutureAction", SystemRoles.Admin)!);
    }

    [Theory]
    [InlineData("Admin", true, true)]
    [InlineData("WarehouseKeeper", true, false)]
    [InlineData("Operator", false, false)]
    [InlineData("SalesManager", false, false)]
    [InlineData("Sales", false, false)]
    [InlineData("Retailer", false, false)]
    [InlineData("CUSTOM_WAREHOUSE", false, false)]
    public void Provisioned_roles_receive_only_their_initial_stocktake_grants(string role, bool canCount, bool canReview)
    {
        var grants = SystemRoleGrants.For(role);
        Assert.Equal(canCount, grants.Contains("stocktakes"));
        foreach (var action in CountingActions)
            Assert.Equal(canCount, grants.Contains($"api:Stocktakes.{action}"));
        foreach (var action in ReviewActions)
            Assert.Equal(canReview, grants.Contains($"api:Stocktakes.{action}"));
    }

    [Fact]
    public void Initial_screen_mappings_do_not_turn_warehouse_screen_saves_into_approval_grants()
    {
        Assert.Contains("stocktakes", SystemScreenKeys.WebScreens);
        var mappings = ScreenOperationDependencies.InitialMappings().Where(mapping => mapping.ScreenCode == "stocktakes").ToArray();
        foreach (var role in SystemRoles.All)
        {
            var operations = mappings.Where(mapping => mapping.BusinessRole == role).Select(mapping => mapping.ApiCode).ToArray();
            foreach (var action in CountingActions)
                Assert.Contains($"api:Stocktakes.{action}", operations);
            foreach (var action in ReviewActions)
                Assert.Equal(role == SystemRoles.Admin, operations.Contains($"api:Stocktakes.{action}"));
            Assert.Equal(operations.Length, operations.Distinct().Count());
        }
    }
}
