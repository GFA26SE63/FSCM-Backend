using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Reflection;
using System.Security.Claims;
using System.Text.Json;
using FSCM.Application.Features.AllocationRuns;
using FSCM.Domain.Allocation;
using FSCM.API.GraphQL;
using FSCM.API.Security;
using FSCM.Domain.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Controllers;
using Microsoft.AspNetCore.Mvc.Infrastructure;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;

namespace FSCM.IntegrationTests.Api;

public sealed class DynamicScreenAuthorizationTests
{
    [Theory]
    [InlineData("/api/v1/delivery-planning/prepare-ready")]
    [InlineData("/api/v1/orders/11111111-1111-4111-8111-111111111111/delivery-plan/prepare-ready")]
    public async Task Bulk_preparation_requires_authentication_and_staff_permissions(string path)
    {
        using var factory = new IdentityAuthorizationTests.IdentityApiFactory();
        using var client = factory.CreateClient();
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.PostAsJsonAsync(path, new { })).StatusCode);
        client.DefaultRequestHeaders.Authorization = new("Bearer", factory.CreateToken(factory.WarehouseKeeper));
        Assert.Equal(HttpStatusCode.Forbidden, (await client.PostAsJsonAsync(path, new { })).StatusCode);
        Assert.Contains("api:DeliveryPlans.PrepareReady", SystemRoleGrants.For(SystemRoles.Operator));
        Assert.Contains("api:DeliveryPlanning.PrepareReady", SystemRoleGrants.For(SystemRoles.Operator));
        Assert.DoesNotContain("api:DeliveryPlans.PrepareReady", SystemRoleGrants.For(SystemRoles.Retailer));
    }

    [Fact]
    public async Task Early_delivery_allocation_is_registered_for_admin_and_not_delegated_to_operator()
    {
        using var factory = new IdentityAuthorizationTests.IdentityApiFactory();
        using var client = factory.CreateClient();
        var path = $"/api/v1/orders/{Guid.NewGuid()}/delivery-plan/allocate-now";
        var malformed = new { expectedVersion = "invalid" };
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.PostAsJsonAsync(path, malformed)).StatusCode);
        client.DefaultRequestHeaders.Authorization = new("Bearer", factory.CreateToken(factory.WarehouseKeeper));
        Assert.Equal(HttpStatusCode.Forbidden, (await client.PostAsJsonAsync(path, malformed)).StatusCode);
        factory.SetPermissions(SystemRoles.WarehouseKeeper, "orders", "api:DeliveryPlans.AllocateNow");
        Assert.Equal(HttpStatusCode.Forbidden, (await client.PostAsJsonAsync(path, new { expectedVersion = 1 })).StatusCode);
        client.DefaultRequestHeaders.Authorization = new("Bearer", factory.CreateToken(factory.Admin));
        Assert.Equal(HttpStatusCode.BadRequest, (await client.PostAsJsonAsync(path, malformed)).StatusCode);
        Assert.Contains("api:DeliveryPlans.AllocateNow", SystemRoleGrants.For(SystemRoles.Admin));
        Assert.DoesNotContain("api:DeliveryPlans.AllocateNow", SystemRoleGrants.For(SystemRoles.Operator));
        Assert.DoesNotContain(ScreenOperationDependencies.InitialMappings(), x =>
            x.ApiCode == "api:DeliveryPlans.AllocateNow" && x.BusinessRole != SystemRoles.Admin);

        const string global = "/api/v1/delivery-planning/allocate-now";
        client.DefaultRequestHeaders.Authorization = null;
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.PostAsJsonAsync(global, new { })).StatusCode);
        client.DefaultRequestHeaders.Authorization = new("Bearer", factory.CreateToken(factory.WarehouseKeeper));
        Assert.Equal(HttpStatusCode.Forbidden, (await client.PostAsJsonAsync(global, new { })).StatusCode);
        factory.SetPermissions(SystemRoles.WarehouseKeeper, "allocation", "api:DeliveryPlanning.AllocateNow");
        Assert.Equal(HttpStatusCode.Forbidden, (await client.PostAsJsonAsync(global, new { })).StatusCode);
        Assert.Contains("api:DeliveryPlanning.AllocateNow", SystemRoleGrants.For(SystemRoles.Admin));
        Assert.DoesNotContain("api:DeliveryPlanning.AllocateNow", SystemRoleGrants.For(SystemRoles.Operator));
        Assert.DoesNotContain(ScreenOperationDependencies.InitialMappings(), x =>
            x.ApiCode == "api:DeliveryPlanning.AllocateNow" && x.BusinessRole != SystemRoles.Admin);
    }

    [Fact]
    public async Task Factory_carton_receipt_uses_the_existing_warehouse_receiving_grant()
    {
        using var factory = new IdentityAuthorizationTests.IdentityApiFactory();
        using var client = factory.CreateClient();
        var path = $"/api/v1/warehouse-documents/{Guid.NewGuid()}/receive-cartons";
        var malformedCount = new { expectedVersion = "invalid" };
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.PostAsJsonAsync(path, malformedCount)).StatusCode);
        client.DefaultRequestHeaders.Authorization = new("Bearer", factory.CreateToken(factory.WarehouseKeeper));
        factory.SetPermissions(SystemRoles.WarehouseKeeper, "warehouse-inbound");
        Assert.Equal(HttpStatusCode.Forbidden, (await client.PostAsJsonAsync(path, malformedCount)).StatusCode);
        factory.SetPermissions(SystemRoles.WarehouseKeeper, "warehouse-inbound", "api:WarehouseDocuments.ReceivePallet");
        Assert.Equal(HttpStatusCode.BadRequest, (await client.PostAsJsonAsync(path, malformedCount)).StatusCode);
    }

    [Fact]
    public async Task Allocation_comparison_is_available_to_admin_and_returns_a_report_and_validation()
    {
        using var fixture = new IdentityAuthorizationTests.IdentityApiFactory();
        using var factory = fixture.WithWebHostBuilder(builder => builder.ConfigureTestServices(services =>
            services.AddScoped<AllocationPolicyService, ComparisonPolicy>()));
        using var client = factory.CreateClient();
        const string path = "/api/v1/allocation-comparisons";
        var input = new AllocationComparisonRequest(40, 42, 7, new(0, 1, 0), null, IncludeFefo: true);
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.PostAsJsonAsync(path, input)).StatusCode);
        client.DefaultRequestHeaders.Authorization = new("Bearer", fixture.CreateToken(fixture.Sales));
        Assert.Equal(HttpStatusCode.Forbidden, (await client.PostAsJsonAsync(path, input)).StatusCode);
        client.DefaultRequestHeaders.Authorization = new("Bearer", fixture.CreateToken(fixture.Admin));

        var weights = await client.GetFromJsonAsync<AllocationWeights>(path + "/weights");
        Assert.Equal(new AllocationWeights(.45m, .35m, .2m, 15_000), weights);
        var response = await client.PostAsJsonAsync(path, input);
        response.EnsureSuccessStatusCode();
        var report = await response.Content.ReadFromJsonAsync<AllocationComparisonReport>();
        Assert.NotNull(report);
        Assert.Equal(["current", "fifo", "fefo", "nearestFefo", "trial"], report.Profiles.Select(profile => profile.Key));
        Assert.Equal(weights, report.Profiles[0].Weights);
        Assert.All(report.Profiles.Skip(1).Take(3), profile => Assert.Null(profile.Weights));
        Assert.Equal(40, report.OrderCount);
        Assert.Equal(HttpStatusCode.BadRequest, (await client.PostAsJsonAsync(path, input with { HorizonDays = 0 })).StatusCode);
        var transfer = await client.PostAsJsonAsync(path, input with { OrderCount = 1, HorizonDays = 10, Scenario = "transfer" });
        transfer.EnsureSuccessStatusCode();
        var transferReport = await transfer.Content.ReadFromJsonAsync<AllocationComparisonReport>();
        Assert.Equal("transfer", transferReport!.Scenario);
        Assert.Equal(24m, transferReport.Profiles[0].Metrics.TransferredAllocatedQuantity);
        Assert.Equal(0m, transferReport.Profiles[1].Metrics.TransferredAllocatedQuantity);
        var legacy = await client.PostAsJsonAsync(path, input with { IncludeFefo = false });
        legacy.EnsureSuccessStatusCode();
        var legacyReport = await legacy.Content.ReadFromJsonAsync<AllocationComparisonReport>();
        Assert.Equal(["current", "fifo", "trial"], legacyReport!.Profiles.Select(profile => profile.Key));
    }

    public sealed class ComparisonPolicy() : AllocationPolicyService(null!, null!)
    {
        public override Task<AllocationWeights> WeightsAsync(CancellationToken ct) =>
            Task.FromResult(new AllocationWeights(.45m, .35m, .2m, 15_000));
    }

    [Fact]
    public async Task Admin_has_every_registered_operation_without_delegated_permissions_or_mappings()
    {
        // No delegated permission/mapping services are available: an Admin must
        // not depend on them. Unknown operations and anonymous callers still fail.
        var access = new OperationAccess(null!, null!);
        var admin = new ClaimsPrincipal(new ClaimsIdentity(
            [new Claim(ClaimTypes.Role, SystemRoles.Admin)], "Test"));
        foreach (var operation in ApiPermissionCatalog.All)
            Assert.True(await access.AllowsAsync(admin, operation.Controller, operation.Action, default), operation.Key);
        Assert.False(await access.AllowsAsync(admin, "Unknown", "Unknown", default));
        Assert.False(await access.AllowsAsync(new ClaimsPrincipal(), "Refunds", "Verify", default));

        using var factory = new IdentityAuthorizationTests.IdentityApiFactory();
        factory.SetPermissions(SystemRoles.Admin);
        using var client = factory.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", factory.CreateToken(factory.Admin));
        var response = await client.PostAsJsonAsync($"/api/v1/refunds/{Guid.NewGuid()}/verify", new { });
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        var graphql = await client.PostAsJsonAsync("/graphql", new { query = "{ entities { products(first: 1) { nodes { id } } } }" });
        var json = await graphql.Content.ReadFromJsonAsync<JsonElement>();
        Assert.False(json.TryGetProperty("errors", out _));
    }

    [Fact]
    public void Every_registered_business_action_has_a_database_permission_and_no_hardcoded_role_attribute()
    {
        using var factory = new IdentityAuthorizationTests.IdentityApiFactory();
        var actions = factory.Services.GetRequiredService<IActionDescriptorCollectionProvider>()
            .ActionDescriptors.Items.OfType<ControllerActionDescriptor>();
        foreach (var action in actions)
        {
            Assert.All(action.ControllerTypeInfo.GetCustomAttributes<AuthorizeAttribute>()
                .Concat(action.MethodInfo.GetCustomAttributes<AuthorizeAttribute>()), attribute => Assert.Null(attribute.Roles));
            if (action.ControllerName is "Auth" or "Notifications" ||
                action.MethodInfo.IsDefined(typeof(AllowAnonymousAttribute))) continue;
            Assert.Contains(ApiPermissionCatalog.All,
                p => p.Key == ApiPermissionCatalog.Key(action.ControllerName, action.ActionName));
        }
    }

    [Fact]
    public async Task Revocation_and_regrant_apply_to_the_same_JWT_for_REST_and_GraphQL()
    {
        using var factory = new IdentityAuthorizationTests.IdentityApiFactory();
        using var client = factory.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", factory.CreateToken(factory.Sales));
        foreach (var granted in new[] { true, false, true })
        {
            factory.SetPermissions(SystemRoles.Sales, granted ? ["mobile-sales-kpi", "mobile-sales-products", "api:Reports.SalesKpis", "api:Products.List"] : []);
            var rest = await client.GetAsync("/api/v1/reports/sales-kpis?fromDate=invalid");
            Assert.Equal(granted ? HttpStatusCode.BadRequest : HttpStatusCode.Forbidden, rest.StatusCode);
            var response = await client.PostAsJsonAsync("/graphql", new
            {
                query = "{ entities { alias: products(first: 1) { nodes { id sku } } } }"
            });
            var json = await response.Content.ReadFromJsonAsync<JsonElement>();
            Assert.Equal(!granted, json.TryGetProperty("errors", out _));
            if (!granted) Assert.Contains("AUTH_NOT_AUTHORIZED", json.ToString());
        }
    }

    [Theory]
    [InlineData(SystemRoles.Operator)]
    [InlineData(SystemRoles.WarehouseKeeper)]
    [InlineData(SystemRoles.SalesManager)]
    [InlineData(SystemRoles.Sales)]
    [InlineData(SystemRoles.Retailer)]
    public async Task Exact_API_grant_and_mapped_screen_are_required_for_every_delegated_profile(string profile)
    {
        using var factory = new IdentityAuthorizationTests.IdentityApiFactory();
        var user = factory.AddTestUser("delegation@test.invalid", profile);
        using var client = factory.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", factory.CreateToken(user));
        foreach (var grants in new string[][] { [], ["skus"], ["api:Products.List"], ["skus", "api:Products.List"] })
        {
            factory.SetPermissions(profile, grants);
            var response = await client.PostAsJsonAsync("/graphql", new
            { query = "{ entities { delegated: products(first: 1) { nodes { id } } } }" });
            var json = await response.Content.ReadFromJsonAsync<JsonElement>();
            Assert.Equal(grants.Length != 2, json.TryGetProperty("errors", out _));
        }
        factory.SetPermissions(profile, "skus", "api:Products.Create");
        Assert.Equal(HttpStatusCode.BadRequest, (await client.PostAsJsonAsync("/api/v1/products", new { })).StatusCode);
        factory.SetPermissions(profile, "skus");
        Assert.Equal(HttpStatusCode.Forbidden, (await client.PostAsJsonAsync("/api/v1/products", new { })).StatusCode);
    }

    [Theory]
    [InlineData(SystemRoles.Operator)]
    [InlineData(SystemRoles.WarehouseKeeper)]
    [InlineData(SystemRoles.SalesManager)]
    public async Task Empty_grants_do_not_restore_default_role_access(string role)
    {
        using var factory = new IdentityAuthorizationTests.IdentityApiFactory();
        var user = factory.AddTestUser("empty-grants@test.local", role);
        factory.SetPermissions(role);
        using var client = factory.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", factory.CreateToken(user));
        Assert.Equal(HttpStatusCode.Forbidden, (await client.GetAsync("/api/v1/dashboard")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/api/v1/auth/me")).StatusCode);
    }

    [Fact]
    public void Transfer_dispatch_goods_uses_the_same_read_grant_as_the_dispatch_list()
    {
        const string goods = nameof(EntityQuery.TransferDispatchGoodsRead);
        const string dispatches = nameof(EntityQuery.WarehouseTransfers);
        Assert.Equal(
            EntityReadOperations.For(dispatches, EntityScreenResources.For(dispatches)),
            EntityReadOperations.For(goods, EntityScreenResources.For(goods)));
        Assert.Equal(("InternalTransfers", "List"), EntityReadOperations.For(goods, EntityScreenResources.For(goods)));
    }

    [Fact]
    public async Task Transfer_attempt_history_and_recording_use_the_dispatch_permissions()
    {
        using var factory = new IdentityAuthorizationTests.IdentityApiFactory();
        using var client = factory.CreateClient();
        var actor = factory.AddTestUser("dispatch-attempts@test.local", SystemRoles.Operator);
        var id = Guid.NewGuid();
        var path = $"/api/v1/transport-dispatches/transfers/{id}/failure";
        var input = new { expectedVersion = 1, reason = "Xe hỏng" };
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.PostAsJsonAsync(path, input)).StatusCode);
        factory.SetPermissions(SystemRoles.Operator, "readiness", "api:TransportDispatches.AssignTransfer", "api:InternalTransfers.List");
        client.DefaultRequestHeaders.Authorization = new("Bearer", factory.CreateToken(actor));
        Assert.Equal(HttpStatusCode.Forbidden, (await client.PostAsJsonAsync(path, input)).StatusCode);

        var response = await client.PostAsJsonAsync("/graphql", new
        {
            query = """
                query TransferAttempts($transferId: UUID!) {
                  entities {
                    warehouseTransferEvents(first: 50,
                      where: { warehouseTransferId: { eq: $transferId }, action: { in: ["Assigned", "Reassigned", "DeliveryFailed"] } },
                      order: [{ occurredAt: DESC }, { id: DESC }]) {
                      nodes { action note occurredAt }
                      pageInfo { hasNextPage endCursor }
                    }
                  }
                }
                """,
            variables = new { transferId = id }
        });
        var json = await response.Content.ReadFromJsonAsync<JsonElement>();
        Assert.False(json.TryGetProperty("errors", out _), json.ToString());
        Assert.Empty(json.GetProperty("data").GetProperty("entities").GetProperty("warehouseTransferEvents").GetProperty("nodes").EnumerateArray());
    }

    [Fact]
    public async Task Portal_warehouse_tab_queries_validate_and_require_authentication()
    {
        using var factory = new IdentityAuthorizationTests.IdentityApiFactory();
        using var client = factory.CreateClient();
        var response = await client.PostAsJsonAsync("/graphql", new
        {
            query = """
                {
                  warehouseReturnReads {
                    id code sourceKind sourceId warehouseId status expectedQuantity receivedQuantity version createdAt postedAt collectionRetryAt
                    cartons { labelId qrCode quantity disposition note location inspectedQuantity posted sourceQrCode }
                  }
                  redeliveryIssueReads { shipmentId shipmentCode orderCode warehouseCode warehouseId outstandingQuantity version createdAt partiallyDelivered }
                  replacementIssueReads {
                    claimId orderCode sku warehouseId outstandingQuantity version pickingVersion pickedCartons { qrCode quantity }
                  }
                  entities {
                    deliveryDispatchPage(input: { history: false, status: DELIVERING }) { rows { status } }
                    deliveryHistory: deliveryDispatchPage(input: { history: true, status: RECEIVED }) { rows { status } }
                    transferHistory: transferDispatchPage(input: { history: true, status: REJECTED }) { rows { status } }
                    replacementDispatches(history: true, first: 10, status: "Received", search: "xe",
                      regionId: "1a000000-0000-0000-0000-000000000000", order: [{ createdAt: ASC }, { id: ASC }]) {
                      nodes { id status driverNameSnapshot plateNumberSnapshot }
                      pageInfo { hasNextPage }
                    }
                    issuedReplacements: replacementDispatches(history: true, issuedOnly: true, first: 10, status: "Issued",
                      search: "RPL-1", order: [{ issuedAt: ASC }, { id: ASC }]) {
                      nodes { id status issuedAt }
                      pageInfo { hasNextPage }
                    }
                    userAccounts(first: 20, where: { id: { in: ["1a000000-0000-0000-0000-000000000000"] } }) { nodes { id fullName } }
                  }
                }
                """
        });
        var json = await response.Content.ReadFromJsonAsync<JsonElement>();
        var errors = json.GetProperty("errors").EnumerateArray().ToArray();
        Assert.NotEmpty(errors);
        Assert.All(errors, error => Assert.Equal("AUTH_NOT_AUTHENTICATED",
            error.GetProperty("extensions").GetProperty("code").GetString()));
    }

    [Fact]
    public void Every_business_controller_and_entity_field_has_a_known_screen_contract()
    {
        foreach (var controller in typeof(ScreenPermissionMap).Assembly.GetTypes()
                     .Where(t => t.IsSubclassOf(typeof(ControllerBase))))
        {
            var name = controller.Name.Replace("Controller", "");
            foreach (var role in SystemRoles.All)
            {
                var keys = ScreenPermissionMap.Rest(name, "List", role);
                if (name is "Auth" or "Notifications") Assert.Null(keys);
                else
                {
                    Assert.NotEmpty(keys!);
                    Assert.All(keys!, key => Assert.Contains(key, SystemScreenKeys.All));
                }
            }
        }
        foreach (var method in typeof(EntityQuery).GetMethods(BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly))
        {
            var resource = EntityScreenResources.For(method.Name);
            Assert.NotEqual("Unmapped", resource);
            if (resource == "Notifications") continue;
            var operation = EntityReadOperations.For(method.Name, resource);
            Assert.NotNull(operation);
            Assert.Contains(ApiPermissionCatalog.All, p => p.Controller == operation.Value.Controller && p.Action == operation.Value.Action);
        }
        Assert.Empty(ScreenPermissionMap.Rest("NewUnreviewedController", "List", SystemRoles.Admin)!);
    }
}
