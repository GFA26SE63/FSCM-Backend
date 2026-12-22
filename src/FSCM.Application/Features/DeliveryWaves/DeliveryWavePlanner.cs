using FSCM.Domain.Allocation;

namespace FSCM.Application.Features.DeliveryWaves;

public sealed record DeliveryDemandBalance(decimal Ordered, decimal Consumed, decimal Cancelled, decimal ProposedCancellation)
{
    public decimal Remaining => Math.Max(0, Ordered - Consumed - Cancelled - ProposedCancellation);
}
public sealed record DeliveryDemand(Guid ProductId, decimal Quantity, string? Sku = null, int ShelfLifeHours = 0,
    decimal MinimumLifeRatio = 0, int? MinimumLifeHours = null)
{
    public DeliveryDemandBalance? Balance { get; init; }
}
public sealed record DeliverySupply(string Key, Guid ProductId, Guid WarehouseId, decimal Quantity,
    DateOnly? AvailableDate, string Kind, DateOnly? UsableThroughDate = null)
{
    public BatchCandidate? Candidate { get; init; }
    public int SelectionRank { get; init; } = int.MaxValue;
    public int SourceVersion { get; init; }
}
public sealed record DeliveryCommitment(string SourceKey, Guid ProductId, decimal Quantity,
    Guid? WarehouseId = null, bool IsMaterialized = false);
public sealed record ProposedDelivery(Guid ProductId, decimal Quantity, string? SourceKey,
    Guid? WarehouseId, DateOnly? DeliveryDate, string SourceKind, bool IsPriced = false)
{
    public Guid? GroupId { get; init; }
    public int SourceVersion { get; init; }
}

public static class DeliveryWavePlanner
{
    public static IReadOnlyList<ProposedDelivery> Propose(IReadOnlyCollection<DeliveryDemand> demand,
        IReadOnlyCollection<DeliverySupply> supply, IReadOnlyCollection<DeliveryCommitment> commitments, DateOnly? notBeforeDate = null)
    {
        if (demand.Any(x => x.Quantity <= 0 || x.ProductId == Guid.Empty) ||
            demand.Select(x => x.ProductId).Distinct().Count() != demand.Count ||
            supply.Any(x => x.Quantity < 0 || string.IsNullOrWhiteSpace(x.Key)) ||
            supply.Select(x => x.Key).Distinct().Count() != supply.Count || commitments.Any(x => x.Quantity < 0))
            throw new ArgumentException("Demand and source keys must be unique; quantities must be valid.");
        var availableSupply = AvailableSupply(supply, commitments);
        var result = new List<ProposedDelivery>();
        foreach (var line in demand)
        {
            var remaining = line.Quantity;
            foreach (var source in availableSupply.Where(x => x.ProductId == line.ProductId &&
                         x.AvailableDate.HasValue && x.WarehouseId != Guid.Empty)
                         .OrderBy(x => x.AvailableDate).ThenBy(x => x.Kind == "Inventory" ? 0 : 1)
                         .ThenBy(x => x.SelectionRank).ThenBy(x => x.Key, StringComparer.Ordinal))
            {
                var date = source.AvailableDate;
                if (notBeforeDate > date) date = notBeforeDate;
                if (source.UsableThroughDate.HasValue && date > source.UsableThroughDate) continue;
                var quantity = Math.Min(remaining, source.Quantity);
                if (quantity <= 0) continue;
                result.Add(new(line.ProductId, quantity, source.Key, source.WarehouseId, date, source.Kind) { SourceVersion = source.SourceVersion });
                remaining -= quantity;
                if (remaining == 0) break;
            }
            if (remaining > 0) result.Add(new(line.ProductId, remaining, null, null, null, "Unscheduled"));
        }
        return result;
    }

    public static IReadOnlyList<DeliverySupply> AvailableSupply(IReadOnlyCollection<DeliverySupply> supply,
        IReadOnlyCollection<DeliveryCommitment> commitments)
    {
        var result = supply.Select(source => source with { Quantity = Math.Max(0, source.Quantity - commitments
            .Where(x => x.SourceKey == source.Key && x.ProductId == source.ProductId).Sum(x => x.Quantity)) }).ToList();
        // A forecast that has arrived disappears from future supply. Its unexecuted promises
        // still own the matching physical stock, rather than becoming free supply a second time.
        foreach (var promise in commitments.Where(x => !x.IsMaterialized && x.WarehouseId.HasValue &&
                     !supply.Any(s => s.Key == x.SourceKey && s.ProductId == x.ProductId)))
        {
            var remaining = promise.Quantity;
            for (var i = 0; i < result.Count && remaining > 0; i++)
            {
                var source = result[i];
                if (source.Kind != "Inventory" || source.ProductId != promise.ProductId || source.WarehouseId != promise.WarehouseId) continue;
                var held = Math.Min(source.Quantity, remaining);
                result[i] = source with { Quantity = source.Quantity - held };
                remaining -= held;
            }
        }
        return result;
    }
}
