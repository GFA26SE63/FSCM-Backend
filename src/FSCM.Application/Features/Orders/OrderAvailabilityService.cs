using FSCM.Application.Features.AllocationRuns;
using FSCM.Domain.Allocation;
using FSCM.Domain.Authorization;

namespace FSCM.Application.Features.Orders;

public sealed record OrderWarehouseAvailability(
    Guid WarehouseId, string WarehouseCode, string WarehouseName,
    decimal EligibleQuantity, decimal? DistanceMeters, string? UnavailableReason);
public sealed record OrderAvailabilityMlorShortfall(
    decimal RequiredShelfLifeHours, decimal BestRejectedShelfLifeHours);

public sealed record OrderAvailabilityItem(Guid ProductId, string Sku, decimal EligibleQuantity)
{
    public IReadOnlyCollection<OrderWarehouseAvailability> Warehouses { get; init; } = [];

    /// <summary>
    /// For retailer requests, the effective MLOR threshold and the highest remaining shelf life
    /// at estimated delivery among batches rejected by the MLOR filter, in hours.
    /// Null when there are no such batches. Compare EligibleQuantity with cart demand separately.
    /// </summary>
    public OrderAvailabilityMlorShortfall? MlorShortfall { get; init; }
}
public sealed record OrderAvailabilityResult(DateTimeOffset CheckedAt, IReadOnlyCollection<OrderAvailabilityItem> Items);

public sealed class OrderAvailabilityService(
    IOrderStore store, OrderService orders, AllocationPolicyService policy, TimeProvider timeProvider)
{
    public async Task<OrderAvailabilityResult> CheckAsync(
        Guid retailerId, IReadOnlyCollection<Guid> productIds,
        Guid actorId, string role, CancellationToken cancellationToken)
    {
        if (retailerId == Guid.Empty || productIds is null || productIds.Count is < 1 or > 100 ||
            productIds.Any(id => id == Guid.Empty))
            throw OrderOperationException.Validation("Availability requires a store and 1 to 100 product IDs.");
        await orders.EnsurePricingScopeAsync(retailerId, actorId, role, cancellationToken);
        var now = timeProvider.GetUtcNow();
        var engine = new AllocationEngine(await policy.WeightsAsync(cancellationToken));
        var items = new List<OrderAvailabilityItem>();
        // Routes are SKU-independent. Retain them for this bounded request so
        // checking a catalog does not repeatedly call ETA/maps per SKU.
        using var routeCache = policy.CacheRoutes();
        foreach (var productId in productIds.Distinct())
        {
            var product = await store.FindPublishedProductAsync(productId, cancellationToken)
                ?? throw OrderOperationException.NotFound("Published product was not found.");
            var positions = await store.ListCandidatesAsync(productId, cancellationToken);
            var inventoryPositions = positions.Select(position =>
                new RealTimeInventoryCandidate(position.Batch, position.Balance,
                    position.Warehouse, product, position.WarehouseLatitude, position.WarehouseLongitude,
                    position.ActiveLockedQuantity)).ToArray();
            var candidates = await policy.CandidatesAsync(
                retailerId, inventoryPositions, now, cancellationToken);
            var mlor = await store.ResolveMlorAsync(retailerId, productId, now, cancellationToken);
            if (mlor is null)
            {
                items.Add(new(productId, product.Sku, 0)
                {
                    Warehouses = positions.GroupBy(p => p.Warehouse.Id)
                    .Select(g => new OrderWarehouseAvailability(g.Key, g.First().Warehouse.Code,
                        g.First().Warehouse.Name, 0,
                        candidates.FirstOrDefault(c => c.WarehouseId == g.Key && c.EstimatedArrivalAt.HasValue)?.DistanceMeters,
                        candidates.Where(c => c.WarehouseId == g.Key).All(engine.IsOutsideServiceRadius)
                            ? "OutsideServiceRadius" : "MissingMlor")).ToArray()
                });
                continue;
            }
            var result = engine.Allocate(new AllocationRequest(product.Sku, 1,
                product.ShelfLifeHours, mlor.MinimumLifeRatio, null, mlor.MinimumLifeHours), candidates);
            var eligibleIds = result.FilterTrace
                .Where(trace => trace.Stage == AllocationFilterStage.Delivery && trace.Passed)
                .Select(trace => trace.BatchId).ToHashSet();
            var warehouses = positions.GroupBy(p => p.Warehouse.Id).Select(group =>
            {
                var warehouse = group.First().Warehouse;
                var rows = candidates.Where(c => c.WarehouseId == group.Key).ToArray();
                var quantity = rows.Where(c => eligibleIds.Contains(c.BatchId)).Sum(c => c.AvailableQuantity);
                var failures = result.FilterTrace.Where(t => t.WarehouseId == group.Key && !t.Passed)
                    .Select(t => t.Reason).ToHashSet();
                var reason = quantity > 0 ? null
                    : rows.All(engine.IsOutsideServiceRadius) ? "OutsideServiceRadius"
                    : rows.All(c => c.AvailableQuantity <= 0) ? "NoIssuableStock"
                    : failures.Contains(AllocationFilterReason.OutsideServiceRadius) ? "OutsideServiceRadius"
                    : failures.Contains(AllocationFilterReason.RouteUnavailable) ? "RouteUnavailable"
                    : failures.Contains(AllocationFilterReason.BelowMlor) ? "BelowMlor" : "NoEligibleStock";
                return new OrderWarehouseAvailability(warehouse.Id, warehouse.Code, warehouse.Name,
                    quantity, rows.FirstOrDefault(c => c.EstimatedArrivalAt.HasValue)?.DistanceMeters, reason);
            }).OrderBy(w => w.EligibleQuantity > 0 ? 0 : 1).ThenBy(w => w.DistanceMeters ?? decimal.MaxValue)
                .ThenBy(w => w.WarehouseCode, StringComparer.Ordinal).ToArray();
            var bestRejected = role == SystemRoles.Retailer
                ? result.FilterTrace.Where(trace => trace.Reason == AllocationFilterReason.BelowMlor)
                    .MaxBy(trace => trace.RemainingShelfLifeHours)
                : null;
            items.Add(new(productId, product.Sku, warehouses.Sum(w => w.EligibleQuantity))
            {
                Warehouses = warehouses,
                MlorShortfall = bestRejected is
                    { RequiredShelfLifeHours: { } requiredHours, RemainingShelfLifeHours: { } remainingHours }
                    ? new(requiredHours, Math.Max(0m, remainingHours))
                    : null
            });
        }
        return new(now, role == SystemRoles.Sales ? items :
            items.Select(item => item with { Warehouses = [] }).ToArray());
    }
}
