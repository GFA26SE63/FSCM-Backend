using FSCM.Domain.Entities;

namespace FSCM.Application.Features.Payments;

public sealed record PaymentView(
    Payment Payment, SalesOrder Order, Retailer Retailer,
    decimal PendingRefundAmount = 0, decimal RefundedAmount = 0, bool HasOpenDispute = false)
{
    public string? InvoiceCode { get; init; }
    public bool HasDeliveryInvoice => InvoiceCode != null;
}

public interface IPaymentPlanService
{
    Task CreateForFinalApprovedOrderAsync(
        SalesOrder order,
        Guid approvalActorUserId,
        DateTimeOffset approvedAt,
        string finalApprovalReference,
        CancellationToken cancellationToken);

    Task CreateForDeliveredOrderAsync(
        SalesOrder order,
        Guid receiptActorUserId,
        DateTimeOffset deliveredAt,
        CancellationToken cancellationToken);
}

public interface IPaymentStore
{
    Task<PaymentView?> FindByOrderAsync(Guid orderId, bool forUpdate, CancellationToken cancellationToken);
    Task<PaymentView?> FindCollectionAsync(string key, string hash, CancellationToken ct) => Task.FromResult<PaymentView?>(null);
    Task<PaymentView?> FindByOperationKeyAsync(string operationKey, CancellationToken cancellationToken);
    Task<bool> ReceiptReferenceInUseAsync(Guid retailerId, string reference, CancellationToken ct) => Task.FromResult(false);
    Task LockComplaintStateAsync(CancellationToken ct) => Task.CompletedTask;
    Task<PaymentView?> FindByPayOsOrderCodeAsync(
        long payOsOrderCode, bool forUpdate, CancellationToken cancellationToken);
    Task<PaymentView?> FindByPayOsLinkIdAsync(string linkId, CancellationToken cancellationToken) =>
        throw new NotSupportedException();
    void AddPrepaidPayOsCheckout(PrepaidPayOsCheckout checkout) => throw new NotSupportedException();
    void AddPrepaidPayOsTransfer(PrepaidPayOsTransfer transfer) => throw new NotSupportedException();
    Task<PrepaidPayOsTransfer?> FindPrepaidPayOsTransferAsync(
        string reference, bool forUpdate, CancellationToken cancellationToken) => throw new NotSupportedException();
    Task<IReadOnlyCollection<PayOsReconciliationResult>> ListPayOsReconciliationsAsync(
        CancellationToken cancellationToken) => throw new NotSupportedException();
    Task<IReadOnlyCollection<PaymentView>> ListAsync(
        Guid actorUserId, string actorRole, CancellationToken cancellationToken);
    Task<IReadOnlyCollection<PaymentView>> ListCreditForRetailerAsync(
        Guid retailerId, CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyCollection<PaymentView>>([]);
    Task<bool> CanViewAsync(
        PaymentView view, Guid actorUserId, string actorRole, CancellationToken cancellationToken);
    void Add(Payment payment);
    Task<string> NextReceiptCodeAsync(DateTimeOffset issuedAt, CancellationToken cancellationToken);
    void AddReceipt(PaymentReceipt receipt, PaymentReceiptAllocation allocation);
    void AddAuditLog(AuditLog auditLog);
    Task SaveChangesAsync(CancellationToken cancellationToken);
    Task ExecuteInTransactionAsync(Func<CancellationToken, Task> operation, CancellationToken cancellationToken);
    void ClearTracking();
}
