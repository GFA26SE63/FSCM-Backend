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
        protected override object? Invoke(MethodInfo? method, object?[]? args) => method?.Name == nameof(IPurchaseOrderBatches.GetCutoffTimesAsync)
            ? Task.FromResult(new[] { "08:30", "12:15", "18:45" }) : throw new NotSupportedException(method?.Name);
    }
}
