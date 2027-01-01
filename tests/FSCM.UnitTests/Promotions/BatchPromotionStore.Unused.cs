using FSCM.Application.Features.Promotions;
using FSCM.Domain.Entities;

namespace FSCM.UnitTests.Promotions;

internal sealed partial class
BatchPromotionStore
{
    public Task<CampaignSubmission?> FindCampaignSubmissionAsync(Guid requestId, CancellationToken cancellationToken) => throw new InvalidOperationException("This fixture must not call FindCampaignSubmissionAsync.");
    public void AddCampaignSubmission(Guid requestId, CampaignSubmission submission, DateTimeOffset now) => throw new InvalidOperationException("This fixture must not call AddCampaignSubmission.");
    public Task<IReadOnlyCollection<PromotionView>> ListPromotionsAsync(bool includeInactive, CancellationToken cancellationToken) => throw new InvalidOperationException("This fixture must not call ListPromotionsAsync.");
    public Task<PromotionView?> FindPromotionViewAsync(Guid id, CancellationToken cancellationToken) => throw new InvalidOperationException("This fixture must not call FindPromotionViewAsync.");
    public Task<Promotion?> FindPromotionAsync(Guid id, CancellationToken cancellationToken) => throw new InvalidOperationException("This fixture must not call FindPromotionAsync.");
    public Task<IReadOnlyCollection<Product>> FindProductsAsync(IReadOnlyCollection<Guid> ids, CancellationToken cancellationToken) => throw new InvalidOperationException("This fixture must not call FindProductsAsync.");
    public Task<IReadOnlyCollection<ProductCategory>> FindCategoriesAsync(IReadOnlyCollection<Guid> ids, CancellationToken cancellationToken) => throw new InvalidOperationException("This fixture must not call FindCategoriesAsync.");
    public Task<IReadOnlyCollection<Retailer>> FindRetailersAsync(IReadOnlyCollection<Guid> ids, CancellationToken cancellationToken) => throw new InvalidOperationException("This fixture must not call FindRetailersAsync.");
    public Task<IReadOnlyCollection<PromotionProduct>> ListPromotionProductsAsync(Guid promotionId, CancellationToken cancellationToken) => throw new InvalidOperationException("This fixture must not call ListPromotionProductsAsync.");
    public Task<IReadOnlyCollection<PromotionCategory>> ListPromotionCategoriesAsync(Guid promotionId, CancellationToken cancellationToken) => throw new InvalidOperationException("This fixture must not call ListPromotionCategoriesAsync.");
    public Task<IReadOnlyCollection<PromotionRetailer>> ListPromotionRetailersAsync(Guid promotionId, CancellationToken cancellationToken) => throw new InvalidOperationException("This fixture must not call ListPromotionRetailersAsync.");
    public Task<PriceProductView?> FindPriceProductAsync(Guid productId, DateTimeOffset at, CancellationToken cancellationToken) => throw new InvalidOperationException("This fixture must not call FindPriceProductAsync.");
    public Task<Batch?> FindPriceBatchAsync(Guid batchId, CancellationToken cancellationToken) => throw new InvalidOperationException("This fixture must not call FindPriceBatchAsync.");
    public Task<IReadOnlyCollection<PromotionView>> ListEligibleCampaignsAsync(Guid productId, Guid categoryId, Guid? retailerId, decimal quantity, DateTimeOffset at, CancellationToken cancellationToken) => throw new InvalidOperationException("This fixture must not call ListEligibleCampaignsAsync.");
    public Task<IReadOnlyCollection<BatchDiscountView>> ListEligibleBatchDiscountsAsync(Guid batchId, decimal quantity, DateTimeOffset at, CancellationToken cancellationToken) => throw new InvalidOperationException("This fixture must not call ListEligibleBatchDiscountsAsync.");
    public void AddPromotionProduct(PromotionProduct link) => throw new InvalidOperationException("This fixture must not call AddPromotionProduct.");
    public void AddPromotionCategory(PromotionCategory link) => throw new InvalidOperationException("This fixture must not call AddPromotionCategory.");
    public void AddPromotionRetailer(PromotionRetailer link) => throw new InvalidOperationException("This fixture must not call AddPromotionRetailer.");
    public void RemovePromotionProducts(IEnumerable<PromotionProduct> links) => throw new InvalidOperationException("This fixture must not call RemovePromotionProducts.");
    public void RemovePromotionCategories(IEnumerable<PromotionCategory> links) => throw new InvalidOperationException("This fixture must not call RemovePromotionCategories.");
    public void RemovePromotionRetailers(IEnumerable<PromotionRetailer> links) => throw new InvalidOperationException("This fixture must not call RemovePromotionRetailers.");
}
