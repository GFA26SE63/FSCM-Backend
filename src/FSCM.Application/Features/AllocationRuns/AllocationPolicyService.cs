using System.Text.Json;
using FSCM.Application.Features.DeliveryEta;
using FSCM.Application.Features.Orders;
using FSCM.Domain.Allocation;
using FSCM.Application.Features.Maps;
using FSCM.Application.Features.Inventory;
using FSCM.Application.Features.Shipments;
using FSCM.Application.Features.TransitTables;

namespace FSCM.Application.Features.AllocationRuns;

/// <summary>The same published rules are used for availability, reservation and delivery rechecks.</summary>
public class AllocationPolicyService(IOrderStore store, DeliveryEtaService eta, MapService? maps = null)
{
    private readonly AsyncLocal<IDictionary<Guid, Task<EtaResult?>>?> routeCache = new();

    /// <summary>Shares warehouse-to-retailer routes for one bounded read operation.</summary>
    public IDisposable CacheRoutes()
    {
        var previous = routeCache.Value;
        routeCache.Value = new Dictionary<Guid, Task<EtaResult?>>();
        return new RouteCacheScope(routeCache, previous);
    }

    public virtual async Task<AllocationWeights> WeightsAsync(CancellationToken ct)
    {
        var weights = new AllocationWeights();
        if (await store.FindConfigurationAsync("allocation.weights", ct) is { } raw)
        {
            using var json = JsonDocument.Parse(raw);
            weights = weights with
            {
                ShelfLife = json.RootElement.GetProperty("expiry").GetDecimal(),
                Distance = json.RootElement.GetProperty("distance").GetDecimal(),
                Coverage = json.RootElement.GetProperty("coverage").GetDecimal()
            };
        }
        if (await store.FindConfigurationAsync("allocation.service_radius_meters", ct) is { } radius)
            weights = weights with { MaximumDistanceMeters = decimal.Parse(radius, System.Globalization.CultureInfo.InvariantCulture) };
        _ = new AllocationEngine(weights); // Validate published values before using them.
        return weights;
    }

    public virtual async Task<BatchCandidate[]> CandidatesAsync(Guid retailerId,
        IReadOnlyCollection<RealTimeInventoryCandidate> positions, DateTimeOffset at, CancellationToken ct)
    {
        var routes = new Dictionary<Guid, EtaResult?>();
        foreach (var warehouseId in positions.Select(p => p.Warehouse.Id).Distinct())
        {
            // An availability request commonly checks many SKUs for the same
            // retailer. The delivery route depends on the warehouse and the
            // retailer, not the SKU, so reuse the in-flight/completed lookup.
            // This also prevents a map-distance refresh for every SKU.
            Task<EtaResult?>? routeTask = null;
            if (this.routeCache.Value is not null)
                this.routeCache.Value.TryGetValue(warehouseId, out routeTask);
            if (routeTask is null)
            {
                routeTask = ResolveRouteAsync(warehouseId, retailerId, at, ct);
                this.routeCache.Value?[warehouseId] = routeTask;
            }
            routes[warehouseId] = await routeTask;
        }
        return positions.Select(p =>
        {
            var route = routes[p.Warehouse.Id];
            var arrival = route is { IsWithinServingDistance: true } ? route.Breakdown.EstimatedArrivalAt : (DateTimeOffset?)null;
            return new BatchCandidate(p.Batch.Id, p.Batch.BatchCode, p.Warehouse.Id, p.Warehouse.Code,
                BatchExpiration.ExclusiveEnd(p.Batch.ExpirationDate),
                p.IssuableQuantityAt(at), route?.DistanceMeters ?? 0, arrival,
                arrival.HasValue ? DateOnly.FromDateTime(arrival.Value.ToOffset(TimeSpan.FromHours(7)).DateTime) : null);
        }).ToArray();
    }

    private sealed class RouteCacheScope(
        AsyncLocal<IDictionary<Guid, Task<EtaResult?>>?> owner,
        IDictionary<Guid, Task<EtaResult?>>? previous) : IDisposable
    {
        public void Dispose() => owner.Value = previous;
    }

    public virtual Task<EtaResult?> EstimateDispatchAsync(Guid warehouseId, Guid retailerId,
        DateTimeOffset departureAt, CancellationToken ct) => ResolveRouteAsync(warehouseId, retailerId, departureAt, ct, departingNow: true);

    private async Task<EtaResult?> ResolveRouteAsync(Guid warehouseId, Guid retailerId,
        DateTimeOffset at, CancellationToken ct, bool departingNow = false)
    {
        ct.ThrowIfCancellationRequested();
        try { return await eta.EstimateAsync(new(warehouseId, retailerId, at, DepartingNow: departingNow), ct); }
        catch (DeliveryEtaOperationException e) when (e.Code is "not_found" or "conflict")
        {
            if (!e.CanRefreshDistance) return null;
        }
        catch (TransitTableOperationException e) when (e.Code == "not_found") { return null; }

        var allowStaleDistance = maps is null;
        if (maps is not null)
        {
            try { await maps.RefreshDistanceAsync(warehouseId, retailerId, ct); }
            catch (MapOperationException e) when (e.Code == "map_provider_error")
            {
                // Only provider outages permit fallback to the same verified coordinates.
                allowStaleDistance = true;
            }
            catch (MapOperationException e) when (e.Code is "not_found" or "conflict") { return null; }
        }

        // A provider can wrap request cancellation as a provider error. Never turn it into fallback.
        ct.ThrowIfCancellationRequested();
        try
        {
            return await eta.EstimateAsync(new(warehouseId, retailerId, at,
                AllowStaleDistance: allowStaleDistance, DepartingNow: departingNow), ct);
        }
        catch (DeliveryEtaOperationException e) when (e.Code is "not_found" or "conflict") { return null; }
        catch (TransitTableOperationException e) when (e.Code == "not_found") { return null; }
    }
}

public sealed class AllocationDeliveryGuard(IOrderStore store, AllocationPolicyService policy, TimeProvider clock)
{
    public async Task ValidateDispatchAsync(ShipmentView shipment, DateTimeOffset departureAt, CancellationToken ct,
        bool useOriginalDeadline = true)
    {
        var view = await store.FindAsync(shipment.Order.Id, false, ct)
            ?? throw ShipmentOperationException.Conflict("Không tìm thấy đơn để kiểm tra điều kiện giao.");
        var route = await policy.EstimateDispatchAsync(shipment.Shipment.WarehouseId, shipment.Order.RetailerId, departureAt, ct);
        if (route is not { IsWithinServingDistance: true })
            throw ShipmentOperationException.Conflict("Chuyến hàng không có tuyến giao hợp lệ để kiểm tra ETA/MLOR.");

        var arrival = route.EstimatedArrivalAt;
        var arrivalDate = DateOnly.FromDateTime(arrival.ToOffset(TimeSpan.FromHours(7)).DateTime);
        var engine = new AllocationEngine(await policy.WeightsAsync(ct));
        var deadline = !useOriginalDeadline || shipment.Shipment.ReplacementCaseId.HasValue ||
            shipment.Shipment.RetryOfShipmentId.HasValue || shipment.Shipment.BackorderPart > 0
            ? null : view.Order.RequestedDeliveryDate;
        foreach (var group in shipment.Lines.GroupBy(item => item.OrderLineId))
        {
            var line = view.Lines.SingleOrDefault(item => item.Line.Id == group.Key)?.Line
                ?? throw ShipmentOperationException.Conflict("Không tìm thấy dòng đơn của carton trên chuyến.");
            var product = await store.FindPublishedProductAsync(line.ProductId, ct)
                ?? throw ShipmentOperationException.Conflict("Sản phẩm không còn được phép giao.");
            var positions = await store.ListCandidatesAsync(product.Id, ct);
            foreach (var outgoing in group)
            {
                var position = positions.SingleOrDefault(item => item.Batch.Id == outgoing.BatchId &&
                    item.Warehouse.Id == shipment.Shipment.WarehouseId);
                if (position?.ProductionRecallHeld == true)
                    throw ShipmentOperationException.Conflict($"Lô {outgoing.BatchCode} đang bị giữ để thu hồi.");
                if (position is null || position.ActiveLockedQuantity > 0 || position.Batch.ExpiryStatus == BatchExpiryStatuses.Expired ||
                    !engine.Allocate(new(line.SkuSnapshot, outgoing.Quantity, product.ShelfLifeHours,
                            line.MlorMinimumLifeRatio, deadline, line.MlorMinimumLifeHours),
                        [new(position.Batch.Id, position.Batch.BatchCode, position.Warehouse.Id, position.Warehouse.Code,
                            BatchExpiration.ExclusiveEnd(position.Batch.ExpirationDate), outgoing.Quantity,
                            route.DistanceMeters, arrival, arrivalDate)]).IsFullyAllocated)
                    throw ShipmentOperationException.Conflict(
                        $"Lô {outgoing.BatchCode} của {line.SkuSnapshot} trên chuyến không còn đạt ETA/MLOR.");
            }
        }
    }

    public async Task ValidateAsync(Guid orderId, CancellationToken ct)
    {
        var view = await store.FindAsync(orderId, false, ct)
            ?? throw OrderOperationException.NotFound("Không tìm thấy đơn để kiểm tra điều kiện giao.");
        var engine = new AllocationEngine(await policy.WeightsAsync(ct));
        foreach (var line in view.Lines)
        {
            if (line.Allocations.Count == 0) continue;
            var product = await store.FindPublishedProductAsync(line.Line.ProductId, ct)
                ?? throw OrderOperationException.Conflict("Sản phẩm không còn được phép giao.");
            var positions = await store.ListCandidatesAsync(product.Id, ct);
            var candidates = await policy.CandidatesAsync(view.Order.RetailerId,
                positions.Where(p => line.Allocations.Any(a => a.BatchId == p.Batch.Id))
                    .Select(p => new RealTimeInventoryCandidate(p.Batch, p.Balance, p.Warehouse, product,
                        p.WarehouseLatitude, p.WarehouseLongitude)).ToArray(), clock.GetUtcNow(), ct);
            foreach (var allocation in line.Allocations)
            {
                if (positions.Any(p => p.Batch.Id == allocation.BatchId && p.ProductionRecallHeld))
                    throw OrderOperationException.Conflict($"Lô đã phân bổ của {line.Line.SkuSnapshot} đang bị giữ để thu hồi.");
                var candidate = candidates.SingleOrDefault(c => c.BatchId == allocation.BatchId);
                if (candidate is null || !engine.Allocate(new(line.Line.SkuSnapshot, allocation.AllocatedQuantity,
                        product.ShelfLifeHours, line.Line.MlorMinimumLifeRatio, view.Order.RequestedDeliveryDate, line.Line.MlorMinimumLifeHours),
                        [candidate with { AvailableQuantity = allocation.AllocatedQuantity }]).IsFullyAllocated)
                    throw OrderOperationException.Conflict($"Batch của {line.Line.SkuSnapshot} không còn đạt ETA/MLOR; cần xử lý lại trước khi thanh toán hoặc xuất kho.");
            }
        }
    }
}
