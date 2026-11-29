using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using FSCM.Application.Features.EntityQueries;
using FSCM.IntegrationTests.Api;
using FSCM.Persistence.DbContexts;
using FSCM.Persistence.EntityQueries;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Xunit.Abstractions;

namespace FSCM.IntegrationTests.Persistence;

/// <summary>Read-only smoke test against the configured database and private blob storage.</summary>
public sealed class ConfiguredProductImagesTests(ITestOutputHelper output)
{
    [ConfiguredDatabaseFact]
    public async Task Product_image_projection_returns_readable_private_blobs_without_changing_data()
    {
        await using var db = new AppDbContextFactory().CreateDbContext([]);
        Assert.Empty(await db.Database.GetPendingMigrationsAsync());
        using var identity = new IdentityAuthorizationTests.IdentityApiFactory();
        using var factory = identity.WithWebHostBuilder(builder => builder.ConfigureTestServices(services =>
        {
            services.RemoveAll<AppDbContext>();
            services.AddSingleton(db);
            services.RemoveAll<IEntityQueryService>();
            services.AddScoped<IEntityQueryService, EntityQueryService>();
        }));
        using var client = factory.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", identity.CreateToken(identity.Admin));
        var response = await client.PostAsJsonAsync("/graphql", new
        {
            query = "{ entities { products(first: 50, where: { imageBlobKey: { neq: null } }) { nodes { id sku imageUrl } } } }"
        });
        var json = await response.Content.ReadFromJsonAsync<JsonElement>();
        // Do not print the GraphQL response: it contains SAS credentials.
        if (json.TryGetProperty("errors", out var errors))
            Assert.Fail(string.Join("; ", errors.EnumerateArray().Select(error => error.GetProperty("message").GetString())));
        var nodes = json.GetProperty("data").GetProperty("entities").GetProperty("products").GetProperty("nodes");
        using var blobs = new HttpClient();
        var count = 0;
        foreach (var node in nodes.EnumerateArray())
        {
            var url = node.GetProperty("imageUrl").GetString();
            if (string.IsNullOrWhiteSpace(url)) continue;
            using var request = new HttpRequestMessage(HttpMethod.Head, url);
            using var image = await blobs.SendAsync(request);
            Assert.True(image.IsSuccessStatusCode, $"SKU {node.GetProperty("sku").GetString()}: blob HTTP {(int)image.StatusCode}.");
            Assert.StartsWith("image/", image.Content.Headers.ContentType?.MediaType);
            count++;
        }
        output.WriteLine($"Verified {count} configured product images through authorized GraphQL and private blob HEAD requests.");
    }
}
