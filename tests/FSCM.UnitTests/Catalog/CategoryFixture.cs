using FSCM.Application.Features.Catalog;
using FSCM.Domain.Entities;
using FSCM.UnitTests.Storage;

namespace FSCM.UnitTests.Catalog;

internal sealed class CategoryFixture : IDisposable
{
    internal static readonly Guid CategoryId = Guid.Parse("ca000000-0000-0000-0000-000000000001");
    internal static readonly Guid ParentId = Guid.Parse("cb000000-0000-0000-0000-000000000001");
    internal static readonly Guid GrandparentId = Guid.Parse("cc000000-0000-0000-0000-000000000001");
    internal static readonly DateTimeOffset Now = new(2027, 1, 11, 3, 0, 0, TimeSpan.Zero);
    private readonly CancellationTokenSource cancellation = new();
    internal CancellationToken Token => cancellation.Token;
    internal CategoryStoreSpy Store { get; } = new();
    internal FakeImageStorage Images { get; } = new();
    // Category targets never use image operations; the excluded read/delete adapter is present only for constructor wiring.
    internal CatalogService Service => new(Store, new Clock(), Images.ToUploadService());
    internal ProductCategory Seed(Guid? id = null, Guid? parent = null, bool active = true, string code = "CAT-01", string name = "Original")
    {
        var category = new ProductCategory { Id = id ?? CategoryId, ParentCategoryId = parent, Code = code, Name = name,
            Description = "original description", IsActive = active, CreatedAt = Now.AddDays(-3), UpdatedAt = Now.AddDays(-1),
            DefaultMlorRatio = 0.5m, DefaultMlorVersion = 2, DefaultMlorUpdatedAt = Now.AddDays(-2) };
        Store.Rows.Add(category); return category;
    }
    internal Task<CategoryResult> Create(Guid? parent = null, string? code = "cat-02", string name = "  Dairy  ", string? description = "  chilled  ") => Service.CreateCategoryAsync(parent, code, name, description, Token);
    internal Task<CategoryResult> Update(Guid? parent = null, string name = "  Revised  ", string? description = "  updated  ") => Service.UpdateCategoryAsync(CategoryId, parent, name, description, Token);
    internal Task Status(bool active) => Service.SetCategoryStatusAsync(CategoryId, active, Token);
    internal Task<DeleteCategoryResult> Delete() => Service.DeleteCategoryAsync(CategoryId, Token);
    internal void Projection(CategoryResult result, ProductCategory category)
    {
        Assert.Equal(category.Id, result.Id); Assert.Equal(category.ParentCategoryId, result.ParentCategoryId); Assert.Equal(category.Code, result.Code);
        Assert.Equal(category.Name, result.Name); Assert.Equal(category.Description, result.Description); Assert.Equal(category.IsActive, result.IsActive);
        Assert.Equal(category.CreatedAt, result.CreatedAt); Assert.Equal(category.UpdatedAt, result.UpdatedAt); Assert.Equal(category.DefaultMlorRatio, result.DefaultMlorRatio);
        Assert.Equal(category.DefaultMlorVersion, result.DefaultMlorVersion); Assert.Equal(category.DefaultMlorUpdatedAt, result.DefaultMlorUpdatedAt);
    }
    internal void Created(CategoryResult result, Guid? parent = null, string code = "CAT-02", string name = "Dairy", string? description = "chilled")
    {
        var category = Assert.Single(Store.Added); Assert.NotEqual(Guid.Empty, category.Id); Assert.Equal(parent, category.ParentCategoryId);
        Assert.Equal(code, category.Code); Assert.Equal(name, category.Name); Assert.Equal(description, category.Description); Assert.True(category.IsActive);
        Assert.Equal(Now, category.CreatedAt); Assert.Equal(Now, category.UpdatedAt); Assert.Null(category.DefaultMlorRatio); Assert.Equal(0, category.DefaultMlorVersion);
        Assert.Null(category.DefaultMlorUpdatedAt); Assert.Equal(1, Store.Saves); Assert.Empty(Store.Removed); Projection(result, category); Tokens();
    }
    internal void Updated(CategoryResult result, ProductCategory category, Guid? parent = null, string name = "Revised", string? description = "updated")
    {
        Assert.Equal(CategoryId, category.Id); Assert.Equal(parent, category.ParentCategoryId); Assert.Equal("CAT-01", category.Code);
        Assert.Equal(name, category.Name); Assert.Equal(description, category.Description); Assert.True(category.IsActive);
        Assert.Equal(Now.AddDays(-3), category.CreatedAt); Assert.Equal(Now, category.UpdatedAt); Assert.Equal(0.5m, category.DefaultMlorRatio);
        Assert.Equal(2, category.DefaultMlorVersion); Assert.Equal(Now.AddDays(-2), category.DefaultMlorUpdatedAt);
        Assert.Empty(Store.Added); Assert.Empty(Store.Removed); Assert.Equal(1, Store.Saves); Projection(result, category); Tokens();
    }
    internal void Unchanged(ProductCategory category, bool active = true, Guid? parent = null)
    {
        Assert.Equal(parent, category.ParentCategoryId); Assert.Equal("CAT-01", category.Code); Assert.Equal("Original", category.Name);
        Assert.Equal("original description", category.Description); Assert.Equal(active, category.IsActive); Assert.Equal(Now.AddDays(-1), category.UpdatedAt);
        Assert.Equal(0.5m, category.DefaultMlorRatio); Assert.Equal(2, category.DefaultMlorVersion);
    }
    internal async Task Error(Func<Task> act, string code, string message)
    { var error = await Assert.ThrowsAsync<CatalogOperationException>(act); Assert.Equal(code, error.Code); Assert.Equal(message, error.Message); NoWrites(); }
    internal void NoWrites() { Assert.Empty(Store.Added); Assert.Empty(Store.Removed); Assert.Equal(0, Store.Saves); Tokens(); }
    internal void Tokens()
    { Assert.All(Store.Calls, c => Assert.Equal(Token, c.Token)); Assert.Empty(Images.Blobs); Assert.Empty(Images.Deleted); }
    public void Dispose() => cancellation.Dispose();
    private sealed class Clock : TimeProvider { public override DateTimeOffset GetUtcNow() => Now; }
}

internal sealed partial class CategoryStoreSpy : ICatalogStore
{
    internal List<ProductCategory> Rows { get; } = [];
    internal List<ProductCategory> Added { get; } = [];
    internal List<ProductCategory> Removed { get; } = [];
    internal Queue<string> NextCodes { get; } = new(new[] { "CAT-02" });
    internal HashSet<Guid> ActiveProducts { get; } = [];
    internal HashSet<Guid> AnyProducts { get; } = [];
    internal Exception? ReadFailure { get; set; }
    internal Exception? SaveFailure { get; set; }
    internal int Saves { get; private set; }
    internal List<(string Method, object? Argument, CancellationToken Token)> Calls { get; } = [];
    public Task<ProductCategory?> FindCategoryAsync(Guid id, CancellationToken ct)
    { Calls.Add((nameof(FindCategoryAsync), id, ct)); if (ReadFailure is not null) throw ReadFailure; return Task.FromResult(Rows.SingleOrDefault(r => r.Id == id)); }
    public Task<ProductCategory?> FindCategoryByCodeAsync(string code, CancellationToken ct)
    { Calls.Add((nameof(FindCategoryByCodeAsync), code, ct)); return Task.FromResult(Rows.SingleOrDefault(r => r.Code == code)); }
    public Task<ProductCategory?> FindCategoryByNameAsync(string name, CancellationToken ct)
    { Calls.Add((nameof(FindCategoryByNameAsync), name, ct)); return Task.FromResult(Rows.SingleOrDefault(r => r.Name.Equals(name, StringComparison.OrdinalIgnoreCase))); }
    public Task<string> NextCategoryCodeAsync(CancellationToken ct)
    { Calls.Add((nameof(NextCategoryCodeAsync), null, ct)); return Task.FromResult(NextCodes.Dequeue()); }
    public Task<bool> CategoryHasActiveChildrenAsync(Guid id, CancellationToken ct)
    { Calls.Add((nameof(CategoryHasActiveChildrenAsync), id, ct)); return Task.FromResult(Rows.Any(r => r.ParentCategoryId == id && r.IsActive)); }
    public Task<bool> CategoryHasActiveProductsAsync(Guid id, CancellationToken ct)
    { Calls.Add((nameof(CategoryHasActiveProductsAsync), id, ct)); return Task.FromResult(ActiveProducts.Contains(id)); }
    public Task<bool> CategoryHasAnyChildrenAsync(Guid id, CancellationToken ct)
    { Calls.Add((nameof(CategoryHasAnyChildrenAsync), id, ct)); return Task.FromResult(Rows.Any(r => r.ParentCategoryId == id)); }
    public Task<bool> CategoryHasAnyProductsAsync(Guid id, CancellationToken ct)
    { Calls.Add((nameof(CategoryHasAnyProductsAsync), id, ct)); return Task.FromResult(AnyProducts.Contains(id) || ActiveProducts.Contains(id)); }
    public void AddCategory(ProductCategory category) { Rows.Add(category); Added.Add(category); }
    public void RemoveCategory(ProductCategory category) { Rows.Remove(category); Removed.Add(category); }
    public Task SaveChangesAsync(CancellationToken ct)
    { Calls.Add((nameof(SaveChangesAsync), null, ct)); Saves++; if (SaveFailure is not null) throw SaveFailure; return Task.CompletedTask; }
}
