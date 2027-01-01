using FSCM.Application.Features.Inventory;
using FSCM.UnitTests.Orders;
using FSCM.Application.Features.AllocationRuns;
using FSCM.Application.Features.Loyalty;
using FSCM.Application.Features.Shipments;
using FSCM.UnitTests.Loyalty;
using FSCM.Application.Features.Payments;
using FSCM.Application.Features.Orders;
using FSCM.Application.Features.Picking;
using FSCM.Application.Features.QrLabels;
using FSCM.Domain.Authorization;
using FSCM.Domain.Entities;

namespace FSCM.UnitTests.Shipments;

public sealed class ShipmentServiceTests
{

    private static readonly DateTimeOffset Now = new(2026, 10, 20, 9, 0, 0, TimeSpan.Zero);

    [Fact]
    public void Unresolved_delivery_exception_stays_in_the_active_dispatch_list()
    {
        var order = new SalesOrder { Id = Guid.NewGuid(), OrderCode = "DH-1" };
        var part = new ShipmentReadinessPartResult(Guid.NewGuid(), "SHIP-1", Guid.NewGuid(), "WH-A",
            ShipmentStatuses.Exception, "Hàng còn trên xe", true);
        Assert.False(ShipmentService.ComposeReadiness(order, [part], [], true).IsHistory);
    }

    [Theory]
    [InlineData(SystemRoles.Retailer)]
    [InlineData(SystemRoles.WarehouseKeeper)]
    [InlineData(SystemRoles.Sales)]
    public async Task Busy_transport_accepts_delegated_profiles_at_the_application_boundary(string role)
    {
        var result = await new Fixture().Service.GetBusyTransportAsync(role, default);
        Assert.NotNull(result);
    }

    private sealed class Fixture
    {
        public Guid WarehouseA { get; } = Guid.NewGuid();
        public Guid WarehouseB { get; } = Guid.NewGuid();
        public SalesOrder Order { get; }
        public Guid RetailerUserId { get; } = Guid.NewGuid();
        public FakeStore Store { get; }
        public ShipmentService Service { get; }

        public Driver DriverA { get; }
        public Vehicle VehicleA { get; }

        public Fixture()
        {
            Order = new SalesOrder
            {
                Id = Guid.NewGuid(), OrderCode = "DH-002001", Status = OrderStatuses.ConvertedToPo,
                PaymentMethod = OrderPaymentMethods.Credit, CreditTermDays = 7, FinalAmount = 1_000_000
            };
            Store = new FakeStore(Order);
            Store.ViewableOrders.Add(Order.Id);
            DriverA = new Driver
            {
                Id = Guid.NewGuid(),
                WarehouseId = WarehouseA,
                Code = "DRV-10",
                FullName = "Phạm Văn Chở",
                Phone = "0901222333",
                LicenseNumber = "GPLX-C-010",
                IsActive = true
            };
            VehicleA = new Vehicle
            {
                Id = Guid.NewGuid(),
                WarehouseId = WarehouseA,
                PlateNumber = "51D-100.10",
                VehicleType = "Xe tải 1 tấn",
                Capacity = 15,
                IsActive = true
            };
            Store.Drivers.Add(DriverA);
            Store.Vehicles.Add(VehicleA);
            PaymentStore = new FakePaymentStore(Order);
            PaymentStore.Payment = new Payment
            {
                Id = Guid.NewGuid(), SalesOrderId = Order.Id, Method = Order.PaymentMethod,
                Status = PaymentStatuses.Unpaid, Amount = Order.FinalAmount,
                AdjustedAmount = Order.FinalAmount, FinalApprovalReference = "PLAN-1"
            };
            // Completion and loyalty are not what these tests are about: both fakes know no
            // orders, so evaluating one is a no-op.
            Service = new ShipmentService(Store, PaymentStore,
                new PaymentPlanService(PaymentStore),
                new OrderCompletionService(
                    new FakeOrderCompletionStore(),
                    new LoyaltyAccrualService(new FakeLoyaltyAccrualStore(), new FixedTimeProvider(Now)),
                    new FixedTimeProvider(Now)),
                new FixedTimeProvider(Now));
        }

        public FakePaymentStore PaymentStore { get; private set; } = null!;

        /// <summary>A completed sheet whose shipment part has not been created yet (Sync repairs it).</summary>
        public void AddPendingPickingList(Guid warehouseId, decimal totalPicked) =>
            Store.PendingLists.Add(new PendingShipmentSource(
                Guid.NewGuid(), Order.Id, warehouseId, totalPicked));

        /// <summary>A completed sheet: the part exists the moment the warehouse closes it.</summary>
        public void AddCompletedPickingList(Guid warehouseId, decimal totalPicked) =>
            Store.Shipments.Add(new Shipment
            {
                Id = Guid.NewGuid(), SalesOrderId = Order.Id, WarehouseId = warehouseId,
                RunPickingListId = Guid.NewGuid(), ShipmentCode = $"SHIP-00300{Store.Shipments.Count}",
                Status = ShipmentStatuses.Ready, TotalQuantity = totalPicked, Version = 1
            });

        /// <summary>
        /// A warehouse that carries this order on a sheet it has not closed, so no shipment part
        /// exists for it. This is the state that used to be invisible to the readiness check.
        /// </summary>
        public void AddOpenPickingList(Guid warehouseId, string warehouseCode = "WH-OPEN",
            string pickingStatus = RunPickingListStatuses.Picking) =>
            Store.OpenPickingLists.Add(new ExpectedWarehousePart(
                warehouseId, warehouseCode, "PS-20261027-02", pickingStatus));

        /// <summary>A part that has been picked and whose stock is still held by the approval.</summary>
        public (Shipment Shipment, InventoryBalance Balance, Reservation Hold) AddReadyShipment(
            Guid warehouseId, decimal quantity, decimal onHand = 100m)
        {
            var shipment = new Shipment
            {
                Id = Guid.NewGuid(), SalesOrderId = Order.Id, WarehouseId = warehouseId,
                RunPickingListId = Guid.NewGuid(), ShipmentCode = $"SHIP-00200{Store.Shipments.Count}",
                Status = ShipmentStatuses.Ready, TotalQuantity = quantity, Version = 1
            };
            var batchId = Guid.NewGuid();
            var batch = new Batch
            {
                Id = batchId, WarehouseId = warehouseId, ProductId = Guid.NewGuid(), BatchCode = "LO-900",
                Quantity = onHand, StockStatus = BatchStockStatuses.InStock, Version = 1
            };
            var balance = new InventoryBalance
            {
                Id = Guid.NewGuid(), BatchId = batchId,
                PhysicalQuantity = onHand, ReservedQuantity = quantity,
                AvailableQuantity = onHand - quantity, Version = 1
            };
            var hold = new Reservation
            {
                Id = Guid.NewGuid(), AllocationRunAllocationId = Guid.NewGuid(), BatchId = batchId,
                Quantity = quantity, Status = ReservationStatuses.Active, ReservedAt = Now
            };
            Store.Shipments.Add(shipment);
            Store.Lines[shipment.Id] = [new ShipmentLineView(
                Guid.NewGuid(), 1, batch.ProductId, "SKU001", "Sữa chua", batchId, "LO-900",
                quantity, 10_000, quantity * 10_000)];
            Store.Issuable[shipment.Id] = [new ShipmentIssueRow(batchId, quantity, batch, balance, [hold])];
            return (shipment, balance, hold);
        }

        public (Shipment Shipment, ShipmentLineView Line, Guid BatchId, string QrCode)
            AddDeliveringShipment(decimal quantity)
        {
            Order.Status = OrderStatuses.Delivering;
            var shipment = new Shipment
            {
                Id = Guid.NewGuid(), SalesOrderId = Order.Id, WarehouseId = WarehouseA,
                RunPickingListId = Guid.NewGuid(), ShipmentCode = "SHIP-001000",
                Status = ShipmentStatuses.Delivering, TotalQuantity = quantity, Version = 2
            };
            var batchId = Guid.NewGuid();
            var line = new ShipmentLineView(Guid.NewGuid(), 1, Guid.NewGuid(), "SKU001", "Sữa chua",
                batchId, "LO-001", quantity, 10_000, quantity * 10_000);
            const string qrCode = "TEM-001000";
            Store.Shipments.Add(shipment);
            Store.Lines[shipment.Id] = [line];
            Store.Labels.Add(new ShipmentLabelView(new BatchQrLabel
            {
                Id = Guid.NewGuid(), BatchId = batchId, CurrentWarehouseId = WarehouseA,
                QrCode = qrCode, Quantity = quantity, Status = QrLabelStatuses.InTransit
            }, batchId));
            return (shipment, line, batchId, qrCode);
        }
    }

    private sealed class FakeStore(SalesOrder order) : IShipmentStore
    {
        public bool ReceiptInvoice { get; set; }
        public bool SkipReceiptKeyLookup { get; set; }
        public int PodClaimsCalls { get; private set; }
        public Task<bool> UsesReceiptInvoiceAsync(Guid orderId, CancellationToken ct) => Task.FromResult(ReceiptInvoice);
        public Task AddPodClaimsAsync(ShipmentView view, ReceiptConfirmation receipt,
            IReadOnlyCollection<ConfirmShipmentReceiptLineData> lines, IReadOnlyCollection<ShipmentLabelView> labels,
            PodInspectionData inspection, IReadOnlyCollection<FSCM.Application.Features.Storage.StoredImage> photos,
            Guid actor, DateTimeOffset now, CancellationToken ct)
        {
            PodClaimsCalls++;
            return Task.CompletedTask;
        }
        public bool TransportBusy { get; set; }
        public Guid? DeniedWarehouseId { get; set; }
        public Task<BusyTransportResult> ListBusyTransportAsync(CancellationToken ct, Guid actorId, string scopeProfile) =>
            Task.FromResult(new BusyTransportResult([], []));
        public Task<bool> IsTransportResourceBusyAsync(Guid driverId, Guid vehicleId, Guid? excludedShipmentId, CancellationToken ct) =>
            Task.FromResult(TransportBusy);
        public List<Shipment> Shipments { get; } = [];
        public List<OrderStatusHistory> History { get; } = [];
        public List<ReceiptConfirmation> Receipts { get; } = [];
        public List<ReceiptConfirmationItem> ReceiptLines { get; } = [];
        public List<ReceiptConfirmationQrLabel> ReceiptLabels { get; } = [];
        public List<ShipmentLabelView> Labels { get; } = [];
        public List<QrLabelEvent> LabelEvents { get; } = [];
        public Dictionary<Guid, IReadOnlyCollection<ShipmentLineView>> Lines { get; } = [];
        public List<PendingShipmentSource> PendingLists { get; } = [];

        /// <summary>
        /// Warehouses whose picking sheet has not closed yet, so they carry the order but have no
        /// shipment part. Production reads these from the sheets the approved plan produced.
        /// </summary>
        public List<ExpectedWarehousePart> OpenPickingLists { get; } = [];
        public HashSet<Guid> ViewableOrders { get; } = [];
        private int _nextCode = 1000;

        public Task<bool> CanAccessWarehouseAsync(Guid userId, string role, Guid warehouseId, CancellationToken cancellationToken) =>
            Task.FromResult(role is SystemRoles.Admin or SystemRoles.Operator || DeniedWarehouseId != warehouseId);

        public Task<bool> CanViewOrderAsync(Guid orderId, Guid userId, string role, CancellationToken cancellationToken) =>
            Task.FromResult(role is SystemRoles.Admin or SystemRoles.Operator || ViewableOrders.Contains(orderId));

        public Task<IReadOnlyCollection<ShipmentView>> ListAsync(
            Guid userId, string role, Guid? orderId, Guid? warehouseId, string? status, CancellationToken cancellationToken)
        {
            var query = Shipments.AsEnumerable();
            if (orderId.HasValue) query = query.Where(item => item.SalesOrderId == orderId.Value);
            if (warehouseId.HasValue) query = query.Where(item => item.WarehouseId == warehouseId.Value);
            if (!string.IsNullOrWhiteSpace(status)) query = query.Where(item => item.Status == status);
            return Task.FromResult<IReadOnlyCollection<ShipmentView>>(query.Select(ToView).ToArray());
        }

        public Task<ShipmentView?> FindByIdAsync(Guid id, bool forUpdate, CancellationToken cancellationToken) =>
            Task.FromResult(Shipments.SingleOrDefault(item => item.Id == id) is { } shipment ? ToView(shipment) : null);

        public Task<ShipmentView?> FindByReceiptOperationKeyAsync(string operationKey, CancellationToken cancellationToken) =>
            Task.FromResult(!SkipReceiptKeyLookup && Receipts.SingleOrDefault(item => item.OperationKey == operationKey) is { ShipmentId: { } shipmentId }
                ? ToView(Shipments.Single(item => item.Id == shipmentId)) : null);

        public Task<SalesOrder?> FindOrderForUpdateAsync(Guid orderId, CancellationToken cancellationToken) =>
            Task.FromResult(order.Id == orderId ? order : null);

        public Task<IReadOnlyCollection<ShipmentLabelView>> ListLabelsAsync(
            Guid shipmentId, bool forUpdate, CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyCollection<ShipmentLabelView>>(Labels.ToArray());

        public Task<IReadOnlyCollection<ExpectedWarehousePart>> ListExpectedWarehousesAsync(
            Guid orderId, CancellationToken cancellationToken)
        {
            // A warehouse that already has a part is expected by definition; OpenPickingLists adds
            // the ones still picking, which is the case the real query exists to cover.
            var covered = Shipments
                .Where(item => item.SalesOrderId == orderId)
                .Select(item => new ExpectedWarehousePart(
                    item.WarehouseId, "WH", $"PS-{item.ShipmentCode}", RunPickingListStatuses.Ready));
            var all = covered
                .Concat(OpenPickingLists)
                .GroupBy(item => item.WarehouseId)
                .Select(group => group.First())
                .ToArray();
            return Task.FromResult<IReadOnlyCollection<ExpectedWarehousePart>>(all);
        }

        public Task<IReadOnlyCollection<PendingShipmentSource>> ListPendingSourcesAsync(
            Guid? orderId, CancellationToken cancellationToken)
        {
            // A (order, warehouse) already covered by a shipment is no longer pending.
            var pending = PendingLists
                .Where(source => !Shipments.Any(s =>
                                     s.SalesOrderId == source.SalesOrderId && s.WarehouseId == source.WarehouseId) &&
                                 (!orderId.HasValue || source.SalesOrderId == orderId.Value))
                .ToArray();
            return Task.FromResult<IReadOnlyCollection<PendingShipmentSource>>(pending);
        }

        public Task<string> NextShipmentCodeAsync(CancellationToken cancellationToken) =>
            Task.FromResult($"SHIP-{_nextCode++:000000}");

        public Task<IReadOnlyCollection<Shipment>> ListByOrderAsync(Guid orderId, CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyCollection<Shipment>>(
                Shipments.Where(item => item.SalesOrderId == orderId).ToArray());

        public List<Driver> Drivers { get; } = [];
        public List<Vehicle> Vehicles { get; } = [];

        public Task<Driver?> FindDriverAsync(Guid id, CancellationToken cancellationToken) =>
            Task.FromResult(Drivers.SingleOrDefault(item => item.Id == id));

        public Task<Vehicle?> FindVehicleAsync(Guid id, CancellationToken cancellationToken) =>
            Task.FromResult(Vehicles.SingleOrDefault(item => item.Id == id));

        public Dictionary<Guid, IReadOnlyCollection<ShipmentIssueRow>> Issuable { get; } = [];
        public List<InventoryTransaction> InventoryTransactions { get; } = [];

        public Task<IReadOnlyCollection<ShipmentIssueRow>> ListIssuableAsync(
            Guid shipmentId, CancellationToken cancellationToken) =>
            Task.FromResult(Issuable.GetValueOrDefault(shipmentId) ?? []);

        public void AddInventoryTransaction(InventoryTransaction transaction) =>
            InventoryTransactions.Add(transaction);

        public void AddShipment(Shipment shipment) => Shipments.Add(shipment);
        public void AddReceipt(ReceiptConfirmation receipt) => Receipts.Add(receipt);
        public void AddReceiptLine(ReceiptConfirmationItem line) => ReceiptLines.Add(line);
        public void AddReceiptQrLabel(ReceiptConfirmationQrLabel qrLabel) => ReceiptLabels.Add(qrLabel);
        public void AddLabelEvent(QrLabelEvent labelEvent) => LabelEvents.Add(labelEvent);
        public void AddOrderHistory(OrderStatusHistory history) => History.Add(history);

        public Task SaveChangesAsync(CancellationToken cancellationToken) => Task.CompletedTask;
        public Task ExecuteInTransactionAsync(Func<CancellationToken, Task> operation, CancellationToken cancellationToken) =>
            operation(cancellationToken);
        public void ClearTracking() { }

        private ShipmentView ToView(Shipment shipment)
        {
            var warehouse = new Warehouse { Id = shipment.WarehouseId, Code = "WH", Name = "Kho" };
            var receipt = Receipts.SingleOrDefault(item => item.ShipmentId == shipment.Id);
            var receiptView = receipt is null ? null : new ShipmentReceiptView(
                receipt,
                ReceiptLines.Where(item => item.ReceiptConfirmationId == receipt.Id).ToArray(),
                ReceiptLabels.Where(item => item.ReceiptConfirmationId == receipt.Id)
                    .Select(link => Labels.Single(label => label.Label.Id == link.BatchQrLabelId).Label.QrCode)
                    .ToArray());
            var lines = Lines.GetValueOrDefault(shipment.Id) ?? [];
            if (receiptView is not null)
            {
                var actuals = receiptView.Lines.Where(item => item.SalesOrderLineId.HasValue)
                    .ToDictionary(item => (item.SalesOrderLineId!.Value, item.BatchId));
                lines = lines.Select(line => actuals.TryGetValue((line.OrderLineId, line.BatchId), out var actual)
                    ? line with
                    {
                        ReceivedQuantity = actual.ReceivedQuantity,
                        DamagedQuantity = actual.DamagedQuantity,
                        MissingQuantity = actual.MissingQuantity
                    }
                    : line).ToArray();
            }
            return new ShipmentView(shipment, order, warehouse, "PS-UNKNOWN", lines, receiptView);
        }
    }

    private sealed class FakePaymentStore(SalesOrder order) : FSCM.Application.Features.Payments.IPaymentStore
    {
        public FSCM.Domain.Entities.Payment? Payment { get; set; }
        private readonly Retailer _retailer = new() { Id = Guid.NewGuid(), UserAccountId = Guid.NewGuid() };

        public Task<FSCM.Application.Features.Payments.PaymentView?> FindByOrderAsync(
            Guid orderId, bool forUpdate, CancellationToken cancellationToken) =>
            Task.FromResult<FSCM.Application.Features.Payments.PaymentView?>(
                Payment is not null && orderId == order.Id
                    ? new(Payment, order, _retailer)
                    : null);

        public Task<FSCM.Application.Features.Payments.PaymentView?> FindByOperationKeyAsync(
            string operationKey, CancellationToken cancellationToken) =>
            Task.FromResult<FSCM.Application.Features.Payments.PaymentView?>(null);
        public Task<FSCM.Application.Features.Payments.PaymentView?> FindByPayOsOrderCodeAsync(
            long payOsOrderCode, bool forUpdate, CancellationToken cancellationToken) =>
            Task.FromResult<FSCM.Application.Features.Payments.PaymentView?>(null);
        public Task<IReadOnlyCollection<FSCM.Application.Features.Payments.PaymentView>> ListAsync(
            Guid actorUserId, string actorRole, CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyCollection<FSCM.Application.Features.Payments.PaymentView>>([]);
        public Task<bool> CanViewAsync(
            FSCM.Application.Features.Payments.PaymentView view, Guid actorUserId, string actorRole,
            CancellationToken cancellationToken) => Task.FromResult(true);
        public void Add(FSCM.Domain.Entities.Payment payment) { }
        public void AddReceipt(PaymentReceipt receipt, PaymentReceiptAllocation allocation) { }
        public Task<string> NextReceiptCodeAsync(DateTimeOffset issuedAt, CancellationToken ct) => throw new NotSupportedException();
        public void AddAuditLog(AuditLog auditLog) { }
        public Task SaveChangesAsync(CancellationToken cancellationToken) => Task.CompletedTask;
        public Task ExecuteInTransactionAsync(Func<CancellationToken, Task> operation, CancellationToken cancellationToken) =>
            operation(cancellationToken);
        public void ClearTracking() { }
    }

    private sealed class FixedTimeProvider(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }
}
