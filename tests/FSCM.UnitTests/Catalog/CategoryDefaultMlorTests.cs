using FSCM.Application.Features.Catalog;
using FSCM.Domain.Entities;

namespace FSCM.UnitTests.Catalog;

[Trait("ProductionMethod", "CategoryDefaultMlor.Resolve(Guid categoryId, IReadOnlyDictionary<Guid, ProductCategory> categories)")]
public sealed class CategoryDefaultMlorTests
{
    private static readonly Guid Root = Guid.Parse("11111111-1111-1111-1111-111111111111");
    private static readonly Guid Middle = Guid.Parse("22222222-2222-2222-2222-222222222222");
    private static readonly Guid Leaf = Guid.Parse("33333333-3333-3333-3333-333333333333");

    [Fact, Trait("CaseId", "MLOR-01"), Trait("Classification", "N")]
    public void The_leaf_default_takes_precedence_over_an_ancestor_default()
    {
        var root = Category(Root, null, 0.2m);
        var leaf = Category(Leaf, Root, 0.4m);
        AssertResolution(Leaf, [root, leaf], leaf);
    }

    [Fact, Trait("CaseId", "MLOR-02"), Trait("Classification", "N")]
    public void Missing_leaf_and_parent_defaults_fall_back_to_the_grandparent()
    {
        var root = Category(Root, null, 0.2m);
        AssertResolution(Leaf, [root, Category(Middle, Root, null), Category(Leaf, Middle, null)], root);
    }

    [Fact, Trait("CaseId", "MLOR-03"), Trait("Classification", "N")]
    public void A_chain_with_no_default_returns_no_category() =>
        AssertResolution(Leaf, [Category(Root, null, null), Category(Leaf, Root, null)], null);

    [Fact, Trait("CaseId", "MLOR-04"), Trait("Classification", "A")]
    public void A_cycle_with_no_default_terminates_without_selecting_a_category() =>
        AssertResolution(Leaf, [Category(Root, Leaf, null), Category(Leaf, Root, null)], null);

    [Fact, Trait("CaseId", "MLOR-05"), Trait("Classification", "A")]
    public void An_unknown_starting_category_returns_no_category() =>
        AssertResolution(Leaf, [Category(Root, null, 0.2m)], null);

    [Fact, Trait("CaseId", "MLOR-06"), Trait("Classification", "A")]
    public void A_missing_parent_reference_terminates_the_chain() =>
        AssertResolution(Leaf, [Category(Leaf, Middle, null)], null);

    [Theory, Trait("Classification", "B")]
    [InlineData("MLOR-07", 0d, 1)]
    [InlineData("MLOR-08", 1d, 1)]
    [InlineData("MLOR-09", 0.4d, 0)]
    public void Ratios_at_the_excluded_endpoints_and_unpublished_versions_fall_back_to_the_parent(string caseId, double ratio, int version)
    {
        Assert.StartsWith("MLOR-", caseId);
        var root = Category(Root, null, 0.2m);
        AssertResolution(Leaf, [root, Category(Leaf, Root, (decimal)ratio, version)], root);
    }

    [Fact, Trait("CaseId", "MLOR-10"), Trait("Classification", "B")]
    public void A_small_positive_ratio_inside_the_open_interval_is_eligible()
    {
        var leaf = Category(Leaf, Root, 0.0001m);
        AssertResolution(Leaf, [Category(Root, null, 0.2m), leaf], leaf);
    }

    private static ProductCategory Category(Guid id, Guid? parent, decimal? ratio, int version = 1) => new()
    {
        Id = id, ParentCategoryId = parent, Code = id.ToString("N"), Name = "Category", IsActive = true,
        DefaultMlorRatio = ratio, DefaultMlorVersion = ratio is null ? 0 : version
    };

    private static void AssertResolution(Guid id, ProductCategory[] categories, ProductCategory? expected)
    {
        var map = categories.ToDictionary(c => c.Id);
        var before = categories.Select(c => (c.Id, c.ParentCategoryId, c.DefaultMlorRatio, c.DefaultMlorVersion)).ToArray();
        var actual = CategoryDefaultMlor.Resolve(id, map);
        Assert.Same(expected, actual);
        Assert.Equal(before, categories.Select(c => (c.Id, c.ParentCategoryId, c.DefaultMlorRatio, c.DefaultMlorVersion)).ToArray());
    }
}
