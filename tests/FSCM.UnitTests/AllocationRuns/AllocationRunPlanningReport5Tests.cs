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
    [Trait("Report5Case", "UT-Allocation Run Planning-UTCID01")]
    public async Task Accepted_so_starts_its_own_allocation_attempt_at_09_01_05_without_a_batch_window()
    {
        var fixture = new Fixture();

        await fixture.Service.AllocateAsync(fixture.Order.Id, fixture.ActorId, default);

        var run = Assert.Single(fixture.Store.Runs);
        Assert.Equal(AcceptedAt, fixture.Order.AcceptedAt);
        Assert.Equal(AcceptedAt, run.StartedAt);
        Assert.Equal(fixture.Order.Id, run.SalesOrderId);
        Assert.Equal("ALT-DH-PLANNING-01", run.RunCode);
        Assert.Equal(AllocationRunStatuses.Succeeded, run.Status);
        Assert.Equal(OrderStatuses.Quoted, fixture.Order.Status);
        Assert.Single(fixture.Store.Reservations);
        Assert.Single(fixture.Store.Transactions);
        Assert.Single(fixture.Store.Quotes);
        Assert.Equal(1, fixture.Store.SaveCalls);
    }

    [Fact]
    [Trait("Report5Case", "UT-Allocation Run Planning-UTCID02")]
    public async Task Duplicate_delivery_returns_the_existing_result_without_a_second_reservation_effect()
    {
        var fixture = new Fixture();

        await fixture.Service.AllocateAsync(fixture.Order.Id, fixture.ActorId, default);
        var firstRun = Assert.Single(fixture.Store.Runs);
        var firstReservation = Assert.Single(fixture.Store.Reservations);
        var firstQuote = Assert.Single(fixture.Store.Quotes);
        var reservedAfterFirstDelivery = fixture.Balance.ReservedQuantity;

        await fixture.Service.AllocateAsync(fixture.Order.Id, fixture.ActorId, default);

        Assert.Same(firstRun, Assert.Single(fixture.Store.Runs));
        Assert.Same(firstReservation, Assert.Single(fixture.Store.Reservations));
        Assert.Same(firstQuote, Assert.Single(fixture.Store.Quotes));
        Assert.Single(fixture.Store.Allocations);
        Assert.Single(fixture.Store.Transactions);
        Assert.Equal(reservedAfterFirstDelivery, fixture.Balance.ReservedQuantity);
        Assert.Equal(10m, fixture.Balance.ReservedQuantity);
        Assert.Equal(1, fixture.Store.SaveCalls);
    }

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
    [Trait("Report5Case", "UT-Allocation Run Result-UTCID01")]
    public async Task Two_region_linked_warehouses_return_a_complete_quoted_result_with_locked_fragment_prices()
    {
        var fixture = new Fixture([6m, 4m]);

        await fixture.Service.AllocateAsync(fixture.Order.Id, fixture.ActorId, default);

        Assert.Equal(OrderStatuses.Quoted, fixture.Order.Status);
        var allocations = fixture.Store.Allocations.OrderBy(item => item.AllocationSequence).ToArray();
        Assert.Equal([6m, 4m], allocations.Select(item => item.AllocatedQuantity));
        Assert.Equal(2, allocations.Select(item => item.WarehouseId).Distinct().Count());
        Assert.Single(fixture.RegionIds.Distinct());
        Assert.All(allocations, item =>
        {
            Assert.Equal(100_000m, item.UnitPrice);
            Assert.Equal(100_000m, item.PostPromotionUnitPrice);
            Assert.Equal(item.AllocatedQuantity * item.UnitPrice, item.NetAmount);
            Assert.Equal(AcceptedAt, item.PricedAt);
            Assert.Equal(AllocationInventoryStatuses.Reserved, item.Status);
            Assert.Contains(fixture.Store.Reservations, reservation =>
                reservation.AllocationId == item.Id && reservation.BatchId == item.BatchId &&
                reservation.Quantity == item.AllocatedQuantity && reservation.Status == ReservationStatuses.Active);
        });
        Assert.Equal(10m, fixture.Store.Reservations.Sum(item => item.Quantity));
        Assert.Equal(1_000_000m, Assert.Single(fixture.Store.Quotes).TotalAmount);
        Assert.Equal(AllocationRunStatuses.Succeeded, Assert.Single(fixture.Store.Runs).Status);
    }

    [Fact]
    [Trait("Report5Case", "UT-Allocation Run Result-UTCID02")]
    public async Task Short_line_returns_out_of_stock_with_sku_and_missing_quantity_without_reservation_or_quote()
    {
        var fixture = new Fixture([6m, 3m]);

        await fixture.Service.AllocateAsync(fixture.Order.Id, fixture.ActorId, default);

        Assert.Equal(OrderStatuses.OutOfStock, fixture.Order.Status);
        var run = Assert.Single(fixture.Store.Runs);
        Assert.Equal(AllocationRunStatuses.OutOfStock, run.Status);
        Assert.Contains("SKU-PLANNING", run.FailureReason);
        Assert.Contains("Thiếu 1 thùng", run.FailureReason);
        Assert.Empty(fixture.Store.Allocations);
        Assert.Empty(fixture.Store.Reservations);
        Assert.Empty(fixture.Store.Transactions);
        Assert.Empty(fixture.Store.Quotes);
        Assert.All(fixture.Balances, balance => Assert.Equal(0m, balance.ReservedQuantity));
    }

    [Fact]
    [Trait("Report5Case", "UT-Allocation Run Result-UTCID04")]
    public async Task Failure_after_temporary_fragment_selection_rolls_back_to_zero_net_reservations()
    {
        var fixture = new Fixture([10m], includeUnfulfillableSecondLine: true);
        var physicalBefore = fixture.Balances.Sum(item => item.PhysicalQuantity);

        await fixture.Service.AllocateAsync(fixture.Order.Id, fixture.ActorId, default);

        Assert.Equal(OrderStatuses.OutOfStock, fixture.Order.Status);
        Assert.Equal(AllocationRunStatuses.OutOfStock, Assert.Single(fixture.Store.Runs).Status);
        Assert.Empty(fixture.Store.Allocations);
        Assert.Empty(fixture.Store.Reservations);
        Assert.Empty(fixture.Store.Transactions);
        Assert.Empty(fixture.Store.Quotes);
        Assert.Equal(physicalBefore, fixture.Balances.Sum(item => item.PhysicalQuantity));
        Assert.All(fixture.Balances, balance =>
        {
            Assert.Equal(0m, balance.ReservedQuantity);
            Assert.Equal(balance.PhysicalQuantity, balance.AvailableQuantity);
        });
        Assert.DoesNotContain(fixture.Store.History, item => item.ToStatus == OrderStatuses.Quoted);
    }

    [Fact]
    public async Task Order_audit_keeps_only_delivery_checks_and_saves_score_inputs()
    {
        var fixture = new Fixture([0m, 25m, 20m, 25m, 20m],
            distances: [1_000m, 30_001m, null, 30_000m, 1_000m],
            reserved: [0m, 0m, 0m, 3m, 0m], locked: [0m, 0m, 0m, 6m, 0m],
            expiredBatchIndex: 4);

        await fixture.Service.AllocateAsync(fixture.Order.Id, fixture.ActorId, default);

        Assert.Equal(OrderStatuses.Quoted, fixture.Order.Status);
        Assert.Equal(10m, Assert.Single(fixture.Store.Allocations).AllocatedQuantity);
        var audit = AllocationAudit.Read(Assert.Single(fixture.Store.Runs).AlgorithmSettings);
        Assert.NotNull(audit);
        var line = Assert.Single(audit.Lines);
        Assert.Equal(720, line.TotalShelfLifeHours);
        var filter = Assert.Single(line.Filters);
        Assert.Equal("LOT-PLANNING-4", filter.BatchCode);
        Assert.Equal(AllocationFilterStage.Delivery, filter.Stage);
        Assert.Equal(16m, filter.AvailableQuantity);
        Assert.Equal(12m, fixture.Balances[3].AvailableQuantity);
        fixture.Balances[3].AvailableQuantity = 0m;
        var reread = AllocationAudit.Read(Assert.Single(fixture.Store.Runs).AlgorithmSettings);
        Assert.NotNull(reread);
        Assert.Equal(16m, Assert.Single(Assert.Single(reread.Lines).Filters).AvailableQuantity);
        Assert.Equal(30_000m, filter.DistanceMeters);
        var score = Assert.Single(line.Scores);
        Assert.Equal(filter.BatchId, score.BatchId);
        Assert.Equal(10m, score.RemainingDemand);
        Assert.Equal(0m, score.DistanceScore);
        Assert.Equal(1m, score.CoverageScore);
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

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Shortages_retain_attempted_scores_but_no_priced_allocations(bool secondLineMissing)
    {
        var fixture = new Fixture([secondLineMissing ? 10m : 9m], includeUnfulfillableSecondLine: secondLineMissing);
        await fixture.Service.AllocateAsync(fixture.Order.Id, fixture.ActorId, default);
        var run = Assert.Single(fixture.Store.Runs);
        Assert.Equal(AllocationRunStatuses.OutOfStock, run.Status);
        var audit = Assert.IsType<AllocationRunAudit>(AllocationRunAudit.Read(run.AlgorithmSettings));
        Assert.Null(audit.QueuedAt);
        Assert.NotNull(audit.Allocations);
        Assert.Empty(audit.Allocations);
        Assert.True(Assert.Single(audit.Lines[0].Scores).Selected);
        Assert.Equal(1m, audit.Lines[^1].ShortageQuantity);
        Assert.Empty(fixture.Store.Allocations);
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
