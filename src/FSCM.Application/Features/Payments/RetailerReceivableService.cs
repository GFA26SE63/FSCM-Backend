using FSCM.Application.Features.Storage;

namespace FSCM.Application.Features.Payments;

public sealed class RetailerReceivableService(
    IRetailerReceivableStore store,
    TimeProvider timeProvider,
    ImageUploadService images)
{
    private static readonly TimeSpan VietnamOffset = TimeSpan.FromHours(7);

    public async Task<RetailerReceivablePage> ListAsync(
        Guid retailerUserId,
        RetailerReceivableFilter filter,
        CancellationToken cancellationToken,
        string actorRole = FSCM.Domain.Authorization.SystemRoles.Retailer)
    {
        Validate(filter);
        var today = Today();
        var query = (await (actorRole == FSCM.Domain.Authorization.SystemRoles.Admin
                ? store.ListAllAsync(cancellationToken)
                : store.ListAsync(retailerUserId, cancellationToken)))
            .Select(view => ToResult(view, today));

        if (!string.IsNullOrWhiteSpace(filter.Status))
        {
            var status = NormalizeStatus(filter.Status);
            query = status == OpenFilter
                ? query.Where(item => item.Status != PaymentStatuses.Paid && item.Status != PaymentStatuses.Cancelled)
                : query.Where(item => item.Status == status);
        }
        if (!string.IsNullOrWhiteSpace(filter.OrderCode))
        {
            var orderCode = filter.OrderCode.Trim();
            query = query.Where(item => item.OrderCode.Contains(orderCode, StringComparison.OrdinalIgnoreCase));
        }
        if (filter.DueFrom.HasValue)
            query = query.Where(item => item.DueDate >= filter.DueFrom.Value);
        if (filter.DueTo.HasValue)
            query = query.Where(item => item.DueDate <= filter.DueTo.Value);
        if (filter.Overdue.HasValue)
            query = query.Where(item => item.IsOverdue == filter.Overdue.Value);

        var ordered = query.OrderBy(item => item.DueDate ?? DateOnly.MaxValue)
            .ThenBy(item => item.OrderCode, StringComparer.Ordinal)
            .ToArray();
        var totalPages = ordered.Length == 0 ? 0 : (int)Math.Ceiling(ordered.Length / (double)filter.PageSize);
        var items = ordered.Skip((filter.Page - 1) * filter.PageSize).Take(filter.PageSize).ToArray();
        return new(items, filter.Page, filter.PageSize, ordered.Length, totalPages);
    }

    public async Task<RetailerReceivableResult> GetByOrderAsync(
        Guid retailerUserId,
        Guid orderId,
        CancellationToken cancellationToken,
        string actorRole = FSCM.Domain.Authorization.SystemRoles.Retailer)
    {
        var view = await (actorRole == FSCM.Domain.Authorization.SystemRoles.Admin
                ? store.FindAnyByOrderAsync(orderId, cancellationToken)
                : store.FindByOrderAsync(retailerUserId, orderId, cancellationToken))
            ?? throw PaymentOperationException.NotFound("Receivable was not found for this retailer.");
        return ToResult(view, Today());
    }

    private DateOnly Today() =>
        DateOnly.FromDateTime(timeProvider.GetUtcNow().ToOffset(VietnamOffset).DateTime);

    /// <summary>
    /// Signs the refund's own transfer-proof image (same "blob:claim/…" rule as the refund
    /// evidence URL endpoint). The view is already scoped to the caller's order.
    /// </summary>
    private string? EvidenceUrl(string? reference)
    {
        if (string.IsNullOrWhiteSpace(reference) || !reference.StartsWith(EvidencePrefix, StringComparison.Ordinal))
            return null;
        var key = reference[EvidencePrefix.Length..];
        return key.Contains("..") || !key.StartsWith("claim/", StringComparison.Ordinal)
            ? null
            : images.GetReadUrl(ImageCategory.ClaimEvidence, key);
    }

    private const string EvidencePrefix = "blob:";

    private RetailerReceivableResult ToResult(RetailerReceivableView view, DateOnly today)
    {
        var payment = view.Payment.Payment;
        var pendingDisputed = view.Disputes.Where(item => item.ResolvedAt == null)
            .Sum(item => item.DisputedAmount);
        var outstanding = Math.Max(0, payment.AdjustedAmount - payment.ConfirmedAmount);
        var collectible = Math.Max(0, outstanding - pendingDisputed);
        var overdue = payment.Status != PaymentStatuses.Cancelled && outstanding > 0 &&
                      payment.DueDate.HasValue && today > payment.DueDate.Value;
        var daysOverdue = overdue ? today.DayNumber - payment.DueDate!.Value.DayNumber : 0;
        var effectiveStatus = overdue ? PaymentStatuses.Overdue : payment.Status;
        var refundDue = Math.Max(0,
            payment.ConfirmedAmount - payment.AdjustedAmount - view.Payment.RefundedAmount);

        return new(payment.Id, view.Payment.Order.Id, view.Payment.Order.OrderCode,
            payment.Method, effectiveStatus, view.Payment.Order.SubtotalAmount, payment.Amount,
            Math.Max(0, payment.Amount - payment.AdjustedAmount), payment.AdjustedAmount,
            payment.ConfirmedAmount, outstanding, pendingDisputed, collectible,
            payment.DueDate, overdue, daysOverdue, view.Payment.PendingRefundAmount,
            view.Payment.RefundedAmount, refundDue, view.Collections, view.Disputes,
            view.Refunds.Select(item => item with { EvidenceUrl = EvidenceUrl(item.EvidenceUrl) }).ToArray(),
            payment.UpdatedAt);
    }

    private static void Validate(RetailerReceivableFilter filter)
    {
        if (filter.Page < 1)
            throw PaymentOperationException.Validation("Page must be at least 1.");
        if (filter.PageSize is < 1 or > 100)
            throw PaymentOperationException.Validation("Page size must be between 1 and 100.");
        if (filter.DueFrom.HasValue && filter.DueTo.HasValue && filter.DueFrom > filter.DueTo)
            throw PaymentOperationException.Validation("Due-from date cannot be after due-to date.");
        if (!string.IsNullOrWhiteSpace(filter.OrderCode) && filter.OrderCode.Trim().Length > 40)
            throw PaymentOperationException.Validation("Order code filter cannot exceed 40 characters.");
        if (!string.IsNullOrWhiteSpace(filter.Status)) NormalizeStatus(filter.Status);
    }

    /// <summary>Filter-only group: every receivable still to be paid.</summary>
    private const string OpenFilter = "Open";

    private static string NormalizeStatus(string value) => value.Trim() switch
    {
        OpenFilter => OpenFilter,
        PaymentStatuses.Unpaid => PaymentStatuses.Unpaid,
        PaymentStatuses.PartiallyPaid => PaymentStatuses.PartiallyPaid,
        PaymentStatuses.Paid => PaymentStatuses.Paid,
        PaymentStatuses.Overdue => PaymentStatuses.Overdue,
        PaymentStatuses.Cancelled => PaymentStatuses.Cancelled,
        _ => throw PaymentOperationException.Validation("Receivable status filter is invalid.")
    };
}


