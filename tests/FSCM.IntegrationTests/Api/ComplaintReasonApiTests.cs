using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using FSCM.Application.Features.Complaints;
using FSCM.Domain.Authorization;
using FSCM.IntegrationTests.Persistence;
using FSCM.Persistence.DbContexts;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace FSCM.IntegrationTests.Api;

public sealed class ComplaintReasonApiTests
{
    [PostgresWorkflowFact]
    public async Task Published_tree_reaches_mobile_with_only_enabled_reasons_and_guards_stale_edits()
    {
        var target = new Npgsql.NpgsqlConnectionStringBuilder(Environment.GetEnvironmentVariable("FSCM_TEST_POSTGRES"));
        Assert.True(target.Host is "127.0.0.1" or "localhost");
        Assert.StartsWith("fscm_e2e_", target.Database);
        target.Database += $"_reasons_{Guid.NewGuid():N}";
        var options = new DbContextOptionsBuilder<AppDbContext>().UseNpgsql(target.ConnectionString).Options;
        using var users = new IdentityAuthorizationTests.IdentityApiFactory();
        await using (var db = new AppDbContext(options))
        {
            Assert.False(await db.Database.CanConnectAsync());
            await db.Database.MigrateAsync();
            db.UserAccountRecords.Add(users.Admin);
            await db.SaveChangesAsync();
        }
        using var api = users.WithWebHostBuilder(builder =>
            builder.ConfigureTestServices(services => services.AddScoped(_ => new AppDbContext(options))));
        using var client = api.CreateClient();
        const string path = "/api/v1/complaints/reasons";
        const string config = path + "/config";
        client.DefaultRequestHeaders.Authorization = new("Bearer", users.CreateToken(users.Admin));
        var defaults = await client.GetFromJsonAsync<ComplaintReasonTree>(config);
        Assert.Equal(0, defaults!.Version);
        var draft = defaults with
        {
            Reasons = [
                defaults.Reasons[0] with { IsActive = false },
                new("broken", "Rách bao bì", "Complaint", "Damaged", true, [new("Replacement", "Đổi nguyên thùng")])
            ]
        };
        var response = await client.PutAsJsonAsync(config, draft);
        response.EnsureSuccessStatusCode();
        var published = await response.Content.ReadFromJsonAsync<ComplaintReasonTree>();
        Assert.Equal(1, published!.Version);
        Assert.Equal(2, (await client.GetFromJsonAsync<ComplaintReasonTree>(config))!.Reasons.Length);

        // Both clients read these snapshots through GraphQL, including on older records.
        var history = await client.PostAsJsonAsync("/graphql", new
        {
            query = "{ entities { complaintReads { reasonCode reasonName requestedHandling requestedHandlingName resolutionType evidenceSuppliedAt shipmentWarehouseId shipmentWarehouseCode shipmentWarehouseName returnWarehouseId returnWarehouseCode returnWarehouseName } } }"
        });
        var graph = await history.Content.ReadFromJsonAsync<JsonElement>();
        Assert.False(graph.TryGetProperty("errors", out _), graph.ToString());
        Assert.Equal(JsonValueKind.Array, graph.GetProperty("data").GetProperty("entities").GetProperty("complaintReads").ValueKind);

        var stale = await client.PutAsJsonAsync(config, draft);
        Assert.Equal(HttpStatusCode.Conflict, stale.StatusCode);
        var details = await stale.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("complaint_reasons_changed", details.GetProperty("code").GetString());
        var retailer = users.AddTestUser("mobile-reasons@test.local", SystemRoles.Retailer);
        client.DefaultRequestHeaders.Authorization = new("Bearer", users.CreateToken(retailer));
        var active = await client.GetFromJsonAsync<ComplaintReasonTree>(path);
        Assert.Equal(published.Version, active!.Version);
        var branch = Assert.Single(active.Reasons);
        Assert.Equal("Rách bao bì", branch.Name);
        Assert.Equal("Đổi nguyên thùng", Assert.Single(branch.Options).Name);
    }
}
