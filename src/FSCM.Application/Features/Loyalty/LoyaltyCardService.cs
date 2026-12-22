using FSCM.Domain.Authorization;
using FSCM.Application.Features.Orders;

namespace FSCM.Application.Features.Loyalty;

public sealed class LoyaltyCardService(ILoyaltyCardStore store, IOrderCompletionStore completionStore, TimeProvider timeProvider,
    ILoyaltyAccrualStore? accrualStore = null)
{
    public async Task<LoyaltyCardResult> GetAsync(Guid actorUserId, string actorRole,
        Guid? requestedRetailerId, CancellationToken cancellationToken)
    {
        var data = await WithCurrentReasonsAsync(
            await store.GetAsync(actorUserId, actorRole, requestedRetailerId, cancellationToken), cancellationToken);
        var pending = data.Ledger.Where(item => item.TransactionType is "PendingEarn" or "Pending" or "PendingEarnCancelled").Sum(item => item.Points);
        var expired = data.Ledger.Where(item => item.TransactionType is "Expired").Sum(item => Math.Abs(item.Points));
        return new(data.Retailer.Id, data.Retailer.Code, data.Retailer.Name,
            data.Program?.Id, data.Program?.Code, data.Program?.Name,
            data.Balance?.CurrentPoints ?? 0, data.Balance?.HeldPoints ?? 0,
            Math.Max(0, pending), expired, null, data.Ledger) { EligiblePrograms = Programs(data) };
    }

    public async Task<LoyaltyCardResult> GetByCodeAsync(Guid actorUserId, string actorRole,
        string retailerCode, CancellationToken cancellationToken) =>
        await GetAsync(actorUserId, actorRole,
            await store.FindRetailerIdByCodeAsync(retailerCode, cancellationToken), cancellationToken);

    public async Task<IReadOnlyCollection<LoyaltyCardResult>> ListAsync(Guid actorUserId, string actorRole,
        CancellationToken cancellationToken)
    {
        var results = new List<LoyaltyCardResult>();
        foreach (var original in await store.ListAsync(actorUserId, actorRole, cancellationToken))
        {
            var data = await WithCurrentReasonsAsync(original, cancellationToken);
            results.Add(new(data.Retailer.Id, data.Retailer.Code, data.Retailer.Name,
                data.Program?.Id, data.Program?.Code, data.Program?.Name, data.Balance?.CurrentPoints ?? 0,
                data.Balance?.HeldPoints ?? 0, Math.Max(0, data.Ledger.Where(item => item.TransactionType is "PendingEarn" or "Pending" or "PendingEarnCancelled").Sum(item => item.Points)),
                data.Ledger.Where(item => item.TransactionType == "Expired").Sum(item => Math.Abs(item.Points)),
                null, data.Ledger) { EligiblePrograms = Programs(data) });
        }
        return results;
    }

    private async Task<LoyaltyCardData> WithCurrentReasonsAsync(LoyaltyCardData data, CancellationToken ct)
    {
        var reasons = new Dictionary<Guid, string>();
        var pendingOrderIds = data.Ledger.Where(e => e.TransactionType is "PendingEarn" or "Pending")
            .Where(e => e.SalesOrderId.HasValue).Select(e => e.SalesOrderId!.Value).Distinct();
        foreach (var orderId in pendingOrderIds)
        {
            var entries = data.Ledger.Where(e => e.SalesOrderId == orderId).ToArray();
            if (entries.Any(e => e.TransactionType == LoyaltyTransactionTypes.Earned))
                reasons[orderId] = "Đơn đã được cộng điểm.";
            else if (entries.Where(e => e.TransactionType is "PendingEarn" or "Pending" or "PendingEarnCancelled").Sum(e => e.Points) <= 0)
                reasons[orderId] = "Điểm chờ của đơn đã được hủy.";
            else
            {
                // Queries are sequential because the stores share one scoped DbContext.
                var accrual = accrualStore is null ? null : await accrualStore.FindAsync(orderId, ct);
                if (accrual is { UsesReceiptInvoice: true })
                {
                    reasons[orderId] = accrual.Program is null ? "Đơn không có chương trình tích điểm đủ điều kiện."
                        : LoyaltyAccrualService.Assess(accrual).Explanation;
                    continue;
                }
                var view = await completionStore.FindAsync(orderId, ct);
                reasons[orderId] = view is null ? "Không tìm thấy đơn nguồn."
                    : view.Status == OrderStatuses.Completed ? "Đơn đã hoàn tất; chưa ghi nhận cộng điểm."
                    : OrderCompletionService.Assess(view, timeProvider.GetUtcNow()).Explanation;
            }
        }
        return data with { Ledger = data.Ledger.Select(e => e.TransactionType is "PendingEarn" or "Pending" &&
            e.SalesOrderId is { } id && reasons.TryGetValue(id, out var reason)
                ? e with { CurrentReason = reason } : e).ToArray() };
    }

    private static LoyaltyCardProgram[] Programs(LoyaltyCardData data) => data.EligiblePrograms.Select(p =>
        new LoyaltyCardProgram(p.Id, p.Code, p.Name, p.SpendAmountPerPoint, p.IsActive, p.StartAt, p.EndAt, null)).ToArray();
}
