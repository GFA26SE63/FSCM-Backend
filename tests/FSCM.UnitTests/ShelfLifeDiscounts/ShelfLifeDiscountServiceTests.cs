using System.Text.Json;
using FSCM.Application.Features.ShelfLifeDiscounts;

namespace FSCM.UnitTests.ShelfLifeDiscounts;

// Replaces all legacy tests in this file. Match receives a controlled version directly;
// publication is never used as Arrange for another service operation. Actual database
// effective-version selection/rollback remain integration concerns. The old multi-Act
// boundary/version checks are split into independent primary behaviors below.

[Trait("ProductionMethod", "ShelfLifeDiscountService.MatchAsync(Guid productId, Guid productCategoryId, decimal remainingPercent, decimal baseNetUnitPrice, DateTimeOffset? at, CancellationToken cancellationToken)")]
public sealed class ShelfLifeDiscountMatchTests
{
    [Fact, Trait("CaseId", "HSD-MATCH-01"), Trait("Classification", "N")]
    public async Task A_sku_tier_wins_over_a_category_tier_and_money_rounds_away_from_zero()
    {
        using var f = new DiscountFixture();
        var sku = DiscountFixture.Tier(); var category = DiscountFixture.Tier("Category", value: 10m);
        f.MatchTiers(category, sku);
        var result = await f.Match(price: 100.02m);
        DiscountFixture.Matched(result, sku, 30m, 25.01m);
        Assert.Equal("Bậc 0–50% theo Sku, giảm 25 kiểu Percent.", result.Explanation);
        f.ReadAt(DiscountFixture.Now);
        f.NoWrites(); Assert.Empty(f.Store.ScopeQueries); Assert.Empty(f.Store.VersionQueries);
        f.Tokens();
    }

    [Fact, Trait("CaseId", "HSD-MATCH-02"), Trait("Classification", "N")]
    public async Task A_category_rule_applies_when_no_sku_rule_covers_the_product()
    {
        using var f = new DiscountFixture();
        var category = DiscountFixture.Tier("Category", value: 10m);
        var otherSku = DiscountFixture.Tier(value: 50m); otherSku.ProductId = Guid.NewGuid();
        f.MatchTiers(otherSku, category); var at = DiscountFixture.Now.AddDays(-2);
        var result = await f.Match(at: at);
        DiscountFixture.Matched(result, category, 30m, 10m); f.ReadAt(at);
        f.NoWrites(); Assert.Empty(f.Store.ScopeQueries); Assert.Empty(f.Store.VersionQueries);
        f.Tokens();
    }

    [Fact, Trait("CaseId", "HSD-MATCH-03"), Trait("Classification", "N")]
    public async Task No_effective_table_means_no_discount_without_inventing_a_version()
    {
        using var f = new DiscountFixture();
        var result = await f.Match();
        Assert.Equal(new ShelfLifeDiscountMatch(null, 0, 30m, null, 0m,
            "Chưa có bảng giảm HSD nào hiệu lực; giữ nguyên giá gốc."), result);
        f.ReadAt(DiscountFixture.Now);
        f.NoWrites(); Assert.Empty(f.Store.ScopeQueries); Assert.Empty(f.Store.VersionQueries);
        f.Tokens();
    }

    [Fact, Trait("CaseId", "HSD-MATCH-04"), Trait("Classification", "N")]
    public async Task An_uncovered_percentage_preserves_table_identity_with_zero_discount()
    {
        using var f = new DiscountFixture();
        f.MatchTiers(DiscountFixture.Tier(max: 20m));
        var result = await f.Match();
        Assert.Equal(new ShelfLifeDiscountMatch(DiscountFixture.TableId, 7, 30m, null, 0m,
            "Không có bậc nào phủ 30% hạn còn; giảm HSD bằng 0."), result);
        f.ReadAt(DiscountFixture.Now);
        f.NoWrites(); Assert.Empty(f.Store.ScopeQueries); Assert.Empty(f.Store.VersionQueries);
        f.Tokens();
    }

    [Fact, Trait("CaseId", "HSD-MATCH-05"), Trait("Classification", "A")]
    public async Task Negative_remaining_life_is_rejected_before_reading_prices()
    {
        using var f = new DiscountFixture();
        await f.Error(() => f.Match(percent: -0.01m), "validation_error", "Remaining percent cannot be negative.");
        Assert.Empty(f.Store.EffectiveQueries);
        f.NoWrites(); Assert.Empty(f.Store.ScopeQueries); Assert.Empty(f.Store.VersionQueries);
        f.Tokens();
    }

    [Fact, Trait("CaseId", "HSD-MATCH-06"), Trait("Classification", "A")]
    public async Task A_negative_base_price_is_rejected_before_reading_prices()
    {
        using var f = new DiscountFixture();
        await f.Error(() => f.Match(price: -0.01m), "validation_error", "Base price cannot be negative.");
        Assert.Empty(f.Store.EffectiveQueries);
        f.NoWrites(); Assert.Empty(f.Store.ScopeQueries); Assert.Empty(f.Store.VersionQueries);
        f.Tokens();
    }

    [Fact, Trait("CaseId", "HSD-MATCH-07"), Trait("Classification", "A")]
    public async Task An_effective_version_lookup_failure_is_propagated()
    {
        using var f = new DiscountFixture();
        var failure = new InvalidOperationException("pricing version unavailable"); f.Store.EffectiveFailure = failure;
        Assert.Same(failure, await Assert.ThrowsAsync<InvalidOperationException>(() => f.Match()));
        f.ReadAt(DiscountFixture.Now);
        f.NoWrites(); Assert.Empty(f.Store.ScopeQueries); Assert.Empty(f.Store.VersionQueries);
        f.Tokens();
    }

    [Fact, Trait("CaseId", "HSD-MATCH-08"), Trait("Classification", "B")]
    public async Task The_lower_endpoint_of_a_band_is_inclusive()
    {
        using var f = new DiscountFixture();
        var tier = DiscountFixture.Tier(min: 20m); f.MatchTiers(tier);
        var result = await f.Match(percent: 20m);
        DiscountFixture.Matched(result, tier, 20m, 25m); f.ReadAt(DiscountFixture.Now);
        f.NoWrites(); Assert.Empty(f.Store.ScopeQueries); Assert.Empty(f.Store.VersionQueries);
        f.Tokens();
    }

    [Fact, Trait("CaseId", "HSD-MATCH-09"), Trait("Classification", "B")]
    public async Task At_an_adjacent_endpoint_only_the_next_band_applies()
    {
        using var f = new DiscountFixture();
        var lower = DiscountFixture.Tier(max: 30m, value: 25m);
        var upper = DiscountFixture.Tier(min: 30m, max: 60m, value: 10m); f.MatchTiers(lower, upper);
        var result = await f.Match(percent: 30m);
        DiscountFixture.Matched(result, upper, 30m, 10m); f.ReadAt(DiscountFixture.Now);
        f.NoWrites(); Assert.Empty(f.Store.ScopeQueries); Assert.Empty(f.Store.VersionQueries);
        f.Tokens();
    }

    [Fact, Trait("CaseId", "HSD-MATCH-10"), Trait("Classification", "B")]
    public async Task A_fixed_discount_above_the_base_price_is_capped_at_the_base_price()
    {
        using var f = new DiscountFixture();
        var tier = DiscountFixture.Tier(type: "FixedPerUnit", value: 150m); f.MatchTiers(tier);
        var result = await f.Match(price: 100m);
        DiscountFixture.Matched(result, tier, 30m, 100m); f.ReadAt(DiscountFixture.Now);
        f.NoWrites(); Assert.Empty(f.Store.ScopeQueries); Assert.Empty(f.Store.VersionQueries);
        f.Tokens();
    }

}

[Trait("ProductionMethod", "ShelfLifeDiscountService.PublishAsync(PublishShelfLifeDiscountTableData data, Guid actorUserId, CancellationToken cancellationToken)")]
public sealed class ShelfLifeDiscountPublishTests
{
    [Fact, Trait("CaseId", "HSD-PUBLISH-01"), Trait("Classification", "N")]
    public async Task The_first_publication_persists_both_scopes_and_complete_audit_metadata()
    {
        using var f = new DiscountFixture();
        var data = f.PublishData(DiscountFixture.Data("Sku", value: 25m), DiscountFixture.Data("Category", value: 10m));
        var result = await f.Publish(data); f.Published(result, DiscountFixture.Tomorrow.AddDays(1));
        Assert.Equal(new[] { "Category", "Sku" }, result.Tiers.Select(t => t.Scope));
        Assert.Equal(2, f.Store.AddedTiers.Count); Assert.Equal(2, f.Store.ScopeQueries.Count);
        Assert.Contains(("Sku", DiscountFixture.Product), f.Store.ScopeQueries);
        Assert.Contains(("Category", DiscountFixture.Category), f.Store.ScopeQueries);
        var sku = Assert.Single(result.Tiers, t => t.Scope == "Sku");
        Assert.Equal(DiscountFixture.Product, sku.ProductId); Assert.Null(sku.ProductCategoryId);
        Assert.Equal((0m, 50m, "Percent", 25m), (sku.MinRemainingPercent, sku.MaxRemainingPercent, sku.DiscountType, sku.DiscountValue));
        var category = Assert.Single(result.Tiers, t => t.Scope == "Category");
        Assert.Equal(DiscountFixture.Category, category.ProductCategoryId); Assert.Null(category.ProductId);
        Assert.Equal(10m, category.DiscountValue); Assert.Null(Assert.Single(f.Store.Audits).OldValues);
        f.Tokens();
    }

    [Fact, Trait("CaseId", "HSD-PUBLISH-02"), Trait("Classification", "N")]
    public async Task Publishing_a_new_version_closes_the_previous_window_without_rewriting_its_start()
    {
        using var f = new DiscountFixture();
        var previous = DiscountFixture.Table(); f.Store.Updating = previous; f.Store.MaxVersion = 7;
        var effective = DiscountFixture.Tomorrow.AddDays(2);
        var result = await f.Publish(f.PublishData() with { EffectiveFrom = effective.ToOffset(TimeSpan.FromHours(7)) });
        f.Published(result, effective, 8);
        Assert.False(previous.IsActive); Assert.Equal(effective, previous.EffectiveTo);
        Assert.Equal(DiscountFixture.Now.AddDays(-10), previous.EffectiveFrom); Assert.Equal(DiscountFixture.Now, previous.UpdatedAt);
        using var old = JsonDocument.Parse(Assert.Single(f.Store.Audits).OldValues!);
        Assert.Equal(7, old.RootElement.GetProperty("Version").GetInt32());
        Assert.Equal(DiscountFixture.Now.AddDays(-10), old.RootElement.GetProperty("EffectiveFrom").GetDateTimeOffset());
        f.Tokens();
    }

    [Fact, Trait("CaseId", "HSD-PUBLISH-03"), Trait("Classification", "N")]
    public async Task Adjacent_bands_for_one_scope_share_one_scope_validation()
    {
        using var f = new DiscountFixture();
        var result = await f.Publish(f.PublishData(DiscountFixture.Data(max: 30m), DiscountFixture.Data(min: 30m, max: 60m, value: 10m)));
        f.Published(result, DiscountFixture.Tomorrow.AddDays(1));
        Assert.Equal(("Sku", DiscountFixture.Product), Assert.Single(f.Store.ScopeQueries));
        Assert.Equal(new[] { 0m, 30m }, result.Tiers.Select(t => t.MinRemainingPercent));
        Assert.Equal(new[] { 30m, 60m }, result.Tiers.Select(t => t.MaxRemainingPercent));
        f.Tokens();
    }

    [Fact, Trait("CaseId", "HSD-PUBLISH-04"), Trait("Classification", "A")]
    public async Task Overlapping_bands_in_one_scope_are_rejected_without_closing_the_previous_version()
    {
        using var f = new DiscountFixture();
        var previous = DiscountFixture.Table(); f.Store.Updating = previous;
        await f.Error(() => f.Publish(f.PublishData(DiscountFixture.Data(max: 40m), DiscountFixture.Data(min: 30m, max: 60m))),
            "validation_error", "Bands overlap between 30% and 40% for the same scope.");
        Assert.Empty(f.Store.ScopeQueries); Assert.Equal(0, f.Store.UpdateReads);
        Assert.True(previous.IsActive); Assert.Null(previous.EffectiveTo);
        f.Tokens();
    }

    [Fact, Trait("CaseId", "HSD-PUBLISH-05"), Trait("Classification", "A")]
    public async Task An_unpublished_sku_or_inactive_category_prevents_publication()
    {
        using var f = new DiscountFixture();
        f.Store.ScopeUsable = false;
        await f.Error(() => f.Publish(), "validation_error", "Discount tiers must reference a published SKU or an active category.");
        Assert.Equal(("Sku", DiscountFixture.Product), Assert.Single(f.Store.ScopeQueries)); Assert.Equal(0, f.Store.UpdateReads);
        f.Tokens();
    }

    [Fact, Trait("CaseId", "HSD-PUBLISH-06"), Trait("Classification", "A")]
    public async Task Excess_numeric_precision_is_rejected_before_scope_reads()
    {
        using var f = new DiscountFixture();
        await f.Error(() => f.Publish(f.PublishData(DiscountFixture.Data(max: 20.001m))), "validation_error",
            "Tier values support at most two decimal places and must fit the supported monetary range.");
        Assert.Empty(f.Store.ScopeQueries); Assert.Equal(0, f.Store.UpdateReads);
        f.Tokens();
    }

    [Fact, Trait("CaseId", "HSD-PUBLISH-07"), Trait("Classification", "A")]
    public async Task An_effective_date_not_after_the_newest_version_is_rejected()
    {
        using var f = new DiscountFixture();
        var previous = DiscountFixture.Table(); previous.EffectiveFrom = DiscountFixture.Tomorrow.AddDays(2); f.Store.Updating = previous;
        await f.Error(() => f.Publish(f.PublishData() with { EffectiveFrom = DiscountFixture.Tomorrow.AddDays(1) }),
            "conflict", "A new discount table must take effect after the current one.");
        Assert.True(previous.IsActive); Assert.Null(previous.EffectiveTo); Assert.Equal(1, f.Store.UpdateReads);
        f.Tokens();
    }

    [Fact, Trait("CaseId", "HSD-PUBLISH-08"), Trait("Classification", "B")]
    public async Task Exactly_Vietnam_midnight_tomorrow_is_the_first_allowed_effective_instant()
    {
        using var f = new DiscountFixture();
        var result = await f.Publish(f.PublishData() with { EffectiveFrom = DiscountFixture.Tomorrow });
        f.Published(result, DiscountFixture.Tomorrow); Assert.Single(result.Tiers);
        f.Tokens();
    }

    [Fact, Trait("CaseId", "HSD-PUBLISH-09"), Trait("Classification", "B")]
    public async Task One_tick_before_tomorrow_is_rejected_before_scope_reads()
    {
        using var f = new DiscountFixture();
        await f.Error(() => f.Publish(f.PublishData() with { EffectiveFrom = DiscountFixture.Tomorrow.AddTicks(-1) }),
            "validation_error", "A new discount table can take effect no earlier than tomorrow (Vietnam time).");
        Assert.Empty(f.Store.ScopeQueries); Assert.Equal(0, f.Store.UpdateReads);
        f.Tokens();
    }

    [Fact, Trait("CaseId", "HSD-PUBLISH-10"), Trait("Classification", "B")]
    public async Task A_full_hundred_percent_discount_is_valid_at_the_upper_value_limit()
    {
        using var f = new DiscountFixture();
        var result = await f.Publish(f.PublishData(DiscountFixture.Data(value: 100m)));
        f.Published(result, DiscountFixture.Tomorrow.AddDays(1));
        var tier = Assert.Single(result.Tiers); Assert.Equal("Percent", tier.DiscountType); Assert.Equal(100m, tier.DiscountValue);
        f.Tokens();
    }

}
