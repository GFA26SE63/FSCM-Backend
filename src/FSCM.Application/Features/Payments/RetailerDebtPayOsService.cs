using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using FSCM.Application.Features.Orders;
using FSCM.Domain.Authorization;
using FSCM.Domain.Entities;

namespace FSCM.Application.Features.Payments;

public sealed class RetailerDebtPayOsService(
    IRetailerDebtPayOsStore store,
    IPayOsGateway payOsGateway,
    TimeProvider timeProvider,
    OrderCompletionService? completionService = null,
    IPayOsLinkLifetimeSource? linkLifetime = null)
{
    private static readonly TimeSpan VietnamOffset = TimeSpan.FromHours(7);

    public async Task<RetailerDebtPayOsCheckoutResult> CreateAsync(
        CreateRetailerDebtPayOsCheckoutData data,
        string operationKey,
        Guid retailerUserId,
        string actorRole,
        CancellationToken cancellationToken)
    {
        operationKey = NormalizeKey(operationKey);
        var mode = NormalizeMode(data.Mode);
        var ids = NormalizeIds(mode, data.PaymentIds);
        var requestHash = HashRequest(mode, ids);
        var retailer = await (actorRole == SystemRoles.Admin
                ? data.RetailerId is { } retailerId
                    ? store.FindRetailerByIdAsync(retailerId, cancellationToken)
                    : Task.FromResult<Retailer?>(null)
                : store.FindRetailerByUserAsync(retailerUserId, cancellationToken))
            ?? throw PaymentOperationException.Forbidden(
                actorRole == SystemRoles.Admin
                    ? "Admin must select a retailer for this debt checkout."
                    : "Retailer account was not found for the signed-in user.");
        var replay = await store.FindByOperationKeyAsync(operationKey, false, cancellationToken);
        if (replay is not null)
        {
            if (replay.Checkout.RetailerId != retailer.Id)
                throw PaymentOperationException.Forbidden("Debt checkout belongs to another retailer.");
            if (replay.Checkout.RequestHash != requestHash)
                throw PaymentOperationException.Conflict("Idempotency key was already used for another debt checkout request.");
            EnsurePendingCheckoutMayBeOpened(replay);
            return ToResult(replay);
        }

        var pending = await store.ListPendingForPaymentsAsync(
            retailer.Id, mode == RetailerDebtCheckoutModes.All ? null : ids, cancellationToken);
        foreach (var checkout in pending)
            await ReconcilePendingCheckoutAsync(checkout, cancellationToken);
        var reusable = await ListReusablePendingAsync(pending, cancellationToken);
        if (mode == RetailerDebtCheckoutModes.Selected &&
            reusable.FirstOrDefault(x => x.Allocations.Select(a => a.PaymentId).ToHashSet().SetEquals(ids))
                is { } sameSelection)
            return ToResult(sameSelection);
        var candidates = await store.ListCollectibleForUpdateAsync(
            retailer.Id, mode == RetailerDebtCheckoutModes.All ? null : ids, cancellationToken);
        if (mode == RetailerDebtCheckoutModes.Selected && candidates.Any(item => item.HasOpenDispute))
            throw PaymentOperationException.PendingComplaint();
        var selected = candidates.Where(item => !item.HasOpenDispute).ToArray();
        if (mode == RetailerDebtCheckoutModes.Selected && selected.Length != ids.Length)
            throw PaymentOperationException.Conflict("Khoản công nợ đã chọn chưa thể thu hoặc đang có giao dịch PayOS chờ xử lý.");
        if (selected.Length == 0)
        {
            // All remaining debt is already held by one open link: reopen it instead of failing.
            if (mode == RetailerDebtCheckoutModes.All && reusable.Count == 1)
                return ToResult(reusable[0]);
            if (candidates.Any(item => item.HasOpenDispute))
                throw PaymentOperationException.PendingComplaint();
            throw PaymentOperationException.Conflict("There is no collectible receivable to pay.");
        }
        var snapshots = selected.Select(x => new
        {
            View = x,
            Amount = x.Payment.AdjustedAmount - x.Payment.ConfirmedAmount
        }).OrderBy(x => x.View.Order.OrderCode, StringComparer.Ordinal).ToArray();
        if (snapshots.Any(x => x.Amount <= 0))
            throw PaymentOperationException.Conflict("A selected receivable no longer has a collectible balance.");
        foreach (var snapshot in snapshots)
            DeliveryOrderSettlement.RequireFull(snapshot.View.Order, snapshot.View.Payment, snapshot.Amount, snapshot.View.HasOpenDispute ? 1m : 0m);
        var total = snapshots.Sum(x => x.Amount);
        var payOsOrderCode = CreatePayOsOrderCode(Guid.NewGuid());
        var link = await payOsGateway.CreatePaymentLinkAsync(new(
            payOsOrderCode, ToPayOsAmount(total),
            CreatePayOsDescription(snapshots.Select(x => x.View.Order.OrderCode)), retailer.Name,
            await PayOsLinkLifetime.ExpiredAtAsync(linkLifetime, timeProvider, cancellationToken)), cancellationToken);
        if (link.OrderCode != payOsOrderCode || link.Amount != ToPayOsAmount(total) ||
            string.IsNullOrWhiteSpace(link.PaymentLinkId) || string.IsNullOrWhiteSpace(link.CheckoutUrl))
            throw PaymentOperationException.Gateway("payOS returned an inconsistent debt payment link.");

        await store.ExecuteInTransactionAsync(async token =>
        {
            await store.LockComplaintStateAsync(token);
            var existing = await store.FindByOperationKeyAsync(operationKey, true, token);
            if (existing is not null)
            {
                if (existing.Checkout.RequestHash != requestHash)
                    throw PaymentOperationException.Conflict("Idempotency key was already used for another debt checkout request.");
                EnsurePendingCheckoutMayBeOpened(existing);
                return;
            }
            var current = await store.ListCollectibleForUpdateAsync(
                retailer.Id, snapshots.Select(x => x.View.Payment.Id).ToArray(), token);
            if (current.Count != snapshots.Length)
                throw PaymentOperationException.Conflict("A receivable changed while the checkout was being created. Refresh and retry.");
            foreach (var snapshot in snapshots)
            {
                var item = current.Single(x => x.Payment.Id == snapshot.View.Payment.Id);
                if (item.HasOpenDispute)
                    throw PaymentOperationException.PendingComplaint();
                var collectible = item.Payment.AdjustedAmount - item.Payment.ConfirmedAmount;
                if (collectible != snapshot.Amount)
                    throw PaymentOperationException.Conflict("A receivable balance changed while the checkout was being created. Refresh and retry.");
            }
            var now = timeProvider.GetUtcNow();
            var checkout = new RetailerDebtPayOsCheckout
            {
                Id = Guid.NewGuid(), RetailerId = retailer.Id, Amount = total,
                Status = RetailerDebtPayOsStatuses.Pending, PayOsOrderCode = link.OrderCode,
                PaymentLinkId = link.PaymentLinkId, CheckoutUrl = link.CheckoutUrl,
                QrCode = link.QrCode, PayOsExpiredAt = link.ExpiredAt,
                OperationKey = operationKey, RequestHash = requestHash, Version = 1,
                CreatedAt = now, UpdatedAt = now
            };
            store.AddCheckout(checkout);
            store.AddAllocations(snapshots.Select(x => new RetailerDebtPayOsAllocation
            {
                Id = Guid.NewGuid(), CheckoutId = checkout.Id,
                PaymentId = x.View.Payment.Id, Amount = x.Amount
            }));
            store.AddAuditLog(new AuditLog
            {
                Id = Guid.NewGuid(), UserAccountId = retailerUserId,
                EntityName = nameof(RetailerDebtPayOsCheckout), EntityId = checkout.Id,
                Action = "Created", NewValues = JsonSerializer.Serialize(new { checkout.Amount, Count = snapshots.Length }),
                Reason = "Retailer tạo checkout PayOS thanh toán công nợ", CreatedAt = now
            });
            await store.SaveChangesAsync(token);
        }, cancellationToken);
        store.ClearTracking();
        var created = (await store.FindByOperationKeyAsync(operationKey, false, cancellationToken))!;
        EnsurePendingCheckoutMayBeOpened(created);
        return ToResult(created);
    }

    public async Task<RetailerDebtPayOsCheckoutResult> GetAsync(
        Guid checkoutId, Guid retailerUserId, string actorRole, CancellationToken cancellationToken)
    {
        var view = await (actorRole == SystemRoles.Admin
                ? store.FindByIdAsync(checkoutId, cancellationToken)
                : FindRetailerCheckoutAsync(checkoutId, retailerUserId, cancellationToken))
            ?? throw PaymentOperationException.NotFound("Debt checkout was not found.");
        if (view.Checkout.Status == RetailerDebtPayOsStatuses.Pending)
        {
            EnsurePendingCheckoutMayBeOpened(view);
            await ReconcilePendingCheckoutAsync(view.Checkout, cancellationToken);
            view = await (actorRole == SystemRoles.Admin
                ? store.FindByIdAsync(checkoutId, cancellationToken)
                : FindRetailerCheckoutAsync(checkoutId, retailerUserId, cancellationToken)) ?? view;
        }
        EnsurePendingCheckoutMayBeOpened(view);
        return ToResult(view);
    }

    /// <summary>Open (pending, unexpired) debt checkouts of the signed-in retailer, reconciled with PayOS.</summary>
    public async Task<IReadOnlyCollection<RetailerDebtPayOsCheckoutResult>> ListPendingAsync(
        Guid retailerUserId, CancellationToken cancellationToken)
    {
        var retailer = await store.FindRetailerByUserAsync(retailerUserId, cancellationToken)
            ?? throw PaymentOperationException.Forbidden("Retailer account was not found for the signed-in user.");
        var pending = await store.ListPendingForPaymentsAsync(retailer.Id, null, cancellationToken);
        var results = new List<RetailerDebtPayOsCheckoutResult>();
        foreach (var checkout in pending)
        {
            await ReconcilePendingCheckoutAsync(checkout, cancellationToken);
            var view = await store.FindByPayOsOrderCodeAsync(checkout.PayOsOrderCode, false, cancellationToken);
            if (view?.Checkout.Status == RetailerDebtPayOsStatuses.Pending && !IsExpired(view.Checkout) &&
                !view.Payments.Any(item => item.HasOpenDispute))
                results.Add(ToResult(view));
        }
        return results;
    }

    /// <summary>
    /// Cancels the retailer's own pending checkout so its receivables can be paid in another
    /// selection. A link that was already paid is never cancelled: it is reconciled to Paid
    /// and returned, so the caller must check the returned status before creating a new one.
    /// </summary>
    public async Task<RetailerDebtPayOsCheckoutResult> CancelAsync(
        Guid checkoutId, Guid retailerUserId, CancellationToken cancellationToken)
    {
        var view = await FindRetailerCheckoutAsync(checkoutId, retailerUserId, cancellationToken)
            ?? throw PaymentOperationException.NotFound("Debt checkout was not found.");
        if (view.Checkout.Status == RetailerDebtPayOsStatuses.Pending)
            view = await ReconcileAndReloadAsync(view, cancellationToken);
        if (view.Checkout.Status != RetailerDebtPayOsStatuses.Pending) return ToResult(view);

        try
        {
            await payOsGateway.CancelPaymentLinkAsync(view.Checkout.PayOsOrderCode,
                "Retailer replaced the debt payment selection", cancellationToken);
        }
        catch (PaymentOperationException)
        {
            // PayOS refuses to cancel a link paid in the meantime; record that payment instead.
            var after = await ReconcileAndReloadAsync(view, cancellationToken);
            if (after.Checkout.Status != RetailerDebtPayOsStatuses.Pending) return ToResult(after);
            throw;
        }

        await store.ExecuteInTransactionAsync(async token =>
        {
            var current = await store.FindByPayOsOrderCodeAsync(view.Checkout.PayOsOrderCode, true, token);
            if (current?.Checkout.Status != RetailerDebtPayOsStatuses.Pending) return;
            current.Checkout.Status = RetailerDebtPayOsStatuses.Cancelled;
            current.Checkout.Version++;
            current.Checkout.UpdatedAt = timeProvider.GetUtcNow();
            store.AddAuditLog(new AuditLog
            {
                Id = Guid.NewGuid(), UserAccountId = retailerUserId,
                EntityName = nameof(RetailerDebtPayOsCheckout), EntityId = current.Checkout.Id,
                Action = RetailerDebtPayOsStatuses.Cancelled,
                NewValues = JsonSerializer.Serialize(new { Source = "Retailer cancelled pending checkout" }),
                Reason = "Retailer hủy giao dịch PayOS đang chờ để chọn lại công nợ",
                CreatedAt = current.Checkout.UpdatedAt
            });
            await store.SaveChangesAsync(token);
        }, cancellationToken);
        store.ClearTracking();
        return ToResult(await store.FindByPayOsOrderCodeAsync(view.Checkout.PayOsOrderCode, false, cancellationToken)
            ?? throw PaymentOperationException.NotFound("Debt checkout was not found."));
    }

    private async Task<RetailerDebtCheckoutView> ReconcileAndReloadAsync(
        RetailerDebtCheckoutView view, CancellationToken cancellationToken)
    {
        await ReconcilePendingCheckoutAsync(view.Checkout, cancellationToken);
        return await store.FindByPayOsOrderCodeAsync(view.Checkout.PayOsOrderCode, false, cancellationToken) ?? view;
    }

    private async Task<RetailerDebtCheckoutView?> FindRetailerCheckoutAsync(
        Guid checkoutId, Guid retailerUserId, CancellationToken cancellationToken)
    {
        var retailer = await store.FindRetailerByUserAsync(retailerUserId, cancellationToken);
        return retailer is null
            ? null
            : await store.FindByIdForRetailerAsync(checkoutId, retailer.Id, cancellationToken);
    }

    public Task<RetailerDebtCheckoutView?> FindByPayOsOrderCodeAsync(
        long orderCode, CancellationToken cancellationToken) =>
        store.FindByPayOsOrderCodeAsync(orderCode, false, cancellationToken);

    public async Task<PayOsWebhookResult> HandleVerifiedWebhookAsync(
        PayOsVerifiedWebhook verified, CancellationToken cancellationToken)
    {
        var existing = await store.FindByPayOsOrderCodeAsync(verified.Data.OrderCode, false, cancellationToken);
        if (existing is null) return new(false, "Webhook does not match an FSCM debt checkout.", null);
        var successful = verified.Success && verified.Code == "00" && verified.Data.Code == "00";
        if (!successful)
        {
            await store.ExecuteInTransactionAsync(async token =>
            {
                var current = await store.FindByPayOsOrderCodeAsync(verified.Data.OrderCode, true, token)
                    ?? throw PaymentOperationException.NotFound("Debt checkout was not found.");
                if (current.Checkout.Status != RetailerDebtPayOsStatuses.Pending) return;
                current.Checkout.Status = IsExpired(current.Checkout) ||
                    verified.Data.Description2.Contains("expire", StringComparison.OrdinalIgnoreCase)
                    ? RetailerDebtPayOsStatuses.Expired
                    : verified.Data.Description2.Contains("cancel", StringComparison.OrdinalIgnoreCase)
                        ? RetailerDebtPayOsStatuses.Cancelled
                        : RetailerDebtPayOsStatuses.Failed;
                current.Checkout.Version++;
                current.Checkout.UpdatedAt = timeProvider.GetUtcNow();
                await store.SaveChangesAsync(token);
            }, cancellationToken);
            return new(true, "Debt checkout failure status was recorded.", null);
        }

        Guid[] affectedOrderIds = [];
        Guid? receiptId = null;
        await store.ExecuteInTransactionAsync(async token =>
        {
            await store.LockComplaintStateAsync(token);
            var current = await store.FindByPayOsOrderCodeAsync(verified.Data.OrderCode, true, token)
                ?? throw PaymentOperationException.NotFound("Debt checkout was not found.");
            ValidateWebhook(current, verified.Data);
            var hash = HashWebhook(verified.Data);
            if (current.Checkout.Status == RetailerDebtPayOsStatuses.Paid)
            {
                if (current.Checkout.PayOsReference == verified.Data.Reference && current.Checkout.WebhookHash == hash)
                { receiptId = current.Checkout.PaymentReceiptId; return; }
                throw PaymentOperationException.Conflict("Debt checkout was already paid by another transaction.");
            }
            if (current.Checkout.Status != RetailerDebtPayOsStatuses.Pending)
                throw PaymentOperationException.Conflict("Debt checkout is no longer payable.");
            var now = timeProvider.GetUtcNow();
            var paidAt = ParseTransactionTime(verified.Data.TransactionDateTime, now);
            foreach (var allocation in current.Allocations)
            {
                var payment = current.Payments.Single(x => x.Payment.Id == allocation.PaymentId);
                if (payment.HasOpenDispute)
                    throw PaymentOperationException.PendingComplaint();
                var collectible = payment.Payment.AdjustedAmount - payment.Payment.ConfirmedAmount;
                if (payment.Payment.Status is PaymentStatuses.Paid or PaymentStatuses.Cancelled ||
                    collectible != allocation.Amount)
                    throw PaymentOperationException.Conflict("Số tiền QR không còn khớp toàn bộ dư nợ của đơn. Cần đối soát giao dịch.");
            }
            var receipt = new PaymentReceipt
            {
                Id = Guid.NewGuid(), ReceiptCode = await store.NextReceiptCodeAsync(now, token),
                RetailerId = current.Checkout.RetailerId, ReceivedAmount = current.Checkout.Amount,
                UnappliedCreditAmount = 0, Status = PaymentReceiptStatus.Confirmed,
                Reference = verified.Data.Reference, Note = "PayOS xác nhận thanh toán công nợ gộp",
                ConfirmedAt = paidAt, OperationKey = $"payos-debt:{current.Checkout.Id:N}",
                Version = 1, CreatedAt = now, UpdatedAt = now
            };
            store.AddReceipt(receipt, current.Allocations.Select(x => new PaymentReceiptAllocation
            {
                Id = Guid.NewGuid(), PaymentReceiptId = receipt.Id, PaymentId = x.PaymentId,
                Amount = x.Amount, CreatedAt = now
            }));
            foreach (var allocation in current.Allocations)
            {
                var payment = current.Payments.Single(x => x.Payment.Id == allocation.PaymentId).Payment;
                payment.ConfirmedAmount += allocation.Amount;
                payment.Status = PaymentStatuses.Paid;
                payment.PaidDate = DateOnly.FromDateTime(paidAt.ToOffset(VietnamOffset).DateTime);
                payment.CollectionMethod = PaymentCollectionMethods.BankTransfer;
                payment.Version++;
                payment.UpdatedAt = now;
            }
            affectedOrderIds = current.Payments.Select(x => x.Order.Id).Distinct().ToArray();
            current.Checkout.Status = RetailerDebtPayOsStatuses.Paid;
            current.Checkout.PayOsReference = verified.Data.Reference;
            current.Checkout.WebhookHash = hash;
            current.Checkout.PaymentReceiptId = receipt.Id;
            current.Checkout.ConfirmedAt = paidAt;
            current.Checkout.Version++;
            current.Checkout.UpdatedAt = now;
            receiptId = receipt.Id;
            store.AddAuditLog(new AuditLog
            {
                Id = Guid.NewGuid(), EntityName = nameof(RetailerDebtPayOsCheckout),
                EntityId = current.Checkout.Id, Action = "Paid",
                NewValues = JsonSerializer.Serialize(new { ReceiptId = receipt.Id, current.Checkout.Amount }),
                Reason = receipt.Note, CreatedAt = now
            });
            await store.SaveChangesAsync(token);
        }, cancellationToken);
        store.ClearTracking();
        if (completionService is not null)
            foreach (var orderId in affectedOrderIds)
                await completionService.EvaluateAsync(orderId,
                    existing.Retailer.UserAccountId ?? Guid.Empty, cancellationToken);
        return new(true, "Debt checkout was confirmed by payOS.", receiptId);
    }

    private async Task MarkExpiredAsync(long orderCode, CancellationToken cancellationToken)
    {
        await store.ExecuteInTransactionAsync(async token =>
        {
            var current = await store.FindByPayOsOrderCodeAsync(orderCode, true, token);
            if (current?.Checkout.Status != RetailerDebtPayOsStatuses.Pending || !IsExpired(current.Checkout)) return;
            current.Checkout.Status = RetailerDebtPayOsStatuses.Expired;
            current.Checkout.Version++;
            current.Checkout.UpdatedAt = timeProvider.GetUtcNow();
            await store.SaveChangesAsync(token);
        }, cancellationToken);
        store.ClearTracking();
    }

    // A retailer who leaves PayOS without cancelling keeps an open link; reopening it avoids
    // a dead end. Only unexpired links whose snapshot still matches the server balance qualify.
    private async Task<IReadOnlyList<RetailerDebtCheckoutView>> ListReusablePendingAsync(
        IEnumerable<RetailerDebtPayOsCheckout> pending, CancellationToken cancellationToken)
    {
        var result = new List<RetailerDebtCheckoutView>();
        foreach (var checkout in pending)
        {
            var view = await store.FindByPayOsOrderCodeAsync(checkout.PayOsOrderCode, false, cancellationToken);
            if (view is null || view.Checkout.Status != RetailerDebtPayOsStatuses.Pending ||
                IsExpired(view.Checkout) || string.IsNullOrWhiteSpace(view.Checkout.CheckoutUrl))
                continue;
            if (view.Allocations.All(a => view.Payments.Any(p => p.Payment.Id == a.PaymentId &&
                    !p.HasOpenDispute && p.Payment.AdjustedAmount - p.Payment.ConfirmedAmount == a.Amount)))
                result.Add(view);
        }
        return result;
    }

    private static void EnsurePendingCheckoutMayBeOpened(RetailerDebtCheckoutView view)
    {
        if (view.Checkout.Status == RetailerDebtPayOsStatuses.Pending && view.Payments.Any(item => item.HasOpenDispute))
            throw PaymentOperationException.PendingComplaint();
    }

    internal async Task<bool> ReconcilePendingForPaymentAsync(Guid retailerId, Guid paymentId, CancellationToken ct)
    {
        var pending = await store.ListPendingForPaymentsAsync(retailerId, [paymentId], ct);
        foreach (var checkout in pending)
            await ReconcilePendingCheckoutAsync(checkout, ct);
        return pending.Count != 0;
    }

    internal async Task<bool> HasPendingForPaymentAsync(Guid retailerId, Guid paymentId, CancellationToken ct) =>
        (await store.ListPendingForPaymentsAsync(retailerId, [paymentId], ct)).Count != 0;

    private async Task ReconcilePendingCheckoutAsync(
        RetailerDebtPayOsCheckout checkout, CancellationToken cancellationToken)
    {
        string? resolvedStatus = null;
        try
        {
            var link = await payOsGateway.GetPaymentLinkStatusAsync(
                checkout.PayOsOrderCode, cancellationToken);
            if (link.OrderCode != checkout.PayOsOrderCode ||
                !string.Equals(link.PaymentLinkId, checkout.PaymentLinkId, StringComparison.Ordinal))
                throw PaymentOperationException.Gateway("payOS returned a different payment link.");

            // Webhooks are the primary confirmation path. Polling the trusted PayOS link
            // status is the recovery path when a device returns from PayOS before its webhook
            // reaches this API (common with a local development tunnel).
            if (string.Equals(link.Status, "PAID", StringComparison.OrdinalIgnoreCase))
            {
                var now = timeProvider.GetUtcNow();
                await HandleVerifiedWebhookAsync(new PayOsVerifiedWebhook("00", true, new(
                    checkout.PayOsOrderCode, ToPayOsAmount(checkout.Amount),
                    "FSCM debt payment", string.Empty, $"PAYOS-STATUS-{checkout.PayOsOrderCode}",
                    now.ToOffset(TimeSpan.FromHours(7)).ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture), "VND",
                    checkout.PaymentLinkId, "00", "paid", null, null, null, null, null, null)), cancellationToken);
                return;
            }

            resolvedStatus = link.Status.ToUpperInvariant() switch
            {
                "CANCELLED" => RetailerDebtPayOsStatuses.Cancelled,
                "EXPIRED" => RetailerDebtPayOsStatuses.Expired,
                _ when IsExpired(checkout) => RetailerDebtPayOsStatuses.Expired,
                _ => null
            };
        }
        catch (PaymentOperationException)
        {
            // A temporary PayOS outage must not make the retailer's existing
            // checkout unreadable. The next mobile poll retries reconciliation.
            return;
        }

        if (resolvedStatus is null) return;
        await store.ExecuteInTransactionAsync(async token =>
        {
            var current = await store.FindByPayOsOrderCodeAsync(checkout.PayOsOrderCode, true, token);
            if (current?.Checkout.Status != RetailerDebtPayOsStatuses.Pending) return;
            current.Checkout.Status = resolvedStatus;
            current.Checkout.Version++;
            current.Checkout.UpdatedAt = timeProvider.GetUtcNow();
            store.AddAuditLog(new AuditLog
            {
                Id = Guid.NewGuid(), EntityName = nameof(RetailerDebtPayOsCheckout),
                EntityId = current.Checkout.Id, Action = resolvedStatus,
                NewValues = JsonSerializer.Serialize(new { Source = "PayOS payment-link reconciliation" }),
                Reason = "Đồng bộ trạng thái link thanh toán PayOS", CreatedAt = current.Checkout.UpdatedAt
            });
            await store.SaveChangesAsync(token);
        }, cancellationToken);
        store.ClearTracking();
    }

    private static RetailerDebtPayOsCheckoutResult ToResult(RetailerDebtCheckoutView view) => new(
        view.Checkout.Id, view.Checkout.Status, view.Checkout.Amount, view.Checkout.PayOsOrderCode,
        view.Checkout.PaymentLinkId, view.Checkout.CheckoutUrl, view.Checkout.QrCode,
        view.Checkout.PayOsExpiredAt, view.Checkout.PayOsReference, view.Checkout.PaymentReceiptId,
        view.Checkout.Version, view.Checkout.CreatedAt, view.Checkout.UpdatedAt,
        view.Allocations.Select(a =>
        {
            var payment = view.Payments.Single(x => x.Payment.Id == a.PaymentId);
            return new RetailerDebtCheckoutAllocationResult(a.PaymentId, payment.Order.Id, payment.Order.OrderCode, a.Amount);
        }).OrderBy(x => x.OrderCode, StringComparer.Ordinal).ToArray());

    private bool IsExpired(RetailerDebtPayOsCheckout checkout) => checkout.PayOsExpiredAt.HasValue &&
        timeProvider.GetUtcNow().ToUnixTimeSeconds() >= checkout.PayOsExpiredAt.Value;
    private static string NormalizeKey(string value) => string.IsNullOrWhiteSpace(value) || value.Trim().Length > 80
        ? throw PaymentOperationException.Validation("Idempotency-Key is required and must not exceed 80 characters.") : value.Trim();
    private static string NormalizeMode(string value) => value?.Trim() switch
    {
        RetailerDebtCheckoutModes.Selected => RetailerDebtCheckoutModes.Selected,
        RetailerDebtCheckoutModes.All => RetailerDebtCheckoutModes.All,
        _ => throw PaymentOperationException.Validation("Checkout mode must be Selected or All.")
    };
    private static Guid[] NormalizeIds(string mode, IReadOnlyCollection<Guid> values)
    {
        var ids = values.Where(x => x != Guid.Empty).Distinct().Order().ToArray();
        if (mode == RetailerDebtCheckoutModes.Selected && (ids.Length == 0 || ids.Length != values.Count))
            throw PaymentOperationException.Validation("Selected checkout requires unique payment identifiers.");
        if (mode == RetailerDebtCheckoutModes.All && values.Count != 0)
            throw PaymentOperationException.Validation("All checkout must not include payment identifiers.");
        return ids;
    }
    private static string HashRequest(string mode, IEnumerable<Guid> ids) => Hash($"{mode}|{string.Join(',', ids.Select(x => x.ToString("N")))}");
    private static string HashWebhook(PayOsWebhookPayload data) => Hash($"{data.OrderCode}|{data.Amount}|{data.PaymentLinkId}|{data.Reference}");
    private static string Hash(string value) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(value))).ToLowerInvariant();
    private static string CreatePayOsDescription(IEnumerable<string> orderCodes)
    {
        const int maxLength = 25;
        var codes = orderCodes.Where(x => !string.IsNullOrWhiteSpace(x))
            .Select(x => x.Trim()).Distinct(StringComparer.Ordinal)
            .OrderBy(x => x, StringComparer.Ordinal).ToArray();
        if (codes.Length == 0) return "CN FSCM";

        var description = $"CN {codes[0]}";
        for (var index = 1; index < codes.Length; index++)
        {
            var candidate = $"{description},{codes[index]}";
            if (candidate.Length <= maxLength)
            {
                description = candidate;
                continue;
            }

            var remaining = $"+{codes.Length - index}";
            return description.Length + remaining.Length <= maxLength
                ? description + remaining
                : description[..(maxLength - remaining.Length)] + remaining;
        }
        return description;
    }
    private static long CreatePayOsOrderCode(Guid id) { var value = Convert.ToInt64(id.ToString("N")[..13], 16); return value == 0 ? 1 : value; }
    private static long ToPayOsAmount(decimal amount) => amount <= 0 || amount != decimal.Truncate(amount) || amount > long.MaxValue
        ? throw PaymentOperationException.Validation("payOS requires a positive whole-number VND amount.") : decimal.ToInt64(amount);
    private static void ValidateWebhook(RetailerDebtCheckoutView view, PayOsWebhookPayload data)
    {
        if (view.Checkout.PaymentLinkId != data.PaymentLinkId) throw PaymentOperationException.Conflict("payOS payment-link identifier does not match.");
        if (ToPayOsAmount(view.Checkout.Amount) != data.Amount) throw PaymentOperationException.Conflict("payOS debt payment amount does not match.");
        if (!string.Equals(data.Currency, "VND", StringComparison.OrdinalIgnoreCase)) throw PaymentOperationException.Conflict("payOS payment currency must be VND.");
        if (string.IsNullOrWhiteSpace(data.Reference) || data.Reference.Length > 74) throw PaymentOperationException.Validation("payOS transaction reference is invalid.");
    }
    private static DateTimeOffset ParseTransactionTime(string value, DateTimeOffset fallback) =>
        DateTime.TryParseExact(value, "yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture, DateTimeStyles.None, out var local)
            ? new DateTimeOffset(DateTime.SpecifyKind(local, DateTimeKind.Unspecified), VietnamOffset) : fallback;
}
