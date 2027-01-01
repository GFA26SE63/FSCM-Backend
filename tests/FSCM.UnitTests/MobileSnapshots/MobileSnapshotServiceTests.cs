using FSCM.Application.Features.MobileSnapshots;
namespace FSCM.UnitTests.MobileSnapshots;

// Partial: one assembly pipeline, an empty payload boundary and two provider exits.
// Do not manufacture ten scenarios by changing only identifiers or hashing the same content again.
[Trait("ProductionMethod", "MobileSnapshotService.GetAsync(Guid salesUserId, CancellationToken cancellationToken)")]
public sealed class MobileSnapshotServiceTests
{
    private static readonly DateTimeOffset At = new(2027, 1, 11, 3, 0, 0, TimeSpan.Zero);
    private static readonly Guid User = Guid.Parse("c8000000-0000-0000-0000-000000000001");
    private static readonly Guid Retailer = Guid.Parse("c8000000-0000-0000-0000-000000000002");
    private static readonly Guid Category = Guid.Parse("c8000000-0000-0000-0000-000000000003");
    private static readonly Guid Product = Guid.Parse("c8000000-0000-0000-0000-000000000004");
    private static Guid Id(int value) => new(value, 0, 0, new byte[8]);
    private sealed class Clock : TimeProvider { public override DateTimeOffset GetUtcNow() => At; }
    private sealed class Store : IMobileSnapshotStore
    {
        internal MobileSnapshotData Data = new([], [], [], [], [], [], [], null);
        internal Exception? Failure;
        internal List<(Guid User, DateTimeOffset At, CancellationToken Token)> Calls = [];
        public Task<MobileSnapshotData> LoadAsync(Guid user, DateTimeOffset at, CancellationToken ct)
        { Calls.Add((user, at, ct)); if (Failure is not null) throw Failure; ct.ThrowIfCancellationRequested(); return Task.FromResult(Data); }
    }
    private static void Header(MobileSnapshotResult result)
    {
        Assert.Equal("Full", result.DeltaMode); Assert.Equal(At, result.GeneratedAt); Assert.Matches("^[0-9A-F]{64}$", result.Checksum); Assert.Equal("f29-v1-" + result.Checksum, result.Version);
        Assert.Equal("Tồn kho chỉ để tham khảo, không phải hàng đã giữ và không dùng để từ chối gửi đơn.", result.StockDisclaimer);
        Assert.Equal("Giá là giá cơ sở dự kiến; giảm theo HSD chỉ được chốt sau khi phân bổ chọn batch.", result.PriceDisclaimer);
    }
    [Fact, Trait("CaseId", "MOBILE-SNAPSHOT-01"), Trait("Classification", "N")]
    public async Task Full_payload_preserves_every_scoped_collection_policy_and_disclaimer()
    {
        using var token = new CancellationTokenSource(); var store = new Store
        {
            Data = new([new(Retailer, "10005000", "Shop", "12 Test Street", "Active", 14, At, 1000)],
                [new(Category, null, "CAT-01", "Dairy", true, At, .2m, 1)],
                [new(Product, Category, "SKU001", "Milk", "Carton", 240, "Published", At)],
                [new(Id(5), Product, 100, At.AddDays(-1), null, true, At)],
                [new(Id(6), "PROMO01", "Discount", "Percent", 5, 10, At.AddDays(-1), At.AddDays(1), true, [Product], [], [Retailer], At)],
                [new(Id(7), Retailer, null, Product, .3m, null, 2, At.AddDays(-1), null, true, At)],
                [new(Product, 20, At)], new(.2m, 1, At.AddDays(-1), At))
        };
        var result = await new MobileSnapshotService(store, new Clock()).GetAsync(User, token.Token); Header(result);
        Assert.Equal((User, At, token.Token), Assert.Single(store.Calls));
        Assert.Equal(new MobileSnapshotRetailer(Retailer, "10005000", "Shop", "12 Test Street", "Active", 14, At, 1000), Assert.Single(result.Retailers));
        Assert.Equal(new MobileSnapshotCategory(Category, null, "CAT-01", "Dairy", true, At, .2m, 1), Assert.Single(result.Categories));
        Assert.Equal(new MobileSnapshotProduct(Product, Category, "SKU001", "Milk", "Carton", 240, "Published", At), Assert.Single(result.Products));
        Assert.Equal(new MobileSnapshotPrice(Id(5), Product, 100, At.AddDays(-1), null, true, At), Assert.Single(result.Prices));
        var promotion = Assert.Single(result.Promotions); Assert.Equal(Id(6), promotion.Id); Assert.Equal("PROMO01", promotion.Code); Assert.Equal("Discount", promotion.Name); Assert.Equal("Percent", promotion.Type); Assert.Equal(5, promotion.MinimumQuantity); Assert.Equal(10, promotion.DiscountPercent); Assert.True(promotion.IsActive); Assert.Equal(At.AddDays(-1), promotion.StartAt); Assert.Equal(At.AddDays(1), promotion.EndAt); Assert.Equal(At, promotion.UpdatedAt); Assert.Equal(new[] { Product }, promotion.ProductIds); Assert.Empty(promotion.CategoryIds); Assert.Equal(new[] { Retailer }, promotion.RetailerIds); Assert.Null(promotion.CampaignMode); Assert.Null(promotion.ProductRules);
        Assert.Equal(new MobileSnapshotMlor(Id(7), Retailer, null, Product, .3m, null, 2, At.AddDays(-1), null, true, At), Assert.Single(result.Mlors));
        Assert.Equal(new MobileSnapshotStock(Product, 20, At), Assert.Single(result.IndicativeStock)); Assert.Equal(new MobileSnapshotDefaultMlor(.2m, 1, At.AddDays(-1), At), result.DefaultMlor);
    }
    [Fact, Trait("CaseId", "MOBILE-SNAPSHOT-02"), Trait("Classification", "A")]
    public async Task Snapshot_provider_failure_is_propagated_with_the_exact_scope_and_instant()
    {
        using var token = new CancellationTokenSource(); var error = new IOException("snapshot unavailable"); var store = new Store { Failure = error };
        Assert.Same(error, await Assert.ThrowsAsync<IOException>(() => new MobileSnapshotService(store, new Clock()).GetAsync(User, token.Token))); Assert.Equal((User, At, token.Token), Assert.Single(store.Calls));
    }
    [Fact, Trait("CaseId", "MOBILE-SNAPSHOT-03"), Trait("Classification", "A")]
    public async Task Provider_cancellation_is_propagated_instead_of_returning_partial_offline_data()
    {
        using var token = new CancellationTokenSource(); token.Cancel(); var store = new Store();
        var error = await Assert.ThrowsAsync<OperationCanceledException>(() => new MobileSnapshotService(store, new Clock()).GetAsync(User, token.Token)); Assert.Equal(token.Token, error.CancellationToken); Assert.Equal((User, At, token.Token), Assert.Single(store.Calls));
    }
    [Fact, Trait("CaseId", "MOBILE-SNAPSHOT-04"), Trait("Classification", "B")]
    public async Task Empty_scope_has_the_known_literal_checksum_without_generated_time_in_payload()
    {
        using var token = new CancellationTokenSource(); var store = new Store(); var result = await new MobileSnapshotService(store, new Clock()).GetAsync(User, token.Token); Header(result);
        // SHA256 of the literal camelCase empty payload, independently calculated once.
        Assert.Equal("55D0C1121E9D8B771E0760589DF4120AFA8EB258B718EA7C7146E8A8F1101633", result.Checksum);
        Assert.Equal("f29-v1-55D0C1121E9D8B771E0760589DF4120AFA8EB258B718EA7C7146E8A8F1101633", result.Version);
        Assert.Empty(result.Retailers); Assert.Empty(result.Categories); Assert.Empty(result.Products); Assert.Empty(result.Prices); Assert.Empty(result.Promotions); Assert.Empty(result.Mlors); Assert.Empty(result.IndicativeStock); Assert.Null(result.DefaultMlor); Assert.Equal((User, At, token.Token), Assert.Single(store.Calls));
    }
}
