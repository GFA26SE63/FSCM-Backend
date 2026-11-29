using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using FSCM.Application.Features.Shipments;
using FSCM.Domain.Authorization;
using FSCM.IntegrationTests.Api;
using FSCM.Persistence.DbContexts;
using FSCM.Persistence.Shipments;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace FSCM.IntegrationTests.Persistence;

public sealed class ConfiguredTransportReadTests
{
    [ConfiguredDatabaseFact]
    public async Task Keeper_outbound_does_not_require_readiness_screen()
    {
        await using var db = new AppDbContextFactory().CreateDbContext([]);
        Assert.Empty(await db.Database.GetPendingMigrationsAsync());
        Assert.DoesNotContain("readiness", SystemRoleGrants.For(SystemRoles.WarehouseKeeper));
        using var identity = new IdentityAuthorizationTests.IdentityApiFactory();
        identity.SetPermissions(SystemRoles.WarehouseKeeper, "warehouse-outbound", "api:Shipments.Dispatch");
        using var factory = identity.WithWebHostBuilder(builder => builder.ConfigureTestServices(services =>
        {
            services.RemoveAll<AppDbContext>();
            services.AddSingleton(db);
        }));
        using var client = factory.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", identity.CreateToken(identity.WarehouseKeeper));
        var missing = await client.PostAsJsonAsync($"/api/v1/shipments/{Guid.NewGuid()}/dispatch", new { expectedVersion = 0 });
        Assert.Equal(HttpStatusCode.NotFound, missing.StatusCode);
        var assignment = await client.PatchAsJsonAsync($"/api/v1/shipments/{Guid.NewGuid()}/assignment",
            new { driverId = Guid.Empty, vehicleId = Guid.Empty, expectedVersion = 0 });
        Assert.Equal(HttpStatusCode.Forbidden, assignment.StatusCode);
    }

    [ConfiguredDatabaseFact]
    public async Task Dispatch_screen_reads_resource_availability_and_lifecycle_without_transfer_screen_grants()
    {
        await using var db = new AppDbContextFactory().CreateDbContext([]);
        Assert.Empty(await db.Database.GetPendingMigrationsAsync());
        Assert.Equal(2, await db.ScreenApiMappings.CountAsync(m =>
            (m.BusinessRole == SystemRoles.Admin || m.BusinessRole == SystemRoles.Operator) &&
            m.ScreenCode == "readiness" && m.ApiCode == "api:Shipments.Dispatch"));
        Assert.False(await db.RoleDefinitionRecords.AnyAsync(role =>
            (role.BaseRole == SystemRoles.Admin || role.BaseRole == SystemRoles.Operator) &&
            db.RolePermissionRecords.Any(p => p.RoleId == role.Id && p.PermissionKey == "readiness") &&
            !db.RolePermissionRecords.Any(p => p.RoleId == role.Id && p.PermissionKey == "api:Shipments.Dispatch")));
        using var identity = new IdentityAuthorizationTests.IdentityApiFactory();
        var actor = identity.AddTestUser("dispatch-read@test.invalid", SystemRoles.Operator);
        identity.SetPermissions(SystemRoles.Operator, "readiness", "api:Shipments.Dispatch", "api:Shipments.Assign", "api:Shipments.OrderReadiness", "api:PickingLists.List", "api:Shipments.List", "api:Orders.List", "api:Warehouses.List", "api:TransportDispatches.Read");
        using var factory = identity.WithWebHostBuilder(builder => builder.ConfigureTestServices(services =>
        {
            services.RemoveAll<AppDbContext>();
            services.AddSingleton(db);
        }));
        using var client = factory.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", identity.CreateToken(actor));

        var response = await client.PostAsJsonAsync("/graphql", new
        {
            query = "query { entities { busyTransportRead { driverIds vehicleIds } } }"
        });
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        Assert.False(json.RootElement.TryGetProperty("errors", out _), json.RootElement.ToString());
        var busy = json.RootElement.GetProperty("data").GetProperty("entities").GetProperty("busyTransportRead");
        var expected = await new ShipmentStore(db).ListBusyTransportAsync(default, actor.Id, SystemRoles.Operator);
        Assert.Equal(expected.DriverIds.Order(), busy.GetProperty("driverIds").EnumerateArray().Select(x => x.GetGuid()).Order());
        Assert.Equal(expected.VehicleIds.Order(), busy.GetProperty("vehicleIds").EnumerateArray().Select(x => x.GetGuid()).Order());
        // This fixture shares one DbContext; independent production calls use separate scopes.
        var pickingResponse = await client.PostAsJsonAsync("/graphql", new
        {
            query = "{ entities { deliveryDispatchPickingReads { id orderId warehouseId items { sku productName requestedQuantity } } } }"
        });
        using var pickingJson = JsonDocument.Parse(await pickingResponse.Content.ReadAsStringAsync());
        Assert.False(pickingJson.RootElement.TryGetProperty("errors", out _), pickingJson.RootElement.ToString());

        // Reach domain validation using the dispatch screen alone, without touching real trips.
        var departure = await client.PostAsJsonAsync($"/api/v1/shipments/{Guid.NewGuid()}/dispatch",
            new { expectedVersion = 0 });
        Assert.Equal(HttpStatusCode.NotFound, departure.StatusCode);

        var orderId = await db.ShipmentRecords.AsNoTracking().Select(x => (Guid?)x.SalesOrderId).FirstOrDefaultAsync();
        if (orderId.HasValue)
        {
            var readinessResponse = await client.PostAsJsonAsync("/graphql", new
            {
                query = "query($orderId: UUID!) { entities { shipmentReadinessRead(orderId: $orderId) { salesOrderId dispatchStatus isHistory parts { warehouseId status } } } }",
                variables = new { orderId }
            });
            Assert.Equal(HttpStatusCode.OK, readinessResponse.StatusCode);
            using var readiness = JsonDocument.Parse(await readinessResponse.Content.ReadAsStringAsync());
            Assert.False(readiness.RootElement.TryGetProperty("errors", out _), readiness.RootElement.ToString());
            var result = readiness.RootElement.GetProperty("data").GetProperty("entities").GetProperty("shipmentReadinessRead");
            Assert.Equal(orderId.Value, result.GetProperty("salesOrderId").GetGuid());
            var batchResponse = await client.PostAsJsonAsync("/graphql", new
            {
                query = "query($orderIds: [UUID!]!) { entities { shipmentReadinessBatchRead(orderIds: $orderIds) { salesOrderId dispatchStatus isHistory parts { warehouseId status } } } }",
                variables = new { orderIds = new[] { orderId.Value } }
            });
            using var batchJson = JsonDocument.Parse(await batchResponse.Content.ReadAsStringAsync());
            Assert.False(batchJson.RootElement.TryGetProperty("errors", out _), batchJson.RootElement.ToString());
            Assert.Equal(result.GetRawText(), batchJson.RootElement.GetProperty("data").GetProperty("entities")
                .GetProperty("shipmentReadinessBatchRead")[0].GetRawText());
            Assert.Equal(result.GetProperty("dispatchStatus").GetString() == "Delivered", result.GetProperty("isHistory").GetBoolean());
        }
    }
}
