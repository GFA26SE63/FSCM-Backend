using FSCM.Application.Features.AllocationRuns;
using FSCM.Application.Features.DeliveryEta;
using FSCM.Application.Features.Orders;
using FSCM.Application.Features.Shipments;
using FSCM.Domain.Allocation;
using FSCM.Domain.Entities;
using AllocationEntity = FSCM.Domain.Entities.Allocation;

namespace FSCM.UnitTests.AllocationRuns;

internal sealed class DeliveryGuardFixture : IDisposable
{
    internal static readonly DateTimeOffset Now = new(2027, 1, 10, 3, 0, 0, TimeSpan.Zero);
    internal static readonly Guid OrderId = Guid.Parse("b1000000-0000-0000-0000-000000000001");
    internal static readonly Guid ProductId = Guid.Parse("b2000000-0000-0000-0000-000000000001");
    internal static readonly Guid WarehouseId = Guid.Parse("b3000000-0000-0000-0000-000000000001");
    internal static readonly Guid RetailerId = Guid.Parse("b4000000-0000-0000-0000-000000000001");
    internal static readonly Guid BatchId = Guid.Parse("b5000000-0000-0000-0000-000000000001");
    internal static readonly Guid LineId = Guid.Parse("b6000000-0000-0000-0000-000000000001");
    internal SalesOrder Order { get; } = new() { Id = OrderId, RetailerId = RetailerId, RequestedDeliveryDate = new(2027, 1, 10), Status = "FinalApproved" };
    internal SalesOrderLine Line { get; } = new() { Id = LineId, SalesOrderId = OrderId, ProductId = ProductId,
        SkuSnapshot = "SKU-A", OrderedQuantity = 5m, MlorMinimumLifeRatio = 0.1m, MlorMinimumLifeHours = 30 };
    internal Batch Batch { get; } = new() { Id = BatchId, ProductId = ProductId, WarehouseId = WarehouseId, BatchCode = "B-001",
        Quantity = 5m, ProductionDate = new(2027, 1, 2), ExpirationDate = new(2027, 1, 11), ExpiryStatus = "Valid" };
    internal Warehouse Warehouse { get; } = new() { Id = WarehouseId, Code = "WH-001", IsActive = true };
    internal InventoryBalance Balance { get; } = new() { BatchId = BatchId,
        PhysicalQuantity = 5m, ReservedQuantity = 5m, AvailableQuantity = 0m };
    internal List<AllocationEntity> Allocations { get; } = [new() { Id = Guid.NewGuid(), SalesOrderLineId = LineId,
        BatchId = BatchId, WarehouseId = WarehouseId, AllocatedQuantity = 5m }];
    internal Shipment Shipment { get; } = new() { Id = Guid.NewGuid(), SalesOrderId = OrderId, WarehouseId = WarehouseId, Status = "Ready" };
    internal DeliveryGuardStore Store { get; } = new();
    internal GuardPolicy Policy { get; }
    private readonly CancellationTokenSource cancellation = new();
    internal CancellationToken Token => cancellation.Token;
    internal AllocationDeliveryGuard Service => new(Store, Policy, new Clock());
    internal DeliveryGuardFixture()
    {
        Store.View = new(Order, [new(Line, Allocations, null)], [], [], new Dictionary<Guid, string>(),
            new Dictionary<Guid, string>(), new Dictionary<Guid, int>());
        Store.Product = new() { Id = ProductId, Sku = "SKU-A", Name = "Product A", Unit = "Thùng", ShelfLifeHours = 240,
            Status = "Published", PublishedAt = Now.AddDays(-10) };
        Store.Positions.Add(new(Batch, Balance, Warehouse, null, null));
        Policy = new(Store);
        Policy.Pool.Add(new(BatchId, "B-001", WarehouseId, "WH-001", new(2027, 1, 11, 17, 0, 0, TimeSpan.Zero),
            0m, 1000m, Now, new(2027, 1, 10)));
        Policy.Route = Route(Now);
    }
    internal static EtaResult Route(DateTimeOffset arrival) => new(WarehouseId, RetailerId, 1000, true, 0m,
        new(Now, Now, Now, Now, Now, Now, arrival, 0, 0, 0, 0, 0, 0, 0), 1, 1, 1, "Estimate");
    internal Task Validate() => Service.ValidateAsync(OrderId, Token);
    internal ShipmentView ShipmentView() => new(Shipment, Order, Warehouse, "PICK-001",
        [new(LineId, 1, ProductId, "SKU-A", "Product A", BatchId, "B-001", 5m, 100m, 500m)]);
    internal Task Dispatch() => Service.ValidateDispatchAsync(ShipmentView(), Now, Token);
    internal async Task OrderError(string code, string message)
    {
        var error = await Assert.ThrowsAsync<OrderOperationException>(Validate);
        Assert.Equal(code, error.Code); Assert.Equal(message, error.Message); Unchanged();
    }
    internal async Task DispatchError(string message)
    {
        var error = await Assert.ThrowsAsync<ShipmentOperationException>(Dispatch);
        Assert.Equal("conflict", error.Code); Assert.Equal(message, error.Message); Unchanged();
    }
    internal void ReadOrder() => Assert.Equal((OrderId, false, Token), Assert.Single(Store.OrderReads));
    internal void ReadStock()
    {
        ReadOrder(); Assert.Equal((ProductId, Token), Assert.Single(Store.ProductReads));
        Assert.Equal((ProductId, Token), Assert.Single(Store.PositionReads));
    }
    internal void ReadCandidates()
    {
        ReadStock(); var call = Assert.Single(Policy.CandidateCalls);
        Assert.Equal(RetailerId, call.Retailer); Assert.Equal(Now, call.At); Assert.Equal(Token, call.Token);
        Assert.Equal(new[] { BatchId }, call.Positions.Select(p => p.Batch.Id));
        Assert.Equal(Token, Assert.Single(Policy.WeightCalls)); Assert.Empty(Policy.DispatchCalls);
    }
    internal void ReadDispatch()
    {
        ReadStock(); Assert.Equal((WarehouseId, RetailerId, Now, Token), Assert.Single(Policy.DispatchCalls));
        Assert.Equal(Token, Assert.Single(Policy.WeightCalls)); Assert.Empty(Policy.CandidateCalls);
    }
    internal void Unchanged()
    {
        Assert.Equal((5m, 5m, 0m), (Balance.PhysicalQuantity, Balance.ReservedQuantity, Balance.AvailableQuantity));
        Assert.All(Allocations, allocation => Assert.Equal(5m, allocation.AllocatedQuantity));
        Assert.Equal("Ready", Shipment.Status); Assert.Equal(0, Shipment.Version);
    }
    public void Dispose() => cancellation.Dispose();
    private sealed class Clock : TimeProvider { public override DateTimeOffset GetUtcNow() => Now; }
}

internal sealed class GuardPolicy(IOrderStore store) : AllocationPolicyService(store, null!)
{
    // Overrides a collaborator, never the AllocationDeliveryGuard target. All route
    // responses are fixed inputs; no ETA/transit/map service is executed.
    internal List<BatchCandidate> Pool { get; } = [];
    internal EtaResult? Route { get; set; }
    internal List<CancellationToken> WeightCalls { get; } = [];
    internal List<(Guid Retailer, RealTimeInventoryCandidate[] Positions, DateTimeOffset At, CancellationToken Token)> CandidateCalls { get; } = [];
    internal List<(Guid, Guid, DateTimeOffset, CancellationToken)> DispatchCalls { get; } = [];
    public override Task<AllocationWeights> WeightsAsync(CancellationToken ct)
    { WeightCalls.Add(ct); return Task.FromResult(new AllocationWeights()); }
    public override Task<BatchCandidate[]> CandidatesAsync(Guid retailerId, IReadOnlyCollection<RealTimeInventoryCandidate> positions, DateTimeOffset at, CancellationToken ct)
    { CandidateCalls.Add((retailerId, positions.ToArray(), at, ct)); return Task.FromResult(Pool.ToArray()); }
    public override Task<EtaResult?> EstimateDispatchAsync(Guid warehouseId, Guid retailerId, DateTimeOffset departureAt, CancellationToken ct)
    { DispatchCalls.Add((warehouseId, retailerId, departureAt, ct)); return Task.FromResult(Route); }
}

internal sealed partial class DeliveryGuardStore : IOrderStore
{
    internal OrderView? View { get; set; }
    internal Product? Product { get; set; }
    internal List<OrderInventoryCandidate> Positions { get; } = [];
    internal List<(Guid, bool, CancellationToken)> OrderReads { get; } = [];
    internal List<(Guid, CancellationToken)> ProductReads { get; } = [];
    internal List<(Guid, CancellationToken)> PositionReads { get; } = [];
    public Task<OrderView?> FindAsync(Guid orderId, bool forUpdate, CancellationToken cancellationToken)
    { OrderReads.Add((orderId, forUpdate, cancellationToken)); return Task.FromResult(View); }
    public Task<Product?> FindPublishedProductAsync(Guid productId, CancellationToken cancellationToken)
    { ProductReads.Add((productId, cancellationToken)); return Task.FromResult(Product); }
    public Task<IReadOnlyCollection<OrderInventoryCandidate>> ListCandidatesAsync(Guid productId, CancellationToken cancellationToken)
    { PositionReads.Add((productId, cancellationToken)); return Task.FromResult<IReadOnlyCollection<OrderInventoryCandidate>>(Positions); }
}
