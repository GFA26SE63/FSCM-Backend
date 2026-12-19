using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using FSCM.Application.Features.Orders;
using FSCM.Application.Features.Notifications;
using FSCM.Application.Features.Loyalty;
using FSCM.Application.Features.InventoryLocks;
using FSCM.Domain.Authorization;
using FSCM.Domain.Entities;

namespace FSCM.Application.Features.Payments;

public sealed class PaymentService(
    IPaymentStore store,
    IPayOsGateway payOsGateway,
    TimeProvider timeProvider,
    PurchaseOrderGateService? purchaseOrderGateService = null,
    OrderCompletionService? completionService = null,
    OrderNotificationService? notifications = null,
    LoyaltyAccrualService? loyalty = null,
    RetailerDebtPayOsService? debtPayOsService = null,
    RetailerCreditPolicy? creditPolicy = null,
    IPayOsLinkLifetimeSource? linkLifetime = null,
    IInventoryAllocationRecovery? allocationRecovery = null)
{
    private static readonly TimeSpan VietnamOffset = TimeSpan.FromHours(7);

    public async Task<IReadOnlyCollection<PaymentResult>> ListAsync(
        Guid actorUserId,
        string actorRole,
        string? status,
        CancellationToken cancellationToken)
    {
        status = NormalizeStatus(status);
        var today = Today();
        return (await store.ListAsync(actorUserId, actorRole, cancellationToken))
            .Select(item => ToResult(item, today))
            .Where(item => status is null || item.Status == status)
            .OrderBy(item => item.DueDate)
            .ThenBy(item => item.OrderCode, StringComparer.Ordinal)
            .ToArray();
    }

    public async Task<PaymentResult> GetByOrderAsync(
        Guid orderId,
        Guid actorUserId,
        string actorRole,
        CancellationToken cancellationToken,
        bool reconcilePrepaid = true)
    {
        var view = await store.FindByOrderAsync(orderId, false, cancellationToken)
            ?? throw PaymentOperationException.NotFound("Payment was not found.");
        if (!await store.CanViewAsync(view, actorUserId, actorRole, cancellationToken))
            throw PaymentOperationException.Forbidden("You cannot view this payment.");

        if (reconcilePrepaid && !view.HasDeliveryInvoice && view.Payment.Method == OrderPaymentMethods.Prepaid &&
            view.Payment.Status != PaymentStatuses.Paid &&
            view.Payment.PayOsOrderCode.HasValue &&
            !string.IsNullOrWhiteSpace(view.Payment.PayOsPaymentLinkId))
        {
            await ReconcilePrepaidPayOsCheckoutAsync(view, cancellationToken);
            store.ClearTracking();
            view = await store.FindByOrderAsync(orderId, false, cancellationToken)
                ?? throw PaymentOperationException.NotFound("Payment was not found.");
        }

        // Paid is committed before the PO gate runs, so a gate that failed, or a read that landed
        // between the two, left a paid order in PaymentPending with nothing to retry it. The gate
        // is idempotent: finish the conversion here before reporting the payment as paid.
        if (reconcilePrepaid && view.Payment.Method == OrderPaymentMethods.Prepaid &&
            view.Payment.Status == PaymentStatuses.Paid &&
            view.Order.Status == OrderStatuses.PaymentPending &&
            purchaseOrderGateService is not null)
        {
            await purchaseOrderGateService.TryCreateAsync(orderId, cancellationToken);
            store.ClearTracking();
            view = await store.FindByOrderAsync(orderId, false, cancellationToken)
                ?? throw PaymentOperationException.NotFound("Payment was not found.");
        }
        return ToResult(view, Today());
    }

    public async Task<PaymentResult> CollectAsync(
        Guid orderId,
        CollectPaymentData data,
        string operationKey,
        Guid actorUserId,
        string actorRole,
        CancellationToken cancellationToken)
    {
        operationKey = NormalizeOperationKey(operationKey);
        var collectionMethod = NormalizeCollectionMethod(data.CollectionMethod);
        ValidateNote(data.Note);
        var reference = data.Reference?.Trim();
        if (string.IsNullOrEmpty(reference) || reference.Length > 100)
            throw PaymentOperationException.Validation("Nhập mã giao dịch đã đối soát, tối đa 100 ký tự.");
        ValidateAmount(data.ReceivedAmount);
        var requestHash = Hash(orderId, data.ReceivedAmount, collectionMethod,
            JsonSerializer.Serialize(new { data.ExpectedVersion, Reference = reference, Note = NormalizeNote(data.Note) }));

        // The payment row records the latest operation. Retain every installment's
        // key on its receipt so a delayed retry after later collections cannot post twice.
        var receiptKey = "collect:" + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(operationKey)));
        var previousReceipt = await store.FindCollectionAsync(receiptKey, requestHash, cancellationToken);
        if (previousReceipt != null)
        {
            if (previousReceipt.Order.Id != orderId ||
                !await store.CanViewAsync(previousReceipt, actorUserId, actorRole, cancellationToken))
                throw PaymentOperationException.Forbidden("You cannot collect this payment.");
            return ToResult(previousReceipt, Today());
        }
        var prior = await store.FindByOperationKeyAsync(operationKey, cancellationToken);
        if (prior is not null)
        {
            if (prior.Order.Id != orderId || prior.Payment.RequestHash != requestHash)
                throw PaymentOperationException.Conflict(
                    "Operation key was already used for a different payment request.");
            if (!await store.CanViewAsync(prior, actorUserId, actorRole, cancellationToken))
                throw PaymentOperationException.Forbidden("You cannot collect this payment.");
            if (prior.Payment.Status == PaymentStatuses.Paid && completionService is not null)
                await completionService.EvaluateAsync(orderId, actorUserId, cancellationToken);
            if (prior.Payment.Status == PaymentStatuses.Paid && notifications is not null)
                await NotifyPaidAsync(prior, cancellationToken);
            return ToResult(prior, Today());
        }

        if (debtPayOsService is not null &&
            await store.FindByOrderAsync(orderId, false, cancellationToken) is { } pending &&
            pending.Payment.Method == OrderPaymentMethods.Credit &&
            pending.Order.Status == OrderStatuses.Delivered &&
            pending.Payment.Status is not (PaymentStatuses.Paid or PaymentStatuses.Cancelled) &&
            !pending.HasOpenDispute &&
            pending.Payment.Version == data.ExpectedVersion &&
            pending.Payment.AdjustedAmount - pending.Payment.ConfirmedAmount == data.ReceivedAmount &&
            await store.CanViewAsync(pending, actorUserId, actorRole, cancellationToken) &&
            (actorRole != SystemRoles.Sales || pending.Order.CreatedByUserId == actorUserId))
        {
            var reconciled = await debtPayOsService.ReconcilePendingForPaymentAsync(
                pending.Order.RetailerId, pending.Payment.Id, cancellationToken);
            if (reconciled)
            {
                var current = await GetByOrderAsync(orderId, actorUserId, actorRole, cancellationToken);
                if (current.Status == PaymentStatuses.Paid) return current;
            }
        }

        var recorded = false;
        await store.ExecuteInTransactionAsync(async transactionCancellationToken =>
        {
            recorded = false;
            await store.LockComplaintStateAsync(transactionCancellationToken);
            var view = await store.FindByOrderAsync(orderId, true, transactionCancellationToken)
                ?? throw PaymentOperationException.NotFound("Payment was not found.");
            if (!await store.CanViewAsync(view, actorUserId, actorRole, transactionCancellationToken))
                throw PaymentOperationException.Forbidden("You cannot collect this payment.");
            var hasPrepaidBalance = view.HasDeliveryInvoice && view.Payment.Method == OrderPaymentMethods.Prepaid &&
                view.Payment.ConfirmedAmount > 0 && view.Payment.AdjustedAmount > view.Payment.ConfirmedAmount &&
                view.Payment.PayOsLinkStatus is null or "PAID";
            if (view.Payment.Method != OrderPaymentMethods.Credit && !hasPrepaidBalance)
                throw PaymentOperationException.Conflict("Chỉ thu công nợ hoặc phần còn thiếu của hóa đơn đã trả trước.");
            if (!view.Payment.DeliveredDate.HasValue || view.Order.Status != OrderStatuses.Delivered)
                throw PaymentOperationException.Conflict("Deferred payment can only be collected after complete receipt.");
            if (!hasPrepaidBalance && view.Payment.PayOsPaymentLinkId is not null && !IsClosedPayOsLink(view.Payment))
                throw PaymentOperationException.Conflict(
                    "Payment has an active payOS checkout and cannot be collected manually.");
            if (view.HasOpenDispute)
                throw PaymentOperationException.PendingComplaint();
            if (view.Payment.Version != data.ExpectedVersion)
                throw PaymentOperationException.Conflict(
                    $"Payment version is {view.Payment.Version}; refresh and retry.");
            if (actorRole == SystemRoles.Sales && view.Order.CreatedByUserId != actorUserId)
                throw PaymentOperationException.Forbidden(
                    "Delegated Sales user can only record bank transfer collection for their own order.");
            if (view.Payment.Status == PaymentStatuses.Paid)
            {
                if (data.ReceivedAmount != view.Payment.ConfirmedAmount)
                    throw PaymentOperationException.Conflict("Số tiền giao dịch phải khớp khoản đã ghi nhận.");
                return; // Re-evaluate order completion below without issuing a second receipt.
            }
            if (view.Payment.Status == PaymentStatuses.Cancelled)
                throw PaymentOperationException.Conflict("Khoản công nợ đã hủy.");
            if (debtPayOsService is not null && await debtPayOsService.HasPendingForPaymentAsync(
                view.Order.RetailerId, view.Payment.Id, transactionCancellationToken))
                throw PaymentOperationException.Conflict("Đơn còn giao dịch PayOS chờ đối soát. Vui lòng kiểm tra giao dịch PayOS trước khi ghi nhận thủ công.");
            var outstanding = Math.Max(0, view.Payment.AdjustedAmount - view.Payment.ConfirmedAmount);
            if (outstanding <= 0)
                throw PaymentOperationException.Conflict("Payment has no outstanding amount to collect.");
            if (data.ReceivedAmount <= 0 || data.ReceivedAmount > outstanding ||
                (!view.HasDeliveryInvoice && data.ReceivedAmount != outstanding))
                throw PaymentOperationException.Conflict("Số tiền giao dịch không hợp lệ hoặc vượt dư nợ còn lại của đơn.");
            if (await store.ReceiptReferenceInUseAsync(view.Order.RetailerId, reference, transactionCancellationToken))
                throw PaymentOperationException.Conflict("Mã giao dịch đã được ghi nhận cho cửa hàng này.");

            var now = timeProvider.GetUtcNow();
            var receipt = new PaymentReceipt
            {
                Id = Guid.NewGuid(),
                ReceiptCode = await store.NextReceiptCodeAsync(now, transactionCancellationToken),
                RetailerId = view.Order.RetailerId,
                ReceivedAmount = data.ReceivedAmount,
                UnappliedCreditAmount = 0,
                Status = PaymentReceiptStatus.Confirmed,
                Reference = reference,
                Note = NormalizeNote(data.Note),
                ConfirmedByUserId = actorUserId,
                ConfirmedAt = now,
                OperationKey = view.HasDeliveryInvoice ? receiptKey : $"collect:{view.Payment.Id:N}:{view.Payment.Version}",
                CollectionRequestHash = view.HasDeliveryInvoice ? requestHash : null,
                Version = 1,
                CreatedAt = now,
                UpdatedAt = now
            };
            store.AddReceipt(receipt, new PaymentReceiptAllocation
            {
                Id = Guid.NewGuid(), PaymentReceiptId = receipt.Id, PaymentId = view.Payment.Id,
                Amount = data.ReceivedAmount, CreatedAt = now
            });
            var oldValues = new
            {
                view.Payment.Status,
                view.Payment.ConfirmedAmount,
                view.Payment.PaidDate,
                view.Payment.CollectionMethod,
                view.Payment.ConfirmedByUserId,
                view.Payment.ConfirmedAt,
                view.Payment.Version
            };
            view.Payment.ConfirmedAmount += data.ReceivedAmount;
            view.Payment.Status = view.Payment.ConfirmedAmount == view.Payment.AdjustedAmount
                ? PaymentStatuses.Paid : PaymentStatuses.PartiallyPaid;
            view.Payment.PaidDate = view.Payment.Status == PaymentStatuses.Paid
                ? DateOnly.FromDateTime(now.ToOffset(VietnamOffset).DateTime) : null;
            view.Payment.CollectionMethod = collectionMethod;
            view.Payment.OperationKey = operationKey;
            view.Payment.RequestHash = requestHash;
            view.Payment.ConfirmedByUserId = actorUserId;
            view.Payment.ConfirmedAt = now;
            view.Payment.Note = NormalizeNote(data.Note);
            view.Payment.Version++;
            view.Payment.UpdatedAt = now;
            store.AddAuditLog(new AuditLog
            {
                Id = Guid.NewGuid(),
                UserAccountId = actorUserId,
                EntityName = nameof(Payment),
                EntityId = view.Payment.Id,
                Action = "Collected",
                OldValues = JsonSerializer.Serialize(oldValues),
                NewValues = JsonSerializer.Serialize(new
                {
                    view.Payment.Status,
                    view.Payment.ConfirmedAmount,
                    view.Payment.PaidDate,
                    view.Payment.CollectionMethod,
                    view.Payment.ConfirmedByUserId,
                    view.Payment.ConfirmedAt,
                    view.Payment.Version
                }),
                Reason = view.Payment.Note,
                CreatedAt = now
            });
            await store.SaveChangesAsync(transactionCancellationToken);
            recorded = true;
        }, cancellationToken);

        store.ClearTracking();
        var committed = await store.FindByOrderAsync(orderId, false, cancellationToken)
            ?? throw PaymentOperationException.Conflict(
                "Payment was committed but could not be reloaded.");
        var result = ToResult(committed, Today());
        if (committed.Payment.Status == PaymentStatuses.Paid && completionService is not null)
        {
            var completion = await completionService.EvaluateAsync(orderId, actorUserId, cancellationToken);
            if (completion.Completed || completion.Block == OrderCompletionBlock.AlreadyCompleted)
                result = result with { OrderStatus = OrderStatuses.Completed };
        }
        if (recorded && committed.Payment.Status == PaymentStatuses.Paid && notifications is not null)
            await NotifyPaidAsync(committed, cancellationToken);
        return result;
    }

    /// <summary>
    /// F64: adjusts the payment obligation from an approved claim. If money has not been collected,
    /// the outstanding receivable is reduced. If the order was already paid, the same adjustment
    /// creates a refund obligation without rewriting the approved price snapshot.
    /// </summary>
    public async Task<PaymentResult> AdjustReceivableAsync(
        Guid orderId,
        AdjustReceivableData data,
        string operationKey,
        Guid actorUserId,
        string actorRole,
        CancellationToken cancellationToken,
        bool closedUndeliveredShipment = false)
    {
        operationKey = NormalizeOperationKey(operationKey);
        var reason = string.IsNullOrWhiteSpace(data.Reason)
            ? throw PaymentOperationException.Validation("Adjustment reason is required.")
            : data.Reason.Trim();
        if (reason.Length > 500)
            throw PaymentOperationException.Validation("Adjustment reason cannot exceed 500 characters.");
        if (data.Amount == 0 || decimal.Round(data.Amount, 2) != data.Amount)
            throw PaymentOperationException.Validation(
                "Adjustment amount must be a non-zero value with at most two decimal places.");
        var requestHash = Hash(orderId, data.Amount, "adjust", reason);

        var prior = await store.FindByOperationKeyAsync(operationKey, cancellationToken);
        if (prior is not null)
        {
            if (prior.Order.Id != orderId || prior.Payment.RequestHash != requestHash)
                throw PaymentOperationException.Conflict(
                    "Operation key was already used for a different adjustment request.");
            if (!await store.CanViewAsync(prior, actorUserId, actorRole, cancellationToken))
                throw PaymentOperationException.Forbidden("You cannot adjust this receivable.");
            return ToResult(prior, Today());
        }

        await store.ExecuteInTransactionAsync(async transactionCancellationToken =>
        {
            var view = await store.FindByOrderAsync(orderId, true, transactionCancellationToken)
                ?? throw PaymentOperationException.NotFound("Payment was not found.");
            if (!view.Payment.DeliveredDate.HasValue && !closedUndeliveredShipment)
                throw PaymentOperationException.Conflict(
                    "A payment obligation can only be adjusted after complete receipt.");
            if (view.Payment.Version != data.ExpectedVersion)
                throw PaymentOperationException.Conflict(
                    $"Payment version is {view.Payment.Version}; refresh and retry.");

            // Positive amount reduces the collectable base (approved claim); negative restores it.
            var adjusted = view.Payment.AdjustedAmount - data.Amount;
            if (adjusted < 0)
                throw PaymentOperationException.Conflict("Điều chỉnh không được vượt tổng nghĩa vụ thanh toán.");
            if (adjusted > view.Payment.Amount)
                throw PaymentOperationException.Conflict(
                    "Adjustment cannot restore the payment obligation above the approved final total.");
            if (view.Payment.Method == OrderPaymentMethods.Credit &&
                view.Payment.Status == PaymentStatuses.Paid && adjusted > view.Payment.ConfirmedAmount)
                throw PaymentOperationException.Conflict("Không thể mở lại dư nợ của đơn đã thanh toán đủ.");
            // Reducing below what was already collected is allowed: the excess becomes a refund
            // obligation (RefundDueAmount), handled by F101 — see F5 step 16. Not blocked here.

            var now = timeProvider.GetUtcNow();
            var oldValues = new { view.Payment.AdjustedAmount, view.Payment.Status, view.Payment.Version };
            view.Payment.AdjustedAmount = adjusted;
            // If the remaining collectable is fully covered by collections, the receivable is settled.
            if (view.Payment.Status != PaymentStatuses.Paid &&
                view.Payment.ConfirmedAmount >= adjusted && adjusted >= 0)
            {
                view.Payment.Status = PaymentStatuses.Paid;
                view.Payment.PaidDate ??= DateOnly.FromDateTime(now.ToOffset(VietnamOffset).DateTime);
            }
            // Nothing delivered and nothing collected: the obligation is void, not "paid".
            if (view.Order.Status == OrderStatuses.DeliveryRejected && adjusted == 0 && view.Payment.ConfirmedAmount == 0)
            {
                view.Payment.Status = PaymentStatuses.Cancelled;
                view.Payment.PaidDate = null;
            }
            if (view.Payment.ConfirmedAmount < adjusted)
            {
                if (view.Payment.Status != PaymentStatuses.PartiallyPaid)
                    view.Payment.Status = PaymentStatuses.Unpaid;
                view.Payment.PaidDate = null;
            }
            view.Payment.OperationKey = operationKey;
            view.Payment.RequestHash = requestHash;
            view.Payment.Note = reason;
            view.Payment.Version++;
            view.Payment.UpdatedAt = now;
            store.AddAuditLog(new AuditLog
            {
                Id = Guid.NewGuid(),
                UserAccountId = actorUserId,
                EntityName = nameof(Payment),
                EntityId = view.Payment.Id,
                Action = "ReceivableAdjusted",
                OldValues = JsonSerializer.Serialize(oldValues),
                NewValues = JsonSerializer.Serialize(new
                {
                    view.Payment.AdjustedAmount,
                    view.Payment.Status,
                    view.Payment.Version
                }),
                Reason = reason,
                CreatedAt = now
            });
            await store.SaveChangesAsync(transactionCancellationToken);
            if (loyalty is not null)
                await loyalty.AdjustAsync(orderId, adjusted, reason, actorUserId, transactionCancellationToken);
        }, cancellationToken);

        store.ClearTracking();
        var committed = await store.FindByOrderAsync(orderId, false, cancellationToken)
            ?? throw PaymentOperationException.Conflict(
                "Payment was committed but could not be reloaded.");
        if (committed.Payment.Status == PaymentStatuses.Paid && completionService is not null)
            await completionService.EvaluateAsync(orderId, actorUserId, cancellationToken);
        return ToResult(committed, Today());
    }

    public async Task<PaymentResult> SwitchToCreditAsync(
        Guid orderId, int expectedVersion, Guid actorUserId, string actorRole,
        CancellationToken cancellationToken)
    {
        await store.ExecuteInTransactionAsync(async token =>
        {
            var view = await store.FindByOrderAsync(orderId, true, token)
                ?? throw PaymentOperationException.NotFound("Không tìm thấy thanh toán.");
            if (!await store.CanViewAsync(view, actorUserId, actorRole, token))
                throw PaymentOperationException.Forbidden("Bạn không có quyền với đơn hàng này.");
            if (view.Payment.Method == OrderPaymentMethods.Credit &&
                view.Order.PaymentMethod == OrderPaymentMethods.Credit)
            {
                if ((view.Order.Status is OrderStatuses.Quoted or OrderStatuses.PaymentPending) && purchaseOrderGateService is not null)
                    await purchaseOrderGateService.TryCreateAsync(orderId, token);
                return;
            }
            if (view.Order.Status != OrderStatuses.PaymentPending ||
                view.Payment.Method != OrderPaymentMethods.Prepaid ||
                view.Payment.Status != PaymentStatuses.Unpaid ||
                view.Payment.ConfirmedAmount != 0)
                throw PaymentOperationException.Conflict("Chỉ đơn trả trước đang chờ và chưa thu tiền mới được đổi.");
            if (view.Payment.Version != expectedVersion)
                throw PaymentOperationException.Conflict("Thanh toán đã thay đổi. Hãy tải lại đơn.");
            if (view.Retailer.CreditTermDays is not (7 or 14 or 30))
                throw PaymentOperationException.Conflict("Cửa hàng chưa được duyệt kỳ hạn công nợ.");
            if (creditPolicy is not null)
                await creditPolicy.EnsureEligibleAsync(view.Retailer, view.Payment.AdjustedAmount, token);
            var closedCheckout = await CloseUnpaidPrepaidCheckoutAsync(view.Payment, token);
            var now = timeProvider.GetUtcNow();
            view.Payment.Method = OrderPaymentMethods.Credit;
            if (closedCheckout is not null)
                view.Payment.PayOsLinkStatus = closedCheckout;
            view.Payment.Version++;
            view.Payment.UpdatedAt = now;
            view.Order.PaymentMethod = OrderPaymentMethods.Credit;
            view.Order.CreditTermDays = view.Retailer.CreditTermDays;
            view.Order.Version++;
            view.Order.UpdatedAt = now;
            store.AddAuditLog(new AuditLog
            {
                Id = Guid.NewGuid(), UserAccountId = actorUserId,
                EntityName = nameof(Payment), EntityId = view.Payment.Id,
                Action = "PaymentMethodChangedToCredit",
                OldValues = JsonSerializer.Serialize(new { Method = OrderPaymentMethods.Prepaid }),
                NewValues = JsonSerializer.Serialize(new {
                    view.Payment.Method, view.Order.CreditTermDays, view.Payment.Version, view.Payment.PayOsLinkStatus
                }),
                Reason = "Retailer chuyển từ trả trước chưa thu tiền sang công nợ được duyệt.",
                CreatedAt = now
            });
            await store.SaveChangesAsync(token);
            if (purchaseOrderGateService is not null)
                await purchaseOrderGateService.TryCreateAsync(orderId, token);
        }, cancellationToken);
        store.ClearTracking();
        return await GetByOrderAsync(orderId, actorUserId, actorRole, cancellationToken);
    }

    private async Task<string?> CloseUnpaidPrepaidCheckoutAsync(Payment payment, CancellationToken ct)
    {
        if (payment.PayOsOrderCode is null && payment.PayOsPaymentLinkId is null)
            return null;
        if (payment.PayOsOrderCode is not { } orderCode || string.IsNullOrWhiteSpace(payment.PayOsPaymentLinkId))
            throw PaymentOperationException.Conflict("Không thể xác minh mã QR PayOS của đơn này.");

        var current = await payOsGateway.GetPaymentLinkStatusAsync(orderCode, ct);
        var status = UnpaidCheckoutStatus(payment, current);
        if (status is "CANCELLED" or "EXPIRED") return status;
        if (status != "PENDING")
            throw PaymentOperationException.Conflict("Giao dịch PayOS đang được xử lý. Hãy kiểm tra lại sau.");

        PayOsPaymentLinkStatus closed;
        try
        {
            closed = await payOsGateway.CancelPaymentLinkAsync(orderCode, "Retailer switched to credit", ct);
        }
        catch (PaymentOperationException)
        {
            // A lost response or a payment made during cancellation may have changed the link.
            closed = await payOsGateway.GetPaymentLinkStatusAsync(orderCode, ct);
            if (UnpaidCheckoutStatus(payment, closed) == "PENDING") throw;
        }
        status = UnpaidCheckoutStatus(payment, closed);
        return status is "CANCELLED" or "EXPIRED" ? status
            : throw PaymentOperationException.Conflict("Chưa xác nhận được mã QR đã đóng. Hãy thử lại.");
    }

    private static string UnpaidCheckoutStatus(Payment payment, PayOsPaymentLinkStatus link)
    {
        if (link.OrderCode != payment.PayOsOrderCode || link.PaymentLinkId != payment.PayOsPaymentLinkId)
            throw PaymentOperationException.Gateway("payOS returned a different payment link.");
        var status = link.Status.ToUpperInvariant();
        if (status == "PAID" || link.AmountPaid > 0 || link.Transactions?.Any(transfer => transfer.Amount > 0) == true)
            throw PaymentOperationException.Conflict("PayOS đã ghi nhận tiền cho đơn này. Không thể chuyển sang công nợ.");
        return status;
    }

    public async Task<PayOsCheckoutResult> CreatePayOsCheckoutAsync(
        Guid orderId,
        CreatePayOsCheckoutData data,
        Guid actorUserId,
        string actorRole,
        CancellationToken cancellationToken)
    {
        var view = await store.FindByOrderAsync(orderId, false, cancellationToken)
            ?? throw PaymentOperationException.NotFound("Payment was not found.");
        if (!await store.CanViewAsync(view, actorUserId, actorRole, cancellationToken))
            throw PaymentOperationException.Forbidden("You cannot create a checkout for this payment.");
        if (view.Payment.Method != OrderPaymentMethods.Prepaid)
            throw PaymentOperationException.Conflict("Only a prepaid order can use payOS checkout.");
        if (view.Payment.Status == PaymentStatuses.Paid)
            throw PaymentOperationException.Conflict("Payment was already collected in full.");
        if (view.Payment.Status == PaymentStatuses.Cancelled)
            throw PaymentOperationException.Conflict("Payment deadline has passed and the order was cancelled.");
        // A cancelled/expired link cannot be reopened, so it is replaced; a live one is reused.
        var replacedLinkId = IsClosedPayOsLink(view.Payment) ? view.Payment.PayOsPaymentLinkId : null;
        if (view.Payment.PayOsPaymentLinkId is not null && replacedLinkId is null)
            return ToCheckoutResult(view.Payment);
        ValidatePayOsEligible(view, data.ExpectedVersion);

        // PayOS rejects a reused orderCode, so a replacement link needs a fresh one.
        var orderCode = CreatePayOsOrderCode(replacedLinkId is null ? view.Payment.Id : Guid.NewGuid());
        var link = await payOsGateway.CreatePaymentLinkAsync(new(
            orderCode,
            ToPayOsAmount(view.Payment.Amount - view.Payment.ConfirmedAmount),
            $"FSCM {view.Order.OrderCode}",
            view.Order.RetailerNameSnapshot,
            await PayOsLinkLifetime.ExpiredAtAsync(linkLifetime, timeProvider, cancellationToken)), cancellationToken);
        if (link.OrderCode != orderCode ||
            link.Amount != ToPayOsAmount(view.Payment.Amount - view.Payment.ConfirmedAmount) ||
            string.IsNullOrWhiteSpace(link.PaymentLinkId) || string.IsNullOrWhiteSpace(link.CheckoutUrl))
            throw PaymentOperationException.Gateway("payOS returned an inconsistent payment link.");

        await store.ExecuteInTransactionAsync(async transactionCancellationToken =>
        {
            var current = await store.FindByOrderAsync(orderId, true, transactionCancellationToken)
                ?? throw PaymentOperationException.NotFound("Payment was not found.");
            if (current.Payment.PayOsPaymentLinkId is not null &&
                !(replacedLinkId is not null && current.Payment.PayOsPaymentLinkId == replacedLinkId &&
                  IsClosedPayOsLink(current.Payment)))
                return;
            ValidatePayOsEligible(current, data.ExpectedVersion);

            var now = timeProvider.GetUtcNow();
            store.AddPrepaidPayOsCheckout(new PrepaidPayOsCheckout
            {
                PaymentId = current.Payment.Id,
                OrderCode = link.OrderCode,
                PaymentLinkId = link.PaymentLinkId
            });
            current.Payment.PayOsOrderCode = link.OrderCode;
            current.Payment.PayOsPaymentLinkId = link.PaymentLinkId;
            current.Payment.PayOsCheckoutUrl = link.CheckoutUrl;
            current.Payment.PayOsQrCode = link.QrCode;
            current.Payment.PayOsLinkStatus = link.Status;
            current.Payment.PayOsExpiredAt = link.ExpiredAt;
            current.Payment.Version++;
            current.Payment.UpdatedAt = now;
            store.AddAuditLog(new AuditLog
            {
                Id = Guid.NewGuid(),
                UserAccountId = actorUserId,
                EntityName = nameof(Payment),
                EntityId = current.Payment.Id,
                Action = "PayOsCheckoutCreated",
                NewValues = JsonSerializer.Serialize(new
                {
                    current.Payment.PayOsOrderCode,
                    current.Payment.PayOsPaymentLinkId,
                    current.Payment.PayOsLinkStatus,
                    current.Payment.Version,
                    ReplacedPaymentLinkId = replacedLinkId
                }),
                Reason = "Tạo link thanh toán payOS cho công nợ",
                CreatedAt = now
            });
            await store.SaveChangesAsync(transactionCancellationToken);
        }, cancellationToken);

        store.ClearTracking();
        return ToCheckoutResult((await store.FindByOrderAsync(orderId, false, cancellationToken)
            ?? throw PaymentOperationException.Conflict(
                "payOS checkout was committed but could not be reloaded.")).Payment);
    }

    public async Task<PayOsWebhookResult> HandlePayOsWebhookAsync(
        PayOsWebhookEnvelope webhook,
        CancellationToken cancellationToken)
    {
        var verified = await payOsGateway.VerifyWebhookAsync(webhook, cancellationToken);
        if (debtPayOsService is not null &&
            await debtPayOsService.FindByPayOsOrderCodeAsync(verified.Data.OrderCode, cancellationToken) is not null)
            return await debtPayOsService.HandleVerifiedWebhookAsync(verified, cancellationToken);
        return await HandleVerifiedPrepaidPayOsWebhookAsync(verified, cancellationToken);
    }

    public Task<IReadOnlyCollection<PayOsReconciliationResult>> ListPayOsReconciliationsAsync(
        CancellationToken cancellationToken) => store.ListPayOsReconciliationsAsync(cancellationToken);

    public async Task ResolvePayOsReconciliationAsync(
        string reference, string note, string evidenceReference, Guid actorUserId,
        CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(reference) || reference.Length > 74)
            throw PaymentOperationException.Validation("Mã giao dịch payOS không hợp lệ.");
        note = NormalizeNote(note)
            ?? throw PaymentOperationException.Validation("Nhập kết quả đối soát.");
        evidenceReference = NormalizeNote(evidenceReference)
            ?? throw PaymentOperationException.Validation("Nhập mã hoặc liên kết chứng từ.");
        if (note.Length > 500 || evidenceReference.Length > 500)
            throw PaymentOperationException.Validation("Kết quả và chứng từ tối đa 500 ký tự mỗi mục.");

        await store.ExecuteInTransactionAsync(async token =>
        {
            var transfer = await store.FindPrepaidPayOsTransferAsync(reference, true, token);
            if (transfer?.ExceptionReason is null)
                throw PaymentOperationException.NotFound("Không tìm thấy giao dịch cần đối soát.");
            if (transfer.ResolvedAt is not null)
            {
                if (transfer.ResolutionNote == note && transfer.EvidenceReference == evidenceReference)
                    return;
                throw PaymentOperationException.Conflict("Giao dịch này đã được đối soát.");
            }

            var now = timeProvider.GetUtcNow();
            transfer.ResolvedAt = now;
            transfer.ResolvedByUserId = actorUserId;
            transfer.ResolutionNote = note;
            transfer.EvidenceReference = evidenceReference;
            store.AddAuditLog(new AuditLog
            {
                Id = Guid.NewGuid(), UserAccountId = actorUserId, EntityName = nameof(Payment),
                EntityId = transfer.PaymentId, Action = "PayOsTransferReconciled",
                NewValues = JsonSerializer.Serialize(new { transfer.Reference, transfer.EvidenceReference }),
                Reason = note, CreatedAt = now
            });
            await store.SaveChangesAsync(token);
        }, cancellationToken);
    }

    private async Task<PayOsWebhookResult> HandleVerifiedPrepaidPayOsWebhookAsync(
        PayOsVerifiedWebhook verified,
        CancellationToken cancellationToken)
    {
        if (!verified.Success || verified.Code != "00" || verified.Data.Code != "00")
            return new(false, "Webhook was verified but does not represent a successful payment.", null);

        var data = verified.Data;
        ValidatePayOsTransfer(data);
        PayOsWebhookResult? result = null;
        Guid? paidOrderId = null;
        async Task ProcessAsync(CancellationToken transactionCancellationToken)
        {
            paidOrderId = null;
            var current = await store.FindByPayOsOrderCodeAsync(
                data.OrderCode, true, transactionCancellationToken)
                ?? await store.FindByPayOsLinkIdAsync(data.PaymentLinkId, transactionCancellationToken);
            if (current is null)
            {
                result = new(false, "Webhook was verified but does not match an FSCM payment.", null);
                return;
            }

            var prior = await store.FindPrepaidPayOsTransferAsync(data.Reference, false, transactionCancellationToken);
            if (prior is not null)
            {
                if (prior.PaymentId != current.Payment.Id || prior.OrderCode != data.OrderCode ||
                    prior.PaymentLinkId != data.PaymentLinkId || prior.Amount != data.Amount ||
                    !string.Equals(prior.Currency, data.Currency, StringComparison.OrdinalIgnoreCase))
                    throw PaymentOperationException.Validation("payOS transaction reference has inconsistent details.");
                if (prior.ExceptionReason is null) paidOrderId = current.Order.Id;
                result = new(true, "Payment webhook was already processed.", current.Payment.Id);
                return;
            }

            var webhookHash = HashPayOsWebhook(data);
            var matchesCurrent = current.Payment.PayOsOrderCode == data.OrderCode &&
                current.Payment.PayOsPaymentLinkId == data.PaymentLinkId;
            var alreadyApplied = matchesCurrent &&
                current.Payment.CollectionMethod == PaymentCollectionMethods.BankTransfer &&
                DataMatchesPreviouslyAppliedTransfer(current.Payment, data, webhookHash);
            var exceptionReason = alreadyApplied ? null : PayOsExceptionReason(current, data, matchesCurrent);
            var now = timeProvider.GetUtcNow();
            var paidAt = ParsePayOsTransactionTime(data.TransactionDateTime, now).ToUniversalTime();
            store.AddPrepaidPayOsTransfer(new PrepaidPayOsTransfer
            {
                Reference = data.Reference,
                PaymentId = current.Payment.Id,
                OrderCode = data.OrderCode,
                PaymentLinkId = data.PaymentLinkId,
                Amount = data.Amount,
                Currency = data.Currency.ToUpperInvariant(),
                TransferredAt = paidAt,
                RecordedAt = now,
                ExceptionReason = exceptionReason
            });
            if (exceptionReason is not null || alreadyApplied)
            {
                if (alreadyApplied)
                {
                    if (current.Payment.PayOsReference != data.Reference)
                    {
                        current.Payment.PayOsReference = data.Reference;
                        current.Payment.PayOsWebhookHash = webhookHash;
                        current.Payment.Version++;
                        current.Payment.UpdatedAt = now;
                    }
                    if (current.Payment.Status == PaymentStatuses.Paid)
                        paidOrderId = current.Order.Id;
                }
                await store.SaveChangesAsync(transactionCancellationToken);
                result = new(true, exceptionReason is not null
                    ? "Payment transfer was recorded for Finance reconciliation."
                    : "Payment webhook was already processed.", current.Payment.Id);
                return;
            }

            var oldValues = new
            {
                current.Payment.Status,
                current.Payment.ConfirmedAmount,
                current.Payment.CollectionMethod,
                current.Payment.Version
            };
            current.Payment.Status = PaymentStatuses.Paid;
            current.Payment.ConfirmedAmount += data.Amount;
            current.Payment.PaidDate = DateOnly.FromDateTime(paidAt.ToOffset(VietnamOffset).DateTime);
            current.Payment.CollectionMethod = PaymentCollectionMethods.BankTransfer;
            current.Payment.OperationKey = $"payos:{data.Reference}";
            current.Payment.RequestHash = webhookHash;
            current.Payment.PayOsLinkStatus = "PAID";
            current.Payment.PayOsReference = data.Reference;
            current.Payment.PayOsWebhookHash = webhookHash;
            current.Payment.ConfirmedByUserId = null;
            current.Payment.ConfirmedAt = paidAt;
            current.Payment.Note = "payOS xác nhận đã nhận đủ tiền";
            current.Payment.Version++;
            current.Payment.UpdatedAt = now;
            store.AddAuditLog(new AuditLog
            {
                Id = Guid.NewGuid(),
                EntityName = nameof(Payment),
                EntityId = current.Payment.Id,
                Action = "PayOsPaymentConfirmed",
                OldValues = JsonSerializer.Serialize(oldValues),
                NewValues = JsonSerializer.Serialize(new
                {
                    current.Payment.Status,
                    current.Payment.ConfirmedAmount,
                    current.Payment.CollectionMethod,
                    current.Payment.PayOsOrderCode,
                    current.Payment.PayOsPaymentLinkId,
                    current.Payment.PayOsReference,
                    current.Payment.PaidDate,
                    current.Payment.ConfirmedAt,
                    current.Payment.Version
                }),
                Reason = current.Payment.Note,
                CreatedAt = now
            });
            await store.SaveChangesAsync(transactionCancellationToken);
            paidOrderId = current.Order.Id;
            result = new(true, "Payment was confirmed by payOS.", current.Payment.Id);
        }

        try
        {
            await store.ExecuteInTransactionAsync(ProcessAsync, cancellationToken);
        }
        catch (PaymentOperationException exception) when (exception.Code == "conflict")
        {
            // A concurrent replay, cancellation or checkout replacement may have committed first.
            await store.ExecuteInTransactionAsync(ProcessAsync, cancellationToken);
        }
        if (paidOrderId.HasValue && allocationRecovery is not null)
            await allocationRecovery.SettleCollectedSurplusAsync(paidOrderId.Value, cancellationToken);
        if (paidOrderId.HasValue && purchaseOrderGateService is not null)
            await purchaseOrderGateService.TryCreateAsync(paidOrderId.Value, cancellationToken);
        if (paidOrderId.HasValue && notifications is not null)
        {
            var paid = await store.FindByOrderAsync(paidOrderId.Value, false, cancellationToken);
            if (paid?.Payment.Status == PaymentStatuses.Paid) await NotifyPaidAsync(paid, cancellationToken);
        }
        return result ?? throw PaymentOperationException.Conflict("Payment webhook could not be processed.");
    }

    private async Task ReconcilePrepaidPayOsCheckoutAsync(
        PaymentView view,
        CancellationToken cancellationToken)
    {
        PayOsPaymentLinkStatus link;
        try
        {
            link = await payOsGateway.GetPaymentLinkStatusAsync(
                view.Payment.PayOsOrderCode!.Value, cancellationToken);
        }
        catch (PaymentOperationException)
        {
            // The verified webhook remains authoritative. A temporary PayOS outage must not
            // prevent the mobile client from reading the order; its next poll retries.
            return;
        }

        if (link.OrderCode != view.Payment.PayOsOrderCode ||
            !string.Equals(link.PaymentLinkId, view.Payment.PayOsPaymentLinkId,
                StringComparison.Ordinal))
            throw PaymentOperationException.Gateway("payOS returned a different payment link.");

        var status = link.Status.ToUpperInvariant();
        if (status == "PAID")
        {
            foreach (var transaction in link.Transactions ?? [])
            {
                await HandleVerifiedPrepaidPayOsWebhookAsync(new PayOsVerifiedWebhook(
                    "00", true,
                    new PayOsWebhookPayload(
                        link.OrderCode,
                        transaction.Amount,
                        $"FSCM {view.Order.OrderCode}",
                        string.Empty,
                        transaction.Reference,
                        transaction.TransactionDateTime,
                        "VND",
                        link.PaymentLinkId,
                        "00",
                        "paid",
                        null, null, null, null, null, null)), cancellationToken);
            }
            return;
        }

        if (status is not ("CANCELLED" or "EXPIRED") ||
            string.Equals(view.Payment.PayOsLinkStatus, status, StringComparison.OrdinalIgnoreCase))
            return;

        await store.ExecuteInTransactionAsync(async token =>
        {
            var current = await store.FindByOrderAsync(view.Order.Id, true, token);
            if (current is null || current.Payment.Status == PaymentStatuses.Paid ||
                current.Payment.PayOsOrderCode != link.OrderCode ||
                !string.Equals(current.Payment.PayOsPaymentLinkId, link.PaymentLinkId,
                    StringComparison.Ordinal))
                return;
            current.Payment.PayOsLinkStatus = status;
            current.Payment.PayOsExpiredAt = link.ExpiredAt ?? current.Payment.PayOsExpiredAt;
            current.Payment.Version++;
            current.Payment.UpdatedAt = timeProvider.GetUtcNow();
            store.AddAuditLog(new AuditLog
            {
                Id = Guid.NewGuid(),
                EntityName = nameof(Payment),
                EntityId = current.Payment.Id,
                Action = $"PayOsCheckout{status}",
                NewValues = JsonSerializer.Serialize(new { current.Payment.PayOsLinkStatus }),
                Reason = "Đồng bộ trạng thái link thanh toán PayOS trả trước",
                CreatedAt = current.Payment.UpdatedAt
            });
            await store.SaveChangesAsync(token);
        }, cancellationToken);
    }

    private Task NotifyPaidAsync(PaymentView view, CancellationToken cancellationToken) =>
        notifications!.PublishRetailerAsync(view.Order.Id, "PaymentConfirmed",
            "Đã xác nhận thanh toán",
            view.Payment.Method == OrderPaymentMethods.Prepaid
                ? $"Đơn {view.Order.OrderCode} đã thanh toán đủ và được chuyển thành PO để soạn hàng."
                : $"Công nợ đơn {view.Order.OrderCode} đã được thu đủ.",
            view.Payment.Id, $"/retailer/orders/{view.Order.Id}", cancellationToken);

    private DateOnly Today() =>
        DateOnly.FromDateTime(timeProvider.GetUtcNow().ToOffset(VietnamOffset).DateTime);

    private static PaymentResult ToResult(PaymentView view, DateOnly today)
    {
        var overdue = view.Payment.Status is not (PaymentStatuses.Paid or PaymentStatuses.Cancelled) &&
                      view.Payment.DueDate.HasValue && today > view.Payment.DueDate.Value;
        var effectiveStatus = overdue ? PaymentStatuses.Overdue : view.Payment.Status;
        var daysOverdue = overdue ? today.DayNumber - view.Payment.DueDate!.Value.DayNumber : 0;
        return new(
            view.Payment.Id, view.Order.Id, view.Order.OrderCode, view.Retailer.Id,
            view.Order.RetailerCodeSnapshot, view.Order.RetailerNameSnapshot,
            view.Order.CreatedByUserId, view.Payment.Method, effectiveStatus,
            view.Payment.Amount, view.Payment.AdjustedAmount, view.Payment.ConfirmedAmount,
            Math.Max(0, view.Payment.AdjustedAmount - view.Payment.ConfirmedAmount),
            view.PendingRefundAmount, view.RefundedAmount,
            Math.Max(0, view.Payment.ConfirmedAmount - view.Payment.AdjustedAmount - view.RefundedAmount),
            view.Order.CreditTermDays, view.Payment.FinalApprovedAt,
            view.Payment.FinalApprovalReference, view.Payment.DeliveredDate,
            view.Payment.DueDate, daysOverdue, view.Payment.PaidDate,
            view.Payment.CollectionMethod, view.Payment.PayOsOrderCode,
            view.Payment.PayOsPaymentLinkId, view.Payment.PayOsCheckoutUrl,
            view.Payment.PayOsQrCode, view.Payment.PayOsLinkStatus, view.Payment.PayOsExpiredAt,
            view.Payment.PayOsReference,
            view.Payment.ConfirmedByUserId,
            view.Payment.ConfirmedAt, view.Payment.Note, view.Payment.Version,
            view.Payment.CreatedAt, view.Payment.UpdatedAt, view.Order.Status)
        { InvoiceCode = view.InvoiceCode };
    }

    private static string? NormalizeStatus(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return null;
        value = value.Trim();
        if (value is PaymentStatuses.Unpaid or PaymentStatuses.PartiallyPaid or PaymentStatuses.Paid or PaymentStatuses.Overdue or PaymentStatuses.Cancelled) return value;
        throw PaymentOperationException.Validation("Payment status filter is invalid.");
    }

    private static string NormalizeCollectionMethod(string value) => value?.Trim() switch
    {
        PaymentCollectionMethods.BankTransfer => PaymentCollectionMethods.BankTransfer,
        _ => throw PaymentOperationException.Validation(
            "Collection method must be BankTransfer.")
    };

    private static string NormalizeOperationKey(string value)
    {
        if (string.IsNullOrWhiteSpace(value))
            throw PaymentOperationException.Validation("Idempotency-Key header is required.");
        value = value.Trim();
        if (value.Length > 80)
            throw PaymentOperationException.Validation("Idempotency-Key cannot exceed 80 characters.");
        return value;
    }

    private static void ValidateNote(string? note)
    {
        if (note?.Trim().Length > 500)
            throw PaymentOperationException.Validation("Note cannot exceed 500 characters.");
    }

    private static string? NormalizeNote(string? note) =>
        string.IsNullOrWhiteSpace(note) ? null : note.Trim();

    private static string Hash(Guid orderId, decimal amount, string method, string? note)
    {
        var canonical = $"{orderId:N}|{amount:0.00}|{method}|{note}";
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(canonical))).ToLowerInvariant();
    }

    private static void ValidatePayOsEligible(PaymentView view, int expectedVersion)
    {
        if (view.Payment.Method != OrderPaymentMethods.Prepaid)
            throw PaymentOperationException.Conflict("Only a prepaid order can use payOS checkout.");
        if (view.Payment.FinalApprovedAt == default || string.IsNullOrWhiteSpace(view.Payment.FinalApprovalReference))
            throw PaymentOperationException.Conflict(
                "PayOS checkout requires a final allocation approval snapshot.");
        if (view.Payment.Status == PaymentStatuses.Paid)
            throw PaymentOperationException.Conflict("Payment was already collected in full.");
        if (view.Payment.Status == PaymentStatuses.Cancelled)
            throw PaymentOperationException.Conflict("Payment deadline has passed and the order was cancelled.");
        if (view.Payment.ConfirmedAmount != 0)
            throw PaymentOperationException.Conflict(
                "PayOS checkout requires the full final approved amount to remain outstanding.");
        if (view.Payment.Version != expectedVersion)
            throw PaymentOperationException.Conflict(
                $"Payment version is {view.Payment.Version}; refresh and retry.");
    }

    private static PayOsCheckoutResult ToCheckoutResult(Payment payment)
    {
        if (payment.PayOsOrderCode is null || payment.PayOsPaymentLinkId is null ||
            payment.PayOsCheckoutUrl is null || payment.PayOsQrCode is null ||
            payment.PayOsLinkStatus is null)
            throw PaymentOperationException.Conflict("Payment does not have a complete payOS checkout.");
        return new(payment.Id, payment.SalesOrderId, payment.PayOsOrderCode.Value,
            payment.Amount, payment.PayOsPaymentLinkId, payment.PayOsCheckoutUrl,
            payment.PayOsQrCode, payment.PayOsLinkStatus, payment.PayOsExpiredAt, payment.Version);
    }

    private static bool IsClosedPayOsLink(Payment payment) =>
        payment.PayOsPaymentLinkId is not null &&
        payment.PayOsLinkStatus?.ToUpperInvariant() is "CANCELLED" or "EXPIRED";

    private static long CreatePayOsOrderCode(Guid paymentId)
    {
        var value = Convert.ToInt64(paymentId.ToString("N")[..13], 16);
        return value == 0 ? 1 : value;
    }

    private static long ToPayOsAmount(decimal amount)
    {
        if (amount <= 0 || amount != decimal.Truncate(amount) || amount > long.MaxValue)
            throw PaymentOperationException.Validation("payOS requires a positive whole-number VND amount.");
        return decimal.ToInt64(amount);
    }

    private static void ValidatePayOsTransfer(PayOsWebhookPayload data)
    {
        if (string.IsNullOrWhiteSpace(data.Reference) || data.Reference.Length > 74)
            throw PaymentOperationException.Validation("payOS transaction reference is invalid.");
        if (string.IsNullOrWhiteSpace(data.PaymentLinkId) || data.PaymentLinkId.Length > 100 ||
            data.Amount <= 0 || string.IsNullOrWhiteSpace(data.Currency) || data.Currency.Length != 3)
            throw PaymentOperationException.Validation("payOS transaction details are invalid.");
    }

    private static bool DataMatchesPreviouslyAppliedTransfer(
        Payment payment, PayOsWebhookPayload data, string webhookHash) =>
        (payment.PayOsReference == data.Reference && payment.PayOsWebhookHash == webhookHash) ||
        // Earlier status polling used a synthetic reference for the same full transfer.
        (payment.PayOsReference == $"PAYOS-STATUS-{data.OrderCode}" &&
         payment.ConfirmedAmount == data.Amount && string.Equals(data.Currency, "VND", StringComparison.OrdinalIgnoreCase));

    private static string? PayOsExceptionReason(PaymentView view, PayOsWebhookPayload data, bool matchesCurrent)
    {
        if (view.Payment.Status == PaymentStatuses.Cancelled ||
            view.Order.Status is OrderStatuses.Withdrawn or OrderStatuses.QuoteRejected or OrderStatuses.QuoteExpired)
            return "OrderCancelled";
        if (!matchesCurrent || view.Payment.Method != OrderPaymentMethods.Prepaid)
            return "CheckoutMismatch";
        if (view.Payment.Status == PaymentStatuses.Paid)
            return "AlreadyPaid";
        if (data.Amount != view.Payment.Amount || view.Payment.ConfirmedAmount != 0 ||
            !string.Equals(data.Currency, "VND", StringComparison.OrdinalIgnoreCase))
            return "AmountOrCurrencyMismatch";
        return null;
    }

    private static DateTimeOffset ParsePayOsTransactionTime(string value, DateTimeOffset fallback)
    {
        if (DateTime.TryParseExact(value, "yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture,
                DateTimeStyles.None, out var local))
            return new DateTimeOffset(DateTime.SpecifyKind(local, DateTimeKind.Unspecified), VietnamOffset);
        return fallback;
    }

    private static string HashPayOsWebhook(PayOsWebhookPayload data)
    {
        var canonical = $"{data.OrderCode}|{data.Amount}|{data.PaymentLinkId}|{data.Reference}";
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(canonical))).ToLowerInvariant();
    }

    private static void ValidateAmount(decimal amount)
    {
        if (amount <= 0 || decimal.Round(amount, 2) != amount)
            throw PaymentOperationException.Validation(
                "Payment amount must be positive and have at most two decimal places.");
    }
}

