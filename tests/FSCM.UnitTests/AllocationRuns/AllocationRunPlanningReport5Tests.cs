using FSCM.Application.Features.AllocationRuns;
using FSCM.Application.Features.Inventory;
using FSCM.Application.Features.Orders;
using FSCM.Application.Features.ShelfLifeDiscounts;
using FSCM.Domain.Allocation;
using FSCM.Domain.Entities;
using AllocationEntity = FSCM.Domain.Entities.Allocation;

namespace FSCM.UnitTests.AllocationRuns;

public sealed class AllocationRunPlanningReport5Tests
{
    private static readonly DateTimeOffset AcceptedAt =
        new(2026, 11, 18, 9, 1, 5, TimeSpan.FromHours(7));

    [Fact]
    [Trait("Report5Case", "UT-Allocation Run Planning-UTCID04")]
    public void Obsolete_global_batch_schedule_and_approval_commands_are_not_exposed()
    {
        var allocationCommands = typeof(IRealTimeAllocationService).GetMethods();
        var orderCommands = typeof(OrderService).GetMethods()
            .Where(method => method.DeclaringType == typeof(OrderService))
            .ToArray();

        var commandNames = allocationCommands.Concat(orderCommands)
            .Select(method => method.Name)
            .ToArray();

        Assert.Equal([nameof(IRealTimeAllocationService.AllocateAsync)],
            allocationCommands.Select(method => method.Name));
        Assert.DoesNotContain(commandNames, name =>
            name.Contains("Batch", StringComparison.OrdinalIgnoreCase) ||
            name.Contains("Schedule", StringComparison.OrdinalIgnoreCase) ||
            name.Contains("ApproveAllocation", StringComparison.OrdinalIgnoreCase) ||
            name.Contains("ApproveRun", StringComparison.OrdinalIgnoreCase));

        // Read commands remain present even though the obsolete bulk mutation contract is absent.
        Assert.Contains(nameof(OrderService.GetAsync), commandNames);
        Assert.Contains(nameof(OrderService.ListAsync), commandNames);
    }

    [Fact]
    public async Task Trace_records_inputs_eliminations_and_priced_lots_without_changing_order_detail()
    {
        var fixture = new Fixture([0m, 25m, 20m, 6m, 8m, 20m],
            distances: [1_000m, 30_001m, null, 30_000m, 1_000m, 1_000m], expiredBatchIndex: 5);
        fixture.Order.OrderCode = "YC-PLANNING";
        fixture.Order.RequestedDeliveryDate = new DateOnly(2026, 11, 19);
        var planner = (IPurchaseOrderPlanner)fixture.Service;
        await planner.PlanPurchaseOrderAsync(fixture.Order.Id, fixture.ActorId, AcceptedAt.AddMinutes(30), default);
        var run = Assert.Single(fixture.Store.Runs);
        var audit = Assert.IsType<AllocationRunAudit>(AllocationRunAudit.Read(run.AlgorithmSettings));

        Assert.Equal(AcceptedAt, audit.QueuedAt);
        Assert.False(audit.LockedPricing);
        var line = Assert.Single(audit.Lines);
        Assert.Equal(10m, line.OrderedQuantity);
        Assert.Equal(0.25m, line.MlorRatio);
        Assert.Equal(180m, line.RequiredShelfLifeHours);
        Assert.Equal(0m, line.ShortageQuantity);
        Assert.Equal(fixture.Order.RequestedDeliveryDate, line.DeliveryDeadline);
        Assert.NotNull(line.Excluded);
        Assert.Equal(4, line.Excluded.Count);
        Assert.Contains(line.Excluded, item => item.Reason == AllocationFilterReason.OutsideServiceRadius &&
            item.DistanceMeters == 30_001m);
        Assert.Contains(line.Excluded, item => item.Reason == AllocationFilterReason.RouteUnavailable &&
            item.DistanceMeters is null);
        Assert.Contains(line.Excluded, item => item.Reason == AllocationFilterReason.NoRemainingQuantity &&
            item.ExpiresAt < run.StartedAt);
        Assert.Equal(2, line.Filters.Count);
        Assert.All(line.Filters, item => Assert.True(item.ExpiresAt > run.StartedAt));
        Assert.Equal(2, line.Scores.Count(item => item.Selected));
        Assert.NotNull(audit.Allocations);
        Assert.Equal(2, audit.Allocations.Count);
        Assert.Equal(10m, audit.Allocations.Sum(item => item.Quantity));
        Assert.Equal(1_000_000m, audit.Allocations.Sum(item => item.NetAmount));
        Assert.Empty(fixture.Store.Reservations);
        var detail = Assert.IsType<AllocationAudit>(AllocationAudit.Read(run.AlgorithmSettings));
        Assert.Equal(line.Filters, Assert.Single(detail.Lines).Filters);
        var originalProjection = System.Text.Json.JsonSerializer.Serialize(detail, AllocationAudit.JsonOptions);
        Assert.DoesNotContain("excluded", originalProjection);
        Assert.DoesNotContain("allocations", originalProjection);
    }

    [Fact]
    public void Legacy_audit_does_not_invent_missing_quantities_prices_or_exclusions()
    {
        var legacy = AllocationRunAudit.Read("""
            {"weights":{"shelfLife":0.7,"distance":0.2,"coverage":0.1,"maximumDistanceMeters":30000},
             "lines":[{"lineId":"99999999-1111-1111-1111-222222222222","sku":"ABC","filters":[],"scores":[]}]}
            """);
        Assert.NotNull(legacy);
        Assert.Equal(.7m, legacy.Weights.ShelfLife);
        var line = Assert.Single(legacy.Lines);
        Assert.Null(line.Excluded);
        Assert.Null(line.OrderedQuantity);
        Assert.Null(line.ShortageQuantity);
        Assert.Null(legacy.Allocations);
        Assert.Null(AllocationRunAudit.Read("{}"));
        Assert.Null(AllocationRunAudit.Read("{"));
    }

    private sealed class Fixture
    {
        public Guid ActorId { get; } = Guid.NewGuid();
        public SalesOrder Order { get; }
        public InventoryBalance Balance => Balances[0];
        public IReadOnlyList<InventoryBalance> Balances { get; }
        public IReadOnlyList<Guid> RegionIds { get; }
        public RecordingStore Store { get; }
        public RealTimeAllocationService Service { get; }

        public Fixture(decimal[]? availableQuantities = null, bool includeUnfulfillableSecondLine = false,
            decimal?[]? distances = null, decimal[]? reserved = null, decimal[]? locked = null,
            int? expiredBatchIndex = null)
        {
            availableQuantities ??= [20m];
            var product = new Product
            {
                Id = Guid.NewGuid(), ProductCategoryId = Guid.NewGuid(), Sku = "SKU-PLANNING",
                Name = "Sản phẩm lập kế hoạch", ShelfLifeHours = 720, Status = ProductStatuses.Published
            };
            var regionId = Guid.NewGuid();
            var warehouses = availableQuantities.Select((_, index) => new Warehouse
            {
                Id = Guid.NewGuid(), RegionId = regionId, Code = $"WH-PLANNING-{index + 1}",
                Name = $"Kho lập kế hoạch {index + 1}", IsActive = true
            }).ToArray();
            var batches = availableQuantities.Select((quantity, index) => new Batch
            {
                Id = Guid.NewGuid(), ProductId = product.Id, WarehouseId = warehouses[index].Id,
                BatchCode = $"LOT-PLANNING-{index + 1}", ProductionDate = new DateOnly(2026, 11, 1),
                ExpirationDate = expiredBatchIndex == index ? new DateOnly(2026, 11, 17) : new DateOnly(2026, 12, 15).AddDays(index),
                Quantity = quantity
            }).ToArray();
            Balances = batches.Select((batch, index) => new InventoryBalance
            {
                Id = Guid.NewGuid(), BatchId = batch.Id, PhysicalQuantity = availableQuantities[index],
                AvailableQuantity = availableQuantities[index] - (reserved?[index] ?? 0m), ReservedQuantity = reserved?[index] ?? 0m,
                Version = 1, UpdatedAt = AcceptedAt
            }).ToArray();
            RegionIds = warehouses.Select(item => item.RegionId).ToArray();
            Order = new SalesOrder
            {
                Id = Guid.NewGuid(), OrderCode = "DH-PLANNING", RetailerId = Guid.NewGuid(),
                Status = OrderStatuses.Allocating, AcceptedAt = AcceptedAt, ServerReceivedAt = AcceptedAt,
                Version = 1, CreatedAt = AcceptedAt, UpdatedAt = AcceptedAt,
                FinalPricePendingAllocation = true
            };
            var line = new SalesOrderLine
            {
                Id = Guid.NewGuid(), SalesOrderId = Order.Id, ProductId = product.Id, LineNumber = 1,
                SkuSnapshot = product.Sku, ProductNameSnapshot = product.Name, OrderedQuantity = 10m,
                UnitPrice = 100_000m, GrossAmount = 1_000_000m, NetAmount = 1_000_000m,
                MlorMinimumLifeRatio = 0.25m, MlorSourceScope = "Default", MlorSourceVersion = 1,
                PricedAt = AcceptedAt, MlorResolvedAt = AcceptedAt, CreatedAt = AcceptedAt,
                FinalPricePendingAllocation = true
            };
            var lines = new List<SalesOrderLine> { line };
            if (includeUnfulfillableSecondLine)
            {
                lines.Add(new SalesOrderLine
                {
                    Id = Guid.NewGuid(), SalesOrderId = Order.Id, ProductId = Guid.NewGuid(), LineNumber = 2,
                    SkuSnapshot = "SKU-MISSING", ProductNameSnapshot = "Sản phẩm thiếu", OrderedQuantity = 1m,
                    UnitPrice = 50_000m, GrossAmount = 50_000m, NetAmount = 50_000m,
                    MlorMinimumLifeRatio = 0.25m, MlorSourceScope = "Default", MlorSourceVersion = 1,
                    PricedAt = AcceptedAt, MlorResolvedAt = AcceptedAt, CreatedAt = AcceptedAt,
                    FinalPricePendingAllocation = true
                });
            }
            var candidates = batches.Select((batch, index) =>
                new RealTimeInventoryCandidate(batch, Balances[index], warehouses[index], product, null, null,
                    locked?[index] ?? 0m)).ToArray();
            Store = new RecordingStore(new(Order, lines, null, candidates, 1));
            var discounts = new ShelfLifeDiscountService(new NoDiscountStore(), new FixedClock(AcceptedAt));
            Service = new RealTimeAllocationService(Store, new AllocationPricingService(discounts),
                new FixedClock(AcceptedAt), new DeterministicPolicy(distances is null ? null :
                    warehouses.Select((warehouse, index) => (warehouse.Id, Distance: distances[index]))
                        .ToDictionary(item => item.Id, item => item.Distance)));
        }
    }

    private sealed class DeterministicPolicy(IReadOnlyDictionary<Guid, decimal?>? distances)
        : AllocationPolicyService(null!, null!)
    {

        public override Task<AllocationWeights> WeightsAsync(CancellationToken ct) =>
            Task.FromResult(new AllocationWeights(MaximumDistanceMeters: 30_000m));

        public override Task<BatchCandidate[]> CandidatesAsync(Guid retailerId,
            IReadOnlyCollection<RealTimeInventoryCandidate> positions, DateTimeOffset at, CancellationToken ct) =>
            Task.FromResult(positions.Select((position, index) =>
            {
                var distance = distances is null ? 1_000m + index : distances[position.Warehouse.Id];
                return new BatchCandidate(position.Batch.Id, position.Batch.BatchCode, position.Warehouse.Id,
                    position.Warehouse.Code, BatchExpiration.ExclusiveEnd(position.Batch.ExpirationDate),
                    position.IssuableQuantity, distance ?? 0m,
                    distance.HasValue ? at.AddHours(1) : null,
                    distance.HasValue ? DateOnly.FromDateTime(at.AddHours(8).DateTime) : null);
            }).ToArray());
    }

    private sealed class RecordingStore(RealTimeAllocationContext context) : IRealTimeAllocationStore
    {
        public List<AllocationRun> Runs { get; } = [];
        public List<AllocationEntity> Allocations { get; } = [];
        public List<Reservation> Reservations { get; } = [];
        public List<InventoryTransaction> Transactions { get; } = [];
        public List<SalesOrderQuote> Quotes { get; } = [];
        public List<OrderStatusHistory> History { get; } = [];
        public int SaveCalls { get; private set; }

        public Task<RealTimeAllocationContext?> LoadForUpdateAsync(Guid orderId, CancellationToken ct) =>
            Task.FromResult(orderId == context.Order.Id ? context : null);
        public Task<(string OrderCode, string Status)> ReadOrderStateAsync(Guid orderId, CancellationToken ct) =>
            Task.FromResult((context.Order.OrderCode, context.Order.Status));
        public void AddRun(AllocationRun run) => Runs.Add(run);
        public void AddAllocation(AllocationEntity allocation) => Allocations.Add(allocation);
        public void AddReservation(Reservation reservation) => Reservations.Add(reservation);
        public void AddTransaction(InventoryTransaction transaction) => Transactions.Add(transaction);
        public void AddQuote(SalesOrderQuote quote) => Quotes.Add(quote);
        public void AddHistory(OrderStatusHistory history) => History.Add(history);
        public Task SaveChangesAsync(CancellationToken ct) { SaveCalls++; return Task.CompletedTask; }
        public Task ExecuteInTransactionAsync(Func<CancellationToken, Task> operation, CancellationToken ct) => operation(ct);
        public void ClearTracking() { }
    }

    private sealed class NoDiscountStore : IShelfLifeDiscountStore
    {
        public Task<bool> ScopeIsUsableAsync(string scope, Guid id, CancellationToken ct) => Task.FromResult(true);
        public Task<ShelfLifeDiscountTableView?> FindCurrentAsync(CancellationToken ct) => Task.FromResult<ShelfLifeDiscountTableView?>(null);
        public Task<ShelfLifeDiscountTableView?> FindByVersionAsync(int version, CancellationToken ct) => Task.FromResult<ShelfLifeDiscountTableView?>(null);
        public Task<ShelfLifeDiscountTableView?> FindEffectiveAtAsync(DateTimeOffset at, CancellationToken ct) => Task.FromResult<ShelfLifeDiscountTableView?>(null);
        public Task<IReadOnlyCollection<ShelfLifeDiscountTableView>> ListAsync(CancellationToken ct) => Task.FromResult<IReadOnlyCollection<ShelfLifeDiscountTableView>>([]);
        public Task<ShelfLifeDiscountTable?> FindCurrentForUpdateAsync(CancellationToken ct) => Task.FromResult<ShelfLifeDiscountTable?>(null);
        public Task<int> MaxVersionAsync(CancellationToken ct) => Task.FromResult(0);
        public void AddTable(ShelfLifeDiscountTable table) { }
        public void AddTiers(IEnumerable<ShelfLifeDiscountTier> tiers) { }
        public void AddAuditLog(AuditLog auditLog) { }
        public Task SaveChangesAsync(CancellationToken ct) => Task.CompletedTask;
    }

    private sealed class FixedClock(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }
}
