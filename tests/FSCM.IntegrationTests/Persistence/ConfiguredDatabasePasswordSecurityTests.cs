using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using FSCM.Application.Features.Identity;
using FSCM.Application.Features.WarehouseConfiguration;
using FSCM.IntegrationTests.Api;
using FSCM.Persistence.DbContexts;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace FSCM.IntegrationTests.Persistence;

public sealed class ConfiguredDatabasePasswordSecurityTests
{
    [ConfiguredDatabaseFact]
    public async Task Configured_database_has_no_pending_migrations_and_serves_portal_security_contract()
    {
        await using var db = new AppDbContextFactory().CreateDbContext([]);
        Assert.Empty(await db.Database.GetPendingMigrationsAsync());
        var admin = await db.UserAccountRecords.AsNoTracking().FirstAsync(user => user.IsActive && user.Role == "Admin");
        using var identity = new IdentityAuthorizationTests.IdentityApiFactory();
        // The fixture already disables production background jobs. Only read the configured database.
        using var factory = identity.WithWebHostBuilder(builder => builder.ConfigureTestServices(services =>
        {
            services.RemoveAll<AppDbContext>();
            services.AddScoped(_ => new AppDbContextFactory().CreateDbContext([]));
            services.RemoveAll<IWarehouseConfigurationStore>();
            services.AddScoped<IWarehouseConfigurationStore, FSCM.Persistence.WarehouseConfiguration.WarehouseConfigurationStore>();
            services.RemoveAll<IIdentityStore>();
            services.AddScoped<IIdentityStore, FSCM.Persistence.Identity.IdentityStore>();
        }));
        using var client = factory.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", identity.CreateToken(admin));
        using var response = await client.PostAsJsonAsync("/graphql", new { query = "query { businessConfigurations { key value } entities { userReads(temporarilyLocked: true, page: 1, pageSize: 20) { totalCount items { id isActive lockedUntil } } } }" });
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        Assert.False(document.RootElement.TryGetProperty("errors", out _));
        var lockedPage = document.RootElement.GetProperty("data").GetProperty("entities").GetProperty("userReads");
        Assert.True(lockedPage.GetProperty("totalCount").GetInt32() >= lockedPage.GetProperty("items").GetArrayLength());
        Assert.All(lockedPage.GetProperty("items").EnumerateArray(), row => Assert.Equal(JsonValueKind.String, row.GetProperty("lockedUntil").ValueKind));
        var rows = document.RootElement.GetProperty("data").GetProperty("businessConfigurations").EnumerateArray().ToArray();
        var policy = Assert.Single(rows, row => row.GetProperty("key").GetString() == PasswordSecurityPolicy.Key);
        PasswordSecurityPolicy.Parse(policy.GetProperty("value"));
        foreach (var key in new[] { EmailTemplates.FailedPasswordKey, EmailTemplates.AccountLockedKey })
        {
            var template = Assert.Single(rows, row => row.GetProperty("key").GetString() == key);
            EmailTemplates.ParseAndValidate(key, template.GetProperty("value"));
        }
    }
}
