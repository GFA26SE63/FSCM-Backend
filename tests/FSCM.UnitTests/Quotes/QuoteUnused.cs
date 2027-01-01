using FSCM.Application.Features.Orders;
using FSCM.Application.Features.Payments;
using FSCM.Domain.Entities;
namespace FSCM.UnitTests.Quotes;

internal sealed class QuoteUnusedGate : IPurchaseOrderGateStore
{
    public Task<PurchaseOrderGateView?> LoadForUpdateAsync(Guid orderId, CancellationToken cancellationToken) => throw new InvalidOperationException("Isolated quote target must not execute IPurchaseOrderGateStore.LoadForUpdateAsync.");
    public void AddPurchaseOrder(PurchaseOrder purchaseOrder) => throw new InvalidOperationException("Isolated quote target must not execute IPurchaseOrderGateStore.AddPurchaseOrder.");
    public void AddPickingList(PickingList pickingList) => throw new InvalidOperationException("Isolated quote target must not execute IPurchaseOrderGateStore.AddPickingList.");
    public void AddPickingItem(PickingItem pickingItem) => throw new InvalidOperationException("Isolated quote target must not execute IPurchaseOrderGateStore.AddPickingItem.");
    public void AddHistory(OrderStatusHistory history) => throw new InvalidOperationException("Isolated quote target must not execute IPurchaseOrderGateStore.AddHistory.");
    public Task SaveChangesAsync(CancellationToken cancellationToken) => throw new InvalidOperationException("Isolated quote target must not execute IPurchaseOrderGateStore.SaveChangesAsync.");
    public Task ExecuteInTransactionAsync(Func<CancellationToken, Task> operation, CancellationToken cancellationToken) => throw new InvalidOperationException("Isolated quote target must not execute IPurchaseOrderGateStore.ExecuteInTransactionAsync.");
    public void ClearTracking() => throw new InvalidOperationException("Isolated quote target must not execute IPurchaseOrderGateStore.ClearTracking.");
}

internal sealed class QuoteUnusedRelease : IOrderReleaseStore
{
    public Task LeaveTentativePlanAsync(Guid salesOrderId, CancellationToken ct) => throw new InvalidOperationException("Isolated quote target must not execute IOrderReleaseStore.LeaveTentativePlanAsync.");
    public Task<IReadOnlyCollection<OrderHeldAllocation>> ListHeldAllocationsAsync(
        Guid salesOrderId, CancellationToken cancellationToken) => throw new InvalidOperationException("Isolated quote target must not execute IOrderReleaseStore.ListHeldAllocationsAsync.");
    public Task<IReadOnlyCollection<OrderPickingShare>> ListPickingSharesAsync(
        Guid salesOrderId, CancellationToken cancellationToken) => throw new InvalidOperationException("Isolated quote target must not execute IOrderReleaseStore.ListPickingSharesAsync.");
    public Task<int> CountPickingItemsAsync(Guid pickingListId, CancellationToken cancellationToken) => throw new InvalidOperationException("Isolated quote target must not execute IOrderReleaseStore.CountPickingItemsAsync.");
    public void RemovePickingItem(PickingItem item) => throw new InvalidOperationException("Isolated quote target must not execute IOrderReleaseStore.RemovePickingItem.");
    public void AddInventoryTransaction(InventoryTransaction transaction) => throw new InvalidOperationException("Isolated quote target must not execute IOrderReleaseStore.AddInventoryTransaction.");
}

internal sealed class QuoteUnusedPayments : IPaymentStore
{
    public Task<PaymentView?> FindByOrderAsync(Guid orderId, bool forUpdate, CancellationToken cancellationToken) => throw new InvalidOperationException("Isolated quote target must not execute IPaymentStore.FindByOrderAsync.");
    public Task<PaymentView?> FindCollectionAsync(string key, string hash, CancellationToken ct) => throw new InvalidOperationException("Isolated quote target must not execute IPaymentStore.FindCollectionAsync.");
    public Task<PaymentView?> FindByOperationKeyAsync(string operationKey, CancellationToken cancellationToken) => throw new InvalidOperationException("Isolated quote target must not execute IPaymentStore.FindByOperationKeyAsync.");
    public Task<bool> ReceiptReferenceInUseAsync(Guid retailerId, string reference, CancellationToken ct) => throw new InvalidOperationException("Isolated quote target must not execute IPaymentStore.ReceiptReferenceInUseAsync.");
    public Task LockComplaintStateAsync(CancellationToken ct) => throw new InvalidOperationException("Isolated quote target must not execute IPaymentStore.LockComplaintStateAsync.");
    public Task<PaymentView?> FindByPayOsOrderCodeAsync(
        long payOsOrderCode, bool forUpdate, CancellationToken cancellationToken) => throw new InvalidOperationException("Isolated quote target must not execute IPaymentStore.FindByPayOsOrderCodeAsync.");
    public Task<PaymentView?> FindByPayOsLinkIdAsync(string linkId, CancellationToken cancellationToken) => throw new InvalidOperationException("Isolated quote target must not execute IPaymentStore.FindByPayOsLinkIdAsync.");
    public void AddPrepaidPayOsCheckout(PrepaidPayOsCheckout checkout) => throw new InvalidOperationException("Isolated quote target must not execute IPaymentStore.AddPrepaidPayOsCheckout.");
    public void AddPrepaidPayOsTransfer(PrepaidPayOsTransfer transfer) => throw new InvalidOperationException("Isolated quote target must not execute IPaymentStore.AddPrepaidPayOsTransfer.");
    public Task<PrepaidPayOsTransfer?> FindPrepaidPayOsTransferAsync(
        string reference, bool forUpdate, CancellationToken cancellationToken) => throw new InvalidOperationException("Isolated quote target must not execute IPaymentStore.FindPrepaidPayOsTransferAsync.");
    public Task<IReadOnlyCollection<PayOsReconciliationResult>> ListPayOsReconciliationsAsync(
        CancellationToken cancellationToken) => throw new InvalidOperationException("Isolated quote target must not execute IPaymentStore.ListPayOsReconciliationsAsync.");
    public Task<IReadOnlyCollection<PaymentView>> ListAsync(
        Guid actorUserId, string actorRole, CancellationToken cancellationToken) => throw new InvalidOperationException("Isolated quote target must not execute IPaymentStore.ListAsync.");
    public Task<IReadOnlyCollection<PaymentView>> ListCreditForRetailerAsync(
        Guid retailerId, CancellationToken cancellationToken) => throw new InvalidOperationException("Isolated quote target must not execute IPaymentStore.ListCreditForRetailerAsync.");
    public Task<bool> CanViewAsync(
        PaymentView view, Guid actorUserId, string actorRole, CancellationToken cancellationToken) => throw new InvalidOperationException("Isolated quote target must not execute IPaymentStore.CanViewAsync.");
    public void Add(Payment payment) => throw new InvalidOperationException("Isolated quote target must not execute IPaymentStore.Add.");
    public Task<string> NextReceiptCodeAsync(DateTimeOffset issuedAt, CancellationToken cancellationToken) => throw new InvalidOperationException("Isolated quote target must not execute IPaymentStore.NextReceiptCodeAsync.");
    public void AddReceipt(PaymentReceipt receipt, PaymentReceiptAllocation allocation) => throw new InvalidOperationException("Isolated quote target must not execute IPaymentStore.AddReceipt.");
    public void AddAuditLog(AuditLog auditLog) => throw new InvalidOperationException("Isolated quote target must not execute IPaymentStore.AddAuditLog.");
    public Task SaveChangesAsync(CancellationToken cancellationToken) => throw new InvalidOperationException("Isolated quote target must not execute IPaymentStore.SaveChangesAsync.");
    public Task ExecuteInTransactionAsync(Func<CancellationToken, Task> operation, CancellationToken cancellationToken) => throw new InvalidOperationException("Isolated quote target must not execute IPaymentStore.ExecuteInTransactionAsync.");
    public void ClearTracking() => throw new InvalidOperationException("Isolated quote target must not execute IPaymentStore.ClearTracking.");
}
