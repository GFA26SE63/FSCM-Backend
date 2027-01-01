using FSCM.Application.Features.Catalog;
using FSCM.Domain.Entities;
using static FSCM.UnitTests.Catalog.CategoryFixture;

namespace FSCM.UnitTests.Catalog;

internal sealed class ProductFixture : IDisposable
{
    internal static readonly Guid ProductId = Guid.Parse("cd000000-0000-0000-0000-000000000001");
    internal static readonly Guid OtherProductId = Guid.Parse("ce000000-0000-0000-0000-000000000001");
    private readonly CategoryFixture category = new();
    internal CancellationToken Token => category.Token;
    internal CategoryStoreSpy Store => category.Store;
    internal FSCM.UnitTests.Storage.FakeImageStorage Images => category.Images;
    internal CatalogService Service => category.Service;
    internal ProductCategory Category { get; }
    internal ProductFixture() => Category = category.Seed();
    internal Product Seed(string status = "Draft", Guid? id = null, string sku = "SKU001")
    {
        var product = new Product { Id = id ?? ProductId, ProductCategoryId = CategoryId, Sku = sku, Name = "Original product", Unit = "Carton",
            ShelfLifeHours = 240, NearDateThresholdHours = 24, Status = status, CreatedAt = Now.AddDays(-3), UpdatedAt = Now.AddDays(-1),
            PublishedAt = status is "Published" or "Inactive" ? Now.AddDays(-2) : null,
            InactivatedAt = status == "Inactive" ? Now.AddDays(-1) : null };
        Store.Products.Add(product);
        // Publishing requires an active price, and inactivation retains it. Keep seeded lifecycle states coherent.
        if (status is "Published" or "Inactive") Price(product.Id);
        return product;
    }
    internal ProductPrice Price(Guid? productId = null, decimal amount = 100m)
    {
        var existing = Store.Prices.SingleOrDefault(p => p.ProductId == (productId ?? ProductId) && p.IsActive);
        if (existing is not null) { Assert.Equal(amount, existing.UnitPrice); return existing; }
        var price = new ProductPrice { Id = Guid.NewGuid(), ProductId = productId ?? ProductId, UnitPrice = amount, IsActive = true,
            EffectiveFrom = Now.AddDays(-2), CreatedAt = Now.AddDays(-2) }; Store.Prices.Add(price); return price;
    }
    internal static CreateProductData Input() => new(CategoryId, " sku002 ", "  New product  ", "  Box  ", 120, 12, 125m);
    internal static UpdateProductData UpdateInput() => new(CategoryId, "  Revised product  ", "  Pack  ", 72, 6);
    internal static CreateReplacementProductData ReplacementInput() => new(" sku002 ", "  New product  ", "  Box  ", 120, 12, null);
    internal static CloneProductData CloneInput() => new(" sku002 ", null, null, null, null, null, null);
    internal Task<ProductResult> Create(CreateProductData? data = null) => Service.CreateProductAsync(data ?? Input(), Token);
    internal Task<ProductResult> Update(UpdateProductData? data = null) => Service.UpdateProductAsync(ProductId, data ?? UpdateInput(), Token);
    internal Task<ProductResult> Publish() => Service.PublishProductAsync(ProductId, Token);
    internal Task<ProductResult> Clone(CloneProductData? data = null) => Service.CloneProductAsync(ProductId, data ?? CloneInput(), Token);
    internal Task<ProductResult> Replacement(CreateReplacementProductData? data = null) => Service.CreateReplacementAsync(ProductId, data ?? ReplacementInput(), Token);
    internal Task<ProductPriceResult> SetPrice(decimal amount) => Service.SetPriceAsync(ProductId, amount, Token);
    internal Task Delete() => Service.DeleteDraftProductAsync(ProductId, Token);
    internal Task<ProductPriceSuggestion> Suggestion() => Service.GetPriceSuggestionAsync(ProductId, Token);
    internal ProductPrice[] History(decimal[] amounts, Guid? productId = null)
    {
        Store.Prices.RemoveAll(p => p.ProductId == (productId ?? ProductId));
        var rows = new List<ProductPrice>();
        for (var i = 0; i < amounts.Length; i++)
        {
            var row = new ProductPrice { Id = Guid.NewGuid(), ProductId = productId ?? ProductId, UnitPrice = amounts[i] };
            row.EffectiveFrom = Now.AddDays(i - amounts.Length); row.CreatedAt = row.EffectiveFrom; Store.Prices.Add(row);
            row.IsActive = i == amounts.Length - 1; row.EffectiveTo = row.IsActive ? null : row.EffectiveFrom.AddDays(1); rows.Add(row);
        }
        return rows.ToArray();
    }
    internal void Suggested(ProductPriceSuggestion result, Guid source, decimal suggested, decimal average, decimal minimum, decimal maximum, int count)
    {
        Assert.Equal(ProductId, result.ProductId); Assert.Equal(source, result.SourceProductId); Assert.Equal(suggested, result.SuggestedUnitPrice);
        Assert.Equal(average, result.AverageRecentUnitPrice); Assert.Equal(minimum, result.MinimumRecentUnitPrice); Assert.Equal(maximum, result.MaximumRecentUnitPrice);
        Assert.Equal(count, result.SampleSize); Assert.Equal(Now.AddDays(-1), result.LatestEffectiveFrom); NoWrites();
    }
    internal void Projection(ProductResult result, Product product, decimal? price)
    {
        var cat = Store.Rows.Single(c => c.Id == product.ProductCategoryId);
        Assert.Equal(product.Id, result.Id); Assert.Equal(cat.Id, result.ProductCategoryId); Assert.Equal(cat.Code, result.CategoryCode); Assert.Equal(cat.Name, result.CategoryName);
        Assert.Equal(product.ReplacesProductId, result.ReplacesProductId); Assert.Equal(product.Sku, result.Sku); Assert.Equal(product.Name, result.Name); Assert.Equal(product.Unit, result.Unit);
        Assert.Equal(product.ShelfLifeHours, result.ShelfLifeHours); Assert.Equal(product.NearDateThresholdHours, result.NearDateThresholdHours); Assert.Equal(product.Status, result.Status);
        Assert.Equal(price, result.CurrentUnitPrice); Assert.Null(result.ImageUrl); Assert.Equal(product.PublishedAt, result.PublishedAt); Assert.Equal(product.InactivatedAt, result.InactivatedAt);
        Assert.Equal(product.CreatedAt, result.CreatedAt); Assert.Equal(product.UpdatedAt, result.UpdatedAt);
    }
    internal void Created(ProductResult result, decimal? price = 125m, Guid? replaces = null, Guid? categoryId = null,
        string name = "New product", string unit = "Box", int shelf = 120, int near = 12)
    {
        var product = Assert.Single(Store.AddedProducts); Assert.NotEqual(Guid.Empty, product.Id); Assert.Equal(categoryId ?? CategoryId, product.ProductCategoryId);
        Assert.Equal("SKU002", product.Sku); Assert.Equal(name, product.Name); Assert.Equal(unit, product.Unit); Assert.Equal(shelf, product.ShelfLifeHours); Assert.Equal(near, product.NearDateThresholdHours);
        Assert.Equal(replaces, product.ReplacesProductId); Assert.Equal("Draft", product.Status); Assert.Null(product.PublishedAt); Assert.Null(product.InactivatedAt); Assert.Null(product.ImageBlobKey);
        Assert.Equal(Now, product.CreatedAt); Assert.Equal(Now, product.UpdatedAt); Assert.Equal(1, Store.Saves);
        if (price.HasValue) NewPrice(Assert.Single(Store.AddedPrices), product.Id, price.Value); else Assert.Empty(Store.AddedPrices);
        Projection(result, product, price); Tokens();
    }
    internal void Updated(ProductResult result, Product product, Guid? categoryId = null, string name = "Revised product", string unit = "Pack", int shelf = 72, int near = 6)
    {
        Assert.Equal(ProductId, product.Id); Assert.Equal("SKU001", product.Sku); Assert.Equal(categoryId ?? CategoryId, product.ProductCategoryId);
        Assert.Equal(name, product.Name); Assert.Equal(unit, product.Unit); Assert.Equal(shelf, product.ShelfLifeHours); Assert.Equal(near, product.NearDateThresholdHours);
        Assert.Equal("Draft", product.Status); Assert.Equal(Now.AddDays(-3), product.CreatedAt); Assert.Equal(Now, product.UpdatedAt);
        Assert.Empty(Store.AddedProducts); Assert.Empty(Store.AddedPrices); Assert.Equal(1, Store.Saves); Projection(result, product, null); Tokens();
    }
    internal void Published(ProductResult result, Product product)
    {
        Assert.Equal("Published", product.Status); Assert.Equal(Now, product.PublishedAt); Assert.Equal(Now, product.UpdatedAt); Assert.Equal(Now.AddDays(-3), product.CreatedAt);
        Assert.Equal("SKU001", product.Sku); Assert.Equal("Original product", product.Name); Assert.Equal("Carton", product.Unit); Assert.Equal(240, product.ShelfLifeHours); Assert.Equal(24, product.NearDateThresholdHours);
        Assert.Equal(1, Store.Saves); Assert.Empty(Store.AddedProducts); Assert.Empty(Store.AddedPrices); Projection(result, product, 100m); Tokens();
    }
    internal void NewPrice(ProductPrice price, Guid productId, decimal amount)
    { Assert.NotEqual(Guid.Empty, price.Id); Assert.Equal(productId, price.ProductId); Assert.Equal(amount, price.UnitPrice); Assert.True(price.IsActive); Assert.Equal(Now, price.EffectiveFrom); Assert.Null(price.EffectiveTo); Assert.Equal(Now, price.CreatedAt); }
    internal void PriceResult(ProductPriceResult result, decimal amount)
    {
        var price = Assert.Single(Store.AddedPrices); NewPrice(price, ProductId, amount); Assert.Equal(price.Id, result.Id); Assert.Equal(ProductId, result.ProductId);
        Assert.Equal(amount, result.UnitPrice); Assert.True(result.IsActive); Assert.Equal(Now, result.EffectiveFrom); Assert.Null(result.EffectiveTo); Assert.Equal(Now, result.CreatedAt);
        Assert.Equal(1, Store.Saves); Assert.Empty(Store.AddedProducts); Tokens();
    }
    internal void Unchanged(Product product, string status = "Draft")
    { Assert.Equal(status, product.Status); Assert.Equal("SKU001", product.Sku); Assert.Equal("Original product", product.Name); Assert.Equal("Carton", product.Unit); Assert.Equal(240, product.ShelfLifeHours); Assert.Equal(24, product.NearDateThresholdHours); Assert.Equal(Now.AddDays(-1), product.UpdatedAt); }
    internal async Task Error(Func<Task> act, string code, string message)
    { var error = await Assert.ThrowsAsync<CatalogOperationException>(act); Assert.Equal(code, error.Code); Assert.Equal(message, error.Message); NoWrites(); }
    internal void NoWrites() { category.NoWrites(); Assert.Empty(Store.AddedProducts); Assert.Empty(Store.AddedPrices); Assert.Empty(Store.RemovedProducts); Assert.Empty(Store.RemovedPrices); }
    internal void Tokens() => Assert.All(Store.Calls, c => Assert.Equal(Token, c.Token));
    public void Dispose() => category.Dispose();
}

internal sealed partial class CategoryStoreSpy
{
    internal List<Product> Products { get; } = [];
    internal List<ProductPrice> Prices { get; } = [];
    internal List<Product> AddedProducts { get; } = [];
    internal List<ProductPrice> AddedPrices { get; } = [];
    internal List<Product> RemovedProducts { get; } = [];
    internal List<ProductPrice> RemovedPrices { get; } = [];
    internal List<(string Method, object Argument)> Mutations { get; } = [];
    internal HashSet<Guid> ProductsWithHistory { get; } = [];
    internal Exception? PriceReadFailure { get; set; }
    public Task<Product?> FindProductAsync(Guid id, CancellationToken ct)
    { Calls.Add((nameof(FindProductAsync), id, ct)); if (ReadFailure is not null) throw ReadFailure; return Task.FromResult(Products.SingleOrDefault(p => p.Id == id)); }
    public Task<Product?> FindProductBySkuAsync(string sku, CancellationToken ct)
    { Calls.Add((nameof(FindProductBySkuAsync), sku, ct)); return Task.FromResult(Products.SingleOrDefault(p => p.Sku == sku)); }
    public Task<Product?> FindReplacementAsync(Guid id, CancellationToken ct)
    { Calls.Add((nameof(FindReplacementAsync), id, ct)); return Task.FromResult(Products.SingleOrDefault(p => p.ReplacesProductId == id)); }
    public Task<ProductView?> FindProductViewAsync(Guid id, CancellationToken ct)
    {
        Calls.Add((nameof(FindProductViewAsync), id, ct)); if (ReadFailure is not null) throw ReadFailure; ct.ThrowIfCancellationRequested(); var product = Products.SingleOrDefault(p => p.Id == id); if (product is null) return Task.FromResult<ProductView?>(null);
        var cat = Rows.Single(c => c.Id == product.ProductCategoryId); var price = Prices.SingleOrDefault(p => p.ProductId == id && p.IsActive)?.UnitPrice;
        return Task.FromResult<ProductView?>(new(product, cat.Code, cat.Name, price));
    }
    public Task<ProductPrice?> FindActivePriceAsync(Guid id, CancellationToken ct)
    { Calls.Add((nameof(FindActivePriceAsync), id, ct)); return Task.FromResult(Prices.SingleOrDefault(p => p.ProductId == id && p.IsActive)); }
    public void AddProduct(Product product) { Products.Add(product); AddedProducts.Add(product); }
    public void AddPrice(ProductPrice price) { Prices.Add(price); AddedPrices.Add(price); }
    public Task<IReadOnlyCollection<ProductPrice>> ListPricesAsync(Guid id, CancellationToken ct)
    { Calls.Add((nameof(ListPricesAsync), id, ct)); if (PriceReadFailure is not null) throw PriceReadFailure; return Task.FromResult<IReadOnlyCollection<ProductPrice>>(Prices.Where(p => p.ProductId == id).OrderByDescending(p => p.EffectiveFrom).ToArray()); }
    public Task<bool> ProductHasTransactionHistoryAsync(Guid id, CancellationToken ct)
    { Calls.Add((nameof(ProductHasTransactionHistoryAsync), id, ct)); return Task.FromResult(ProductsWithHistory.Contains(id)); }
    public void RemoveProduct(Product product) { Mutations.Add((nameof(RemoveProduct), product.Id)); Products.Remove(product); RemovedProducts.Add(product); }
    public void RemovePrices(IEnumerable<ProductPrice> prices)
    { var rows = prices.ToArray(); Mutations.Add((nameof(RemovePrices), rows.Select(p => p.Id).ToArray())); foreach (var price in rows) { Prices.Remove(price); RemovedPrices.Add(price); } }
}
