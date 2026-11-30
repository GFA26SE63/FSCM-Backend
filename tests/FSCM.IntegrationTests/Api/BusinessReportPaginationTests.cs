using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using FSCM.Application.Features.Reports;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace FSCM.IntegrationTests.Api;

public sealed class BusinessReportPaginationTests
{
    [Fact]
    public async Task Financial_query_forwards_selected_page_and_size_under_the_reports_policy()
    {
        using var identity = new IdentityAuthorizationTests.IdentityApiFactory();
        var store = new RecordingStore();
        using var factory = identity.WithWebHostBuilder(builder => builder.ConfigureTestServices(services =>
        {
            services.RemoveAll<IBusinessReportStore>();
            services.AddSingleton<IBusinessReportStore>(store);
        }));
        using var client = factory.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", identity.CreateToken(identity.Admin));

        var request = new
        {
            query = """
                query FinancialReport($query: FinancialReportQueryInput!) {
                  financialReport(query: $query) {
                    orders { page pageSize totalCount items { orderCode } }
                  }
                }
                """,
            variables = new { query = new { fromDate = "2026-11-01", toDate = "2026-11-30", page = 3, pageSize = 20 } }
        };

        using var response = await client.PostAsJsonAsync("/graphql", request);
        using var body = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        Assert.False(body.RootElement.TryGetProperty("errors", out _), body.RootElement.ToString());
        var page = body.RootElement.GetProperty("data").GetProperty("financialReport").GetProperty("orders");
        Assert.Equal(3, page.GetProperty("page").GetInt32());
        Assert.Equal(20, page.GetProperty("pageSize").GetInt32());
        Assert.Equal(61, page.GetProperty("totalCount").GetInt32());
        Assert.Equal(identity.Admin.Id, store.Actor);
        Assert.Equal("Admin", store.Role);

        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", identity.CreateToken(identity.WarehouseKeeper));
        using var forbidden = await client.PostAsJsonAsync("/graphql", request);
        using var forbiddenBody = JsonDocument.Parse(await forbidden.Content.ReadAsStringAsync());
        Assert.True(forbiddenBody.RootElement.TryGetProperty("errors", out _), forbiddenBody.RootElement.ToString());
        Assert.Equal(1, store.ReadCount);
    }

    private sealed class RecordingStore : IBusinessReportStore
    {
        public Guid Actor { get; private set; }
        public string? Role { get; private set; }
        public int ReadCount { get; private set; }

        public Task<FinancialReportResult> GetFinancialAsync(FinancialReportQuery query, Guid actorUserId, string actorRole, CancellationToken ct)
        {
            Actor = actorUserId;
            Role = actorRole;
            ReadCount++;
            return Task.FromResult(new FinancialReportResult(query.FromDate, query.ToDate, query.Tab, "All",
                new(0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, false, 0),
                new([], 61, query.Page, query.PageSize),
                new([], 0, query.Page, query.PageSize),
                new([], 0, query.Page, query.PageSize), []));
        }

        public Task<ReceivablesReportResult> GetReceivablesAsync(ReceivablesReportQuery query, Guid actorUserId, string actorRole, CancellationToken ct) =>
            throw new NotSupportedException();
        public Task<PromotionsReportResult> GetPromotionsAsync(PromotionsReportQuery query, Guid actorUserId, string actorRole, CancellationToken ct) =>
            throw new NotSupportedException();
        public Task<LoyaltyReportResult> GetLoyaltyAsync(LoyaltyReportQuery query, Guid actorUserId, string actorRole, CancellationToken ct) =>
            throw new NotSupportedException();
        public Task<ClaimsReportResult> GetClaimsAsync(ClaimsReportQuery query, Guid actorUserId, string actorRole, CancellationToken ct) =>
            throw new NotSupportedException();
        public Task<FulfillmentReportResult> GetFulfillmentAsync(FulfillmentReportQuery query, Guid actorUserId, string actorRole, CancellationToken ct) =>
            throw new NotSupportedException();
        public Task<InventoryRiskReportResult> GetInventoryRiskAsync(InventoryRiskReportQuery query, Guid actorUserId, string actorRole, CancellationToken ct) =>
            throw new NotSupportedException();
    }
}
