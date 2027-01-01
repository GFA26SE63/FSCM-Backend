using FSCM.Application.Features.Roles;
using FSCM.Domain.Authorization;
using FSCM.Domain.Entities;

namespace FSCM.UnitTests.Roles;

public sealed class RoleServiceTests
{
    [Theory]
    [Trait("TestScope", "Initial provisioning/catalog contract integrity; outside business-method quota")]
    [InlineData(SystemRoles.Retailer, "mobile-rt-order-create")]
    [InlineData(SystemRoles.Sales, "mobile-sales-order-create")]
    public void Shortage_revision_is_registered_and_has_a_mobile_screen(string role, string screen)
    {
        Assert.Contains(ApiPermissionCatalog.All, operation =>
            operation.Key == "api:Orders.ReviseShortage" && operation.InitialRoles.Contains(role));
        Assert.Contains(ScreenOperationDependencies.InitialMappings(), mapping =>
            mapping.BusinessRole == role && mapping.ScreenCode == screen &&
            mapping.ApiCode == "api:Orders.ReviseShortage");
        Assert.Contains(ScreenOperationDependencies.InitialMappings(), mapping =>
            mapping.BusinessRole == SystemRoles.Retailer &&
            mapping.ScreenCode == "mobile-rt-order-create" && mapping.ApiCode == "api:Orders.SubmitOffline");
    }

    [Fact]
    [Trait("TestScope", "Initial provisioning/catalog contract integrity; outside business-method quota")]
    public void Production_variance_report_is_restricted_to_admin_and_operator()
    {
        const string key = "api:BusinessReports.ProductionVariance";
        var catalog = Assert.Single(ApiPermissionCatalog.All, x => x.Key == key);
        Assert.Equal(["Admin", "Operator"], catalog.InitialRoles);
        var mappings = ScreenOperationDependencies.InitialMappings()
            .Where(x => x.ApiCode == key)
            .Select(x => (x.BusinessRole, x.ScreenCode))
            .OrderBy(x => x.BusinessRole)
            .ToArray();
        Assert.Equal([("Admin", "reports"), ("Operator", "reports")], mappings);
    }

}
