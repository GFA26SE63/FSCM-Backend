using FSCM.Domain.Authorization;

namespace FSCM.UnitTests.Roles;

public sealed class WarehousePalletAuthorizationTests
{
    [Theory]
    [InlineData("Admin", true)]
    [InlineData("WarehouseKeeper", true)]
    [InlineData("Retailer", false)]
    [InlineData("Sales", false)]
    [InlineData("Operator", false)]
    public void Initial_pallet_grants_are_limited_to_warehouse_roles(string role, bool allowed)
    {
        var grants = SystemRoleGrants.For(role);
        foreach (var action in new[] { "List", "Detail", "Create", "Move", "Label", "Qr" })
            Assert.Equal(allowed, grants.Contains($"api:WarehousePallets.{action}"));
        Assert.Equal(allowed, grants.Contains("api:WarehouseDocuments.PickPallet"));
        Assert.Equal(allowed, grants.Contains("api:WarehouseDocuments.PickingPallet"));
    }
}
