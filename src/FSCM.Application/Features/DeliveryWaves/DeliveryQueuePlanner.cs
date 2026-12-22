using FSCM.Domain.Allocation;

namespace FSCM.Application.Features.DeliveryWaves;

public sealed record DeliveryManualWave(Guid Id, Guid? WarehouseId, DateOnly? DeliveryDate,
    IReadOnlyCollection<DeliveryDemand> Demand);
public sealed record DeliveryQueueOrder(Guid SalesOrderId, DateTimeOffset ReceivedAt, string OrderCode,
    IReadOnlyCollection<DeliveryDemand> Demand, IReadOnlyCollection<DeliverySupply> Supply,
    DateOnly? NotBeforeDate = null, IReadOnlyCollection<DeliveryManualWave>? ManualWaves = null);
public sealed record DeliveryStockSelection(Guid ProductId, decimal Quantity, IReadOnlyList<AllocationScoreTrace> Scores);
public sealed record DeliveryQueuePlan(Guid SalesOrderId, IReadOnlyList<ProposedDelivery> Deliveries)
{
    public required IReadOnlyList<DeliverySupply> Available { get; init; }
    public required IReadOnlyList<DeliveryStockSelection> Selections { get; init; }
}

/// <summary>FCFS shares quantities between orders; the existing batch policy still selects stock.</summary>
public static class DeliveryQueuePlanner
{
    public static IReadOnlyList<DeliveryQueuePlan> Propose(IReadOnlyCollection<DeliveryQueueOrder> orders,
        IReadOnlyCollection<DeliveryCommitment> protectedClaims, AllocationWeights? weights = null)
    {
        if (orders.Select(x => x.SalesOrderId).Distinct().Count() != orders.Count)
            throw new ArgumentException("Each demand order must occur once.", nameof(orders));
        var claims = protectedClaims.Select(x => x with { IsMaterialized = true }).ToList();
        var result = new List<DeliveryQueuePlan>();
        foreach (var order in orders.OrderBy(x => x.ReceivedAt).ThenBy(x => x.OrderCode, StringComparer.Ordinal).ThenBy(x => x.SalesOrderId))
        {
            // The shared pool contains draft holds too; an approval click cannot jump the queue.
            var available = DeliveryWavePlanner.AvailableSupply(order.Supply, claims);
            var selections = new List<DeliveryStockSelection>();
            var parts = PreserveManual(order, available, weights, selections);
            if (parts is null)
            {
                // A failed attempt to preserve manual waves must not appear in the final scoring rounds.
                selections.Clear();
                parts = Plan(order, available, weights, selections);
            }
            claims.AddRange(parts.Where(x => x.SourceKey != null).Select(x =>
                new DeliveryCommitment(x.SourceKey!, x.ProductId, x.Quantity, x.WarehouseId, true)));
            result.Add(new(order.SalesOrderId, parts) { Available = available, Selections = selections });
        }
        return result;
    }

    private static IReadOnlyList<ProposedDelivery> Plan(DeliveryQueueOrder order,
        IReadOnlyCollection<DeliverySupply> available, AllocationWeights? weights, List<DeliveryStockSelection> selections)
    {
        var stock = new List<DeliverySupply>();
        foreach (var demand in order.Demand)
        {
            var eligible = available.Where(x => x.Kind == "Inventory" && x.ProductId == demand.ProductId && x.Quantity > 0 &&
                x.AvailableDate.HasValue && (!x.UsableThroughDate.HasValue ||
                    (x.UsableThroughDate >= x.AvailableDate && (!order.NotBeforeDate.HasValue || x.UsableThroughDate >= order.NotBeforeDate)))).ToArray();
            if (eligible.Length == 0) continue;
            if (demand.ShelfLifeHours <= 0 || eligible.Any(x => x.Candidate is null))
            {
                stock.AddRange(eligible);
                continue;
            }
            var quantity = Math.Min(demand.Quantity, eligible.Sum(x => x.Quantity));
            var candidates = eligible.Select(x => x.Candidate! with { AvailableQuantity = x.Quantity }).ToArray();
            var selected = new AllocationEngine(weights).Allocate(new(demand.Sku ?? demand.ProductId.ToString(), quantity,
                demand.ShelfLifeHours, demand.MinimumLifeRatio, null, demand.MinimumLifeHours), candidates);
            selections.Add(new(demand.ProductId, quantity, selected.ScoreTrace));
            foreach (var allocation in selected.Allocations)
            {
                var source = eligible.Single(x => x.Candidate!.BatchId == allocation.BatchId);
                stock.Add(source with { Quantity = allocation.Quantity, SelectionRank = allocation.Sequence });
            }
        }
        return DeliveryWavePlanner.Propose(order.Demand, stock.Concat(available.Where(x => x.Kind != "Inventory")).ToArray(), [], order.NotBeforeDate);
    }

    private static IReadOnlyList<ProposedDelivery>? PreserveManual(DeliveryQueueOrder order,
        IReadOnlyCollection<DeliverySupply> available, AllocationWeights? weights, List<DeliveryStockSelection> selections)
    {
        if (order.ManualWaves is not { Count: > 0 }) return null;
        var result = new List<ProposedDelivery>();
        var claims = new List<DeliveryCommitment>();
        foreach (var wave in order.ManualWaves.Where(x => x.WarehouseId.HasValue && x.DeliveryDate.HasValue))
        {
            var pool = DeliveryWavePlanner.AvailableSupply(available, claims).Where(x => x.WarehouseId == wave.WarehouseId &&
                x.AvailableDate <= wave.DeliveryDate && (!x.UsableThroughDate.HasValue || x.UsableThroughDate >= wave.DeliveryDate)).ToArray();
            var parts = Plan(order with { Demand = wave.Demand, NotBeforeDate = wave.DeliveryDate, ManualWaves = null }, pool, weights, selections);
            if (parts.Any(x => x.SourceKey is null)) return null;
            result.AddRange(parts.Select(x => x with { GroupId = wave.Id }));
            claims.AddRange(parts.Select(x => new DeliveryCommitment(x.SourceKey!, x.ProductId, x.Quantity, x.WarehouseId, true)));
        }
        foreach (var wave in order.ManualWaves.Where(x => !x.WarehouseId.HasValue && !x.DeliveryDate.HasValue))
            result.AddRange(wave.Demand.Select(d => new ProposedDelivery(d.ProductId, d.Quantity, null, null, null, "Unscheduled") { GroupId = wave.Id }));
        if (order.Demand.Any(d => result.Where(x => x.ProductId == d.ProductId).Sum(x => x.Quantity) > d.Quantity)) return null;
        var remainder = order.Demand.Select(d => d with { Quantity = d.Quantity - result.Where(x => x.ProductId == d.ProductId).Sum(x => x.Quantity) })
            .Where(x => x.Quantity > 0).ToArray();
        if (remainder.Length > 0)
            result.AddRange(Plan(order with { Demand = remainder, ManualWaves = null }, DeliveryWavePlanner.AvailableSupply(available, claims), weights, selections));
        return result;
    }
}
