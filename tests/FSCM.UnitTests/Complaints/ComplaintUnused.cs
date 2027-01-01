using FSCM.Application.Features.Complaints;
using FSCM.Application.Features.Orders;
using FSCM.Application.Features.Loyalty;
using FSCM.Domain.Entities;

namespace FSCM.UnitTests.Complaints;

internal sealed partial class ComplaintCaseStore : IComplaintStore
{
    public Task<ComplaintReasonTree> ReadReasonsAsync(CancellationToken ct) => throw new InvalidOperationException("Isolated complaint target must not call IComplaintStore.ReadReasonsAsync.");
    public Task<IReadOnlyCollection<ComplaintOrderOption>> ListEligibleOrdersAsync(Guid actor, DateTimeOffset now, CancellationToken ct) => throw new InvalidOperationException("Isolated complaint target must not call IComplaintStore.ListEligibleOrdersAsync.");
    public Task<IReadOnlyCollection<ComplaintTarget>> ListTargetsAsync(Guid actor, Guid orderId, DateTimeOffset now, CancellationToken ct) => throw new InvalidOperationException("Isolated complaint target must not call IComplaintStore.ListTargetsAsync.");
    public Task<ReceiptDiscrepancy> CreateAsync(Guid actorUserId, CreateComplaintData data, DateTimeOffset now, CancellationToken ct) => throw new InvalidOperationException("Isolated complaint target must not call IComplaintStore.CreateAsync.");
    public Task MarkFinancialAdjustmentAppliedAsync(Guid id, CancellationToken ct) => throw new InvalidOperationException("Isolated complaint target must not call IComplaintStore.MarkFinancialAdjustmentAppliedAsync.");
    public Task<PendingComplaintHandling[]> ListPendingHandlingAsync(CancellationToken ct) => throw new InvalidOperationException("Isolated complaint target must not call IComplaintStore.ListPendingHandlingAsync.");
    public Task<ComplaintEvidence?> FindEvidenceAsync(Guid complaintId, Guid evidenceId, CancellationToken ct) => throw new InvalidOperationException("Isolated complaint target must not call IComplaintStore.FindEvidenceAsync.");
}

internal sealed partial class ComplaintUnusedCompletion : IOrderCompletionStore
{
    public Task<OrderCompletionView?> FindAsync(Guid salesOrderId, CancellationToken cancellationToken) => throw new InvalidOperationException("Isolated complaint target must not call IOrderCompletionStore.FindAsync.");
    public Task<IReadOnlyCollection<Guid>> ListDeliveredOrderIdsAsync(CancellationToken cancellationToken) => throw new InvalidOperationException("Isolated complaint target must not call IOrderCompletionStore.ListDeliveredOrderIdsAsync.");
    public Task CompleteAsync(
        Guid salesOrderId, Guid? actorUserId, DateTimeOffset now, CancellationToken cancellationToken) => throw new InvalidOperationException("Isolated complaint target must not call IOrderCompletionStore.CompleteAsync.");
}

internal sealed partial class ComplaintUnusedAccrual : ILoyaltyAccrualStore
{
    public Task<LoyaltyAccrualView?> FindAsync(Guid salesOrderId, CancellationToken cancellationToken) => throw new InvalidOperationException("Isolated complaint target must not call ILoyaltyAccrualStore.FindAsync.");
    public Task<RetailerBalanceSnapshot> EnsureBalanceAsync(
        Guid retailerId, DateTimeOffset now, CancellationToken cancellationToken) => throw new InvalidOperationException("Isolated complaint target must not call ILoyaltyAccrualStore.EnsureBalanceAsync.");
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
        CancellationToken cancellationToken, decimal? spendAmountPerPointSnapshot = null) => throw new InvalidOperationException("Isolated complaint target must not call ILoyaltyAccrualStore.AppendAsync.");
    public Task SaveChangesAsync(CancellationToken cancellationToken) => throw new InvalidOperationException("Isolated complaint target must not call ILoyaltyAccrualStore.SaveChangesAsync.");
}
