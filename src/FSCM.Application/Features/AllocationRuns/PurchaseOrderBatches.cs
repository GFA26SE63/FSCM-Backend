namespace FSCM.Application.Features.AllocationRuns;

public static class PurchaseOrderCutoffs
{
    private static readonly TimeSpan VietnamOffset = TimeSpan.FromHours(7);
    private static readonly int[] Hours = [9, 13, 17];

    public static DateTimeOffset For(DateTimeOffset submittedAt)
    {
        var local = submittedAt.ToOffset(VietnamOffset);
        foreach (var hour in Hours)
        {
            var cutoff = new DateTimeOffset(local.Date.AddHours(hour), VietnamOffset);
            if (cutoff >= local) return cutoff.ToUniversalTime();
        }
        return new DateTimeOffset(local.Date.AddDays(1).AddHours(Hours[0]), VietnamOffset).ToUniversalTime();
    }

    public static bool IsCutoff(DateTimeOffset cutoff)
    {
        var local = cutoff.ToOffset(VietnamOffset);
        return Hours.Any(hour => local.TimeOfDay == TimeSpan.FromHours(hour));
    }
}

public sealed record QueuedPurchaseOrder(Guid OrderId, Guid ActorId, DateTimeOffset QueuedAt);
public sealed record PurchaseOrderBatchLine(Guid OrderId, string RequestCode, string RetailerName,
    string Status, string? Failure, decimal ProposedTotal)
{
    public string PurchaseOrderCode => RequestCode;
}
public sealed record PurchaseOrderBatch(DateTimeOffset CutoffAt, bool CanApprove, PurchaseOrderBatchLine[] Orders);

public interface IPurchaseOrderPlanner
{
    Task PlanPurchaseOrderAsync(Guid orderId, Guid actorUserId, DateTimeOffset cutoff, CancellationToken ct);
}

public interface IPurchaseOrderBatches
{
    Task<QueuedPurchaseOrder[]> ListDueAsync(DateTimeOffset now, CancellationToken ct);
    Task<PurchaseOrderBatch[]> ListAsync(CancellationToken ct);
    Task<int> ApproveAsync(DateTimeOffset cutoff, Guid actor, CancellationToken ct);
}
