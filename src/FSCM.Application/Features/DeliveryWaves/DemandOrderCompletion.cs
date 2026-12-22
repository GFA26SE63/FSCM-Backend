using FSCM.Application.Features.Orders;

namespace FSCM.Application.Features.DeliveryWaves;

public sealed record DemandReceipt(Guid ProductId, decimal Ordered, decimal Received, decimal Cancelled);

public static class DemandOrderCompletion
{
    // Moving demand to a DO is not receipt. Only actual receipt and committed cancellations close it.
    public static string? Status(IReadOnlyCollection<DemandReceipt> demand,
        IReadOnlyCollection<string> executionStatuses, bool settlementBlocked)
    {
        if (demand.Count == 0 || demand.Any(d => d.Ordered <= 0 || d.Received < 0 || d.Cancelled < 0 ||
                d.Received + d.Cancelled < d.Ordered) ||
            executionStatuses.Any(s => s is not (OrderStatuses.Delivered or OrderStatuses.Completed))) return null;
        if (executionStatuses.Count == 0 && demand.Any(d => d.Cancelled < d.Ordered)) return null;
        if (!settlementBlocked && executionStatuses.All(s => s == OrderStatuses.Completed)) return OrderStatuses.Completed;
        // An entirely cancelled demand has no delivery event to invent.
        return executionStatuses.Count > 0 ? OrderStatuses.Delivered : null;
    }
}
