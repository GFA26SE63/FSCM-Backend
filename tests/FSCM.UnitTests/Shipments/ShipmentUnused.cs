using FSCM.Application.Features.Shipments;
using FSCM.Application.Features.Orders;
using FSCM.Application.Features.Payments;
using FSCM.Application.Features.Loyalty;
using FSCM.Domain.Entities;

namespace FSCM.UnitTests.Shipments;

internal sealed partial class ShipmentCaseStore : IShipmentStore
{
    public Task AddPodClaimsAsync(ShipmentView view, ReceiptConfirmation receipt,
        IReadOnlyCollection<ConfirmShipmentReceiptLineData> lines, IReadOnlyCollection<ShipmentLabelView> labels,
        PodInspectionData inspection, IReadOnlyCollection<FSCM.Application.Features.Storage.StoredImage> photos,
        Guid actor, DateTimeOffset now, CancellationToken ct) => throw new InvalidOperationException("Isolated shipment target must not call IShipmentStore.AddPodClaimsAsync.");
    public Task<BusyTransportResult> ListBusyTransportAsync(CancellationToken ct, Guid actorId, string scopeProfile) => throw new InvalidOperationException("Isolated shipment target must not call IShipmentStore.ListBusyTransportAsync.");
    public Task UpdateReplacementAsync(Guid replacementId, bool received, DateTimeOffset now, CancellationToken ct) => throw new InvalidOperationException("Isolated shipment target must not call IShipmentStore.UpdateReplacementAsync.");
    public Task<bool> CompleteRedeliveryAsync(Shipment retry, DateTimeOffset now, CancellationToken ct) => throw new InvalidOperationException("Isolated shipment target must not call IShipmentStore.CompleteRedeliveryAsync.");
    public Task SyncDeliveryStatusAsync(Guid root, DateTimeOffset now, CancellationToken ct) => throw new InvalidOperationException("Isolated shipment target must not call IShipmentStore.SyncDeliveryStatusAsync.");
    public Task SettleReceiptAsync(Guid orderId, Guid actor, DateTimeOffset now, CancellationToken ct) => throw new InvalidOperationException("Isolated shipment target must not call IShipmentStore.SettleReceiptAsync.");
}

internal sealed partial class ShipmentCasePayments : IPaymentStore
{
    public void AddReceipt(PaymentReceipt receipt, PaymentReceiptAllocation allocation) => throw new InvalidOperationException("Isolated shipment target must not call IPaymentStore.AddReceipt.");
    public Task<PaymentView?> FindCollectionAsync(string key, string hash, CancellationToken ct) => throw new InvalidOperationException("Isolated shipment target must not call IPaymentStore.FindCollectionAsync.");
    public Task<PaymentView?> FindByOperationKeyAsync(string operationKey, CancellationToken cancellationToken) => throw new InvalidOperationException("Isolated shipment target must not call IPaymentStore.FindByOperationKeyAsync.");
    public Task<bool> ReceiptReferenceInUseAsync(Guid retailerId, string reference, CancellationToken ct) => throw new InvalidOperationException("Isolated shipment target must not call IPaymentStore.ReceiptReferenceInUseAsync.");
    public Task LockComplaintStateAsync(CancellationToken ct) => throw new InvalidOperationException("Isolated shipment target must not call IPaymentStore.LockComplaintStateAsync.");
    public Task<PaymentView?> FindByPayOsOrderCodeAsync(
        long payOsOrderCode, bool forUpdate, CancellationToken cancellationToken) => throw new InvalidOperationException("Isolated shipment target must not call IPaymentStore.FindByPayOsOrderCodeAsync.");
    public Task<PaymentView?> FindByPayOsLinkIdAsync(string linkId, CancellationToken cancellationToken) => throw new InvalidOperationException("Isolated shipment target must not call IPaymentStore.FindByPayOsLinkIdAsync.");
    public void AddPrepaidPayOsCheckout(PrepaidPayOsCheckout checkout) => throw new InvalidOperationException("Isolated shipment target must not call IPaymentStore.AddPrepaidPayOsCheckout.");
    public void AddPrepaidPayOsTransfer(PrepaidPayOsTransfer transfer) => throw new InvalidOperationException("Isolated shipment target must not call IPaymentStore.AddPrepaidPayOsTransfer.");
    public Task<PrepaidPayOsTransfer?> FindPrepaidPayOsTransferAsync(
        string reference, bool forUpdate, CancellationToken cancellationToken) => throw new InvalidOperationException("Isolated shipment target must not call IPaymentStore.FindPrepaidPayOsTransferAsync.");
    public Task<IReadOnlyCollection<PayOsReconciliationResult>> ListPayOsReconciliationsAsync(
        CancellationToken cancellationToken) => throw new InvalidOperationException("Isolated shipment target must not call IPaymentStore.ListPayOsReconciliationsAsync.");
    public Task<IReadOnlyCollection<PaymentView>> ListAsync(
        Guid actorUserId, string actorRole, CancellationToken cancellationToken) => throw new InvalidOperationException("Isolated shipment target must not call IPaymentStore.ListAsync.");
    public Task<IReadOnlyCollection<PaymentView>> ListCreditForRetailerAsync(
        Guid retailerId, CancellationToken cancellationToken) => throw new InvalidOperationException("Isolated shipment target must not call IPaymentStore.ListCreditForRetailerAsync.");
    public Task<bool> CanViewAsync(
        PaymentView view, Guid actorUserId, string actorRole, CancellationToken cancellationToken) => throw new InvalidOperationException("Isolated shipment target must not call IPaymentStore.CanViewAsync.");
    public void Add(Payment payment) => throw new InvalidOperationException("Isolated shipment target must not call IPaymentStore.Add.");
    public Task<string> NextReceiptCodeAsync(DateTimeOffset issuedAt, CancellationToken cancellationToken) => throw new InvalidOperationException("Isolated shipment target must not call IPaymentStore.NextReceiptCodeAsync.");
    public void AddAuditLog(AuditLog auditLog) => throw new InvalidOperationException("Isolated shipment target must not call IPaymentStore.AddAuditLog.");
    public Task SaveChangesAsync(CancellationToken cancellationToken) => throw new InvalidOperationException("Isolated shipment target must not call IPaymentStore.SaveChangesAsync.");
    public Task ExecuteInTransactionAsync(Func<CancellationToken, Task> operation, CancellationToken cancellationToken) => throw new InvalidOperationException("Isolated shipment target must not call IPaymentStore.ExecuteInTransactionAsync.");
    public void ClearTracking() => throw new InvalidOperationException("Isolated shipment target must not call IPaymentStore.ClearTracking.");
}

internal sealed partial class ShipmentUnusedCompletion : IOrderCompletionStore
{
    public Task<OrderCompletionView?> FindAsync(Guid salesOrderId, CancellationToken cancellationToken) => throw new InvalidOperationException("Isolated shipment target must not call IOrderCompletionStore.FindAsync.");
    public Task<IReadOnlyCollection<Guid>> ListDeliveredOrderIdsAsync(CancellationToken cancellationToken) => throw new InvalidOperationException("Isolated shipment target must not call IOrderCompletionStore.ListDeliveredOrderIdsAsync.");
    public Task CompleteAsync(
        Guid salesOrderId, Guid? actorUserId, DateTimeOffset now, CancellationToken cancellationToken) => throw new InvalidOperationException("Isolated shipment target must not call IOrderCompletionStore.CompleteAsync.");
}

internal sealed partial class ShipmentUnusedAccrual : ILoyaltyAccrualStore
{
    public Task<LoyaltyAccrualView?> FindAsync(Guid salesOrderId, CancellationToken cancellationToken) => throw new InvalidOperationException("Isolated shipment target must not call ILoyaltyAccrualStore.FindAsync.");
    public Task<RetailerBalanceSnapshot> EnsureBalanceAsync(
        Guid retailerId, DateTimeOffset now, CancellationToken cancellationToken) => throw new InvalidOperationException("Isolated shipment target must not call ILoyaltyAccrualStore.EnsureBalanceAsync.");
    public Task<int> AppendAsync(
        Guid retailerLoyaltyId,
        Guid loyaltyProgramId,
        Guid? salesOrderId,
        Guid? actorUserId,
        string transactionType,
        int points,
        bool movesBalance,
        string note,
        DateTimeOffset now,
        CancellationToken cancellationToken, decimal? spendAmountPerPointSnapshot = null) => throw new InvalidOperationException("Isolated shipment target must not call ILoyaltyAccrualStore.AppendAsync.");
    public Task SaveChangesAsync(CancellationToken cancellationToken) => throw new InvalidOperationException("Isolated shipment target must not call ILoyaltyAccrualStore.SaveChangesAsync.");
}
