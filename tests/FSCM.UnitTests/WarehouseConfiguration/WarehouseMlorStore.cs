using FSCM.Application.Features.WarehouseConfiguration;
using FSCM.Domain.Entities;

namespace FSCM.UnitTests.WarehouseConfiguration;

internal sealed partial class WarehouseCaseStore
{
    internal Retailer? Retailer;
    internal Product? Product;
    internal ProductCategory? Category;
    internal List<RetailerProductMlor> MlorRules { get; } = [];
    internal List<RetailerProductMlor> AddedMlor { get; } = [];
    internal List<AuditLog> Audits { get; } = [];
    public Task<Retailer?> FindRetailerAsync(Guid id, CancellationToken ct)
    { Call(nameof(FindRetailerAsync), id, ct); return Task.FromResult(Retailer?.Id == id ? Retailer : null); }
    public Task<Product?> FindProductAsync(Guid id, CancellationToken ct)
    { Call(nameof(FindProductAsync), id, ct); return Task.FromResult(Product?.Id == id ? Product : null); }
    public Task<ProductCategory?> FindCategoryAsync(Guid id, CancellationToken ct)
    { Call(nameof(FindCategoryAsync), id, ct); return Task.FromResult(Category?.Id == id ? Category : null); }
    public Task<IReadOnlyCollection<MlorView>> ListMlorAsync(Guid? retailerId, Guid? categoryId, Guid? productId, bool includeInactive, CancellationToken ct)
    {
        Call(nameof(ListMlorAsync), (retailerId, categoryId, productId, includeInactive), ct);
        return Task.FromResult<IReadOnlyCollection<MlorView>>(MlorRules.Where(r => (!retailerId.HasValue || r.RetailerId == retailerId) && (!categoryId.HasValue || r.ProductCategoryId == categoryId) && (!productId.HasValue || r.ProductId == productId) && (includeInactive || r.IsActive)).Select(r => new MlorView(r, Retailer!.Code, Retailer.Name, r.ProductCategoryId.HasValue ? Category?.Code : null, r.ProductCategoryId.HasValue ? Category?.Name : null, r.ProductId.HasValue ? Product?.Sku : null, r.ProductId.HasValue ? Product?.Name : null)).ToArray());
    }
    public Task<RetailerProductMlor?> FindActiveMlorAsync(Guid retailerId, Guid? categoryId, Guid? productId, CancellationToken ct)
    { Call(nameof(FindActiveMlorAsync), (retailerId, categoryId, productId), ct); return Task.FromResult(MlorRules.SingleOrDefault(r => r.RetailerId == retailerId && r.ProductCategoryId == categoryId && r.ProductId == productId && r.IsActive)); }
    public Task<RetailerProductMlor?> FindMlorAsync(Guid id, CancellationToken ct)
    { Call(nameof(FindMlorAsync), id, ct); return Task.FromResult(MlorRules.SingleOrDefault(r => r.Id == id)); }
    public void AddMlor(RetailerProductMlor row) { MlorRules.Add(row); AddedMlor.Add(row); }
    public void AddAuditLog(AuditLog audit) => Audits.Add(audit);
}
