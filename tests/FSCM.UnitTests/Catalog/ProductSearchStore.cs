using FSCM.Application.Features.Catalog;
namespace FSCM.UnitTests.Catalog;
internal sealed partial class CategoryStoreSpy
{
    internal Exception? SearchFailure;
    private ProductView[] SearchProducts(ProductQuery query)
        => Products.Where(p => (query.Search is null || p.Sku.Contains(query.Search, StringComparison.OrdinalIgnoreCase) || p.Name.Contains(query.Search, StringComparison.OrdinalIgnoreCase)) &&
            (!query.CategoryId.HasValue || p.ProductCategoryId == query.CategoryId) && (query.Status is null || p.Status == query.Status))
            .OrderBy(p => p.Sku, StringComparer.Ordinal).Select(p =>
            { var cat = Rows.Single(c => c.Id == p.ProductCategoryId); return new ProductView(p, cat.Code, cat.Name, Prices.SingleOrDefault(price => price.ProductId == p.Id && price.IsActive)?.UnitPrice); }).ToArray();
    public Task<(IReadOnlyCollection<ProductView> Items, int TotalCount)> ListProductsAsync(ProductSearch search, CancellationToken ct)
    {
        Calls.Add((nameof(ListProductsAsync), search, ct)); if (SearchFailure is not null) throw SearchFailure;
        var rows = SearchProducts(new(search.Search, search.CategoryId, search.Status));
        return Task.FromResult<(IReadOnlyCollection<ProductView>, int)>((rows.Skip((search.Page - 1) * search.PageSize).Take(search.PageSize).ToArray(), rows.Length));
    }
    public Task<IReadOnlyCollection<ProductView>> ListProductsForQueryAsync(ProductQuery query, CancellationToken ct)
    { Calls.Add((nameof(ListProductsForQueryAsync), query, ct)); if (SearchFailure is not null) throw SearchFailure; return Task.FromResult<IReadOnlyCollection<ProductView>>(SearchProducts(query)); }
}
