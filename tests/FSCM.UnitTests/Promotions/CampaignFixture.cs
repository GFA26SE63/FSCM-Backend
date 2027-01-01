using System.Text.Json;
using FSCM.Application.Features.Promotions;
using FSCM.Domain.Entities;
using static FSCM.UnitTests.Promotions.PricingFixture;

namespace FSCM.UnitTests.Promotions;

internal sealed class CampaignFixture : IDisposable
{
    internal static readonly Guid Actor = Guid.Parse("c6000000-0000-0000-0000-000000000001");
    internal static readonly Guid CampaignId = Guid.Parse("c8000000-0000-0000-0000-000000000001");
    private readonly CancellationTokenSource cancellation = new();
    internal CancellationToken Token => cancellation.Token;
    internal void Cancel() => cancellation.Cancel();
    internal CampaignStore Store { get; } = new();
    internal PromotionService Service => new(Store, new Clock());
    internal static CreatePromotionData Input() => new("  Campaign  ", 10m, 15m,
        Now.AddDays(1).ToOffset(TimeSpan.FromHours(7)), Now.AddDays(3).ToOffset(TimeSpan.FromHours(7)),
        [ProductId], [CategoryId], [RetailerId]);
    internal Task<PromotionResult> Create(CreatePromotionData? data = null) => Service.CreateAsync(data ?? Input(), Actor, Token);
    internal Task<PromotionResult> Activate() => Service.ActivateAsync(CampaignId, Actor, Token);
    internal Task<PromotionResult> Deactivate() => Service.DeactivateAsync(CampaignId, Actor, Token);
    internal Task<PromotionResult> Get() => Service.GetAsync(CampaignId, Token);
    internal Task<IReadOnlyCollection<PromotionResult>> List(bool includeInactive = false) => Service.ListAsync(includeInactive, Token);
    internal static UpdatePromotionData UpdateInput() => new("  Updated campaign  ", 20m, 25m,
        Now.AddDays(1), Now.AddDays(3), [Product2], [CategoryId], [RetailerId]);
    internal Task<PromotionResult> Update(UpdatePromotionData? data = null) => Service.UpdateAsync(CampaignId, data ?? UpdateInput(), Actor, Token);
    internal static CreateCampaignGroupData GroupInput() => new(
        Guid.Parse("c9000000-0000-0000-0000-000000000001"), "ProductGroup", "  Campaign  ", 10m, 15m,
        Now.AddDays(1), Now.AddDays(3), [ProductId], [CategoryId], [RetailerId], [], false);
    internal static UpdateCampaignDraftData DraftInput() => new("ProductGroup", "Updated campaign", 20m, 25m,
        Now.AddDays(1), Now.AddDays(3), [Product2], [CategoryId], [RetailerId], [], false, Now.AddHours(-2));
    internal async Task<PromotionResult> Group(CreateCampaignGroupData? data = null) =>
        Assert.Single(await Service.CreateCampaignGroupAsync(data ?? GroupInput(), Actor, Token));
    internal Task<PromotionResult> Draft(UpdateCampaignDraftData? data = null) => Service.UpdateDraftAsync(CampaignId, data ?? DraftInput(), Actor, Token);
    internal static CampaignSubmission Saved(CreateCampaignGroupData data, Guid? actor = null)
    {
        var requestHash = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(
            System.Text.Encoding.UTF8.GetBytes(JsonSerializer.Serialize(data))));
        var result = new PromotionResult(CampaignId, "KM-SAVED", data.Name.Trim(), "Campaign", data.MinimumQuantity,
            data.DiscountPercent, data.StartAt, data.EndAt, data.ActivateOnSave, actor ?? Actor, Now.AddHours(-1), Now.AddHours(-1),
            data.ProductIds, data.CategoryIds, data.RetailerIds, data.CampaignMode, data.ProductRules, !data.ActivateOnSave);
        return new(actor ?? Actor, requestHash, [result]);
    }
    internal void Updated(PromotionResult result, Promotion promotion, decimal minimum = 20m,
        decimal discount = 25m, DateTimeOffset? start = null)
    {
        Assert.Equal("Updated campaign", promotion.Name); Assert.Equal(minimum, promotion.MinimumQuantity);
        Assert.Equal(discount, promotion.DiscountPercent); Assert.Equal(start ?? Now.AddDays(1), promotion.StartAt);
        Assert.Equal(Now.AddDays(3), promotion.EndAt); Assert.Equal(TimeSpan.Zero, promotion.StartAt.Offset);
        Assert.Equal(Now, promotion.UpdatedAt); Assert.Equal(Now.AddDays(-1), promotion.CreatedAt);
        Assert.Equal(Actor, promotion.CreatedByUserId); Assert.Equal(1, Store.Saves); Assert.Empty(Store.Added);
        Projected(result, promotion); Tokens();
    }
    internal Promotion Seed(bool active = false)
    {
        var promotion = new Promotion { Id = CampaignId, Code = "KM-OLD", Name = "Existing campaign", PromotionType = "Campaign",
            MinimumQuantity = 10m, DiscountPercent = 15m, IsActive = active, IsDraft = false,
            StartAt = Now.AddHours(-1), EndAt = Now.AddDays(1), CreatedByUserId = Actor,
            CreatedAt = Now.AddDays(-1), UpdatedAt = Now.AddHours(-2) };
        Store.Promotions.Add(promotion); Store.Products.Add(new() { Id = Guid.NewGuid(), PromotionId = CampaignId, ProductId = ProductId });
        return promotion;
    }
    internal async Task Error(Func<Task> act, string code, string message)
    {
        var error = await Assert.ThrowsAsync<PromotionOperationException>(act);
        Assert.Equal(code, error.Code); Assert.Equal(message, error.Message); NoWrites();
    }
    internal void NoWrites()
    {
        Assert.Empty(Store.Added); Assert.Empty(Store.Audits); Assert.Empty(Store.AddedSubmissions);
        Assert.Equal(0, Store.Saves); Assert.Equal(0, Store.ScopeWrites); Tokens();
    }
    internal void Tokens() => Assert.All(Store.Calls, c => Assert.Equal(Token, c.Token));
    internal void Created(PromotionResult result, string name = "Campaign", decimal discount = 15m,
        IReadOnlyCollection<Guid>? products = null, IReadOnlyCollection<Guid>? categories = null, IReadOnlyCollection<Guid>? retailers = null,
        DateTimeOffset? start = null)
    {
        var promotion = Assert.Single(Store.Added); Assert.NotEqual(Guid.Empty, promotion.Id);
        Assert.Equal("KM-NEW", promotion.Code); Assert.Equal(name, promotion.Name); Assert.Equal("Campaign", promotion.PromotionType);
        Assert.Equal(10m, promotion.MinimumQuantity); Assert.Equal(discount, promotion.DiscountPercent);
        Assert.False(promotion.IsActive); Assert.True(promotion.IsDraft); Assert.Equal(Actor, promotion.CreatedByUserId);
        Assert.Equal(Now, promotion.CreatedAt); Assert.Equal(Now, promotion.UpdatedAt);
        Assert.Equal(start ?? Now.AddDays(1), promotion.StartAt); Assert.Equal(Now.AddDays(3), promotion.EndAt);
        Assert.Equal(TimeSpan.Zero, promotion.StartAt.Offset); Assert.Equal(TimeSpan.Zero, promotion.EndAt.Offset);
        Assert.Equal(products ?? [ProductId], Store.Products.Select(p => p.ProductId));
        Assert.Equal(categories ?? [CategoryId], Store.Categories.Select(c => c.ProductCategoryId));
        Assert.Equal(retailers ?? [RetailerId], Store.Retailers.Select(r => r.RetailerId));
        Assert.All(Store.Products, p => { Assert.NotEqual(Guid.Empty, p.Id); Assert.Equal(promotion.Id, p.PromotionId); Assert.Null(p.MinimumQuantity); Assert.Null(p.DiscountPercent); });
        Assert.All(Store.Categories, c => { Assert.NotEqual(Guid.Empty, c.Id); Assert.Equal(promotion.Id, c.PromotionId); });
        Assert.All(Store.Retailers, r => { Assert.NotEqual(Guid.Empty, r.Id); Assert.Equal(promotion.Id, r.PromotionId); });
        Projected(result, promotion);
        var audit = Audit(promotion.Id, "Created"); Assert.Null(audit.OldValues);
        using var json = JsonDocument.Parse(audit.NewValues!); Assert.Equal("KM-NEW", json.RootElement.GetProperty("Code").GetString());
        Assert.Equal(name, json.RootElement.GetProperty("Name").GetString()); Assert.Equal(discount, json.RootElement.GetProperty("DiscountPercent").GetDecimal());
        Assert.Equal(start ?? Now.AddDays(1), json.RootElement.GetProperty("StartAt").GetDateTimeOffset());
        Assert.Equal(Now.AddDays(3), json.RootElement.GetProperty("EndAt").GetDateTimeOffset());
        Assert.Equal(1, Store.Saves); Tokens();
    }
    internal AuditLog Audit(Guid id, string action)
    {
        var audit = Assert.Single(Store.Audits); Assert.NotEqual(Guid.Empty, audit.Id);
        Assert.Equal(id, audit.EntityId); Assert.Equal("Promotion", audit.EntityName); Assert.Equal(Actor, audit.UserAccountId);
        Assert.Equal(action, audit.Action); Assert.Equal(Now, audit.CreatedAt); return audit;
    }
    internal void Changed(PromotionResult result, Promotion promotion, bool active, DateTimeOffset oldStart,
        DateTimeOffset expectedStart, bool oldActive)
    {
        Assert.Equal(active, promotion.IsActive); Assert.Equal(expectedStart, promotion.StartAt); Assert.Equal(Now, promotion.UpdatedAt);
        Assert.Equal(Now.AddDays(-1), promotion.CreatedAt); Assert.Equal(Actor, promotion.CreatedByUserId);
        Assert.Equal(1, Store.Saves); Assert.Empty(Store.Added); Projected(result, promotion);
        var audit = Audit(promotion.Id, active ? "Activated" : "Deactivated");
        using var old = JsonDocument.Parse(audit.OldValues!); using var current = JsonDocument.Parse(audit.NewValues!);
        Assert.Equal(oldActive, old.RootElement.GetProperty("IsActive").GetBoolean());
        Assert.Equal(oldStart, old.RootElement.GetProperty("StartAt").GetDateTimeOffset());
        Assert.Equal(active, current.RootElement.GetProperty("IsActive").GetBoolean());
        Assert.Equal(expectedStart, current.RootElement.GetProperty("StartAt").GetDateTimeOffset()); Tokens();
    }
    internal void Projected(PromotionResult result, Promotion promotion)
    {
        Assert.Equal(promotion.Id, result.Id); Assert.Equal(promotion.Code, result.Code); Assert.Equal(promotion.Name, result.Name);
        Assert.Equal("Campaign", result.PromotionType); Assert.Equal(promotion.MinimumQuantity, result.MinimumQuantity);
        Assert.Equal(promotion.DiscountPercent, result.DiscountPercent); Assert.Equal(promotion.StartAt, result.StartAt); Assert.Equal(promotion.EndAt, result.EndAt);
        Assert.Equal(promotion.IsActive, result.IsActive); Assert.Equal(promotion.IsDraft, result.IsDraft);
        Assert.Equal(promotion.CreatedByUserId, result.CreatedByUserId); Assert.Equal(promotion.CreatedAt, result.CreatedAt); Assert.Equal(promotion.UpdatedAt, result.UpdatedAt);
        Assert.Equal(Store.Products.Where(p => p.PromotionId == promotion.Id).Select(p => p.ProductId), result.ProductIds);
        Assert.Equal(Store.Categories.Where(c => c.PromotionId == promotion.Id).Select(c => c.ProductCategoryId), result.CategoryIds);
        Assert.Equal(Store.Retailers.Where(r => r.PromotionId == promotion.Id).Select(r => r.RetailerId), result.RetailerIds);
        var rules = Store.Products.Where(p => p.PromotionId == promotion.Id && p.MinimumQuantity.HasValue && p.DiscountPercent.HasValue)
            .Select(p => new CampaignProductRuleData(p.ProductId, p.MinimumQuantity!.Value, p.DiscountPercent!.Value)).ToArray();
        Assert.Equal(promotion.CampaignMode ?? (rules.Length > 0 ? "PerSku" : null), result.CampaignMode);
        Assert.Equal(rules, result.ProductRules!);
    }
    public void Dispose() => cancellation.Dispose();
    private sealed class Clock : TimeProvider { public override DateTimeOffset GetUtcNow() => Now; }
}

internal sealed partial class CampaignStore : IPromotionStore
{
    internal List<Promotion> Promotions { get; } = [];
    internal List<Promotion> Added { get; } = [];
    internal List<PromotionProduct> Products { get; } = [];
    internal List<PromotionCategory> Categories { get; } = [];
    internal List<PromotionRetailer> Retailers { get; } = [];
    internal List<AuditLog> Audits { get; } = [];
    internal Dictionary<Guid, CampaignSubmission> Submissions { get; } = [];
    internal List<(Guid, CampaignSubmission, DateTimeOffset)> AddedSubmissions { get; } = [];
    internal bool MissingProduct { get; set; }
    internal Exception? FindFailure { get; set; }
    internal Exception? ViewFailure { get; set; }
    internal Exception? ListFailure { get; set; }
    internal Exception? SaveFailure { get; set; }
    internal List<(string Method, object? Argument, CancellationToken Token)> Calls { get; } = [];
    internal int Saves { get; private set; }
    internal int ScopeWrites { get; private set; }
    public Task<Promotion?> FindPromotionAsync(Guid id, CancellationToken ct)
    { Calls.Add((nameof(FindPromotionAsync), id, ct)); ct.ThrowIfCancellationRequested(); if (FindFailure is not null) throw FindFailure; return Task.FromResult(Promotions.SingleOrDefault(p => p.Id == id)); }
    public Task<PromotionView?> FindPromotionViewAsync(Guid id, CancellationToken ct)
    { Calls.Add((nameof(FindPromotionViewAsync), id, ct)); if (ViewFailure is not null) throw ViewFailure; var p = Promotions.SingleOrDefault(p => p.Id == id); return Task.FromResult(p is null ? null : View(p)); }
    public Task<IReadOnlyCollection<PromotionView>> ListPromotionsAsync(bool includeInactive, CancellationToken ct)
    { Calls.Add((nameof(ListPromotionsAsync), includeInactive, ct)); if (ListFailure is not null) throw ListFailure; return Task.FromResult<IReadOnlyCollection<PromotionView>>(Promotions.Where(p => includeInactive || p.IsActive).Select(View).ToArray()); }
    private PromotionView View(Promotion p) => new(p, Products.Where(x => x.PromotionId == p.Id).Select(x => x.ProductId).ToArray(),
        Categories.Where(x => x.PromotionId == p.Id).Select(x => x.ProductCategoryId).ToArray(), Retailers.Where(x => x.PromotionId == p.Id).Select(x => x.RetailerId).ToArray(),
        Products.Where(x => x.PromotionId == p.Id && x.MinimumQuantity.HasValue && x.DiscountPercent.HasValue).Select(x => new CampaignProductRuleData(x.ProductId, x.MinimumQuantity!.Value, x.DiscountPercent!.Value)).ToArray());
    public Task<CampaignSubmission?> FindCampaignSubmissionAsync(Guid id, CancellationToken ct)
    { Calls.Add((nameof(FindCampaignSubmissionAsync), id, ct)); return Task.FromResult(Submissions.GetValueOrDefault(id)); }
    public void AddCampaignSubmission(Guid id, CampaignSubmission submission, DateTimeOffset now) => AddedSubmissions.Add((id, submission, now));
    public Task<IReadOnlyCollection<PromotionProduct>> ListPromotionProductsAsync(Guid id, CancellationToken ct)
    { Calls.Add((nameof(ListPromotionProductsAsync), id, ct)); return Task.FromResult<IReadOnlyCollection<PromotionProduct>>(Products.Where(p => p.PromotionId == id).ToArray()); }
    public Task<IReadOnlyCollection<PromotionCategory>> ListPromotionCategoriesAsync(Guid id, CancellationToken ct)
    { Calls.Add((nameof(ListPromotionCategoriesAsync), id, ct)); return Task.FromResult<IReadOnlyCollection<PromotionCategory>>(Categories.Where(p => p.PromotionId == id).ToArray()); }
    public Task<IReadOnlyCollection<PromotionRetailer>> ListPromotionRetailersAsync(Guid id, CancellationToken ct)
    { Calls.Add((nameof(ListPromotionRetailersAsync), id, ct)); return Task.FromResult<IReadOnlyCollection<PromotionRetailer>>(Retailers.Where(p => p.PromotionId == id).ToArray()); }
    public void RemovePromotionProducts(IEnumerable<PromotionProduct> rows) { foreach (var row in rows.ToArray()) { Products.Remove(row); ScopeWrites++; } }
    public void RemovePromotionCategories(IEnumerable<PromotionCategory> rows) { foreach (var row in rows.ToArray()) { Categories.Remove(row); ScopeWrites++; } }
    public void RemovePromotionRetailers(IEnumerable<PromotionRetailer> rows) { foreach (var row in rows.ToArray()) { Retailers.Remove(row); ScopeWrites++; } }
    public Task<IReadOnlyCollection<Product>> FindProductsAsync(IReadOnlyCollection<Guid> ids, CancellationToken ct)
    { Calls.Add((nameof(FindProductsAsync), ids.ToArray(), ct)); return Task.FromResult<IReadOnlyCollection<Product>>(MissingProduct ? [] : ids.Select(id => new Product { Id = id, Status = "Published" }).ToArray()); }
    public Task<IReadOnlyCollection<ProductCategory>> FindCategoriesAsync(IReadOnlyCollection<Guid> ids, CancellationToken ct)
    { Calls.Add((nameof(FindCategoriesAsync), ids.ToArray(), ct)); return Task.FromResult<IReadOnlyCollection<ProductCategory>>(ids.Select(id => new ProductCategory { Id = id, IsActive = true }).ToArray()); }
    public Task<IReadOnlyCollection<Retailer>> FindRetailersAsync(IReadOnlyCollection<Guid> ids, CancellationToken ct)
    { Calls.Add((nameof(FindRetailersAsync), ids.ToArray(), ct)); return Task.FromResult<IReadOnlyCollection<Retailer>>(ids.Select(id => new Retailer { Id = id, Status = "Active" }).ToArray()); }
    public Task<string> NextPromotionCodeAsync(CancellationToken ct)
    { Calls.Add((nameof(NextPromotionCodeAsync), null, ct)); return Task.FromResult("KM-NEW"); }
    public void AddPromotion(Promotion promotion) { Promotions.Add(promotion); Added.Add(promotion); }
    public void AddPromotionProduct(PromotionProduct link) { Products.Add(link); ScopeWrites++; }
    public void AddPromotionCategory(PromotionCategory link) { Categories.Add(link); ScopeWrites++; }
    public void AddPromotionRetailer(PromotionRetailer link) { Retailers.Add(link); ScopeWrites++; }
    public void AddAuditLog(AuditLog log) => Audits.Add(log);
    public Task SaveChangesAsync(CancellationToken ct)
    { Calls.Add((nameof(SaveChangesAsync), null, ct)); Saves++; if (SaveFailure is not null) throw SaveFailure; return Task.CompletedTask; }
}
