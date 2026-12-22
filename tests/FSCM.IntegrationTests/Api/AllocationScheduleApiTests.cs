using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Reflection;
using FSCM.Application.Features.AllocationRuns;
using FSCM.Domain.Authorization;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace FSCM.IntegrationTests.Api;

public sealed class AllocationScheduleApiTests
{
    [Theory]
    [InlineData("allocationRuns { nodes { algorithmSettings } }")]
    [InlineData("allocationRuns(where: { algorithmSettings: { eq: \"{}\" } }) { totalCount }")]
    [InlineData("allocationRuns(order: [{ algorithmSettings: ASC }]) { totalCount }")]
    public async Task Generic_connections_cannot_read_or_query_raw_run_snapshots(string field)
    {
        using var identity = new IdentityAuthorizationTests.IdentityApiFactory();
        using var client = identity.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", identity.CreateToken(identity.Admin));
        var response = await client.PostAsJsonAsync("/graphql", new { query = "{ entities { " + field + " } }" });
        var result = await response.Content.ReadFromJsonAsync<System.Text.Json.JsonElement>();
        var errors = result.GetProperty("errors").EnumerateArray();
        Assert.Contains(errors, e => e.GetProperty("message").GetString()!.Contains("algorithmSettings"));
    }

    [Fact]
    public async Task Allocation_users_can_read_schedule_but_only_Admin_can_edit_configuration()
    {
        using var identity = new IdentityAuthorizationTests.IdentityApiFactory();
        var batches = DispatchProxy.Create<IPurchaseOrderBatches, ScheduleStore>();
        using var factory = identity.WithWebHostBuilder(builder => builder.ConfigureTestServices(services =>
        {
            services.RemoveAll<IPurchaseOrderBatches>();
            services.AddSingleton(batches);
        }));
        using var client = factory.CreateClient();
        var op = identity.AddTestUser("schedule-operator@test.local", SystemRoles.Operator);
        var retailer = identity.AddTestUser("schedule-retailer@test.local", SystemRoles.Retailer);
        identity.SetPermissions(SystemRoles.Operator, "allocation", "api:PurchaseOrderBatches.Schedule");
        foreach (var user in new[] { identity.Admin, op })
        {
            client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", identity.CreateToken(user));
            Assert.Equal(new[] { "08:30", "12:15", "18:45" },
                await client.GetFromJsonAsync<string[]>("/api/v1/allocation/purchase-order-batches/schedule"));
        }
        foreach (var user in new[] { op, retailer })
        {
            client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", identity.CreateToken(user));
            Assert.Equal(HttpStatusCode.Forbidden, (await client.PutAsJsonAsync(
                "/api/v1/configurations/allocation.cutoff_times", new { value = new[] { "08:00", "12:00", "18:00" } })).StatusCode);
            Assert.Equal(HttpStatusCode.Forbidden, (await client.PutAsJsonAsync(
                "/api/v1/configurations/batch", new { entries = new[] { new { key = "allocation.cutoff_times", value = new[] { "08:00", "12:00", "18:00" } } } })).StatusCode);
        }
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", identity.CreateToken(retailer));
        Assert.Equal(HttpStatusCode.Forbidden,
            (await client.GetAsync("/api/v1/allocation/purchase-order-batches/schedule")).StatusCode);
    }

    public class ScheduleStore : DispatchProxy
    {
        public Guid RunId { get; } = Guid.NewGuid();

        protected override object? Invoke(MethodInfo? method, object?[]? args) => method?.Name switch
        {
            nameof(IPurchaseOrderBatches.GetCutoffTimesAsync) => Task.FromResult(new[] { "08:30", "12:15", "18:45" }),
            nameof(IPurchaseOrderBatches.TraceAsync) when args?[0] is Guid id && id == RunId =>
                Task.FromResult(new AllocationAttemptTrace(id, "ALT-01", Guid.NewGuid(), "YC-01",
                    "Shop", DateTimeOffset.UtcNow, 1, null, DateTimeOffset.UtcNow, null, null,
                    AllocationRunStatuses.TechnicalFailed, "No snapshot", [], [], null)),
            nameof(IPurchaseOrderBatches.TraceAsync) => throw AllocationRunOperationException.NotFound("Unknown run"),
            _ => throw new NotSupportedException(method?.Name)
        };
    }

    [Fact]
    public async Task Trace_requires_its_own_allocation_permission_and_looks_up_the_exact_run()
    {
        using var identity = new IdentityAuthorizationTests.IdentityApiFactory();
        var batches = DispatchProxy.Create<IPurchaseOrderBatches, ScheduleStore>();
        using var factory = identity.WithWebHostBuilder(builder => builder.ConfigureTestServices(services =>
        {
            services.RemoveAll<IPurchaseOrderBatches>();
            services.AddSingleton(batches);
        }));
        using var client = factory.CreateClient();
        var op = identity.AddTestUser("trace-operator@test.local", SystemRoles.Operator);
        var retailer = identity.AddTestUser("trace-retailer@test.local", SystemRoles.Retailer);
        var runId = ((ScheduleStore)batches).RunId;
        var url = $"/api/v1/allocation/purchase-order-batches/{runId}/trace";
        identity.SetPermissions(SystemRoles.Operator, "allocation", "api:PurchaseOrderBatches.List");
        foreach (var user in new[] { retailer, op })
        {
            client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", identity.CreateToken(user));
            Assert.Equal(HttpStatusCode.Forbidden, (await client.GetAsync(url)).StatusCode);
        }
        identity.SetPermissions(SystemRoles.Operator, "allocation", "api:PurchaseOrderBatches.Trace");
        foreach (var user in new[] { identity.Admin, op })
        {
            client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", identity.CreateToken(user));
            var trace = await client.GetFromJsonAsync<AllocationAttemptTrace>(url);
            Assert.NotNull(trace);
            Assert.Equal(runId, trace.RunId);
            Assert.Null(trace.Audit);
            Assert.Equal(HttpStatusCode.NotFound,
                (await client.GetAsync($"/api/v1/allocation/purchase-order-batches/{Guid.NewGuid()}/trace")).StatusCode);
        }
    }
}
