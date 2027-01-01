using FSCM.Application.Features.Catalog;
namespace FSCM.UnitTests.Catalog;

[Trait("ProductionMethod", "CatalogService.ListProductsForQueryAsync(string? search, Guid? categoryId, string? status, CancellationToken cancellationToken)")]
public sealed class ProductQueryTests
{
    private static async Task Read(ProductFixture f, string? search, Guid? category, string? status, ProductQuery expected, params Guid[] ids)
    {
        var result = await f.Service.ListProductsForQueryAsync(search, category, status, f.Token); Assert.Equal(ids, result.Select(p => p.Id));
        var call = Assert.Single(f.Store.Calls); Assert.Equal("ListProductsForQueryAsync", call.Method); Assert.Equal(expected, call.Argument);
        foreach (var item in result) f.Projection(item, f.Store.Products.Single(p => p.Id == item.Id), item.Status == "Draft" ? null : 100m);
        f.NoWrites();
    }
    [Theory, InlineData("CATALOG-QUERY-01", "draft", "Draft"), InlineData("CATALOG-QUERY-02", "PUBLISHED", "Published"), InlineData("CATALOG-QUERY-03", "inactive", "Inactive"), Trait("Classification", "N")]
    public async Task Each_supported_product_lifecycle_filter_is_canonicalized(string caseId, string input, string status)
    { using var f = new ProductFixture(); f.Seed(status); await Read(f, null, null, input, new(null, null, status), ProductFixture.ProductId); }
    [Fact, Trait("CaseId", "CATALOG-QUERY-04"), Trait("Classification", "N")]
    public async Task Null_filters_return_unfiltered_products_in_SKU_order()
    { using var f = new ProductFixture(); f.Seed(id: ProductFixture.OtherProductId, sku: "SKU002"); f.Seed(); await Read(f, null, null, null, new(null, null, null), ProductFixture.ProductId, ProductFixture.OtherProductId); }
    [Fact, Trait("CaseId", "CATALOG-QUERY-05"), Trait("Classification", "N")]
    public async Task Search_text_is_trimmed_and_category_identity_is_preserved()
    { using var f = new ProductFixture(); f.Seed(); await Read(f, " Original ", CategoryFixture.CategoryId, null, new("Original", CategoryFixture.CategoryId, null), ProductFixture.ProductId); }
    [Fact, Trait("CaseId", "CATALOG-QUERY-06"), Trait("Classification", "A")]
    public async Task Unsupported_status_is_rejected_before_provider_access()
    { using var f = new ProductFixture(); await f.Error(() => f.Service.ListProductsForQueryAsync(null, null, "SoldOut", f.Token), "validation_error", "Status must be Draft, Published, or Inactive."); Assert.Empty(f.Store.Calls); }
    [Fact, Trait("CaseId", "CATALOG-QUERY-07"), Trait("Classification", "A")]
    public async Task Provider_failure_is_propagated_without_writes()
    { using var f = new ProductFixture(); var error = new IOException("catalog query unavailable"); f.Store.SearchFailure = error; Assert.Same(error, await Assert.ThrowsAsync<IOException>(() => f.Service.ListProductsForQueryAsync(null, null, null, f.Token))); Assert.Equal(new ProductQuery(null, null, null), Assert.Single(f.Store.Calls).Argument); f.NoWrites(); }
    [Fact, Trait("CaseId", "CATALOG-QUERY-08"), Trait("Classification", "B")]
    public async Task No_products_returns_an_empty_collection()
    { using var f = new ProductFixture(); await Read(f, null, null, null, new(null, null, null)); }
    [Fact, Trait("CaseId", "CATALOG-QUERY-09"), Trait("Classification", "B")]
    public async Task No_products_in_selected_category_returns_an_empty_collection()
    { using var f = new ProductFixture(); f.Seed(); await Read(f, null, Guid.Empty, null, new(null, Guid.Empty, null)); }
    [Fact, Trait("CaseId", "CATALOG-QUERY-10"), Trait("Classification", "B")]
    public async Task Whitespace_filters_are_normalized_to_null()
    { using var f = new ProductFixture(); f.Seed(); await Read(f, " ", null, " ", new(null, null, null), ProductFixture.ProductId); }
}
