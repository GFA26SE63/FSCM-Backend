using FSCM.Application.Features.ShelfLifeDiscounts;
namespace FSCM.UnitTests.ShelfLifeDiscounts;

internal static class DiscountTableReadAssertions
{
    internal static void Result(DiscountFixture f, ShelfLifeDiscountTableResult result, Guid tier, bool active = true)
    {
        Assert.Equal(DiscountFixture.TableId, result.Id); Assert.Equal(7, result.Version); Assert.Equal(DiscountFixture.Now.AddDays(-10), result.EffectiveFrom); Assert.Equal(active, result.IsActive); Assert.Equal("Version seven", result.Note); Assert.Equal(DiscountFixture.Actor, result.CreatedByUserId); Assert.Equal(DiscountFixture.Now.AddDays(-11), result.CreatedAt); Assert.Equal(DiscountFixture.Now.AddDays(-10), result.UpdatedAt);
        Assert.Equal(new ShelfLifeDiscountTierResult(tier, "Sku", DiscountFixture.Product, null, 0, 50, "Percent", 25), Assert.Single(result.Tiers));
        Assert.Equal(0, f.Store.Saves); Assert.Empty(f.Store.AddedTables); Assert.Empty(f.Store.AddedTiers); Assert.Empty(f.Store.Audits); Assert.Empty(f.Store.ScopeQueries); Assert.Equal(f.Token, Assert.Single(f.Store.Tokens));
    }
}
// Three observable outcomes per reader; no range/boundary rule or extra scenarios are invented.
[Trait("ProductionMethod", "ShelfLifeDiscountService.GetCurrentAsync(CancellationToken cancellationToken)")]
public sealed class DiscountCurrentReadTests
{
    [Fact, Trait("CaseId", "DISCOUNT-CURRENT-01"), Trait("Classification", "N")]
    public async Task Current_table_maps_its_version_and_sku_discount_tier_without_writes()
    { using var f = new DiscountFixture(); var tier = DiscountFixture.Tier(); f.Store.Current = new(DiscountFixture.Table(), [tier]); var result = await f.Service.GetCurrentAsync(f.Token); DiscountTableReadAssertions.Result(f, result, tier.Id); Assert.Null(result.EffectiveTo); Assert.Equal(1, f.Store.CurrentReads); Assert.Empty(f.Store.VersionQueries); }
    [Fact, Trait("CaseId", "DISCOUNT-CURRENT-02"), Trait("Classification", "A")]
    public async Task Missing_current_table_is_reported_without_using_defaults()
    { using var f = new DiscountFixture(); await f.Error(() => f.Service.GetCurrentAsync(f.Token), "not_found", "No shelf-life discount table has been published yet."); Assert.Equal(1, f.Store.CurrentReads); Assert.Equal(f.Token, Assert.Single(f.Store.Tokens)); }
    [Fact, Trait("CaseId", "DISCOUNT-CURRENT-03"), Trait("Classification", "A")]
    public async Task Current_table_provider_failure_is_propagated_without_writes()
    { using var f = new DiscountFixture(); var error = new IOException("discount table unavailable"); f.Store.CurrentFailure = error; Assert.Same(error, await Assert.ThrowsAsync<IOException>(() => f.Service.GetCurrentAsync(f.Token))); Assert.Equal(1, f.Store.CurrentReads); Assert.Equal(0, f.Store.Saves); Assert.Empty(f.Store.AddedTables); Assert.Empty(f.Store.Audits); Assert.Equal(f.Token, Assert.Single(f.Store.Tokens)); }
}
[Trait("ProductionMethod", "ShelfLifeDiscountService.GetVersionAsync(int version, CancellationToken cancellationToken)")]
public sealed class DiscountVersionReadTests
{
    [Fact, Trait("CaseId", "DISCOUNT-VERSION-01"), Trait("Classification", "N")]
    public async Task Historical_inactive_version_is_returned_with_its_original_discount_tier()
    { using var f = new DiscountFixture(); var table = DiscountFixture.Table(); table.IsActive = false; table.EffectiveTo = DiscountFixture.Now.AddDays(-1); var tier = DiscountFixture.Tier(); f.Store.Versions[7] = new(table, [tier]); var result = await f.Service.GetVersionAsync(7, f.Token); DiscountTableReadAssertions.Result(f, result, tier.Id, false); Assert.Equal(DiscountFixture.Now.AddDays(-1), result.EffectiveTo); Assert.Equal(7, Assert.Single(f.Store.VersionQueries)); Assert.Equal(0, f.Store.CurrentReads); }
    [Fact, Trait("CaseId", "DISCOUNT-VERSION-02"), Trait("Classification", "A")]
    public async Task Unknown_version_uses_not_found_instead_of_an_invented_range_error()
    { using var f = new DiscountFixture(); await f.Error(() => f.Service.GetVersionAsync(99, f.Token), "not_found", "Shelf-life discount table version 99 was not found."); Assert.Equal(99, Assert.Single(f.Store.VersionQueries)); Assert.Equal(f.Token, Assert.Single(f.Store.Tokens)); }
    [Fact, Trait("CaseId", "DISCOUNT-VERSION-03"), Trait("Classification", "A")]
    public async Task Version_provider_failure_is_propagated_without_writes()
    { using var f = new DiscountFixture(); var error = new IOException("discount history unavailable"); f.Store.VersionFailure = error; Assert.Same(error, await Assert.ThrowsAsync<IOException>(() => f.Service.GetVersionAsync(7, f.Token))); Assert.Equal(7, Assert.Single(f.Store.VersionQueries)); Assert.Equal(0, f.Store.Saves); Assert.Empty(f.Store.AddedTables); Assert.Empty(f.Store.Audits); Assert.Equal(f.Token, Assert.Single(f.Store.Tokens)); }
}
