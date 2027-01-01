using FSCM.Application.Features.AllocationRuns;
using FSCM.Application.Features.ShelfLifeDiscounts;
using FSCM.Domain.Entities;

namespace FSCM.UnitTests.AllocationRuns;

// AllocationPricingService is the target. Its sealed discount collaborator runs against a controlled store.
[Trait("ProductionMethod", "AllocationPricingService.PriceAsync(DateTimeOffset pricedAt, IReadOnlyList<PricingOrder> orders, CancellationToken cancellationToken)")]
public sealed class AllocationPricingGuardTests
{
    private static readonly DateTimeOffset At = new(2027, 1, 11, 3, 0, 0, TimeSpan.Zero);
    private static readonly Guid Order = Guid.Parse("b4000000-0000-0000-0000-000000000001");
    private static readonly Guid Line = Guid.Parse("b4000000-0000-0000-0000-000000000002");
    private static readonly Guid Batch = Guid.Parse("b4000000-0000-0000-0000-000000000003");
    private static readonly Guid Warehouse = Guid.Parse("b4000000-0000-0000-0000-000000000004");
    private static readonly Guid Product = Guid.Parse("b4000000-0000-0000-0000-000000000005");
    private static readonly Guid Category = Guid.Parse("b4000000-0000-0000-0000-000000000006");
    private static AllocationPricingService Service(UnusedPricingDiscountStore? store = null) => new(new ShelfLifeDiscountService(store ?? new(), TimeProvider.System));
    private static PricingOrder Input(int shelfLifeHours) => new(Order, "DH-0000000001", [new(Line, Batch, Warehouse, Product, Category, "SKU01", 2, At.AddHours(24), shelfLifeHours, 120, 100)]);

    [Fact, Trait("CaseId", "ALLOCATION-PRICING-GUARD-01"), Trait("Classification", "A")]
    public async Task Null_orders_is_rejected_with_the_parameter_name()
    {
        var error = await Assert.ThrowsAsync<ArgumentNullException>(() => Service().PriceAsync(At, null!, default));
        Assert.Equal("orders", error.ParamName);
    }

    [Fact, Trait("CaseId", "ALLOCATION-PRICING-GUARD-02"), Trait("Classification", "A")]
    public async Task Negative_shelf_life_cannot_be_priced()
    {
        var error = await Assert.ThrowsAsync<AllocationRunOperationException>(() => Service().PriceAsync(At, [Input(-1)], default));
        Assert.Equal("validation_error", error.Code); Assert.Equal("Product SKU01 has no usable shelf life, so a remaining percentage cannot be measured.", error.Message);
    }

    [Fact, Trait("CaseId", "ALLOCATION-PRICING-GUARD-03"), Trait("Classification", "B")]
    public async Task Zero_shelf_life_is_rejected_before_discount_matching()
    {
        var error = await Assert.ThrowsAsync<AllocationRunOperationException>(() => Service().PriceAsync(At, [Input(0)], default));
        Assert.Equal("validation_error", error.Code); Assert.Equal("Product SKU01 has no usable shelf life, so a remaining percentage cannot be measured.", error.Message);
    }

    [Fact, Trait("CaseId", "ALLOCATION-PRICING-GUARD-04"), Trait("Classification", "B")]
    public async Task No_orders_returns_an_empty_price_at_the_supplied_time()
    {
        var result = await Service().PriceAsync(At, [], default); Assert.Equal(At, result.PricedAt); Assert.Empty(result.Orders);
    }

    [Fact, Trait("CaseId", "ALLOCATION-PRICING-GUARD-05"), Trait("Classification", "B")]
    public async Task Order_without_parts_has_zero_totals()
    {
        var result = await Service().PriceAsync(At, [new(Order, "DH-0000000001", [])], default);
        Assert.Equal(At, result.PricedAt); var order = Assert.Single(result.Orders); Assert.Equal(Order, order.RunOrderId); Assert.Equal("DH-0000000001", order.OrderCode);
        Assert.Empty(order.Parts); Assert.Equal(0m, order.BaseAmount); Assert.Equal(0m, order.ShelfLifeDiscountAmount); Assert.Equal(0m, order.FinalAmount);
    }

    [Fact, Trait("CaseId", "ALLOCATION-PRICING-06"), Trait("Classification", "N")]
    public async Task Missing_discount_table_prices_the_part_at_its_captured_base_price()
    {
        using var token = new CancellationTokenSource(); var store = new UnusedPricingDiscountStore();
        var result = await Service(store).PriceAsync(At, [Input(48)], token.Token);
        Priced(result, 50m, 0m, 100m, 200m, 200m, 0m);
        Assert.Null(Assert.Single(Assert.Single(result.Orders).Parts).TierId);
        Assert.Equal((At, token.Token), Assert.Single(store.Reads));
    }
    [Fact, Trait("CaseId", "ALLOCATION-PRICING-07"), Trait("Classification", "N")]
    public async Task Percentage_discount_and_final_unit_price_are_rounded_before_multiplying_quantity()
    {
        using var token = new CancellationTokenSource(); var table = Guid.NewGuid(); var tier = Guid.NewGuid();
        var store = new UnusedPricingDiscountStore { View = new(new ShelfLifeDiscountTable { Id = table, Version = 2 },
            [new ShelfLifeDiscountTier { Id = tier, ShelfLifeDiscountTableId = table, Scope = ShelfLifeDiscountScopes.Sku,
                ProductId = Product, MinRemainingPercent = 0, MaxRemainingPercent = 100,
                DiscountType = ShelfLifeDiscountTypes.Percent, DiscountValue = 1 }]) };
        var input = new PricingOrder(Order, "DH-0000000001", [new(Line, Batch, Warehouse, Product, Category, "SKU01", 2, At.AddHours(24), 48, 120, 100.5m)]);
        var result = await Service(store).PriceAsync(At, [input], token.Token);
        Priced(result, 50m, 1m, 100m, 200m, 201m, 1m);
        var part = Assert.Single(Assert.Single(result.Orders).Parts);
        Assert.Equal(tier, part.TierId); Assert.Equal(2, part.DiscountTableVersion);
        Assert.Equal(ShelfLifeDiscountTypes.Percent, part.DiscountType); Assert.Equal(1m, part.DiscountValue);
        Assert.Equal((At, token.Token), Assert.Single(store.Reads));
    }
    [Fact, Trait("CaseId", "ALLOCATION-PRICING-08"), Trait("Classification", "A")]
    public async Task Discount_table_read_failure_does_not_return_a_partial_price()
    {
        using var token = new CancellationTokenSource(); var error = new IOException("discount unavailable");
        var store = new UnusedPricingDiscountStore { Failure = error };
        Assert.Same(error, await Assert.ThrowsAsync<IOException>(() => Service(store).PriceAsync(At, [Input(48)], token.Token)));
        Assert.Equal((At, token.Token), Assert.Single(store.Reads));
    }
    [Fact, Trait("CaseId", "ALLOCATION-PRICING-09"), Trait("Classification", "B")]
    public async Task Already_expired_batch_is_measured_at_zero_percent_remaining()
    {
        var store = new UnusedPricingDiscountStore();
        var input = new PricingOrder(Order, "DH-0000000001", [new(Line, Batch, Warehouse, Product, Category, "SKU01", 2, At.AddHours(-1), 24, 120, 100)]);
        Priced(await Service(store).PriceAsync(At, [input], default), 0m, 0m, 100m, 200m, 200m, 0m);
        Assert.Equal((At, default(CancellationToken)), Assert.Single(store.Reads));
    }
    [Fact, Trait("CaseId", "ALLOCATION-PRICING-10"), Trait("Classification", "B")]
    public async Task Remaining_life_above_total_shelf_life_is_capped_at_one_hundred_percent()
    {
        var store = new UnusedPricingDiscountStore();
        Priced(await Service(store).PriceAsync(At, [Input(12)], default), 100m, 0m, 100m, 200m, 200m, 0m);
        Assert.Equal((At, default(CancellationToken)), Assert.Single(store.Reads));
    }
    private static void Priced(AllocationPricing result, decimal remaining, decimal discount, decimal unit, decimal amount, decimal baseAmount, decimal totalDiscount)
    {
        Assert.Equal(At, result.PricedAt); var order = Assert.Single(result.Orders);
        Assert.Equal(Order, order.RunOrderId); Assert.Equal("DH-0000000001", order.OrderCode);
        Assert.Equal(baseAmount, order.BaseAmount); Assert.Equal(totalDiscount, order.ShelfLifeDiscountAmount); Assert.Equal(amount, order.FinalAmount);
        var part = Assert.Single(order.Parts); Assert.Equal(Line, part.RunLineId); Assert.Equal(Batch, part.BatchId);
        Assert.Equal(Warehouse, part.WarehouseId); Assert.Equal("SKU01", part.Sku); Assert.Equal(2m, part.Quantity);
        Assert.Equal(remaining, part.RemainingPercent); Assert.Equal(discount, part.ShelfLifeDiscountPerUnit);
        Assert.Equal(unit, part.FinalNetUnitPrice); Assert.Equal(amount, part.Amount);
    }
    internal sealed class UnusedPricingDiscountStore : IShelfLifeDiscountStore
    {
        internal ShelfLifeDiscountTableView? View;
        internal Exception? Failure;
        internal List<(DateTimeOffset At, CancellationToken Token)> Reads { get; } = [];
        public Task<bool> ScopeIsUsableAsync(string scope, Guid id, CancellationToken ct) => throw new InvalidOperationException("Discount service must remain unused.");
        public Task<ShelfLifeDiscountTableView?> FindCurrentAsync(CancellationToken ct) => throw new InvalidOperationException("Discount service must remain unused.");
        public Task<ShelfLifeDiscountTableView?> FindByVersionAsync(int version, CancellationToken ct) => throw new InvalidOperationException("Discount service must remain unused.");
        public Task<ShelfLifeDiscountTableView?> FindEffectiveAtAsync(DateTimeOffset at, CancellationToken ct)
        { Reads.Add((at, ct)); if (Failure is not null) throw Failure; ct.ThrowIfCancellationRequested(); return Task.FromResult(View); }
        public Task<IReadOnlyCollection<ShelfLifeDiscountTableView>> ListAsync(CancellationToken ct) => throw new InvalidOperationException("Discount service must remain unused.");
        public Task<ShelfLifeDiscountTable?> FindCurrentForUpdateAsync(CancellationToken ct) => throw new InvalidOperationException("Discount service must remain unused.");
        public Task<int> MaxVersionAsync(CancellationToken ct) => throw new InvalidOperationException("Discount service must remain unused.");
        public void AddTable(ShelfLifeDiscountTable table) => throw new InvalidOperationException("Discount service must remain unused.");
        public void AddTiers(IEnumerable<ShelfLifeDiscountTier> tiers) => throw new InvalidOperationException("Discount service must remain unused.");
        public void AddAuditLog(AuditLog audit) => throw new InvalidOperationException("Discount service must remain unused.");
        public Task SaveChangesAsync(CancellationToken ct) => throw new InvalidOperationException("Discount service must remain unused.");
    }
}
