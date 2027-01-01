using FSCM.Application.Features.AllocationRuns;
using FSCM.Application.Features.Loyalty;
using FSCM.Application.Features.Inventory;
using FSCM.Application.Features.Orders;
using FSCM.Application.Features.Picking;
using FSCM.Application.Features.WarehouseConfiguration;
using FSCM.Domain.Authorization;
using FSCM.Domain.Entities;
using FSCM.Domain.Allocation;
using DomainAllocation = FSCM.Domain.Entities.Allocation;

namespace FSCM.UnitTests.Orders;

public sealed class OrderServiceTests
{

    private sealed class InterruptOnceAllocator : IRealTimeAllocationService
    {
        public int Calls { get; private set; }
        public Task AllocateAsync(Guid id, Guid actor, CancellationToken ct)
        {
            if (++Calls == 1) throw new InvalidOperationException("Simulated failure after SO commit");
            return Task.CompletedTask;
        }
    }

    private sealed class StubAvailabilityPolicy(IOrderStore store) : AllocationPolicyService(null!, null!)
    {
        public override Task<AllocationWeights> WeightsAsync(CancellationToken ct) => Task.FromResult(new AllocationWeights());
        public override async Task<BatchCandidate[]> CandidatesAsync(Guid retailerId,
            IReadOnlyCollection<RealTimeInventoryCandidate> positions, DateTimeOffset at, CancellationToken ct)
        {
            var location = await store.FindRetailerLocationAsync(retailerId, ct);
            return positions.Select(p => new BatchCandidate(p.Batch.Id, p.Batch.BatchCode, p.Warehouse.Id, p.Warehouse.Code,
                new DateTimeOffset(p.Batch.ExpirationDate.ToDateTime(TimeOnly.MinValue), TimeSpan.Zero), p.IssuableQuantity,
                location is null || Math.Abs(location.Latitude - (p.WarehouseLatitude ?? 0)) > .1m ? 25000 : 5000,
                at.AddDays(1), DateOnly.FromDateTime(at.AddDays(1).UtcDateTime))).ToArray();
        }
    }

    private static readonly DateTimeOffset Now = new(2026, 10, 14, 3, 0, 0, TimeSpan.Zero);

    private static OrderAllocationFragmentView Fragment(
        Guid lineId, Guid batchId, Guid warehouseId, decimal quantity,
        decimal finalUnitPrice, decimal netAmount, int sequence) => new(
        Guid.NewGuid(), Guid.NewGuid(), lineId, batchId, $"BATCH-{sequence}", new DateOnly(2026, 11, 30),
        warehouseId, "WH-TD", quantity, sequence, 0.9m, 1000m, Now.AddHours(8), 500m,
        100m, 90m, 60m, Guid.NewGuid(), "Sku", "SKU001", 4,
        "Percentage", 10m, 10m, finalUnitPrice, netAmount, "Giảm giá theo hạn sử dụng");

    private sealed class Fixture
    {
        public Guid SalesUserId { get; } = Guid.NewGuid();
        public Guid OperatorUserId { get; } = Guid.NewGuid();
        public FakeStore Store { get; }
        public FakeInventoryLifecycle Inventory { get; }
        public FakePickingPlan PickingPlan { get; }
        public OrderService Service { get; }
        public bool TerritoryAllowed { get => Store.TerritoryAllowed; set => Store.TerritoryAllowed = value; }

        public FakeOrderReleaseStore Release { get; }

        public Fixture(decimal physicalQuantity = 50, IRealTimeAllocationService? allocator = null)
        {
            Store = new FakeStore(SalesUserId, physicalQuantity);
            Inventory = new FakeInventoryLifecycle(Store);
            PickingPlan = new FakePickingPlan();
            Release = new FakeOrderReleaseStore();
            // Releasing what a run holds is covered by OrderReleaseServiceTests; here the fake
            // holds nothing, so cancelling reports zero released and these tests stay about the
            // order's own state machine.
            Service = new OrderService(Store, new FakePricing(), Inventory, PickingPlan,
                new OrderReleaseService(Release, new FixedTimeProvider(Now)), new FixedTimeProvider(Now), allocator);
        }

        public CreateAssistedOrderData Request(int quantity) => new(
            Guid.Parse("10000000-0000-0000-0000-000000000001"),
            Store.Retailer.Id,
            OrderPaymentMethods.Credit,
            new DateOnly(2026, 10, 20),
            null,
            "Giao trong giờ hành chính",
            [new CreateOrderLineData(Store.Product.Id, quantity)]);

        public Task<OrderDetailResult> CreateAsync(int quantity) =>
            Service.CreateAsync(Request(quantity), SalesUserId, default);

        public SubmitOfflineOrderData OfflineRequest(int quantity, decimal estimate) => new(
            Guid.Parse("10000000-0000-0000-0000-000000000002"),
            Store.Retailer.Id,
            OrderPaymentMethods.Credit,
            new DateOnly(2026, 10, 20),
            null,
            "Đơn nháp offline",
            estimate,
            [new CreateOrderLineData(Store.Product.Id, quantity)],
            "123",
            false,
            [new OfflineExpectedConditionData(Store.Product.Id, 90m, 2, 0.25m)]);

        public Task<OrderDetailResult> SubmitOfflineAsync(int quantity, decimal estimate) =>
            Service.SubmitOfflineAsync(OfflineRequest(quantity, estimate), SalesUserId, default);
    }

    private sealed class FakePickingPlan : IPickingPlanService
    {
        public int Calls { get; private set; }
        public int CancelCalls { get; private set; }

        public Task CreateForApprovedOrderAsync(
            OrderView order, DateTimeOffset now, CancellationToken cancellationToken)
        {
            Calls++;
            return Task.CompletedTask;
        }

        public Task CancelForOrderAsync(
            Guid orderId, DateTimeOffset now, CancellationToken cancellationToken)
        {
            CancelCalls++;
            return Task.CompletedTask;
        }
    }

    private sealed class FakeStore : IOrderStore
    {
        private readonly Guid salesUserId;
        public Retailer Retailer { get; }
        public Product Product { get; }
        public Warehouse Warehouse { get; }
        public Batch Batch { get; }
        public InventoryBalance Balance { get; }
        public MapLocation RetailerLocation { get; }
        public bool TerritoryAllowed { get; set; } = true;
        public List<OrderInventoryCandidate> AdditionalCandidates { get; } = [];
        public decimal ActiveLockedQuantity { get; set; }
        public bool MlorConfigured { get; set; } = true;
        public Dictionary<string, string> Configurations { get; } = new(StringComparer.Ordinal)
        {
            [BusinessConfigurationKeys.AllocationWeights] = "{\"expiry\":0.5,\"distance\":0.3,\"coverage\":0.2}",
            [BusinessConfigurationKeys.ServiceRadiusMeters] = "20000",
            [BusinessConfigurationKeys.DefaultMlorRatio] = "0.25",
            [BusinessConfigurationKeys.OrderBufferStockCartons] = "0",
            [BusinessConfigurationKeys.OrderStepCartons] = "1"
        };
        public List<SalesOrder> Orders { get; } = [];
        public List<SalesOrderLine> Lines { get; } = [];
        public List<DomainAllocation> Allocations { get; } = [];
        public List<OrderPromotion> Promotions { get; } = [];
        public List<OrderStatusHistory> History { get; } = [];
        public List<AuditLog> Audits { get; } = [];
        public List<LoyaltyProgram> LoyaltyPrograms { get; } = [];
        public Task<IReadOnlyCollection<LoyaltyProgram>> ListEligibleLoyaltyProgramsAsync(Guid retailerId, DateTimeOffset at, CancellationToken ct) =>
            Task.FromResult<IReadOnlyCollection<LoyaltyProgram>>(LoyaltyPrograms.ToArray());
        public OrderAllocationReadContext? ReadContext { get; set; }

        public FakeStore(Guid salesUserId, decimal physicalQuantity)
        {
            this.salesUserId = salesUserId;
            Retailer = new Retailer
            {
                Id = Guid.NewGuid(),
                Code = "10004127",
                Name = "Cửa hàng An Phú",
                Address = "Thành phố Hồ Chí Minh",
                Status = "Active",
                CreditTermDays = 14
            };
            Product = new Product
            {
                Id = Guid.NewGuid(),
                Sku = "SKU001",
                Name = "Sữa tươi 1 lít",
                Status = ProductStatuses.Published,
                ShelfLifeHours = 720
            };
            Warehouse = new Warehouse { Id = Guid.NewGuid(), Code = "WH-TD", Name = "Kho vùng Thủ Đức", IsActive = true };
            Batch = new Batch
            {
                Id = Guid.NewGuid(),
                WarehouseId = Warehouse.Id,
                ProductId = Product.Id,
                BatchCode = "WH-TD-SKU001-30112026",
                ExpirationDate = new DateOnly(2026, 11, 30),
                Quantity = physicalQuantity
            };
            Balance = new InventoryBalance
            {
                Id = Guid.NewGuid(),
                BatchId = Batch.Id,
                PhysicalQuantity = physicalQuantity,
                AvailableQuantity = physicalQuantity
            };
            RetailerLocation = new MapLocation
            {
                Id = Guid.NewGuid(),
                RetailerId = Retailer.Id,
                Latitude = 10.802m,
                Longitude = 106.743m
            };
        }

        public Task<SalesOrder?> FindByClientOrderKeyAsync(Guid clientOrderKey, CancellationToken cancellationToken) =>
            Task.FromResult(Orders.SingleOrDefault(item => item.ClientOrderKey == clientOrderKey));
        public Guid? ResponsibleSalesUserId { get; set; }

        public Task<OrderRetailerContext?> FindLinkedRetailerContextAsync(Guid userId, Guid retailerId, CancellationToken cancellationToken) =>
            Task.FromResult<OrderRetailerContext?>(Retailer.UserAccountId == userId && retailerId == Retailer.Id
                ? new(Retailer, Guid.Parse("20000000-0000-0000-0000-000000000001"), ResponsibleSalesUserId) : null);
        public Task<OrderRetailerContext?> FindRetailerContextAsync(Guid userId, Guid retailerId, CancellationToken cancellationToken) =>
            Task.FromResult<OrderRetailerContext?>(TerritoryAllowed && userId == salesUserId && retailerId == Retailer.Id
                ? new(Retailer, Guid.Parse("20000000-0000-0000-0000-000000000001")) : null);
        public Task<Product?> FindPublishedProductAsync(Guid productId, CancellationToken cancellationToken) =>
            Task.FromResult<Product?>(productId == Product.Id ? Product : null);
        public Task<IReadOnlyCollection<OrderInventoryCandidate>> ListCandidatesAsync(Guid productId, CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyCollection<OrderInventoryCandidate>>(
                [new(Batch, Balance, Warehouse, 10.802m, 106.743m, ActiveLockedQuantity), .. AdditionalCandidates]);
        public Task<MapLocation?> FindRetailerLocationAsync(Guid retailerId, CancellationToken cancellationToken) =>
            Task.FromResult<MapLocation?>(retailerId == Retailer.Id ? RetailerLocation : null);
        public Task<OrderMlorSnapshot?> ResolveMlorAsync(
            Guid retailerId, Guid productId, DateTimeOffset at, CancellationToken cancellationToken) =>
            Task.FromResult<OrderMlorSnapshot?>(MlorConfigured ? new(
                "Sku", Guid.Parse("30000000-0000-0000-0000-000000000001"), 2,
                null, 0.25m, null, at) : null);
        public Task<string?> FindConfigurationAsync(string key, CancellationToken cancellationToken) =>
            Task.FromResult(Configurations.GetValueOrDefault(key));
        public Task<string> NextOrderCodeAsync(CancellationToken cancellationToken) => Task.FromResult("DH-001030");
        public Task<OrderView?> FindAsync(Guid orderId, bool forUpdate, CancellationToken cancellationToken) =>
            Task.FromResult(ToView(Orders.SingleOrDefault(item => item.Id == orderId)));
        public Task<OrderView?> FindByCodeAsync(string orderCode, bool forUpdate, CancellationToken cancellationToken) =>
            Task.FromResult(ToView(Orders.SingleOrDefault(item => item.OrderCode == orderCode)));
        public Task<(IReadOnlyCollection<OrderView> Items, int TotalCount)> ListAsync(
            Guid actorUserId, string actorRole, OrderListQuery query, CancellationToken cancellationToken)
        {
            var items = Orders.Where(item => !query.CreatedByMe || item.CreatedByUserId == actorUserId)
                .Select(item => ToView(item)!).ToArray();
            return Task.FromResult<(IReadOnlyCollection<OrderView>, int)>((items, items.Length));
        }
        public Task<bool> CanViewAsync(OrderView order, Guid actorUserId, string actorRole, CancellationToken cancellationToken) =>
            Task.FromResult(actorRole is SystemRoles.Admin or SystemRoles.Operator || order.Order.CreatedByUserId == actorUserId);
        public void AddOrder(SalesOrder order) => Orders.Add(order);
        public void AddLine(SalesOrderLine line) => Lines.Add(line);
        public void AddAllocation(DomainAllocation allocation) => Allocations.Add(allocation);
        public void AddPromotion(OrderPromotion promotion) => Promotions.Add(promotion);
        public void AddHistory(OrderStatusHistory history) => History.Add(history);
        public void AddAuditLog(AuditLog auditLog) => Audits.Add(auditLog);
        public Task<AuditLog?> FindShortageRevisionAsync(Guid id, Guid key, CancellationToken ct) =>
            Task.FromResult(Audits.SingleOrDefault(x => x.EntityId == id && x.Action == "OrderShortageRevised" && x.Reason == "shortage:" + key.ToString("N")));
        public Task ReplaceUnallocatedLinesAsync(Guid id, CancellationToken ct)
        {
            var ids = Lines.Where(x => x.SalesOrderId == id).Select(x => x.Id).ToHashSet();
            Promotions.RemoveAll(x => ids.Contains(x.SalesOrderLineId));
            Lines.RemoveAll(x => x.SalesOrderId == id);
            return Task.CompletedTask;
        }
        public Task SaveChangesAsync(CancellationToken cancellationToken) => Task.CompletedTask;
        public Task ExecuteInTransactionAsync(
            Func<CancellationToken, Task> operation,
            CancellationToken cancellationToken) => operation(cancellationToken);
        public void ClearTracking() { }

        private OrderView? ToView(SalesOrder? order)
        {
            if (order is null) return null;
            var lines = Lines.Where(item => item.SalesOrderId == order.Id)
                .Select(line => new OrderLineView(line,
                    Allocations.Where(item => item.SalesOrderLineId == line.Id).ToArray(),
                    Promotions.SingleOrDefault(item => item.SalesOrderLineId == line.Id))).ToArray();
            return new OrderView(order, lines, History.Where(item => item.SalesOrderId == order.Id).ToArray(), [],
                new Dictionary<Guid, string> { [Batch.Id] = Batch.BatchCode },
                new Dictionary<Guid, string> { [Warehouse.Id] = Warehouse.Code },
                new Dictionary<Guid, int> { [Batch.Id] = Balance.Version })
            {
                AllocationContext = ReadContext
            };
        }
    }

    private sealed class FakePricing : IOrderPricingService
    {
        public Task<OrderPriceSnapshot> CalculateAsync(Guid productId, int quantity,
            Guid retailerId, DateTimeOffset pricedAt, CancellationToken cancellationToken)
        {
            var gross = quantity * 100m;
            return Task.FromResult(new OrderPriceSnapshot(100m, gross, 10m, gross * 0.1m,
                gross * 0.9m, Guid.Parse("50000000-0000-0000-0000-000000000001"),
                Now.AddDays(-30), null, Guid.NewGuid(), "Campaign", "KM-001",
                "Khuyến mãi tháng mười", 5m, Now.AddDays(-1), Now.AddDays(10)));
        }
    }

    private sealed class FakeInventoryLifecycle(FakeStore store) : IInventoryLifecycleService
    {
        public int ReserveCalls { get; private set; }
        public int ReleaseCalls { get; private set; }

        public Task<InventoryLifecycleResult> ReserveAsync(Guid allocationId, Guid actorUserId, int expectedVersion, CancellationToken cancellationToken)
        {
            ReserveCalls++;
            var allocation = store.Allocations.Single(item => item.Id == allocationId);
            store.Balance.ReservedQuantity += allocation.AllocatedQuantity;
            store.Balance.AvailableQuantity = store.Balance.PhysicalQuantity - store.Balance.ReservedQuantity;
            store.Balance.Version++;
            allocation.Status = AllocationInventoryStatuses.Reserved;
            return Task.FromResult(Result(allocation));
        }

        public Task<InventoryLifecycleResult> ReleaseAsync(Guid allocationId, Guid actorUserId, int expectedVersion, CancellationToken cancellationToken)
        {
            ReleaseCalls++;
            var allocation = store.Allocations.Single(item => item.Id == allocationId);
            if (allocation.Status == AllocationInventoryStatuses.Reserved)
            {
                store.Balance.ReservedQuantity -= allocation.AllocatedQuantity;
                store.Balance.AvailableQuantity = store.Balance.PhysicalQuantity - store.Balance.ReservedQuantity;
                store.Balance.Version++;
            }
            allocation.Status = AllocationInventoryStatuses.Released;
            return Task.FromResult(Result(allocation));
        }

        public Task<InventoryLifecycleResult> IssueAsync(Guid allocationId, Guid actorUserId, int expectedVersion, CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        private InventoryLifecycleResult Result(DomainAllocation allocation) => new(
            allocation.Id, allocation.BatchId, allocation.WarehouseId, allocation.AllocatedQuantity,
            allocation.Status, store.Balance.PhysicalQuantity, store.Balance.ReservedQuantity,
            store.Balance.AvailableQuantity, store.Balance.Version);
    }

    private sealed class FixedTimeProvider(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }
}
