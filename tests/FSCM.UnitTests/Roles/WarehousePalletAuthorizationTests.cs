using FSCM.Domain.Authorization;

namespace FSCM.UnitTests.Roles;

// Reviewed provisioning defaults, not persisted runtime role grants. Kept as
// catalog integrity checks and explicitly excluded from the ten-case business quota.
[Trait("TestScope", "Initial role provisioning/catalog integrity; outside business-method quota")]
[Trait("CatalogContract", "SystemRoleGrants.For(string role)")]
public sealed class WarehousePalletAuthorizationTests
{
    [Theory, Trait("Classification", "N")]
    [InlineData("ROLE-GRANTS-01", "Admin", true, true, true, true)]
    [InlineData("ROLE-GRANTS-02", "Operator", true, false, false, false)]
    [InlineData("ROLE-GRANTS-03", "WarehouseKeeper", false, false, true, false)]
    [InlineData("ROLE-GRANTS-04", "Sales", false, false, false, false)]
    [InlineData("ROLE-GRANTS-05", "Retailer", false, false, false, false)]
    [InlineData("ROLE-GRANTS-06", "SalesManager", false, false, false, false)]
    public void Built_in_roles_receive_their_exact_planning_stocktake_and_preparation_grants(
        string caseId, string role, bool plan, bool reviewPlan, bool countStock, bool reviewStock) =>
        AssertGrants(caseId, role, plan, reviewPlan, countStock, reviewStock);

    [Theory, Trait("Classification", "A")]
    [InlineData("ROLE-GRANTS-07", "CUSTOM_WAREHOUSE")]
    [InlineData("ROLE-GRANTS-08", "admin")]
    public void Unknown_and_wrong_case_roles_do_not_inherit_builtin_permissions(string caseId, string role)
    {
        var grants = AssertGrants(caseId, role, false, false, false, false);
        Assert.Empty(grants);
    }

    [Theory, Trait("Classification", "B")]
    [InlineData("ROLE-GRANTS-09", null)]
    [InlineData("ROLE-GRANTS-10", "")]
    public void Missing_roles_receive_no_permissions(string caseId, string? role)
    {
        var grants = AssertGrants(caseId, role!, false, false, false, false);
        Assert.Empty(grants);
    }

    private static IReadOnlyList<string> AssertGrants(string caseId, string role, bool plan, bool reviewPlan, bool countStock, bool reviewStock)
    {
        Assert.StartsWith("ROLE-GRANTS-", caseId);
        var grants = SystemRoleGrants.For(role);
        Assert.Equal(grants.Count, grants.Distinct(StringComparer.Ordinal).Count());
        Assert.Equal(plan, grants.Contains("production-plans"));
        foreach (var action in new[] { "List", "Get", "Orders", "Analysis", "Generate", "Adjust" })
            Assert.Equal(plan, grants.Contains($"api:ProductionPlans.{action}"));
        foreach (var action in new[] { "Approve", "Reject" })
            Assert.Equal(reviewPlan, grants.Contains($"api:ProductionPlans.{action}"));
        Assert.Equal(countStock, grants.Contains("stocktakes"));
        foreach (var action in new[] { "List", "Warehouses", "Candidates", "Get", "Create", "SaveCounts", "Submit", "Refresh", "Cancel" })
            Assert.Equal(countStock, grants.Contains($"api:Stocktakes.{action}"));
        foreach (var action in new[] { "Approve", "Reject" })
            Assert.Equal(reviewStock, grants.Contains($"api:Stocktakes.{action}"));
        Assert.Equal(plan, grants.Contains("api:DeliveryPlans.PrepareReady"));
        Assert.Equal(plan, grants.Contains("api:DeliveryPlanning.PrepareReady"));
        foreach (var action in new[] { "List", "Detail", "Create", "Move", "Label", "Qr" })
            Assert.DoesNotContain($"api:WarehousePallets.{action}", grants);
        foreach (var action in new[] { "PickPallet", "PickingPallet", "PreviewPallet", "ScanPallet", "MissingPallet" })
            Assert.DoesNotContain($"api:WarehouseDocuments.{action}", grants);
        return grants;
    }
}

[Trait("TestScope", "Constant catalog integrity; properties are outside the production-method quota")]
public sealed class RetiredPalletCatalogTests
{
    [Fact, Trait("CaseId", "RETIRED-PALLET-CATALOG-01"), Trait("Classification", "N")]
    public void The_catalog_does_not_expose_retired_pallet_operations() =>
        Assert.DoesNotContain(ApiPermissionCatalog.All, operation => operation.Controller == "WarehousePallets" ||
            operation.Controller == "WarehouseDocuments" && operation.Action is "PickPallet" or "PickingPallet" or "PreviewPallet" or "ScanPallet" or "MissingPallet");
}
