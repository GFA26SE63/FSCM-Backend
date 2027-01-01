using FSCM.Application.Features.Catalog;
namespace FSCM.UnitTests.Catalog;

[Trait("ProductionMethod", "CatalogService.ListProductsAsync(ProductSearch search, CancellationToken cancellationToken)")]
public sealed class ProductPaginationTests
{
    private static ProductSearch Query => new(null, null, null, 1, 20);
    private static async Task Read(ProductFixture f, ProductSearch query, ProductSearch expected, int total, params Guid[] ids)
    {
        var result = await f.Service.ListProductsAsync(query, f.Token); Assert.Equal(expected.Page, result.Page); Assert.Equal(expected.PageSize, result.PageSize); Assert.Equal(total, result.TotalCount); Assert.Equal(ids, result.Items.Select(p => p.Id));
        var call = Assert.Single(f.Store.Calls); Assert.Equal("ListProductsAsync", call.Method); Assert.Equal(expected, call.Argument); f.NoWrites();
        foreach (var item in result.Items) f.Projection(item, f.Store.Products.Single(p => p.Id == item.Id), null);
    }
    [Fact, Trait("CaseId", "CATALOG-PAGE-01"), Trait("Classification", "N")]
    public async Task Search_is_trimmed_and_status_is_canonicalized_before_provider_read()
    { using var f = new ProductFixture(); f.Seed(); await Read(f, Query with { Search = " Original ", Status = " draft " }, Query with { Search = "Original", Status = "Draft" }, 1, ProductFixture.ProductId); }
    [Fact, Trait("CaseId", "CATALOG-PAGE-02"), Trait("Classification", "N")]
    public async Task Whitespace_filters_become_null_and_leave_the_product_visible()
    { using var f = new ProductFixture(); f.Seed(); await Read(f, Query with { Search = " ", Status = " " }, Query, 1, ProductFixture.ProductId); }
    [Fact, Trait("CaseId", "CATALOG-PAGE-03"), Trait("Classification", "N")]
    public async Task Second_page_retains_total_count_and_returns_only_the_requested_product()
    { using var f = new ProductFixture(); f.Seed(); f.Seed(id: ProductFixture.OtherProductId, sku: "SKU002"); var query = Query with { Page = 2, PageSize = 1 }; await Read(f, query, query, 2, ProductFixture.OtherProductId); }
    [Fact, Trait("CaseId", "CATALOG-PAGE-04"), Trait("Classification", "A")]
    public async Task Unknown_status_is_rejected_before_provider_access()
    { using var f = new ProductFixture(); await f.Error(() => f.Service.ListProductsAsync(Query with { Status = "SoldOut" }, f.Token), "validation_error", "Status must be Draft, Published, or Inactive."); Assert.Empty(f.Store.Calls); }
    [Fact, Trait("CaseId", "CATALOG-PAGE-05"), Trait("Classification", "A")]
    public async Task Negative_page_is_rejected_before_provider_access()
    { using var f = new ProductFixture(); await f.Error(() => f.Service.ListProductsAsync(Query with { Page = -3 }, f.Token), "validation_error", "Page must be at least 1."); Assert.Empty(f.Store.Calls); }
    [Fact, Trait("CaseId", "CATALOG-PAGE-06"), Trait("Classification", "A")]
    public async Task Search_provider_failure_is_propagated_without_writes()
    { using var f = new ProductFixture(); var error = new IOException("catalog unavailable"); f.Store.SearchFailure = error; Assert.Same(error, await Assert.ThrowsAsync<IOException>(() => f.Service.ListProductsAsync(Query, f.Token))); Assert.Equal(Query, Assert.Single(f.Store.Calls).Argument); f.NoWrites(); }
    [Theory, InlineData("CATALOG-PAGE-07", 1), InlineData("CATALOG-PAGE-08", 100), Trait("Classification", "B")]
    public async Task Inclusive_page_size_endpoints_are_forwarded(string caseId, int size)
    { using var f = new ProductFixture(); f.Seed(); var query = Query with { PageSize = size }; await Read(f, query, query, 1, ProductFixture.ProductId); }
    [Theory, InlineData("CATALOG-PAGE-09", 0), InlineData("CATALOG-PAGE-10", 101), Trait("Classification", "B")]
    public async Task Page_size_just_outside_supported_range_is_rejected(string caseId, int size)
    { using var f = new ProductFixture(); await f.Error(() => f.Service.ListProductsAsync(Query with { PageSize = size }, f.Token), "validation_error", "Page size must be between 1 and 100."); Assert.Empty(f.Store.Calls); }
}
