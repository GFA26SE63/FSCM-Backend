using FSCM.Application.Features.Loyalty;
using FSCM.Domain.Authorization;
using FSCM.Domain.Entities;

namespace FSCM.UnitTests.Loyalty;

[Trait("ProductionMethod", "RedemptionService.ListVisibleAsync(Guid userAccountId, string businessRole, CancellationToken cancellationToken)")]
public sealed class RedemptionVisibilityTests
{
    private static readonly DateTimeOffset At = new(2027, 1, 11, 3, 0, 0, TimeSpan.Zero);
    private static readonly Guid Id = Guid.Parse("be000000-0000-0000-0000-000000000001");
    private static readonly Guid Actor = Guid.Parse("be000000-0000-0000-0000-000000000002");
    private static readonly Guid Retailer = Guid.Parse("be000000-0000-0000-0000-000000000003");
    private static readonly Guid Reward = Guid.Parse("be000000-0000-0000-0000-000000000004");
    private static readonly Guid Region = Guid.Parse("be000000-0000-0000-0000-000000000005");
    private static readonly Guid Group = Guid.Parse("be000000-0000-0000-0000-000000000006");
    private static ReadStore Store()
    {
        var row = new RewardRedemption { Id = Id, RetailerId = Retailer, LoyaltyRewardId = Reward, ClientRequestId = "redeem-01", RedeemedPoints = 200, Quantity = 2, RequiredPointsSnapshot = 100, RedeemedByUserId = Actor, Status = "Pending", RedeemedAt = At, CreatedAt = At, UpdatedAt = At };
        var reward = new LoyaltyReward { Id = Reward, LoyaltyProgramId = Guid.Parse("be000000-0000-0000-0000-000000000007"), Code = "GIFT01", Name = "Gift box", RewardType = "Gift", RequiredPoints = 100, AvailableQuantity = 10, IsActive = true };
        var store = new ReadStore(); store.Rows.Add(new(row, reward, 500, "10005000", "Corner shop", 200, Region, [Group])); return store;
    }
    private static Task<IReadOnlyCollection<RedemptionResult>> Read(ReadStore store, CancellationToken ct, string role = SystemRoles.Retailer)
        => new RedemptionService(store, TimeProvider.System).ListVisibleAsync(Actor, role, ct);
    private static void Result(RedemptionResult result, int quantity = 2, int points = 200, bool estimated = false)
    {
        Assert.Equal(Id, result.Id); Assert.Equal(Retailer, result.RetailerId); Assert.Equal(Reward, result.RewardId); Assert.Equal("GIFT01", result.RewardCode); Assert.Equal("Gift box", result.RewardName); Assert.Equal(quantity, result.Quantity); Assert.Equal(points, result.RedeemedPoints); Assert.Equal("Pending", result.Status); Assert.Equal(500, result.BalanceAfter); Assert.Equal(200, result.HeldPoints); Assert.Equal("redeem-01", result.ClientRequestId); Assert.Equal(At, result.CreatedAt); Assert.Equal(At, result.UpdatedAt); Assert.Equal("10005000", result.RetailerCode); Assert.Equal("Corner shop", result.RetailerName); Assert.Equal(estimated, result.QuantityIsEstimated); Assert.Equal(Region, result.RegionId); Assert.Equal(new[] { Group }, result.SalesGroupIds);
    }

    [Fact, Trait("CaseId", "REDEMPTION-VISIBILITY-01"), Trait("Classification", "N")]
    public async Task Admin_uses_the_administrative_read_and_maps_the_record()
    { using var token = new CancellationTokenSource(); var store = Store(); Result(Assert.Single(await Read(store, token.Token, SystemRoles.Admin))); Assert.Equal(new[] { ("Admin", (Guid?)null, token.Token) }, store.Calls); }

    [Fact, Trait("CaseId", "REDEMPTION-VISIBILITY-02"), Trait("Classification", "N")]
    public async Task Operator_also_uses_the_administrative_read()
    { using var token = new CancellationTokenSource(); var store = Store(); Result(Assert.Single(await Read(store, token.Token, SystemRoles.Operator))); Assert.Equal(new[] { ("Admin", (Guid?)null, token.Token) }, store.Calls); }

    [Fact, Trait("CaseId", "REDEMPTION-VISIBILITY-03"), Trait("Classification", "N")]
    public async Task Retailer_read_is_routed_with_the_exact_user_account()
    { using var token = new CancellationTokenSource(); var store = Store(); Result(Assert.Single(await Read(store, token.Token))); Assert.Equal(new[] { ("User", (Guid?)Actor, token.Token) }, store.Calls); }

    [Fact, Trait("CaseId", "REDEMPTION-VISIBILITY-04"), Trait("Classification", "N")]
    public async Task Legacy_quantity_uses_the_frozen_points_snapshot_before_live_reward_price()
    {
        using var token = new CancellationTokenSource(); var store = Store(); store.Rows[0].Redemption.Quantity = null; store.Rows[0].Redemption.RedeemedPoints = 250; store.Rows[0].Redemption.RequiredPointsSnapshot = 50;
        Result(Assert.Single(await Read(store, token.Token)), 5, 250, true);
    }

    [Fact, Trait("CaseId", "REDEMPTION-VISIBILITY-05"), Trait("Classification", "A")]
    public async Task Administrative_provider_failure_is_propagated()
    { using var token = new CancellationTokenSource(); var store = Store(); store.Failing = "Admin"; var error = new IOException("admin redemptions unavailable"); store.Failure = error; Assert.Same(error, await Assert.ThrowsAsync<IOException>(() => Read(store, token.Token, SystemRoles.Admin))); Assert.Equal(new[] { ("Admin", (Guid?)null, token.Token) }, store.Calls); }

    [Fact, Trait("CaseId", "REDEMPTION-VISIBILITY-06"), Trait("Classification", "A")]
    public async Task User_provider_failure_is_propagated()
    { using var token = new CancellationTokenSource(); var store = Store(); store.Failing = "User"; var error = new IOException("user redemptions unavailable"); store.Failure = error; Assert.Same(error, await Assert.ThrowsAsync<IOException>(() => Read(store, token.Token))); Assert.Equal(new[] { ("User", (Guid?)Actor, token.Token) }, store.Calls); }

    [Fact, Trait("CaseId", "REDEMPTION-VISIBILITY-07"), Trait("Classification", "B")]
    public async Task Administrative_read_without_rows_returns_an_empty_collection()
    { using var token = new CancellationTokenSource(); var store = Store(); store.Rows.Clear(); Assert.Empty(await Read(store, token.Token, SystemRoles.Admin)); Assert.Equal(new[] { ("Admin", (Guid?)null, token.Token) }, store.Calls); }

    [Fact, Trait("CaseId", "REDEMPTION-VISIBILITY-08"), Trait("Classification", "B")]
    public async Task User_read_without_rows_returns_an_empty_collection()
    { using var token = new CancellationTokenSource(); var store = Store(); store.Rows.Clear(); Assert.Empty(await Read(store, token.Token)); Assert.Equal(new[] { ("User", (Guid?)Actor, token.Token) }, store.Calls); }

    [Fact, Trait("CaseId", "REDEMPTION-VISIBILITY-09"), Trait("Classification", "B")]
    public async Task Legacy_quantity_without_snapshot_uses_integer_division_of_live_reward_price()
    {
        using var token = new CancellationTokenSource(); var store = Store(); store.Rows[0].Redemption.Quantity = null; store.Rows[0].Redemption.RequiredPointsSnapshot = null; store.Rows[0].Redemption.RedeemedPoints = 250;
        Result(Assert.Single(await Read(store, token.Token)), 2, 250, true);
    }

    [Fact, Trait("CaseId", "REDEMPTION-VISIBILITY-10"), Trait("Classification", "B")]
    public async Task Live_reward_price_above_legacy_redeemed_points_can_estimate_zero_quantity()
    {
        using var token = new CancellationTokenSource(); var store = Store(); store.Rows[0].Redemption.Quantity = null; store.Rows[0].Redemption.RequiredPointsSnapshot = null; store.Rows[0].Redemption.RedeemedPoints = 250; store.Rows[0].Reward.RequiredPoints = 300;
        Result(Assert.Single(await Read(store, token.Token)), 0, 250, true);
    }

    private sealed class ReadStore : IRedemptionStore
    {
        internal List<RedemptionView> Rows { get; } = [];
        internal List<(string Method, Guid? User, CancellationToken Token)> Calls { get; } = [];
        internal string? Failing;
        internal Exception? Failure;
        public Task<RedemptionView> CreateAsync(Guid userAccountId, CreateRedemptionData data, DateTimeOffset now, CancellationToken ct) => throw new InvalidOperationException("ListVisible must not create a redemption.");
        public Task<IReadOnlyCollection<RedemptionView>> ListForUserAsync(Guid actor, CancellationToken ct)
        { Calls.Add(("User", actor, ct)); if (Failing == "User") throw Failure!; return Task.FromResult<IReadOnlyCollection<RedemptionView>>(actor == Actor ? Rows.ToArray() : []); }
        public Task<IReadOnlyCollection<RedemptionView>> ListForAdminAsync(CancellationToken ct)
        { Calls.Add(("Admin", null, ct)); if (Failing == "Admin") throw Failure!; return Task.FromResult<IReadOnlyCollection<RedemptionView>>(Rows.ToArray()); }
    }
}
