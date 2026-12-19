using FSCM.Domain.Entities;

namespace FSCM.Application.Features.Refunds;

public sealed record RefundView(
    ManualRefund Refund, Payment Payment, SalesOrder Order, Retailer Retailer,
    decimal PendingRefundAmount, decimal RefundedAmount)
{
    public string? Code { get; init; }
    public string? ComplaintCode { get; init; }
}

public interface IRefundStore
{
    Task<RefundView?> FindAsync(Guid id, bool forUpdate, CancellationToken cancellationToken);
    Task<RefundView?> FindByOperationKeyAsync(string operationKey, CancellationToken cancellationToken);
    Task<IReadOnlyCollection<RefundView>> ListAsync(Guid? orderId, string? status,
        Guid actorUserId, string actorRole, CancellationToken cancellationToken);
    Task<(decimal Pending, decimal Refunded)> TotalsAsync(Guid paymentId, CancellationToken cancellationToken);
    Task<RefundClaimSource?> FindClaimSourceAsync(Guid claimId, CancellationToken cancellationToken);
    Task<IReadOnlyCollection<RefundObligationResult>> ListObligationsAsync(Guid actorUserId, string actorRole, CancellationToken cancellationToken);
    Task<string> NextRefundCodeAsync(DateTimeOffset issuedAt, CancellationToken cancellationToken);
    void Add(ManualRefund refund);
    void AddAuditLog(AuditLog auditLog);
    Task ReconcileParentAsync(Guid parentId, Guid actorId, DateTimeOffset now, CancellationToken ct);
    Task SaveChangesAsync(CancellationToken cancellationToken);
}
