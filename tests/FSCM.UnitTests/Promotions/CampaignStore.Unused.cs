using FSCM.Application.Features.Promotions;
using FSCM.Domain.Entities;

namespace FSCM.UnitTests.Promotions;

internal sealed partial class
CampaignStore
{
    public Task<IReadOnlyCollection<BatchDiscountCandidate>> ListBatchDiscountCandidatesAsync(Guid? warehouseId, Guid? productId, CancellationToken cancellationToken) => throw new InvalidOperationException("This fixture must not call ListBatchDiscountCandidatesAsync.");
    public Task<Batch?> FindBatchAsync(Guid batchId, CancellationToken cancellationToken) => throw new InvalidOperationException("This fixture must not call FindBatchAsync.");
    public Task<BatchDiscountView?> FindBatchDiscountAsync(Guid id, CancellationToken cancellationToken) => throw new InvalidOperationException("This fixture must not call FindBatchDiscountAsync.");
    public Task<IReadOnlyCollection<BatchDiscountView>> ListBatchDiscountsAsync(Guid? warehouseId, Guid? productId, bool includeInactive, CancellationToken cancellationToken) => throw new InvalidOperationException("This fixture must not call ListBatchDiscountsAsync.");
    public Task<bool> HasOverlappingBatchDiscountAsync(Guid batchId, DateTimeOffset startAt, DateTimeOffset endAt, Guid? excludingAssignmentId, CancellationToken cancellationToken) => throw new InvalidOperationException("This fixture must not call HasOverlappingBatchDiscountAsync.");
    public Task<PriceProductView?> FindPriceProductAsync(Guid productId, DateTimeOffset at, CancellationToken cancellationToken) => throw new InvalidOperationException("This fixture must not call FindPriceProductAsync.");
    public Task<Batch?> FindPriceBatchAsync(Guid batchId, CancellationToken cancellationToken) => throw new InvalidOperationException("This fixture must not call FindPriceBatchAsync.");
    public Task<IReadOnlyCollection<PromotionView>> ListEligibleCampaignsAsync(Guid productId, Guid categoryId, Guid? retailerId, decimal quantity, DateTimeOffset at, CancellationToken cancellationToken) => throw new InvalidOperationException("This fixture must not call ListEligibleCampaignsAsync.");
    public Task<IReadOnlyCollection<BatchDiscountView>> ListEligibleBatchDiscountsAsync(Guid batchId, decimal quantity, DateTimeOffset at, CancellationToken cancellationToken) => throw new InvalidOperationException("This fixture must not call ListEligibleBatchDiscountsAsync.");
    public void AddBatchPromotion(BatchPromotion assignment) => throw new InvalidOperationException("This fixture must not call AddBatchPromotion.");
}
