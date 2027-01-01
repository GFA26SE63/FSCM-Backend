using FSCM.Application.Features.Catalog;
using FSCM.Domain.Entities;
namespace FSCM.UnitTests.Catalog;

[Trait("ProductionMethod", "CatalogService.SetCategoryDefaultMlorAsync(Guid categoryId, decimal? minimumLifeRatio, CancellationToken cancellationToken)")]
public sealed class CategoryMlorCommandTests
{
    private static Task<CategoryResult> Set(CategoryFixture f, decimal? ratio) => f.Service.SetCategoryDefaultMlorAsync(CategoryFixture.CategoryId, ratio, f.Token);
    private static void Changed(CategoryFixture f, ProductCategory row, CategoryResult result, decimal? ratio)
    {
        Assert.Equal(CategoryFixture.CategoryId, row.Id); Assert.Equal(ratio, row.DefaultMlorRatio); Assert.Equal(3, row.DefaultMlorVersion);
        Assert.Equal(CategoryFixture.Now, row.DefaultMlorUpdatedAt); Assert.Equal(CategoryFixture.Now, row.UpdatedAt);
        Assert.Equal("CAT-01", row.Code); Assert.Equal("Original", row.Name); Assert.Equal("original description", row.Description); Assert.True(row.IsActive); Assert.Null(row.ParentCategoryId); Assert.Equal(CategoryFixture.Now.AddDays(-3), row.CreatedAt);
        f.Projection(result, row); Assert.Equal(1, f.Store.Saves); Assert.Empty(f.Store.Added); Assert.Empty(f.Store.Removed);
        Assert.Equal(new[] { "FindCategoryAsync", "SaveChangesAsync" }, f.Store.Calls.Select(c => c.Method)); f.Tokens();
    }
    [Fact, Trait("CaseId", "CATEGORY-MLOR-01"), Trait("Classification", "N")]
    public async Task Changed_ratio_is_rounded_away_from_zero_and_increments_the_published_version()
    { using var f = new CategoryFixture(); var row = f.Seed(); Changed(f, row, await Set(f, 0.456785m), 0.45679m); }
    [Fact, Trait("CaseId", "CATEGORY-MLOR-02"), Trait("Classification", "N")]
    public async Task Null_clears_the_category_override_and_increments_version()
    { using var f = new CategoryFixture(); var row = f.Seed(); Changed(f, row, await Set(f, null), null); }
    [Fact, Trait("CaseId", "CATEGORY-MLOR-03"), Trait("Classification", "N")]
    public async Task Ratio_equal_to_the_stored_value_after_rounding_does_not_save()
    { using var f = new CategoryFixture(); var row = f.Seed(); var result = await Set(f, 0.500004m); f.Unchanged(row); Assert.Equal(CategoryFixture.Now.AddDays(-2), row.DefaultMlorUpdatedAt); f.Projection(result, row); Assert.Equal("FindCategoryAsync", Assert.Single(f.Store.Calls).Method); f.NoWrites(); }
    [Fact, Trait("CaseId", "CATEGORY-MLOR-04"), Trait("Classification", "A")]
    public async Task Unknown_category_is_reported_without_writes()
    { using var f = new CategoryFixture(); await f.Error(() => Set(f, 0.4m), "not_found", "Category was not found."); Assert.Equal("FindCategoryAsync", Assert.Single(f.Store.Calls).Method); }
    [Fact, Trait("CaseId", "CATEGORY-MLOR-05"), Trait("Classification", "A")]
    public async Task Category_read_failure_is_propagated_without_mutation()
    { using var f = new CategoryFixture(); var row = f.Seed(); var error = new IOException("category unavailable"); f.Store.ReadFailure = error; Assert.Same(error, await Assert.ThrowsAsync<IOException>(() => Set(f, 0.4m))); f.Unchanged(row); f.NoWrites(); }
    [Fact, Trait("CaseId", "CATEGORY-MLOR-06"), Trait("Classification", "A")]
    public async Task Save_failure_propagates_with_updated_state_still_staged()
    { using var f = new CategoryFixture(); var row = f.Seed(); var error = new IOException("category save unavailable"); f.Store.SaveFailure = error; Assert.Same(error, await Assert.ThrowsAsync<IOException>(() => Set(f, 0.4m))); Assert.Equal(0.4m, row.DefaultMlorRatio); Assert.Equal(3, row.DefaultMlorVersion); Assert.Equal(CategoryFixture.Now, row.DefaultMlorUpdatedAt); Assert.Equal(CategoryFixture.Now, row.UpdatedAt); Assert.Equal(1, f.Store.Saves); f.Tokens(); }
    [Theory, InlineData("CATEGORY-MLOR-07", 0), InlineData("CATEGORY-MLOR-08", 1), Trait("Classification", "B")]
    public async Task Excluded_ratio_endpoints_are_rejected_before_category_lookup(string caseId, int ratio)
    { using var f = new CategoryFixture(); await f.Error(() => Set(f, ratio), "validation_error", "MLOR ratio must be greater than 0 and less than 1."); Assert.Empty(f.Store.Calls); }
    [Fact, Trait("CaseId", "CATEGORY-MLOR-09"), Trait("Classification", "B")]
    public async Task Positive_ratio_below_rounding_precision_is_stored_as_zero()
    { using var f = new CategoryFixture(); var row = f.Seed(); Changed(f, row, await Set(f, 0.000004m), 0m); }
    [Fact, Trait("CaseId", "CATEGORY-MLOR-10"), Trait("Classification", "B")]
    public async Task Ratio_inside_the_upper_bound_can_round_to_one()
    { using var f = new CategoryFixture(); var row = f.Seed(); Changed(f, row, await Set(f, 0.999995m), 1m); }
}
