using FSCM.Domain.Authorization;

namespace FSCM.UnitTests.Roles;

public sealed class WarehousePalletAuthorizationTests
{
    [Theory]
    [InlineData("Admin")]
    [InlineData("WarehouseKeeper")]
    [InlineData("Retailer")]
    [InlineData("Sales")]
    [InlineData("Operator")]
    [InlineData("SalesManager")]
    public void No_role_receives_retired_pallet_management_or_bulk_picking_grants(string role)
    {
        var grants = SystemRoleGrants.For(role);
        foreach (var action in new[] { "List", "Detail", "Create", "Move", "Label", "Qr" })
            Assert.DoesNotContain($"api:WarehousePallets.{action}", grants);
        Assert.DoesNotContain("api:WarehouseDocuments.PickPallet", grants);
        Assert.DoesNotContain("api:WarehouseDocuments.PickingPallet", grants);
        foreach (var action in new[] { "PreviewPallet", "ScanPallet", "MissingPallet" })
            Assert.DoesNotContain($"api:WarehouseDocuments.{action}", grants);
        Assert.DoesNotContain(ApiPermissionCatalog.All, operation => operation.Controller == "WarehousePallets" ||
            operation.Controller == "WarehouseDocuments" && operation.Action is "PickPallet" or "PickingPallet" or "PreviewPallet" or "ScanPallet" or "MissingPallet");
    }
}
