using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;

namespace FSCM.IntegrationTests.Api;

public sealed class StocktakeApiTests
{
    [Fact]
    public async Task Stocktake_routes_require_exact_capabilities_and_reject_invalid_creation()
    {
        using var factory = new IdentityAuthorizationTests.IdentityApiFactory();
        using var host = factory.WithWebHostBuilder(builder => builder.ConfigureTestServices(services =>
            services.AddDataProtection().UseEphemeralDataProtectionProvider()));
        using var client = host.CreateClient();
        foreach (var path in new[] { "", "/warehouses", "/candidates", $"/{Guid.NewGuid()}" })
            Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync("/api/v1/stocktakes" + path)).StatusCode);
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", factory.CreateToken(factory.Sales));
        Assert.Equal(HttpStatusCode.Forbidden, (await client.GetAsync("/api/v1/stocktakes")).StatusCode);
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", factory.CreateToken(factory.WarehouseKeeper));
        foreach (var action in new[] { "approve", "reject" })
            Assert.Equal(HttpStatusCode.Forbidden, (await client.PostAsJsonAsync($"/api/v1/stocktakes/{Guid.NewGuid()}/{action}",
                new { expectedVersion = 1, note = "Review" })).StatusCode);
        factory.SetPermissions("WarehouseKeeper", "stocktakes");
        Assert.Equal(HttpStatusCode.Forbidden, (await client.PostAsJsonAsync("/api/v1/stocktakes",
            new { operationId = Guid.NewGuid(), warehouseId = Guid.NewGuid(), batchIds = Array.Empty<Guid>() })).StatusCode);
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", factory.CreateToken(factory.Admin));
        Assert.Equal(HttpStatusCode.BadRequest, (await client.PostAsJsonAsync("/api/v1/stocktakes",
            new { operationId = Guid.NewGuid(), warehouseId = Guid.NewGuid(), batchIds = Array.Empty<Guid>() })).StatusCode);
    }
}
