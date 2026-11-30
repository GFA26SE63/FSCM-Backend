using System.Net;
using System.Net.Http.Headers;
using FSCM.Application.Features.Loyalty;
using FSCM.Domain.Authorization;
using FSCM.Domain.Entities;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace FSCM.IntegrationTests.Api;

public sealed class GiftReceiptConfirmationApiTests
{
    [Fact]
    public async Task Completion_is_retailer_only_and_replays_the_same_request()
    {
        using var identity = new IdentityAuthorizationTests.IdentityApiFactory();
        var owner = identity.AddTestUser("gift-owner@test.local", SystemRoles.Retailer);
        var other = identity.AddTestUser("gift-other@test.local", SystemRoles.Retailer);
        var staff = identity.AddTestUser("gift-staff@test.local", SystemRoles.Operator);
        identity.SetPermissions(SystemRoles.Retailer, "mobile-rt-gifts", "api:LoyaltyRedemptionWorkflow.Complete");
        identity.SetPermissions(SystemRoles.Operator, "mobile-rt-gifts", "api:LoyaltyRedemptionWorkflow.Complete");
        var store = new ReceiptStore(owner.Id);
        using var factory = identity.WithWebHostBuilder(builder => builder.ConfigureTestServices(services =>
        {
            services.RemoveAll<IRedemptionWorkflowStore>();
            services.AddSingleton<IRedemptionWorkflowStore>(store);
        }));
        using var client = factory.CreateClient();
        var path = $"/api/v1/loyalty/redemptions/{store.Request.Id}/complete";
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.PostAsync(path, null)).StatusCode);
        foreach (var user in new[] { identity.Admin, staff })
        {
            client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", identity.CreateToken(user));
            Assert.Equal(HttpStatusCode.Forbidden, (await client.PostAsync(path, null)).StatusCode);
        }
        // Dynamic permissions allow entry; resource ownership rejects staff in the store.
        Assert.Equal(2, store.Calls);
        Assert.Equal(0, store.CompletedCount);
        client.DefaultRequestHeaders.Authorization = new("Bearer", identity.CreateToken(other));
        Assert.Equal(HttpStatusCode.Forbidden, (await client.PostAsync(path, null)).StatusCode);
        client.DefaultRequestHeaders.Authorization = new("Bearer", identity.CreateToken(owner));
        Assert.Equal(HttpStatusCode.OK, (await client.PostAsync(path, null)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await client.PostAsync(path, null)).StatusCode);
        Assert.Equal(1, store.CompletedCount);
        client.DefaultRequestHeaders.Authorization = new("Bearer", identity.CreateToken(other));
        Assert.Equal(HttpStatusCode.Forbidden, (await client.PostAsync(path, null)).StatusCode);
    }

    private sealed class ReceiptStore(Guid owner) : IRedemptionWorkflowStore
    {
        public RewardRedemption Request { get; } = new() { Id = Guid.NewGuid(), RetailerId = Guid.NewGuid(),
            LoyaltyRewardId = Guid.NewGuid(), Status = "Delivered", Quantity = 1, RedeemedPoints = 100,
            RequiredPointsSnapshot = 100, ClientRequestId = "gift-receipt-test", CreatedAt = DateTimeOffset.UtcNow };
        public int Calls { get; private set; }
        public int CompletedCount { get; private set; }
        public Task<RedemptionView> TransitionAsync(Guid id, string target, Guid actor, DateTimeOffset now, CancellationToken ct)
        {
            Calls++;
            if (actor != owner) throw LoyaltyOperationException.Forbidden("Yêu cầu thuộc điểm bán khác.");
            if (id != Request.Id) throw LoyaltyOperationException.NotFound("Không tìm thấy yêu cầu.");
            if (target != "Completed") throw LoyaltyOperationException.Conflict("Sai thao tác.");
            if (Request.Status != target) { Request.Status = target; CompletedCount++; }
            return Task.FromResult(new RedemptionView(Request, new LoyaltyReward {
                Id = Request.LoyaltyRewardId, Name = "Quà", Code = "QUA-TEST", RequiredPoints = 100 }, 900, HeldPoints: 0));
        }
    }
}
