namespace FSCM.API.Contracts.Promotions;

public sealed record CampaignProductRuleRequest(Guid ProductId, decimal MinimumQuantity, decimal DiscountPercent);
public sealed record CreateCampaignGroupRequest(
    Guid RequestId, string CampaignMode, string Name, decimal MinimumQuantity, decimal DiscountPercent,
    DateTimeOffset StartAt, DateTimeOffset EndAt, IReadOnlyCollection<Guid> ProductIds,
    IReadOnlyCollection<Guid> CategoryIds, IReadOnlyCollection<Guid> RetailerIds,
    IReadOnlyCollection<CampaignProductRuleRequest> ProductRules, bool ActivateOnSave);

public sealed record CreatePromotionRequest(
    string Name, decimal MinimumQuantity, decimal DiscountPercent,
    DateTimeOffset StartAt, DateTimeOffset EndAt,
    IReadOnlyCollection<Guid> ProductIds, IReadOnlyCollection<Guid> CategoryIds,
    IReadOnlyCollection<Guid> RetailerIds);

public sealed record UpdatePromotionRequest(
    string Name, decimal MinimumQuantity, decimal DiscountPercent,
    DateTimeOffset StartAt, DateTimeOffset EndAt,
    IReadOnlyCollection<Guid> ProductIds, IReadOnlyCollection<Guid> CategoryIds,
    IReadOnlyCollection<Guid> RetailerIds);

public sealed record UpdateCampaignDraftRequest(
    string CampaignMode, string Name, decimal MinimumQuantity, decimal DiscountPercent,
    DateTimeOffset StartAt, DateTimeOffset EndAt, IReadOnlyCollection<Guid> ProductIds,
    IReadOnlyCollection<Guid> CategoryIds, IReadOnlyCollection<Guid> RetailerIds,
    IReadOnlyCollection<CampaignProductRuleRequest> ProductRules, bool ActivateOnSave, DateTimeOffset ExpectedUpdatedAt);

public sealed record ApplyBatchDiscountRequest(
    decimal DiscountPercent, DateTimeOffset StartAt, DateTimeOffset EndAt);

public sealed record CartPriceSnapshotRequest(
    Guid RetailerId,
    IReadOnlyCollection<CartPriceSnapshotLineRequest> Lines,
    DateTimeOffset? At = null);

public sealed record CartPriceSnapshotLineRequest(Guid ProductId, decimal Quantity);
