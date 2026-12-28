using FSCM.Application.Features.Orders;
using FSCM.Application.Features.Payments;
using FSCM.Application.Features.Refunds;
using FSCM.Domain.Entities;
using FSCM.Persistence.DbContexts;
using Microsoft.EntityFrameworkCore;

namespace FSCM.Persistence.Payments;

public sealed class RetailerReceivableStore(AppDbContext dbContext) : IRetailerReceivableStore
{
    public Task<IReadOnlyCollection<RetailerReceivableView>> ListAsync(
        Guid retailerUserId, CancellationToken cancellationToken) =>
        LoadAsync(retailerUserId, null, cancellationToken);

    public async Task<RetailerReceivableView?> FindByOrderAsync(
        Guid retailerUserId, Guid orderId, CancellationToken cancellationToken) =>
        (await LoadAsync(retailerUserId, orderId, cancellationToken)).SingleOrDefault();

    public Task<IReadOnlyCollection<RetailerReceivableView>> ListAllAsync(CancellationToken cancellationToken) =>
        LoadAsync(null, null, cancellationToken);

    public async Task<RetailerReceivableView?> FindAnyByOrderAsync(
        Guid orderId, CancellationToken cancellationToken) =>
        (await LoadAsync(null, orderId, cancellationToken)).SingleOrDefault();

    /// <summary>
    /// One order of any payment method, or every Credit order. Each table is read once for all
    /// orders: a query per order made long lists exceed the GraphQL execution timeout.
    /// </summary>
    private async Task<IReadOnlyCollection<RetailerReceivableView>> LoadAsync(
        Guid? retailerUserId, Guid? orderId, CancellationToken cancellationToken)
    {
        var scope = from payment in dbContext.PaymentRecords.AsNoTracking()
                    join order in dbContext.SalesOrderRecords.AsNoTracking()
                        on payment.SalesOrderId equals order.Id
                    join retailer in dbContext.RetailerRecords.AsNoTracking()
                        on order.RetailerId equals retailer.Id
                    where (orderId.HasValue ? order.Id == orderId.Value : payment.Method == OrderPaymentMethods.Credit) &&
                        (!retailerUserId.HasValue || retailer.UserAccountId == retailerUserId.Value)
                    select new { payment, order, retailer };
        var cores = await scope.OrderBy(item => item.payment.DueDate).ThenBy(item => item.order.OrderCode)
            .ToArrayAsync(cancellationToken);
        if (cores.Length == 0) return [];
        var paymentIds = cores.Select(item => item.payment.Id).ToArray();
        var orderIds = cores.Select(item => item.order.Id).ToArray();

        var refundsByPayment = (await dbContext.ManualRefundRecords.AsNoTracking()
            .Where(item => paymentIds.Contains(item.PaymentId))
            .OrderByDescending(item => item.CreatedAt)
            .Select(item => new
            {
                item.PaymentId,
                Refund = new ReceivableRefundHistory(item.Id, item.Amount, item.Status,
                    item.TransferredAt, item.TransactionReference, item.VerifiedAt, item.Reason, item.EvidenceReference,
                    BusinessDocumentNumbers.DisplayCode(item.Code, "HT", item.Id))
            })
            .ToArrayAsync(cancellationToken)).ToLookup(item => item.PaymentId, item => item.Refund);

        var receiptsByPayment = (await (from allocation in dbContext.PaymentReceiptAllocationRecords.AsNoTracking()
            join receipt in dbContext.PaymentReceiptRecords.AsNoTracking() on allocation.PaymentReceiptId equals receipt.Id
            where paymentIds.Contains(allocation.PaymentId)
            orderby receipt.CreatedAt descending
            select new { allocation.PaymentId, Receipt = receipt, allocation.Amount }).ToArrayAsync(cancellationToken))
            .ToLookup(item => item.PaymentId);

        // Single source of truth: the adjustment the claim already stored at the final price
        // of exactly the affected shipment part (no recomputation from current tables).
        var disputesByOrder = (await dbContext.ReceiptDiscrepancyRecords.AsNoTracking()
            .Where(item => orderIds.Contains(item.SalesOrderId))
            .OrderByDescending(item => item.ReportedAt)
            .Select(item => new
            {
                item.SalesOrderId, item.Id, item.Status, item.ReportedAt, item.ResolvedAt, item.Note,
                Amount = dbContext.ReceiptDiscrepancyItemRecords
                    .Where(line => line.ReceiptDiscrepancyId == item.Id)
                    .Sum(line => (decimal?)line.AdjustmentAmount) ?? 0m
            })
            .ToArrayAsync(cancellationToken)).ToLookup(item => item.SalesOrderId, item =>
                new ReceivableDisputeHistory(item.Id, item.Status, decimal.Round(item.Amount, 2),
                    item.ReportedAt, item.ResolvedAt, item.Note));

        return cores.Select(core =>
        {
            var refunds = refundsByPayment[core.payment.Id].ToArray();
            var pendingRefund = refunds.Where(item => RefundStatuses.Open.Contains(item.Status))
                .Sum(item => item.Amount);
            var completedRefund = refunds.Where(item => item.Status == RefundStatuses.Refunded)
                .Sum(item => item.Amount);

            var collections = receiptsByPayment[core.payment.Id].Select(item => new ReceivableCollectionHistory(
                item.Receipt.Id, "PaymentReceipt", item.Amount, item.Receipt.Status.ToString(),
                item.Receipt.ConfirmedAt, item.Receipt.Reference, item.Receipt.Note)).ToList();
            if (core.payment.ConfirmedAmount > 0 && collections.All(item => item.Status != PaymentReceiptStatus.Confirmed.ToString()))
            {
                collections.Add(new(core.payment.Id, core.payment.CollectionMethod ?? core.payment.Method,
                    core.payment.ConfirmedAmount, PaymentStatuses.Paid, core.payment.ConfirmedAt,
                    core.payment.PayOsReference, core.payment.Note));
            }

            var disputes = disputesByOrder[core.order.Id].ToArray();
            var paymentView = new PaymentView(core.payment, core.order, core.retailer,
                pendingRefund, completedRefund, disputes.Any(item => item.ResolvedAt == null));
            return new RetailerReceivableView(paymentView, collections, disputes, refunds);
        }).ToArray();
    }
}
