namespace FSCM.Application.Features.InventoryLocks;

public sealed record AllocationRecoveryPart(Guid OriginalAllocationId, Guid OriginalBatchId, string OriginalBatchCode,
    Guid ReplacementAllocationId, Guid ReplacementBatchId, string ReplacementBatchCode, string Sku,
    decimal Quantity, decimal PreviousAmount, decimal ReplacementAmount, decimal ChargedAmount, decimal CompanyDifference)
{
    public DateOnly? OriginalExpirationDate { get; init; }
    public DateOnly? ReplacementExpirationDate { get; init; }
    public decimal? OriginalShelfLifeDiscountPerUnit { get; init; }
    public decimal? ReplacementShelfLifeDiscountPerUnit { get; init; }
}

public sealed record AllocationRecoveryResult(Guid Id, Guid LockId, Guid OrderId, string OrderCode, string Outcome,
    decimal PreviousAmount, decimal ReplacementAmount, decimal ChargedAmount, decimal CompanyDifference,
    decimal DebtReduction, decimal RefundAmount, Guid? RefundId, string Message, DateTimeOffset OccurredAt,
    IReadOnlyList<AllocationRecoveryPart> Parts)
{
    public IReadOnlyList<string> AffectedSkus { get; init; } = [];
    public bool? AdjustsAcceptedPrice { get; init; }
}

public interface IInventoryAllocationRecovery
{
    Task<IReadOnlyList<AllocationRecoveryResult>> RecoverAsync(Guid lockId, Guid actor, string role, CancellationToken ct);
    Task<IReadOnlyList<AllocationRecoveryResult>> ListAsync(Guid lockId, Guid actor, string role, CancellationToken ct);
    Task SettleCollectedSurplusAsync(Guid orderId, CancellationToken ct);
}
