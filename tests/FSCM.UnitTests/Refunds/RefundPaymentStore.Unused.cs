using FSCM.Application.Features.Payments;
using FSCM.Domain.Entities;

namespace FSCM.UnitTests.Refunds;

internal sealed partial class RefundPaymentStore
{
    public Task<PaymentView?> FindCollectionAsync(string key, string hash, CancellationToken ct) => throw new InvalidOperationException("Refund unit must not call FindCollectionAsync.");
    public Task<PaymentView?> FindByOperationKeyAsync(string operationKey, CancellationToken cancellationToken) => throw new InvalidOperationException("Refund unit must not call FindByOperationKeyAsync.");
    public Task<bool> ReceiptReferenceInUseAsync(Guid retailerId, string reference, CancellationToken ct) => throw new InvalidOperationException("Refund unit must not call ReceiptReferenceInUseAsync.");
    public Task LockComplaintStateAsync(CancellationToken ct) => throw new InvalidOperationException("Refund unit must not call LockComplaintStateAsync.");
    public Task<PaymentView?> FindByPayOsOrderCodeAsync(
        long payOsOrderCode, bool forUpdate, CancellationToken cancellationToken) => throw new InvalidOperationException("Refund unit must not call FindByPayOsOrderCodeAsync.");
    public Task<PaymentView?> FindByPayOsLinkIdAsync(string linkId, CancellationToken cancellationToken) => throw new InvalidOperationException("Refund unit must not call FindByPayOsLinkIdAsync.");
    public void AddPrepaidPayOsCheckout(PrepaidPayOsCheckout checkout) => throw new InvalidOperationException("Refund unit must not call AddPrepaidPayOsCheckout.");
    public void AddPrepaidPayOsTransfer(PrepaidPayOsTransfer transfer) => throw new InvalidOperationException("Refund unit must not call AddPrepaidPayOsTransfer.");
    public Task<PrepaidPayOsTransfer?> FindPrepaidPayOsTransferAsync(
        string reference, bool forUpdate, CancellationToken cancellationToken) => throw new InvalidOperationException("Refund unit must not call FindPrepaidPayOsTransferAsync.");
    public Task<IReadOnlyCollection<PayOsReconciliationResult>> ListPayOsReconciliationsAsync(
        CancellationToken cancellationToken) => throw new InvalidOperationException("Refund unit must not call ListPayOsReconciliationsAsync.");
    public Task<IReadOnlyCollection<PaymentView>> ListAsync(
        Guid actorUserId, string actorRole, CancellationToken cancellationToken) => throw new InvalidOperationException("Refund unit must not call ListAsync.");
    public Task<IReadOnlyCollection<PaymentView>> ListCreditForRetailerAsync(
        Guid retailerId, CancellationToken cancellationToken) => throw new InvalidOperationException("Refund unit must not call ListCreditForRetailerAsync.");
    public void Add(Payment payment) => throw new InvalidOperationException("Refund unit must not call Add.");
    public Task<string> NextReceiptCodeAsync(DateTimeOffset issuedAt, CancellationToken cancellationToken) => throw new InvalidOperationException("Refund unit must not call NextReceiptCodeAsync.");
    public void AddReceipt(PaymentReceipt receipt, PaymentReceiptAllocation allocation) => throw new InvalidOperationException("Refund unit must not call AddReceipt.");
    public void AddAuditLog(AuditLog auditLog) => throw new InvalidOperationException("Refund unit must not call AddAuditLog.");
    public Task SaveChangesAsync(CancellationToken cancellationToken) => throw new InvalidOperationException("Refund unit must not call SaveChangesAsync.");
}
