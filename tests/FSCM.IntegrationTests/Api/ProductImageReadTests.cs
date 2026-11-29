using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using FSCM.Application.Features.Storage;
using FSCM.Domain.Authorization;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace FSCM.IntegrationTests.Api;

public sealed class ProductImageReadTests
{
    [Fact]
    public async Task GraphQL_projects_the_key_and_signs_only_authorized_product_images()
    {
        using var factory = new IdentityAuthorizationTests.IdentityApiFactory();
        factory.EntityQueries.Products[0].ImageBlobKey = "product/manual.png";
        using var app = factory.WithWebHostBuilder(builder => builder.ConfigureTestServices(services =>
        {
            services.RemoveAll<IImageStorage>();
            services.AddSingleton<IImageStorage, ReadStorage>();
        }));
        using var client = app.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", factory.CreateToken(factory.Sales));
        factory.SetPermissions(SystemRoles.Sales, ["mobile-sales-products", "api:Products.List"]);
        var query = new { query = "{ entities { products(first: 10) { nodes { id imageUrl } } } }" };
        var response = await client.PostAsJsonAsync("/graphql", query);
        var json = await response.Content.ReadFromJsonAsync<JsonElement>();
        Assert.False(json.TryGetProperty("errors", out _), json.ToString());
        var nodes = json.GetProperty("data").GetProperty("entities").GetProperty("products").GetProperty("nodes");
        Assert.Contains(nodes.EnumerateArray(), node => node.GetProperty("imageUrl").GetString() == "https://storage.invalid/product/manual.png?sig=read-only");
        Assert.Contains(nodes.EnumerateArray(), node => node.GetProperty("imageUrl").ValueKind == JsonValueKind.Null);

        factory.SetPermissions(SystemRoles.Sales, []);
        response = await client.PostAsJsonAsync("/graphql", query);
        json = await response.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Contains("AUTH_NOT_AUTHORIZED", json.ToString());
        Assert.DoesNotContain("sig=read-only", json.ToString());
    }

    [Fact]
    public async Task Image_update_requires_the_exact_write_operation_even_with_catalog_read_access()
    {
        using var factory = new IdentityAuthorizationTests.IdentityApiFactory();
        factory.SetPermissions(SystemRoles.Sales, ["mobile-sales-products", "api:Products.List"]);
        using var client = factory.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", factory.CreateToken(factory.Sales));
        using var form = new MultipartFormDataContent();
        form.Add(new ByteArrayContent([0x89, 0x50, 0x4e, 0x47]), "file", "photo.png");
        var response = await client.PostAsync($"/api/v1/products/{factory.EntityQueries.Products[0].Id}/image", form);
        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
    }

    private sealed class ReadStorage : IImageStorage
    {
        public bool IsConfigured => true;
        public string GetReadUrl(ImageCategory category, string blobKey) => $"https://storage.invalid/{blobKey}?sig=read-only";
        public Task<StoredImage> UploadAsync(ImageCategory category, ImageUpload upload, CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task DeleteAsync(ImageCategory category, string blobKey, CancellationToken cancellationToken) => throw new NotSupportedException();
    }
}
