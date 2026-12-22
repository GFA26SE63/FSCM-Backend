using System.Text.Json;
using FSCM.Domain.Allocation;

namespace FSCM.Application.Features.AllocationRuns;

public sealed record AllocationAttempt(Guid RunId, string RunCode, int AttemptNumber,
    DateTimeOffset? CutoffAt, DateTimeOffset StartedAt, string Status);

public sealed record AllocationBatchMember(Guid RunId, string RequestCode, DateTimeOffset StartedAt, string Status);

public sealed record AllocationAttemptTrace(Guid RunId, string RunCode, Guid OrderId, string RequestCode,
    string RetailerName, DateTimeOffset ServerReceivedAt, int AttemptNumber, DateTimeOffset? CutoffAt,
    DateTimeOffset StartedAt, DateTimeOffset? CompletedAt, DateTimeOffset? ApprovedAt, string Status,
    string? Failure, AllocationAttempt[] Attempts, AllocationBatchMember[] BatchOrders, AllocationRunAudit? Audit);

public sealed record AllocationPriceAudit(Guid LineId, Guid BatchId, string BatchCode, string WarehouseCode,
    decimal Quantity, decimal UnitPrice, decimal PostPromotionUnitPrice, decimal ShelfLifeDiscountPerUnit,
    decimal GrossAmount, decimal DiscountAmount, decimal NetAmount, string? PricingExplanation);

// Keep the original order-detail projection (AllocationAudit) narrow. Only the trace permission
// unlocks eliminated stock, order inputs and the frozen pricing breakdown for a particular run.
public sealed record AllocationRunLineAudit(Guid LineId, string Sku,
    IReadOnlyList<AllocationFilterTrace> Filters, IReadOnlyList<AllocationScoreTrace> Scores,
    int? TotalShelfLifeHours, IReadOnlyList<AllocationFilterTrace>? Excluded,
    decimal? OrderedQuantity, string? MlorSource, decimal? MlorRatio, int? MinimumLifeHours,
    DateOnly? DeliveryDeadline, decimal? RequiredShelfLifeHours, decimal? ShortageQuantity);

public sealed record AllocationRunAudit(AllocationWeights Weights, IReadOnlyList<AllocationRunLineAudit> Lines,
    IReadOnlyList<AllocationPriceAudit>? Allocations, DateTimeOffset? QueuedAt, bool? LockedPricing)
{
    // Older runs have just weights, delivery checks and scores. A null field is unknown, while
    // an empty collection on new runs is positive evidence (e.g. no committed quantities).
    public static AllocationRunAudit? Read(string json)
    {
        try
        {
            var audit = JsonSerializer.Deserialize<AllocationRunAudit>(json, AllocationAudit.JsonOptions);
            return audit?.Weights is null || audit.Lines is null ||
                audit.Lines.Any(line => line?.Filters is null || line.Scores is null) ? null : audit;
        }
        catch (JsonException) { return null; }
    }
}
