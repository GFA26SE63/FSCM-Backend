using FSCM.Application.Features.Payments;
using FSCM.Application.Features.Orders;
using FSCM.Application.Features.Refunds;
using FSCM.Application.Features.Complaints;
using FSCM.Domain.Authorization;
using FSCM.Domain.Entities;
using FSCM.Persistence.DbContexts;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace FSCM.Persistence.Payments;

public sealed class PaymentStore(AppDbContext dbContext) : IPaymentStore
{
    public Task LockComplaintStateAsync(CancellationToken ct) =>
        FSCM.Persistence.Complaints.ComplaintStore.LockComplaintStateAsync(dbContext, ct);

    public Task<bool> ReceiptReferenceInUseAsync(Guid retailerId, string reference, CancellationToken ct) =>
        dbContext.PaymentReceiptRecords.AnyAsync(receipt => receipt.RetailerId == retailerId &&
            receipt.Reference == reference && receipt.Status != PaymentReceiptStatus.Reversed, ct);

    public async Task<PaymentView?> FindByOrderAsync(
        Guid orderId, bool forUpdate, CancellationToken cancellationToken)
    {
        var query = dbContext.PaymentRecords.Where(item => item.SalesOrderId == orderId);
        if (!forUpdate) query = query.AsNoTracking();
        var payment = await query.SingleOrDefaultAsync(cancellationToken);
        return payment is null ? null : await LoadAsync(payment, forUpdate, cancellationToken);
    }

    public async Task<PaymentView?> FindByPayOsLinkIdAsync(string linkId, CancellationToken cancellationToken)
    {
        var paymentId = await dbContext.Set<PrepaidPayOsCheckout>()
            .Where(item => item.PaymentLinkId == linkId)
            .Select(item => (Guid?)item.PaymentId)
            .SingleOrDefaultAsync(cancellationToken)
            ?? await dbContext.PaymentRecords.Where(item => item.PayOsPaymentLinkId == linkId)
                .Select(item => (Guid?)item.Id).SingleOrDefaultAsync(cancellationToken);
        return paymentId.HasValue ? await FindByPaymentIdAsync(paymentId.Value, true, cancellationToken) : null;
    }

    private async Task<PaymentView?> FindByPaymentIdAsync(
        Guid paymentId, bool forUpdate, CancellationToken cancellationToken)
    {
        var query = dbContext.PaymentRecords.Where(item => item.Id == paymentId);
        if (!forUpdate) query = query.AsNoTracking();
        var payment = await query.SingleOrDefaultAsync(cancellationToken);
        return payment is null ? null : await LoadAsync(payment, forUpdate, cancellationToken);
    }

    public void AddPrepaidPayOsCheckout(PrepaidPayOsCheckout checkout) =>
        dbContext.Set<PrepaidPayOsCheckout>().Add(checkout);

    public void AddPrepaidPayOsTransfer(PrepaidPayOsTransfer transfer) =>
        dbContext.Set<PrepaidPayOsTransfer>().Add(transfer);

    public Task<PrepaidPayOsTransfer?> FindPrepaidPayOsTransferAsync(
        string reference, bool forUpdate, CancellationToken cancellationToken)
    {
        var query = dbContext.Set<PrepaidPayOsTransfer>().Where(item => item.Reference == reference);
        if (!forUpdate) query = query.AsNoTracking();
        return query.SingleOrDefaultAsync(cancellationToken);
    }

    public async Task<IReadOnlyCollection<PayOsReconciliationResult>> ListPayOsReconciliationsAsync(
        CancellationToken cancellationToken) =>
        await (from transfer in dbContext.Set<PrepaidPayOsTransfer>().AsNoTracking()
               join payment in dbContext.PaymentRecords.AsNoTracking() on transfer.PaymentId equals payment.Id
               join order in dbContext.SalesOrderRecords.AsNoTracking() on payment.SalesOrderId equals order.Id
               where transfer.ExceptionReason != null
               orderby transfer.ResolvedAt != null, transfer.RecordedAt descending, transfer.Reference
               select new PayOsReconciliationResult(transfer.Reference, order.Id, order.OrderCode,
                   order.RetailerNameSnapshot, transfer.OrderCode, transfer.PaymentLinkId, transfer.Amount,
                   transfer.Currency, transfer.TransferredAt, transfer.ExceptionReason!, transfer.ResolvedAt,
                   transfer.ResolutionNote, transfer.EvidenceReference)).ToArrayAsync(cancellationToken);

    public async Task<PaymentView?> FindCollectionAsync(string key, string hash, CancellationToken ct)
    {
        var prior = await (from receipt in dbContext.PaymentReceiptRecords
            join link in dbContext.PaymentReceiptAllocationRecords on receipt.Id equals link.PaymentReceiptId
            where receipt.OperationKey == key && receipt.CollectionRequestHash != null
            select new { receipt.CollectionRequestHash, link.PaymentId }).SingleOrDefaultAsync(ct);
        if (prior == null) return null;
        if (prior.CollectionRequestHash != hash)
            throw PaymentOperationException.Conflict("Mã giao dịch đã được sử dụng cho một khoản thu khác.");
        return await FindByPaymentIdAsync(prior.PaymentId, false, ct);
    }

    public async Task<PaymentView?> FindByOperationKeyAsync(
        string operationKey, CancellationToken cancellationToken)
    {
        var orderId = await dbContext.PaymentRecords.AsNoTracking()
            .Where(item => item.OperationKey == operationKey)
            .Select(item => (Guid?)item.SalesOrderId)
            .SingleOrDefaultAsync(cancellationToken);
        return orderId.HasValue ? await FindByOrderAsync(orderId.Value, false, cancellationToken) : null;
    }

    public async Task<PaymentView?> FindByPayOsOrderCodeAsync(
        long payOsOrderCode, bool forUpdate, CancellationToken cancellationToken)
    {
        var query = dbContext.PaymentRecords.Where(item => item.PayOsOrderCode == payOsOrderCode);
        if (!forUpdate) query = query.AsNoTracking();
        var payment = await query.SingleOrDefaultAsync(cancellationToken);
        if (payment is not null) return await LoadAsync(payment, forUpdate, cancellationToken);
        var paymentId = await dbContext.Set<PrepaidPayOsCheckout>()
            .Where(item => item.OrderCode == payOsOrderCode)
            .Select(item => (Guid?)item.PaymentId)
            .SingleOrDefaultAsync(cancellationToken);
        return paymentId.HasValue
            ? await FindByPaymentIdAsync(paymentId.Value, forUpdate, cancellationToken)
            : null;
    }

    public async Task<IReadOnlyCollection<PaymentView>> ListAsync(
        Guid actorUserId,
        string actorRole,
        CancellationToken cancellationToken)
    {
        var query = dbContext.PaymentRecords.AsNoTracking().AsQueryable();
        query = actorRole switch
        {
            SystemRoles.Admin or SystemRoles.Operator => query,
            SystemRoles.Sales => query.Where(item => dbContext.SalesOrderRecords.Any(order =>
                order.Id == item.SalesOrderId && order.CreatedByUserId == actorUserId)),
            SystemRoles.SalesManager => query.Where(item => dbContext.SalesOrderRecords.Any(order =>
                order.Id == item.SalesOrderId && dbContext.SalesGroupMemberRecords.Any(membership =>
                    membership.UserAccountId == actorUserId && membership.SalesGroupId == order.SalesGroupId &&
                    membership.IsActive))),
            SystemRoles.WarehouseKeeper => query.Where(item => ReportingScopeQueries.WarehouseOrderIds(dbContext, actorUserId).Contains(item.SalesOrderId)),
            SystemRoles.Retailer => query.Where(item => dbContext.SalesOrderRecords.Any(order =>
                order.Id == item.SalesOrderId && dbContext.RetailerRecords.Any(retailer =>
                    retailer.Id == order.RetailerId && retailer.UserAccountId == actorUserId))),
            _ => query.Where(_ => false)
        };
        return await ReadPaymentViews(query, cancellationToken);
    }

    public async Task<IReadOnlyCollection<PaymentView>> ListCreditForRetailerAsync(
        Guid retailerId, CancellationToken cancellationToken)
    {
        var payments = dbContext.PaymentRecords.AsNoTracking()
            .Where(payment => payment.Method == OrderPaymentMethods.Credit &&
                dbContext.SalesOrderRecords.Any(order =>
                    order.Id == payment.SalesOrderId && order.RetailerId == retailerId));
        return await ReadPaymentViews(payments, cancellationToken);
    }

    private Task<PaymentView[]> ReadPaymentViews(IQueryable<Payment> payments, CancellationToken ct) =>
        (from payment in payments
         join order in dbContext.SalesOrderRecords.AsNoTracking() on payment.SalesOrderId equals order.Id
         join retailer in dbContext.RetailerRecords.AsNoTracking() on order.RetailerId equals retailer.Id
         orderby payment.DueDate, payment.CreatedAt
         select new PaymentView(payment, order, retailer,
             dbContext.ManualRefundRecords
                 .Where(refund => refund.PaymentId == payment.Id && RefundStatuses.Open.Contains(refund.Status))
                 .Sum(refund => (decimal?)refund.Amount) ?? 0,
             dbContext.ManualRefundRecords
                 .Where(refund => refund.PaymentId == payment.Id && refund.Status == RefundStatuses.Refunded)
                 .Sum(refund => (decimal?)refund.Amount) ?? 0,
             dbContext.ReceiptDiscrepancyRecords.Any(dispute =>
                 dispute.SalesOrderId == order.Id && dispute.ResolvedAt == null && !dbContext.AuditLogRecords.Any(a =>
                     a.EntityName == nameof(ReceiptDiscrepancy) && a.EntityId == dispute.Id && a.Action == PodClaimOrigin.AuditAction)))
         { InvoiceCode = dbContext.Set<DeliveryInvoice>().Where(i => i.PaymentId == payment.Id)
              .Select(i => i.InvoiceCode).SingleOrDefault() })
        .ToArrayAsync(ct);

    public Task<bool> CanViewAsync(
        PaymentView view,
        Guid actorUserId,
        string actorRole,
        CancellationToken cancellationToken) => actorRole switch
        {
            SystemRoles.Admin or SystemRoles.Operator => Task.FromResult(true),
            SystemRoles.Sales => Task.FromResult(view.Order.CreatedByUserId == actorUserId),
            SystemRoles.SalesManager => dbContext.SalesGroupMemberRecords.AsNoTracking().AnyAsync(item =>
                item.UserAccountId == actorUserId && item.SalesGroupId == view.Order.SalesGroupId && item.IsActive,
                cancellationToken),
            SystemRoles.WarehouseKeeper => ReportingScopeQueries.WarehouseOrderIds(dbContext, actorUserId)
                .AnyAsync(id => id == view.Order.Id, cancellationToken),
            SystemRoles.Retailer => Task.FromResult(view.Retailer.UserAccountId == actorUserId),
            _ => Task.FromResult(false)
        };

    public void Add(Payment payment) => dbContext.PaymentRecords.Add(payment);
    public Task<string> NextReceiptCodeAsync(DateTimeOffset issuedAt, CancellationToken ct) =>
        BusinessDocumentNumbers.NextCodeAsync(dbContext, "PT", issuedAt, ct);

    public void AddReceipt(PaymentReceipt receipt, PaymentReceiptAllocation allocation)
    {
        dbContext.PaymentReceiptRecords.Add(receipt);
        dbContext.PaymentReceiptAllocationRecords.Add(allocation);
    }

    public void AddAuditLog(AuditLog auditLog) => dbContext.AuditLogRecords.Add(auditLog);

    public async Task SaveChangesAsync(CancellationToken cancellationToken)
    {
        try
        {
            await dbContext.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateConcurrencyException)
        {
            throw PaymentOperationException.Conflict(
                "Payment changed concurrently. Refresh and retry.");
        }
        catch (DbUpdateException exception) when (
            exception.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation })
        {
            throw PaymentOperationException.Conflict(
                "Payment operation conflicts with an existing business record.");
        }
    }

    public async Task ExecuteInTransactionAsync(
        Func<CancellationToken, Task> operation,
        CancellationToken cancellationToken)
    {
        if (dbContext.Database.CurrentTransaction is not null)
        {
            await operation(cancellationToken);
            return;
        }
        var strategy = dbContext.Database.CreateExecutionStrategy();
        await strategy.ExecuteAsync(async () =>
        {
            dbContext.ChangeTracker.Clear();
            await using var transaction = await dbContext.Database.BeginTransactionAsync(cancellationToken);
            try
            {
                await operation(cancellationToken);
                await transaction.CommitAsync(cancellationToken);
            }
            catch
            {
                await transaction.RollbackAsync(cancellationToken);
                throw;
            }
        });
    }

    public void ClearTracking() => dbContext.ChangeTracker.Clear();

    private async Task<PaymentView> LoadAsync(
        Payment payment, bool forUpdate, CancellationToken cancellationToken)
    {
        var orderQuery = dbContext.SalesOrderRecords.Where(item => item.Id == payment.SalesOrderId);
        if (!forUpdate) orderQuery = orderQuery.AsNoTracking();
        var order = await orderQuery.SingleAsync(cancellationToken);
        var retailer = await dbContext.RetailerRecords.AsNoTracking()
            .SingleAsync(item => item.Id == order.RetailerId, cancellationToken);
        var pendingRefundAmount = await dbContext.ManualRefundRecords.AsNoTracking()
            .Where(item => item.PaymentId == payment.Id &&
                RefundStatuses.Open.Contains(item.Status))
            .SumAsync(item => (decimal?)item.Amount, cancellationToken) ?? 0;
        var refundedAmount = await dbContext.ManualRefundRecords.AsNoTracking()
            .Where(item => item.PaymentId == payment.Id && item.Status == RefundStatuses.Refunded)
            .SumAsync(item => (decimal?)item.Amount, cancellationToken) ?? 0;
        var hasOpenDispute = await dbContext.ReceiptDiscrepancyRecords.AsNoTracking()
            .AnyAsync(item => item.SalesOrderId == payment.SalesOrderId && item.ResolvedAt == null && !dbContext.AuditLogRecords.Any(a =>
                a.EntityName == nameof(ReceiptDiscrepancy) && a.EntityId == item.Id && a.Action == PodClaimOrigin.AuditAction),
                cancellationToken);
        return new(payment, order, retailer, pendingRefundAmount, refundedAmount, hasOpenDispute)
        {
            InvoiceCode = order.ParentSalesOrderId == null ? null :
                await dbContext.Set<DeliveryInvoice>().Where(i => i.PaymentId == payment.Id)
                    .Select(i => i.InvoiceCode).SingleOrDefaultAsync(cancellationToken)
        };
    }
}

