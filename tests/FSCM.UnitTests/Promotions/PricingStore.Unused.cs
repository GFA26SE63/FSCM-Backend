using FSCM.Application.Features.Promotions;
using FSCM.Domain.Entities;

namespace FSCM.UnitTests.Promotions;

internal sealed partial class PricingStore
{
    public Task<CampaignSubmission?> FindCampaignSubmissionAsync(Guid requestId, CancellationToken cancellationToken) => throw new InvalidOperationException("Pricing must not call FindCampaignSubmissionAsync.");
    public void AddCampaignSubmission(Guid requestId, CampaignSubmission submission, DateTimeOffset now) => throw new InvalidOperationException("Pricing must not call AddCampaignSubmission.");
    public Task<IReadOnlyCollection<PromotionView>> ListPromotionsAsync(bool includeInactive, CancellationToken cancellationToken) => throw new InvalidOperationException("Pricing must not call ListPromotionsAsync.");
    public Task<PromotionView?> FindPromotionViewAsync(Guid id, CancellationToken cancellationToken) => throw new InvalidOperationException("Pricing must not call FindPromotionViewAsync.");
    public Task<Promotion?> FindPromotionAsync(Guid id, CancellationToken cancellationToken) => throw new InvalidOperationException("Pricing must not call FindPromotionAsync.");
    public Task<string> NextPromotionCodeAsync(CancellationToken cancellationToken) => throw new InvalidOperationException("Pricing must not call NextPromotionCodeAsync.");
    public Task<IReadOnlyCollection<Product>> FindProductsAsync(IReadOnlyCollection<Guid> ids, CancellationToken cancellationToken) => throw new InvalidOperationException("Pricing must not call FindProductsAsync.");
    public Task<IReadOnlyCollection<ProductCategory>> FindCategoriesAsync(IReadOnlyCollection<Guid> ids, CancellationToken cancellationToken) => throw new InvalidOperationException("Pricing must not call FindCategoriesAsync.");
    public Task<IReadOnlyCollection<Retailer>> FindRetailersAsync(IReadOnlyCollection<Guid> ids, CancellationToken cancellationToken) => throw new InvalidOperationException("Pricing must not call FindRetailersAsync.");
    public Task<IReadOnlyCollection<PromotionProduct>> ListPromotionProductsAsync(Guid promotionId, CancellationToken cancellationToken) => throw new InvalidOperationException("Pricing must not call ListPromotionProductsAsync.");
    public Task<IReadOnlyCollection<PromotionCategory>> ListPromotionCategoriesAsync(Guid promotionId, CancellationToken cancellationToken) => throw new InvalidOperationException("Pricing must not call ListPromotionCategoriesAsync.");
    public Task<IReadOnlyCollection<PromotionRetailer>> ListPromotionRetailersAsync(Guid promotionId, CancellationToken cancellationToken) => throw new InvalidOperationException("Pricing must not call ListPromotionRetailersAsync.");
    public Task<IReadOnlyCollection<BatchDiscountCandidate>> ListBatchDiscountCandidatesAsync(Guid? warehouseId, Guid? productId, CancellationToken cancellationToken) => throw new InvalidOperationException("Pricing must not call ListBatchDiscountCandidatesAsync.");
    public Task<Batch?> FindBatchAsync(Guid batchId, CancellationToken cancellationToken) => throw new InvalidOperationException("Pricing must not call FindBatchAsync.");
    public Task<BatchDiscountView?> FindBatchDiscountAsync(Guid id, CancellationToken cancellationToken) => throw new InvalidOperationException("Pricing must not call FindBatchDiscountAsync.");
    public Task<IReadOnlyCollection<BatchDiscountView>> ListBatchDiscountsAsync(Guid? warehouseId, Guid? productId, bool includeInactive, CancellationToken cancellationToken) => throw new InvalidOperationException("Pricing must not call ListBatchDiscountsAsync.");
    public Task<bool> HasOverlappingBatchDiscountAsync(Guid batchId, DateTimeOffset startAt, DateTimeOffset endAt, Guid? excludingAssignmentId, CancellationToken cancellationToken) => throw new InvalidOperationException("Pricing must not call HasOverlappingBatchDiscountAsync.");
    public void AddPromotion(Promotion promotion) => throw new InvalidOperationException("Pricing must not call AddPromotion.");
    public void AddPromotionProduct(PromotionProduct link) => throw new InvalidOperationException("Pricing must not call AddPromotionProduct.");
    public void AddPromotionCategory(PromotionCategory link) => throw new InvalidOperationException("Pricing must not call AddPromotionCategory.");
    public void AddPromotionRetailer(PromotionRetailer link) => throw new InvalidOperationException("Pricing must not call AddPromotionRetailer.");
    public void AddBatchPromotion(BatchPromotion assignment) => throw new InvalidOperationException("Pricing must not call AddBatchPromotion.");
    public void AddAuditLog(AuditLog auditLog) => throw new InvalidOperationException("Pricing must not call AddAuditLog.");
    public void RemovePromotionProducts(IEnumerable<PromotionProduct> links) => throw new InvalidOperationException("Pricing must not call RemovePromotionProducts.");
    public void RemovePromotionCategories(IEnumerable<PromotionCategory> links) => throw new InvalidOperationException("Pricing must not call RemovePromotionCategories.");
    public void RemovePromotionRetailers(IEnumerable<PromotionRetailer> links) => throw new InvalidOperationException("Pricing must not call RemovePromotionRetailers.");
    public Task SaveChangesAsync(CancellationToken cancellationToken) => throw new InvalidOperationException("Pricing must not call SaveChangesAsync.");
}
