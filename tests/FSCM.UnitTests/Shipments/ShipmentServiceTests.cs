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
    [Fact]
    public async Task Pod_shortage_without_fake_scanned_carton_creates_claim_once_and_rejects_changed_replay()
    {
        var fixture = new Fixture();
        fixture.Store.ReceiptInvoice = true;
        var (shipment, line, batch, _) = fixture.AddDeliveringShipment(2);
        fixture.Store.Labels.Clear();
        for (var n = 1; n <= 2; n++) fixture.Store.Labels.Add(new(new BatchQrLabel
        {
            Id = Guid.NewGuid(), BatchId = batch, CurrentWarehouseId = fixture.WarehouseA,
            QrCode = $"CID-{n}", Quantity = 1, Status = QrLabelStatuses.InTransit
        }, batch));
        var request = new ConfirmShipmentReceiptData(["CID-1"], [new(line.OrderLineId, batch, 1, 0)],
            shipment.Version, "POD", new([], null, "Thiếu một thùng"));
        var result = await fixture.Service.ConfirmReceiptAsync(shipment.Id, request, "pod-shortage",
            fixture.RetailerUserId, SystemRoles.Retailer, default);
        Assert.Equal(ShipmentStatuses.Exception, result.Status);
        Assert.Equal(1, result.Receipt!.Lines.Single().MissingQuantity);
        Assert.Equal(1, fixture.Store.PodClaimsCalls);
        await fixture.Service.ConfirmReceiptAsync(shipment.Id, request, "pod-shortage",
            fixture.RetailerUserId, SystemRoles.Retailer, default);
        Assert.Equal(1, fixture.Store.PodClaimsCalls);
        Assert.Single(fixture.Store.Receipts);
        fixture.Store.SkipReceiptKeyLookup = true; // Simulate a pre-lock lookup that ran before the other commit.
        await fixture.Service.ConfirmReceiptAsync(shipment.Id, request, "pod-shortage",
            fixture.RetailerUserId, SystemRoles.Retailer, default);
        Assert.Equal(1, fixture.Store.PodClaimsCalls);
        await Assert.ThrowsAsync<ShipmentOperationException>(() => fixture.Service.ConfirmReceiptAsync(shipment.Id,
            request with { Inspection = new([], null, "Đổi lý do") }, "pod-shortage",
            fixture.RetailerUserId, SystemRoles.Retailer, default));
    }

    private static readonly DateTimeOffset Now = new(2026, 10, 20, 9, 0, 0, TimeSpan.Zero);

    [Fact]
    public async Task Sync_creates_one_shipment_per_completed_picking_list()
    {
        var fixture = new Fixture();
        // Order fans out across two warehouses → two completed picking lists.
        fixture.AddPendingPickingList(fixture.WarehouseA, totalPicked: 8);
        fixture.AddPendingPickingList(fixture.WarehouseB, totalPicked: 5);

        var result = await fixture.Service.SyncOrderAsync(fixture.Order.Id, SystemRoles.Operator, default);

        Assert.Equal(2, result.Count);
        Assert.All(result, item => Assert.Equal(ShipmentStatuses.Ready, item.Status));
        Assert.Contains(result, item => item.WarehouseId == fixture.WarehouseA && item.TotalQuantity == 8);
        Assert.Contains(result, item => item.WarehouseId == fixture.WarehouseB && item.TotalQuantity == 5);
    }

    [Fact]
    public async Task Sync_is_idempotent_across_repeated_calls()
    {
        var fixture = new Fixture();
        fixture.AddPendingPickingList(fixture.WarehouseA, totalPicked: 8);

        await fixture.Service.SyncOrderAsync(fixture.Order.Id, SystemRoles.Operator, default);
        await fixture.Service.SyncOrderAsync(fixture.Order.Id, SystemRoles.Operator, default);

        Assert.Single(fixture.Store.Shipments);
    }

    [Fact]
    public async Task Reading_shipments_never_creates_them()
    {
        var fixture = new Fixture();
        fixture.AddPendingPickingList(fixture.WarehouseA, totalPicked: 8);

        var result = await fixture.Service.ListAsync(
            Guid.Empty, SystemRoles.Operator, fixture.Order.Id, null, null, default);

        Assert.Empty(result);
        Assert.Empty(fixture.Store.Shipments);
    }

    [Fact]
    public async Task Sync_rejects_orders_outside_the_actor_scope()
    {
        var fixture = new Fixture();
        fixture.Store.ViewableOrders.Clear();

        var exception = await Assert.ThrowsAsync<ShipmentOperationException>(() =>
            fixture.Service.SyncOrderAsync(fixture.Order.Id, SystemRoles.Sales, default));

        Assert.Equal("forbidden", exception.Code);
    }

    [Fact]
    public async Task List_rejects_invalid_status_filter()
    {
        var fixture = new Fixture();

        var exception = await Assert.ThrowsAsync<ShipmentOperationException>(() =>
            fixture.Service.ListAsync(Guid.Empty, SystemRoles.Operator, null, null, "Nonsense", default));

        Assert.Equal("validation_error", exception.Code);
    }

    [Fact]
    public async Task Flag_exception_sets_status_and_reason()
    {
        var fixture = new Fixture();
        fixture.AddCompletedPickingList(fixture.WarehouseA, totalPicked: 8);
        var created = (await fixture.Service.ListAsync(
            Guid.Empty, SystemRoles.Operator, fixture.Order.Id, null, null, default)).Single();

        var result = await fixture.Service.FlagExceptionAsync(
            created.Id, new FlagShipmentExceptionData("Thiếu 2 thùng", created.Version),
            SystemRoles.Operator, default);

        Assert.Equal(ShipmentStatuses.Exception, result.Status);
        Assert.Equal("Thiếu 2 thùng", result.ExceptionReason);
    }

    [Fact]
    public async Task Flag_exception_rejects_stale_version()
    {
        var fixture = new Fixture();
        fixture.AddCompletedPickingList(fixture.WarehouseA, totalPicked: 8);
        var created = (await fixture.Service.ListAsync(
            Guid.Empty, SystemRoles.Operator, fixture.Order.Id, null, null, default)).Single();

        var exception = await Assert.ThrowsAsync<ShipmentOperationException>(() =>
            fixture.Service.FlagExceptionAsync(
                created.Id, new FlagShipmentExceptionData("Lý do", created.Version + 3),
                SystemRoles.Operator, default));

        Assert.Equal("conflict", exception.Code);
    }

    [Fact]
    public async Task Get_forbidden_when_role_cannot_view_order()
    {
        var fixture = new Fixture();
        fixture.AddCompletedPickingList(fixture.WarehouseA, totalPicked: 8);
        var created = (await fixture.Service.ListAsync(
            Guid.Empty, SystemRoles.Operator, fixture.Order.Id, null, null, default)).Single();
        fixture.Store.ViewableOrders.Clear();

        var exception = await Assert.ThrowsAsync<ShipmentOperationException>(() =>
            fixture.Service.GetAsync(created.Id, Guid.NewGuid(), SystemRoles.Retailer, default));

        Assert.Equal("forbidden", exception.Code);
    }

    [Fact]
    public async Task Assign_stores_driver_and_vehicle_snapshots_without_changing_status()
    {
        var fixture = new Fixture();
        fixture.AddCompletedPickingList(fixture.WarehouseA, totalPicked: 8);
        var created = (await fixture.Service.ListAsync(
            Guid.Empty, SystemRoles.Operator, fixture.Order.Id, null, null, default)).Single();

        var result = await fixture.Service.AssignAsync(
            created.Id, new AssignShipmentData(fixture.DriverA.Id, fixture.VehicleA.Id, created.Version),
            SystemRoles.Operator, default);

        Assert.Equal(fixture.DriverA.Id, result.DriverId);
        Assert.Equal("DRV-10", result.DriverCode);
        Assert.Equal("51D-100.10", result.PlateNumber);
        Assert.NotNull(result.AssignedAt);
        // F58: assignment does not move the shipment into Delivering.
        Assert.Equal(ShipmentStatuses.Ready, result.Status);
    }

    [Fact]
    public async Task Clearing_assignment_before_dispatch_preserves_issued_stock_and_records_reason()
    {
        var fixture = new Fixture();
        fixture.AddCompletedPickingList(fixture.WarehouseA, totalPicked: 8);
        var part = (await fixture.Service.ListAsync(
            Guid.Empty, SystemRoles.Operator, fixture.Order.Id, null, null, default)).Single();
        var assigned = await fixture.Service.AssignAsync(part.Id,
            new AssignShipmentData(fixture.DriverA.Id, fixture.VehicleA.Id, part.Version),
            SystemRoles.Operator, default);
        fixture.Store.Shipments.Single().Status = ShipmentStatuses.Issued;

        var result = await fixture.Service.AssignAsync(part.Id,
            new AssignShipmentData(null, null, assigned.Version, "Xe cần bảo trì"),
            SystemRoles.Operator, default, Guid.NewGuid());

        Assert.Equal(ShipmentStatuses.Issued, result.Status);
        Assert.Null(result.DriverId);
        Assert.Null(result.VehicleId);
        Assert.Null(result.AssignedAt);
        Assert.Contains("Xe cần bảo trì", fixture.Store.History.Single().Reason);
    }

    [Fact]
    public async Task Assign_rejects_driver_from_another_warehouse()
    {
        var fixture = new Fixture();
        fixture.AddCompletedPickingList(fixture.WarehouseA, totalPicked: 8);
        var created = (await fixture.Service.ListAsync(
            Guid.Empty, SystemRoles.Operator, fixture.Order.Id, null, null, default)).Single();
        var foreignDriver = new Driver
        {
            Id = Guid.NewGuid(), WarehouseId = fixture.WarehouseB, Code = "DRV-99",
            FullName = "Lạc kho", Phone = "0900000000", LicenseNumber = "X", IsActive = true
        };
        fixture.Store.Drivers.Add(foreignDriver);

        var exception = await Assert.ThrowsAsync<ShipmentOperationException>(() =>
            fixture.Service.AssignAsync(
                created.Id, new AssignShipmentData(foreignDriver.Id, fixture.VehicleA.Id, created.Version),
                SystemRoles.Operator, default));

        Assert.Equal("conflict", exception.Code);
    }

    [Fact]
    public async Task Delegated_keeper_assignment_uses_the_same_business_validation()
    {
        var fixture = new Fixture();
        fixture.AddCompletedPickingList(fixture.WarehouseA, totalPicked: 8);
        var created = (await fixture.Service.ListAsync(Guid.Empty, SystemRoles.Operator, fixture.Order.Id, null, null, default)).Single();
        var assigned = await fixture.Service.AssignAsync(created.Id,
            new AssignShipmentData(fixture.DriverA.Id, fixture.VehicleA.Id, created.Version), SystemRoles.WarehouseKeeper, default);
        Assert.Equal(fixture.DriverA.Id, assigned.DriverId);
        Assert.Equal(fixture.VehicleA.Id, assigned.VehicleId);
    }

    [Theory]
    [InlineData(SystemRoles.Admin)]
    [InlineData(SystemRoles.Operator)]
    [InlineData(SystemRoles.WarehouseKeeper)]
    public async Task Dispatch_moves_picked_labels_and_order_without_deducting_stock_twice(string actorRole)
    {
        var fixture = new Fixture();
        var (shipment, _, hold) = fixture.AddReadyShipment(fixture.WarehouseA, 8);
        var issued = await fixture.Service.ConfirmIssueAsync(
            shipment.Id, new ConfirmShipmentIssueData(shipment.Version), Guid.NewGuid(),
            SystemRoles.WarehouseKeeper, default);
        var label = new BatchQrLabel
        {
            Id = Guid.NewGuid(), BatchId = hold.BatchId, CurrentWarehouseId = fixture.WarehouseA,
            QrCode = "TEM-009001", Quantity = 8, Status = QrLabelStatuses.Picked, Version = 1
        };
        fixture.Store.Labels.Add(new ShipmentLabelView(label, hold.BatchId));
        var assigned = await fixture.Service.AssignAsync(
            shipment.Id, new AssignShipmentData(fixture.DriverA.Id, fixture.VehicleA.Id, issued.Version),
            SystemRoles.Operator, default);
        var inventoryTransactionsBeforeDispatch = fixture.Store.InventoryTransactions.Count;

        var result = await fixture.Service.DispatchAsync(
            shipment.Id, new DispatchShipmentData(assigned.Version), Guid.NewGuid(),
            actorRole, default);

        Assert.Equal(ShipmentStatuses.Delivering, result.Status);
        Assert.Equal(OrderStatuses.Delivering, fixture.Order.Status);
        Assert.Equal(QrLabelStatuses.InTransit, label.Status);
        Assert.Single(fixture.Store.LabelEvents);
        Assert.Equal(QrLabelEventTypes.Dispatched, fixture.Store.LabelEvents[0].EventType);
        Assert.Equal(inventoryTransactionsBeforeDispatch, fixture.Store.InventoryTransactions.Count);
    }

    [Fact]
    public async Task Dispatch_rejects_cartons_from_an_unexpected_batch_before_updating_inventory_or_labels()
    {
        var fixture = new Fixture();
        var (shipment, _, _) = fixture.AddReadyShipment(fixture.WarehouseA, 8);
        var issued = await fixture.Service.ConfirmIssueAsync(
            shipment.Id, new ConfirmShipmentIssueData(shipment.Version), Guid.NewGuid(),
            SystemRoles.WarehouseKeeper, default);
        var label = new BatchQrLabel
        {
            Id = Guid.NewGuid(), BatchId = Guid.NewGuid(), CurrentWarehouseId = fixture.WarehouseA,
            QrCode = "TEM-009001", Quantity = 8, Status = QrLabelStatuses.Picked, Version = 1
        };
        fixture.Store.Labels.Add(new ShipmentLabelView(label, label.BatchId));
        var assigned = await fixture.Service.AssignAsync(
            shipment.Id, new AssignShipmentData(fixture.DriverA.Id, fixture.VehicleA.Id, issued.Version),
            SystemRoles.Operator, default);
        var before = fixture.Store.InventoryTransactions.Count;

        var error = await Assert.ThrowsAsync<ShipmentOperationException>(() => fixture.Service.DispatchAsync(
            shipment.Id, new DispatchShipmentData(assigned.Version), Guid.NewGuid(), SystemRoles.Operator, default));

        Assert.Equal("conflict", error.Code);
        Assert.Equal(ShipmentStatuses.Issued, shipment.Status);
        Assert.Equal(QrLabelStatuses.Picked, label.Status);
        Assert.Equal(before, fixture.Store.InventoryTransactions.Count);
        Assert.Empty(fixture.Store.LabelEvents);
    }

    [Fact]
    public async Task Dispatch_rejects_an_issued_shipment_without_transport_assignment()
    {
        var fixture = new Fixture();
        var (shipment, _, _) = fixture.AddReadyShipment(fixture.WarehouseA, 8);
        var issued = await fixture.Service.ConfirmIssueAsync(
            shipment.Id, new ConfirmShipmentIssueData(shipment.Version), Guid.NewGuid(),
            SystemRoles.WarehouseKeeper, default);

        var exception = await Assert.ThrowsAsync<ShipmentOperationException>(() =>
            fixture.Service.DispatchAsync(
                shipment.Id, new DispatchShipmentData(issued.Version), Guid.NewGuid(),
                SystemRoles.Operator, default));

        Assert.Equal("conflict", exception.Code);
    }

    [Fact]
    public async Task Retailer_order_delivery_view_returns_shipments_and_payment_status()
    {
        var fixture = new Fixture();
        fixture.AddCompletedPickingList(fixture.WarehouseA, totalPicked: 8);
        fixture.AddCompletedPickingList(fixture.WarehouseB, totalPicked: 5);
        fixture.PaymentStore.Payment = new Payment
        {
            Id = Guid.NewGuid(),
            SalesOrderId = fixture.Order.Id,
            Method = "Credit",
            Status = "Unpaid",
            Amount = 1_000_000,
            AdjustedAmount = 1_000_000,
            ConfirmedAmount = 200_000,
            DueDate = new DateOnly(2026, 10, 10) // before "Now" (2026-10-20) → overdue
        };

        var result = await fixture.Service.GetRetailerOrderDeliveryAsync(
            fixture.Order.Id, Guid.NewGuid(), SystemRoles.Retailer, default);

        Assert.Equal(fixture.Order.OrderCode, result.OrderCode);
        Assert.Equal(2, result.Shipments.Count);
        Assert.NotNull(result.Payment);
        Assert.Equal("Overdue", result.Payment!.Status);
        Assert.Equal(800_000, result.Payment.OutstandingAmount);
        Assert.True(result.Payment.DaysOverdue > 0);
    }

    [Fact]
    public async Task Retailer_order_delivery_view_forbidden_when_not_viewable()
    {
        var fixture = new Fixture();
        fixture.Store.ViewableOrders.Clear();

        var exception = await Assert.ThrowsAsync<ShipmentOperationException>(() =>
            fixture.Service.GetRetailerOrderDeliveryAsync(
                fixture.Order.Id, Guid.NewGuid(), SystemRoles.Retailer, default));

        Assert.Equal("forbidden", exception.Code);
    }

    [Fact]
    public async Task Receipt_records_actuals_and_completes_order_when_all_shipments_are_received()
    {
        var fixture = new Fixture();
        var (shipment, line, batchId, qrCode) = fixture.AddDeliveringShipment(quantity: 8);

        var result = await fixture.Service.ConfirmReceiptAsync(
            shipment.Id,
            new ConfirmShipmentReceiptData([qrCode],
                [new ConfirmShipmentReceiptLineData(line.OrderLineId, batchId, 8, 0)],
                shipment.Version, "Đã nhận đủ"),
            "receipt-full-1", fixture.RetailerUserId, SystemRoles.Retailer, default);

        Assert.Equal(ShipmentStatuses.Received, result.Status);
        Assert.Equal(8, result.ReceivedQuantity);
        Assert.Equal(OrderStatuses.Delivered, fixture.Order.Status);
        Assert.NotNull(result.Receipt);
        Assert.Equal(0, result.Receipt!.Lines.Single().MissingQuantity);
        Assert.Equal(QrLabelStatuses.Delivered, fixture.Store.Labels.Single().Label.Status);
        Assert.Empty(fixture.Store.InventoryTransactions);
        Assert.Equal(0, fixture.PaymentStore.Payment!.ConfirmedAmount);
        Assert.Equal(PaymentStatuses.Unpaid, fixture.PaymentStore.Payment.Status);

        var retry = await fixture.Service.ConfirmReceiptAsync(
            shipment.Id,
            new ConfirmShipmentReceiptData([qrCode],
                [new ConfirmShipmentReceiptLineData(line.OrderLineId, batchId, 8, 0)],
                shipment.Version, "Đã nhận đủ"),
            "receipt-full-1", fixture.RetailerUserId, SystemRoles.Retailer, default);
        Assert.Equal(result.Receipt.Id, retry.Receipt!.Id);
        Assert.Single(fixture.Store.Receipts);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    public async Task Partial_delivery_outcome_keeps_refused_stock_in_transit_and_only_marks_actual_missing(int missing)
    {
        var fixture = new Fixture();
        var (shipment, line, batchId, _) = fixture.AddDeliveringShipment(quantity: 10);
        var stored = fixture.Store.Shipments.Single();
        stored.DispatchedAt = DateTimeOffset.UtcNow;
        stored.DriverId = fixture.DriverA.Id;
        stored.VehicleId = fixture.VehicleA.Id;
        fixture.Store.Labels.Clear();
        var codes = Enumerable.Range(1, 10).Select(i => $"CID-{i:D6}").ToArray();
        foreach (var code in codes)
            fixture.Store.Labels.Add(new ShipmentLabelView(new BatchQrLabel
            {
                Id = Guid.NewGuid(), BatchId = batchId, CurrentWarehouseId = fixture.WarehouseA,
                QrCode = code, Quantity = 1, Status = QrLabelStatuses.InTransit
            }, batchId));
        var data = new RecordDeliveryOutcomeData(Guid.NewGuid(), shipment.Version, "Khách nhận 6 thùng", "POD-1",
            codes[..6], codes[6..(10 - missing)], codes[(10 - missing)..], false);

        var result = await fixture.Service.RecordDeliveryOutcomeAsync(shipment.Id, data,
            fixture.RetailerUserId, SystemRoles.Retailer, default);
        var retry = await fixture.Service.RecordDeliveryOutcomeAsync(shipment.Id, data,
            fixture.RetailerUserId, SystemRoles.Retailer, default);

        Assert.Equal(ShipmentStatuses.Exception, result.Status);
        Assert.Equal(6, result.ReceivedQuantity);
        Assert.Equal(4 - missing, result.DeliveryOutcome!.OnVehicleQuantity);
        Assert.Equal(missing, result.DeliveryOutcome.MissingQuantity);
        Assert.Equal(result.DeliveryOutcome, retry.DeliveryOutcome);
        Assert.Equal(6 + missing, fixture.Store.LabelEvents.Count);
        Assert.Equal(4 - missing, fixture.Store.Labels.Count(label => label.Label.Status == QrLabelStatuses.InTransit));
        Assert.Equal(missing, fixture.Store.Labels.Count(label => label.Label.Status == QrLabelStatuses.Missing));
        Assert.Empty(fixture.Store.InventoryTransactions);
        Assert.NotEqual(OrderStatuses.Delivered, fixture.Order.Status);

        if (missing == 0)
        {
            var actorId = Guid.NewGuid();
            var schedule = await fixture.Service.ScheduleDeliveryRetryAsync(shipment.Id,
                new(result.Version, Now), actorId, SystemRoles.Operator, default);
            var retryShipment = await fixture.Service.StartDeliveryRetryAsync(shipment.Id, schedule.Version, actorId, SystemRoles.Operator, default);
            Assert.Equal(4, retryShipment.RetryQuantity);
            var confirmed = await fixture.Service.ConfirmReceiptAsync(shipment.Id,
                new(codes[6..], [new(line.OrderLineId, batchId, 4, 0)], retryShipment.Version, null),
                "partial-retry", fixture.RetailerUserId, SystemRoles.Retailer, default);
            Assert.Equal(10, confirmed.ReceivedQuantity);
            Assert.Equal(10, confirmed.Receipt!.QrCodes.Count);
            Assert.Equal(10, fixture.Store.LabelEvents.Count);
            Assert.Empty(fixture.Store.InventoryTransactions);
        }
    }

    [Fact]
    public async Task Refusal_can_be_scheduled_and_retried_without_a_second_stock_issue()
    {
        var fixture = new Fixture();
        var (part, line, batchId, qrCode) = fixture.AddDeliveringShipment(quantity: 8);
        var shipment = fixture.Store.Shipments.Single();
        shipment.DriverId = fixture.DriverA.Id;
        shipment.VehicleId = fixture.VehicleA.Id;
        shipment.DispatchedAt = Now.AddHours(-1);
        var refusal = new RecordDeliveryOutcomeData(Guid.NewGuid(), part.Version, "Khách vắng mặt", "Biên bản giao",
            [], [], [], true);
        var actor = Guid.NewGuid();
        var outcome = await fixture.Service.RecordDeliveryOutcomeAsync(part.Id, refusal, actor, SystemRoles.Operator, default);
        await Assert.ThrowsAsync<ShipmentOperationException>(() => fixture.Service.ResolveExceptionAsync(part.Id,
            new("Bỏ qua", outcome.Version), actor, SystemRoles.Operator, default));

        var scheduled = await fixture.Service.ScheduleDeliveryRetryAsync(part.Id,
            new(outcome.Version, Now), actor, SystemRoles.Operator, default);
        Assert.Equal(Now, scheduled.DeliveryOutcome!.ScheduledRetryAt);
        var retry = await fixture.Service.StartDeliveryRetryAsync(part.Id, scheduled.Version, actor, SystemRoles.Operator, default);
        Assert.Equal(ShipmentStatuses.Delivering, retry.Status);
        Assert.Equal(fixture.DriverA.Id, retry.DriverId);
        Assert.Equal(QrLabelStatuses.InTransit, fixture.Store.Labels.Single().Label.Status);
        Assert.Empty(fixture.Store.InventoryTransactions);
        Assert.Empty(fixture.Store.LabelEvents);

        var received = await fixture.Service.ConfirmReceiptAsync(part.Id,
            new([qrCode], [new(line.OrderLineId, batchId, 8, 0)], retry.Version, null),
            "refusal-retried", fixture.RetailerUserId, SystemRoles.Retailer, default);
        Assert.Equal(ShipmentStatuses.Received, received.Status);
        Assert.Equal(8, received.ReceivedQuantity);
        Assert.Contains(refusal.AttemptId.ToString(), shipment.DeliveryOutcomeJson);
    }

    [Fact]
    public void Unresolved_delivery_exception_stays_in_the_active_dispatch_list()
    {
        var order = new SalesOrder { Id = Guid.NewGuid(), OrderCode = "DH-1" };
        var part = new ShipmentReadinessPartResult(Guid.NewGuid(), "SHIP-1", Guid.NewGuid(), "WH-A",
            ShipmentStatuses.Exception, "Hàng còn trên xe", true);
        Assert.False(ShipmentService.ComposeReadiness(order, [part], [], true).IsHistory);
    }

    [Fact]
    public async Task Retailer_cannot_record_an_outcome_for_another_order()
    {
        var fixture = new Fixture();
        var (shipment, _, _, _) = fixture.AddDeliveringShipment(quantity: 8);
        fixture.Store.ViewableOrders.Clear();
        var error = await Assert.ThrowsAsync<ShipmentOperationException>(() =>
            fixture.Service.RecordDeliveryOutcomeAsync(shipment.Id,
                new(Guid.NewGuid(), shipment.Version, "Từ chối", null, [], [], [], true),
                Guid.NewGuid(), SystemRoles.Retailer, default));
        Assert.Equal("forbidden", error.Code);
        Assert.Null(fixture.Store.Shipments.Single().DeliveryOutcomeJson);
    }

    [Fact]
    public async Task Receipt_with_missing_or_damaged_quantity_creates_shipment_exception()
    {
        var fixture = new Fixture();
        var (shipment, line, batchId, qrCode) = fixture.AddDeliveringShipment(quantity: 8);

        var result = await fixture.Service.ConfirmReceiptAsync(
            shipment.Id,
            new ConfirmShipmentReceiptData([qrCode],
                [new ConfirmShipmentReceiptLineData(line.OrderLineId, batchId, 6, 2)],
                shipment.Version, "Thiếu hai thùng, hai thùng hư"),
            "receipt-exception-1", fixture.RetailerUserId, SystemRoles.Retailer, default);

        Assert.Equal(ShipmentStatuses.Exception, result.Status);
        Assert.Equal(OrderStatuses.Delivered, fixture.Order.Status);
        var actual = Assert.Single(result.Receipt!.Lines);
        Assert.Equal(6, actual.ReceivedQuantity);
        Assert.Equal(2, actual.DamagedQuantity);
        Assert.Equal(2, actual.MissingQuantity);
    }

    [Fact]
    public async Task Receipt_with_partial_qr_labels_marks_scanned_delivered_and_unscanned_missing()
    {
        var fixture = new Fixture();
        var (shipment, line, batchId, _) = fixture.AddDeliveringShipment(quantity: 10);
        fixture.Store.Labels.Clear();
        var codes = Enumerable.Range(1, 10).Select(i => $"CID-261126-{i:D6}").ToArray();
        foreach (var code in codes)
        {
            fixture.Store.Labels.Add(new ShipmentLabelView(new BatchQrLabel
            {
                Id = Guid.NewGuid(), BatchId = batchId, CurrentWarehouseId = fixture.WarehouseA,
                QrCode = code, Quantity = 1, Status = QrLabelStatuses.InTransit
            }, batchId));
        }

        var scannedCodes = codes.Take(9).ToArray();
        var missingCode = codes[9];

        var result = await fixture.Service.ConfirmReceiptAsync(
            shipment.Id,
            new ConfirmShipmentReceiptData(scannedCodes,
                [new ConfirmShipmentReceiptLineData(line.OrderLineId, batchId, 9, 0)],
                shipment.Version, "Thiếu 1 thùng khi nhận"),
            "receipt-partial-qr-1", fixture.RetailerUserId, SystemRoles.Retailer, default);

        Assert.Equal(ShipmentStatuses.Exception, result.Status);
        Assert.Equal(9, result.ReceivedQuantity);
        Assert.Equal(OrderStatuses.Delivered, fixture.Order.Status);
        Assert.Equal(FSCM.Application.Features.Deliveries.ReceiptConfirmationStatuses.Exception, result.Receipt!.Status);
        var actual = Assert.Single(result.Receipt.Lines);
        Assert.Equal(9, actual.ReceivedQuantity);
        Assert.Equal(1, actual.MissingQuantity);
        Assert.Equal(9, fixture.Store.Labels.Count(l => l.Label.Status == QrLabelStatuses.Delivered));
        var missingLabel = Assert.Single(fixture.Store.Labels, l => l.Label.QrCode == missingCode);
        Assert.Equal(QrLabelStatuses.Missing, missingLabel.Label.Status);
        Assert.Contains(fixture.Store.LabelEvents,
            e => e.BatchQrLabelId == missingLabel.Label.Id && e.EventType == QrLabelEventTypes.Missing && e.ToStatus == QrLabelStatuses.Missing);
    }

    [Fact]
    public async Task Receipt_rejects_received_quantity_exceeding_scanned_qr_quantity()
    {
        var fixture = new Fixture();
        var (shipment, line, batchId, _) = fixture.AddDeliveringShipment(quantity: 10);
        fixture.Store.Labels.Clear();
        var codes = Enumerable.Range(1, 10).Select(i => $"CID-261126-{i:D6}").ToArray();
        foreach (var code in codes)
        {
            fixture.Store.Labels.Add(new ShipmentLabelView(new BatchQrLabel
            {
                Id = Guid.NewGuid(), BatchId = batchId, CurrentWarehouseId = fixture.WarehouseA,
                QrCode = code, Quantity = 1, Status = QrLabelStatuses.InTransit
            }, batchId));
        }

        var exception = await Assert.ThrowsAsync<ShipmentOperationException>(() =>
            fixture.Service.ConfirmReceiptAsync(
                shipment.Id,
                new ConfirmShipmentReceiptData(codes.Take(9).ToArray(),
                    [new ConfirmShipmentReceiptLineData(line.OrderLineId, batchId, 10, 0)],
                    shipment.Version, null),
                "receipt-exceed-scanned-1", fixture.RetailerUserId, SystemRoles.Retailer, default));

        Assert.Equal("validation_error", exception.Code);
        Assert.Empty(fixture.Store.Receipts);
    }

    [Fact]
    public async Task Receipt_rejects_actual_quantity_outside_invariant()
    {
        var fixture = new Fixture();
        var (shipment, line, batchId, qrCode) = fixture.AddDeliveringShipment(quantity: 8);

        var exception = await Assert.ThrowsAsync<ShipmentOperationException>(() =>
            fixture.Service.ConfirmReceiptAsync(
                shipment.Id,
                new ConfirmShipmentReceiptData([qrCode],
                    [new ConfirmShipmentReceiptLineData(line.OrderLineId, batchId, 5, 6)],
                    shipment.Version, null),
                "receipt-invalid-1", fixture.RetailerUserId, SystemRoles.Retailer, default));

        Assert.Equal("validation_error", exception.Code);
        Assert.Empty(fixture.Store.Receipts);
    }

    [Theory]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public async Task Receipt_rejects_lines_or_batches_outside_the_selected_shipment_without_side_effects(
        bool wrongLine, bool wrongBatch)
    {
        var fixture = new Fixture();
        var (shipment, line, batchId, qrCode) = fixture.AddDeliveringShipment(quantity: 8);
        var version = shipment.Version;

        var exception = await Assert.ThrowsAsync<ShipmentOperationException>(() =>
            fixture.Service.ConfirmReceiptAsync(shipment.Id,
                new ConfirmShipmentReceiptData([qrCode],
                    [new ConfirmShipmentReceiptLineData(
                        wrongLine ? Guid.NewGuid() : line.OrderLineId,
                        wrongBatch ? Guid.NewGuid() : batchId, 8, 0)],
                    version, null),
                "receipt-foreign-reference", fixture.RetailerUserId, SystemRoles.Retailer, default));

        Assert.Equal("validation_error", exception.Code);
        Assert.Empty(fixture.Store.Receipts);
        Assert.Empty(fixture.Store.InventoryTransactions);
        Assert.Empty(fixture.Store.LabelEvents);
        Assert.Equal(ShipmentStatuses.Delivering, shipment.Status);
        Assert.Equal(version, shipment.Version);
        Assert.Equal(QrLabelStatuses.InTransit, fixture.Store.Labels.Single().Label.Status);
    }

    [Fact]
    public async Task Receipt_rejects_out_of_scope_orders_and_wrong_qr_without_side_effects()
    {
        var fixture = new Fixture();
        var (shipment, line, batchId, _) = fixture.AddDeliveringShipment(quantity: 8);

        fixture.Store.ViewableOrders.Clear();
        var role = await Assert.ThrowsAsync<ShipmentOperationException>(() =>
            fixture.Service.ConfirmReceiptAsync(
                shipment.Id,
                new ConfirmShipmentReceiptData(["TEM-KHONG-THUOC-PHAN-GIAO"],
                    [new ConfirmShipmentReceiptLineData(line.OrderLineId, batchId, 8, 0)],
                    shipment.Version, null),
                "receipt-wrong-role", Guid.NewGuid(), SystemRoles.Sales, default));

        Assert.Equal("forbidden", role.Code);
        Assert.Empty(fixture.Store.Receipts);

        fixture.Store.ViewableOrders.Add(fixture.Order.Id);
        var qr = await Assert.ThrowsAsync<ShipmentOperationException>(() =>
            fixture.Service.ConfirmReceiptAsync(
                shipment.Id,
                new ConfirmShipmentReceiptData(["TEM-KHONG-THUOC-PHAN-GIAO"],
                    [new ConfirmShipmentReceiptLineData(line.OrderLineId, batchId, 8, 0)],
                    shipment.Version, null),
                "receipt-wrong-qr", fixture.RetailerUserId, SystemRoles.Retailer, default));

        Assert.Equal("validation_error", qr.Code);
        Assert.Empty(fixture.Store.Receipts);
        Assert.Empty(fixture.Store.InventoryTransactions);
        Assert.Equal(0, fixture.PaymentStore.Payment!.ConfirmedAmount);
        Assert.Equal(PaymentStatuses.Unpaid, fixture.PaymentStore.Payment.Status);
    }

    [Theory]
    [InlineData(50, 38, BatchStockStatuses.InStock)]
    [InlineData(12, 0, BatchStockStatuses.Depleted)]
    public async Task Issuing_a_part_updates_the_batch_balance_and_hold_together(
        int onHand, int expectedQuantity, string expectedStockStatus)
    {
        var fixture = new Fixture();
        var (shipment, balance, hold) = fixture.AddReadyShipment(fixture.WarehouseA, 12m, onHand);
        var batch = Assert.Single(fixture.Store.Issuable[shipment.Id]).Batch;

        await fixture.Service.ConfirmIssueAsync(
            shipment.Id, new ConfirmShipmentIssueData(shipment.Version),
            Guid.NewGuid(), SystemRoles.WarehouseKeeper, CancellationToken.None);

        // Approval raised Reserved and left OnHand alone; issuing is where both fall.
        Assert.Equal(expectedQuantity, balance.PhysicalQuantity);
        Assert.Equal(0m, balance.ReservedQuantity);
        Assert.Equal(expectedQuantity, balance.AvailableQuantity);
        Assert.Equal(balance.PhysicalQuantity, batch.Quantity);
        Assert.Equal(expectedStockStatus, batch.StockStatus);
        Assert.Equal(2, batch.Version);
        Assert.Equal(ReservationStatuses.Consumed, hold.Status);
        Assert.Equal(ShipmentStatuses.Issued, shipment.Status);
    }

    [Fact]
    public async Task Issuing_writes_one_stock_movement_naming_the_shipment()
    {
        var fixture = new Fixture();
        var (shipment, _, _) = fixture.AddReadyShipment(fixture.WarehouseA, 12m, onHand: 50m);

        await fixture.Service.ConfirmIssueAsync(
            shipment.Id, new ConfirmShipmentIssueData(shipment.Version),
            Guid.NewGuid(), SystemRoles.WarehouseKeeper, CancellationToken.None);

        var movement = Assert.Single(fixture.Store.InventoryTransactions);
        Assert.Equal(InventoryTransactionTypes.OrderIssue, movement.TransactionType);
        Assert.Equal(-12m, movement.PhysicalQuantityDelta);
        Assert.Equal(-12m, movement.ReservedQuantityDelta);
        Assert.Equal(shipment.ShipmentCode, movement.ReferenceCode);
    }

    [Fact]
    public async Task Confirming_twice_does_not_deduct_twice()
    {
        var fixture = new Fixture();
        var (shipment, balance, _) = fixture.AddReadyShipment(fixture.WarehouseA, 12m, onHand: 50m);
        var actor = Guid.NewGuid();

        await fixture.Service.ConfirmIssueAsync(
            shipment.Id, new ConfirmShipmentIssueData(shipment.Version), actor,
            SystemRoles.WarehouseKeeper, CancellationToken.None);
        // A keeper whose connection dropped presses the button again.
        await fixture.Service.ConfirmIssueAsync(
            shipment.Id, new ConfirmShipmentIssueData(shipment.Version), actor,
            SystemRoles.WarehouseKeeper, CancellationToken.None);

        Assert.Equal(38m, balance.PhysicalQuantity);
        Assert.Single(fixture.Store.InventoryTransactions);
    }

    [Fact]
    public async Task A_part_leaves_while_another_warehouse_is_still_picking()
    {
        var fixture = new Fixture();
        var (ready, balance, _) = fixture.AddReadyShipment(fixture.WarehouseA, 12m, onHand: 50m);
        // The slow warehouse has no shipment part, because a part is only created when its sheet
        // closes.
        fixture.AddOpenPickingList(fixture.WarehouseB);

        await fixture.Service.ConfirmIssueAsync(
            ready.Id, new ConfirmShipmentIssueData(ready.Version), Guid.NewGuid(),
            SystemRoles.WarehouseKeeper, CancellationToken.None);

        // The ready warehouse ships on its own; the order is not Issued while WH-B is still picking.
        Assert.Equal(38m, balance.PhysicalQuantity);
        Assert.Equal(ShipmentStatuses.Issued, ready.Status);
        Assert.Equal(OrderStatuses.ConvertedToPo, fixture.Order.Status);
    }

    [Fact]
    public async Task Delivering_and_receiving_the_first_part_does_not_close_the_order_while_another_warehouse_picks()
    {
        var fixture = new Fixture();
        var (shipment, line, batchId, qrCode) = fixture.AddDeliveringShipment(8);
        fixture.Order.Status = OrderStatuses.ConvertedToPo;
        fixture.AddOpenPickingList(fixture.WarehouseB, "WH-B");

        var received = await fixture.Service.ConfirmReceiptAsync(
            shipment.Id,
            new ConfirmShipmentReceiptData([qrCode],
                [new ConfirmShipmentReceiptLineData(line.OrderLineId, batchId, 8, 0)],
                shipment.Version, null),
            "receipt-first-part", fixture.RetailerUserId, SystemRoles.Retailer, CancellationToken.None);

        // Retailer receives the first warehouse's goods now; the order waits for WH-B.
        Assert.Equal(ShipmentStatuses.Received, received.Status);
        Assert.Equal(OrderStatuses.ConvertedToPo, fixture.Order.Status);
    }

    [Fact]
    public async Task A_warehouse_with_no_part_yet_is_still_reported_and_still_holds_the_order()
    {
        var fixture = new Fixture();
        fixture.AddReadyShipment(fixture.WarehouseA, 12m, onHand: 50m);
        fixture.AddOpenPickingList(fixture.WarehouseB, "WH-B");

        var readiness = await fixture.Service.GetOrderReadinessAsync(
            fixture.Order.Id, Guid.NewGuid(), SystemRoles.Operator, CancellationToken.None);

        Assert.False(readiness.IsReady);
        // Reported, not merely counted as a refusal: a keeper standing in the other warehouse has
        // to be able to see which warehouse they are waiting on.
        Assert.Equal(2, readiness.Parts.Count);
        var pending = Assert.Single(readiness.Parts, item => item.WarehouseCode == "WH-B");
        Assert.Null(pending.ShipmentId);
        Assert.Null(pending.ShipmentCode);
        Assert.Equal(ShipmentStatuses.WaitingToPick, pending.Status);
        Assert.Contains("WH-B", Assert.Single(readiness.BlockingReasons));
    }

    [Fact]
    public async Task An_order_with_only_open_picking_lists_reports_waiting_instead_of_not_found()
    {
        var fixture = new Fixture();
        fixture.AddOpenPickingList(fixture.WarehouseA, "WH-A");

        var readiness = await fixture.Service.GetOrderReadinessAsync(
            fixture.Order.Id, Guid.NewGuid(), SystemRoles.Operator, CancellationToken.None);

        Assert.False(readiness.IsReady);
        var pending = Assert.Single(readiness.Parts);
        Assert.Equal("WH-A", pending.WarehouseCode);
        Assert.Equal(ShipmentStatuses.WaitingToPick, pending.Status);
    }

    [Fact]
    public async Task A_sheet_closed_with_an_exception_holds_the_order_before_any_part_exists()
    {
        var fixture = new Fixture();
        fixture.AddReadyShipment(fixture.WarehouseA, 12m, onHand: 50m);
        fixture.AddOpenPickingList(
            fixture.WarehouseB, "WH-B", PickingListStatuses.Exception);

        var readiness = await fixture.Service.GetOrderReadinessAsync(
            fixture.Order.Id, Guid.NewGuid(), SystemRoles.Operator, CancellationToken.None);

        Assert.False(readiness.IsReady);
        // An exception recorded on the sheet is an exception on the order, whether or not that
        // warehouse ever got as far as having a shipment part.
        Assert.True(readiness.HasException);
    }

    [Fact]
    public async Task An_order_served_by_one_warehouse_is_ready_once_that_warehouse_has_closed()
    {
        var fixture = new Fixture();
        var (ready, balance, _) = fixture.AddReadyShipment(fixture.WarehouseA, 12m, onHand: 50m);

        // Guards the other direction: waiting for warehouses that were never part of the plan
        // would stop every order instead of only the half-picked ones.
        await fixture.Service.ConfirmIssueAsync(
            ready.Id, new ConfirmShipmentIssueData(ready.Version), Guid.NewGuid(),
            SystemRoles.WarehouseKeeper, CancellationToken.None);

        Assert.Equal(38m, balance.PhysicalQuantity);
    }

    [Fact]
    public async Task One_warehouse_in_exception_holds_only_its_own_part()
    {
        var fixture = new Fixture();
        var (ready, balance, _) = fixture.AddReadyShipment(fixture.WarehouseA, 12m, onHand: 50m);
        fixture.Store.Shipments.Add(new Shipment
        {
            Id = Guid.NewGuid(), SalesOrderId = fixture.Order.Id, WarehouseId = fixture.WarehouseB,
            RunPickingListId = Guid.NewGuid(), ShipmentCode = "SHIP-002098",
            Status = ShipmentStatuses.Exception, ExceptionReason = "Hàng hỏng khi soạn",
            TotalQuantity = 5m, Version = 1
        });

        await fixture.Service.ConfirmIssueAsync(
            ready.Id, new ConfirmShipmentIssueData(ready.Version), Guid.NewGuid(),
            SystemRoles.WarehouseKeeper, CancellationToken.None);

        Assert.Equal(38m, balance.PhysicalQuantity);
        Assert.NotEqual(OrderStatuses.Issued, fixture.Order.Status);
    }

    [Fact]
    public async Task A_prepaid_order_that_has_not_been_paid_cannot_leave()
    {
        var fixture = new Fixture();
        fixture.Order.PaymentMethod = OrderPaymentMethods.Prepaid;
        fixture.PaymentStore.Payment!.Status = PaymentStatuses.Unpaid;
        var (ready, balance, _) = fixture.AddReadyShipment(fixture.WarehouseA, 12m, onHand: 50m);

        var error = await Assert.ThrowsAsync<ShipmentOperationException>(() =>
            fixture.Service.ConfirmIssueAsync(
                ready.Id, new ConfirmShipmentIssueData(ready.Version), Guid.NewGuid(),
                SystemRoles.WarehouseKeeper, CancellationToken.None));

        Assert.Equal("conflict", error.Code);
        Assert.Equal(50m, balance.PhysicalQuantity);
    }

    [Fact]
    public async Task A_credit_order_does_not_have_to_be_paid_before_it_leaves()
    {
        var fixture = new Fixture();
        // Credit is settled on terms, so it does not gate the door.
        fixture.PaymentStore.Payment!.Status = PaymentStatuses.Unpaid;
        var (ready, balance, _) = fixture.AddReadyShipment(fixture.WarehouseA, 12m, onHand: 50m);

        await fixture.Service.ConfirmIssueAsync(
            ready.Id, new ConfirmShipmentIssueData(ready.Version), Guid.NewGuid(),
            SystemRoles.WarehouseKeeper, CancellationToken.None);

        Assert.Equal(38m, balance.PhysicalQuantity);
    }

    [Fact]
    public async Task The_order_is_only_issued_once_every_warehouse_part_has_left()
    {
        var fixture = new Fixture();
        var (first, _, _) = fixture.AddReadyShipment(fixture.WarehouseA, 12m, onHand: 50m);
        var (second, _, _) = fixture.AddReadyShipment(fixture.WarehouseB, 5m, onHand: 20m);
        var actor = Guid.NewGuid();

        await fixture.Service.ConfirmIssueAsync(
            first.Id, new ConfirmShipmentIssueData(first.Version), actor,
            SystemRoles.WarehouseKeeper, CancellationToken.None);
        Assert.Equal(OrderStatuses.ConvertedToPo, fixture.Order.Status);

        await fixture.Service.ConfirmIssueAsync(
            second.Id, new ConfirmShipmentIssueData(second.Version), actor,
            SystemRoles.WarehouseKeeper, CancellationToken.None);
        Assert.Equal(OrderStatuses.Issued, fixture.Order.Status);
    }

    [Fact]
    public async Task Keeper_readiness_excludes_pending_warehouses_outside_scope()
    {
        var fixture = new Fixture();
        fixture.Store.ViewableOrders.Add(fixture.Order.Id);
        fixture.Store.DeniedWarehouseId = fixture.WarehouseB;
        fixture.AddOpenPickingList(fixture.WarehouseA, "WH-A");
        fixture.AddOpenPickingList(fixture.WarehouseB, "WH-B");
        var result = await fixture.Service.GetOrderReadinessAsync(
            fixture.Order.Id, Guid.NewGuid(), SystemRoles.WarehouseKeeper, CancellationToken.None);
        Assert.Single(result.Parts);
        Assert.Equal(fixture.WarehouseA, result.Parts.Single().WarehouseId);
        Assert.DoesNotContain(result.BlockingReasons, reason => reason.Contains("WH-B"));
    }

    [Fact]
    public async Task Readiness_names_the_warehouse_that_is_holding_the_order_up()
    {
        var fixture = new Fixture();
        fixture.AddReadyShipment(fixture.WarehouseA, 12m, onHand: 50m);
        fixture.AddOpenPickingList(fixture.WarehouseB, "WH-B");

        var readiness = await fixture.Service.GetOrderReadinessAsync(
            fixture.Order.Id, Guid.NewGuid(), SystemRoles.Operator, CancellationToken.None);

        Assert.False(readiness.IsReady);
        Assert.True(readiness.PaymentSettled);
        Assert.Equal(2, readiness.Parts.Count);
        Assert.Single(readiness.BlockingReasons);
    }

    [Fact]
    public async Task A_part_already_gone_does_not_make_the_order_unready_forever()
    {
        var fixture = new Fixture();
        var (first, _, _) = fixture.AddReadyShipment(fixture.WarehouseA, 12m, onHand: 50m);
        fixture.AddReadyShipment(fixture.WarehouseB, 5m, onHand: 20m);

        await fixture.Service.ConfirmIssueAsync(
            first.Id, new ConfirmShipmentIssueData(first.Version), Guid.NewGuid(),
            SystemRoles.WarehouseKeeper, CancellationToken.None);

        var readiness = await fixture.Service.GetOrderReadinessAsync(
            fixture.Order.Id, Guid.NewGuid(), SystemRoles.Operator, CancellationToken.None);

        Assert.True(readiness.IsReady);
    }

    [Theory]
    [InlineData("Issued", "Issued", "AwaitingAssignment", false)]
    [InlineData("Issued", "Delivering", "Delivering", false)]
    [InlineData("Received", "Delivering", "Delivering", false)]
    [InlineData("Received", "Ready", "Delivering", false)]
    [InlineData("Received", "Exception", "Exception", true)]
    [InlineData("Exception", "Exception", "Exception", true)]
    [InlineData("Exception", "Delivering", "Exception", false)]
    [InlineData("Received", "Received", "Delivered", true)]
    public async Task Dispatch_history_waits_for_every_expected_warehouse_trip(
        string firstStatus, string secondStatus, string expectedStatus, bool history)
    {
        var fixture = new Fixture();
        var (first, _, _) = fixture.AddReadyShipment(fixture.WarehouseA, 2);
        var (second, _, _) = fixture.AddReadyShipment(fixture.WarehouseB, 3);
        first.Status = firstStatus;
        second.Status = secondStatus;
        var result = await fixture.Service.GetOrderReadinessAsync(fixture.Order.Id,
            Guid.NewGuid(), SystemRoles.Operator, default);
        Assert.Equal(2, result.Parts.Count);
        Assert.Equal(expectedStatus, result.DispatchStatus);
        Assert.Equal(history, result.IsHistory);
    }

    [Fact]
    public void Picking_exception_without_a_shipment_remains_in_dispatch_requests()
    {
        var result = new OrderShipmentReadinessResult(Guid.NewGuid(), "DH-TEST", false, true, true,
            Array.Empty<string>(), new[] {
                new ShipmentReadinessPartResult(Guid.NewGuid(), "SHIP-1", Guid.NewGuid(), "WH-A", ShipmentStatuses.Received, null),
                new ShipmentReadinessPartResult(null, null, Guid.NewGuid(), "WH-B", ShipmentStatuses.Exception, "Picking exception")
            });
        Assert.False(result.IsHistory);
    }

    [Fact]
    public async Task A_received_trip_with_an_expected_warehouse_still_picking_stays_active()
    {
        var fixture = new Fixture();
        var (first, _, _) = fixture.AddReadyShipment(fixture.WarehouseA, 2);
        first.Status = ShipmentStatuses.Received;
        fixture.AddOpenPickingList(fixture.WarehouseB);
        var result = await fixture.Service.GetOrderReadinessAsync(fixture.Order.Id,
            Guid.NewGuid(), SystemRoles.Operator, default);
        Assert.Equal(2, result.Parts.Count);
        Assert.False(result.IsHistory);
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

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Dispatch_rechecks_transport_that_changed_after_assignment(bool busy)
    {
        var fixture = new Fixture();
        var (shipment, balance, _) = fixture.AddReadyShipment(fixture.WarehouseA, 8);
        shipment.Status = ShipmentStatuses.Issued;
        await fixture.Service.AssignAsync(shipment.Id,
            new AssignShipmentData(fixture.DriverA.Id, fixture.VehicleA.Id, shipment.Version),
            SystemRoles.Operator, default);
        if (busy) fixture.Store.TransportBusy = true;
        else fixture.DriverA.IsActive = false;
        var originalVersion = shipment.Version;
        var error = await Assert.ThrowsAsync<ShipmentOperationException>(() =>
            fixture.Service.DispatchAsync(shipment.Id, new DispatchShipmentData(shipment.Version),
                Guid.NewGuid(), SystemRoles.Operator, default));
        Assert.Equal("conflict", error.Code);
        Assert.Equal(ShipmentStatuses.Issued, shipment.Status);
        Assert.Equal(originalVersion, shipment.Version);
        Assert.Equal(100, balance.PhysicalQuantity);
        Assert.Empty(fixture.Store.LabelEvents);
    }

    [Theory]
    [InlineData(ShipmentStatuses.Issued)]
    [InlineData(ShipmentStatuses.Delivering)]
    public async Task Keeper_cannot_dispatch_or_replay_a_trip_from_an_unassigned_warehouse(string status)
    {
        var fixture = new Fixture();
        var (shipment, balance, _) = fixture.AddReadyShipment(fixture.WarehouseB, 8);
        shipment.Status = status;
        fixture.Store.DeniedWarehouseId = fixture.WarehouseB;
        var version = shipment.Version;
        var error = await Assert.ThrowsAsync<ShipmentOperationException>(() => fixture.Service.DispatchAsync(
            shipment.Id, new DispatchShipmentData(version), Guid.NewGuid(), SystemRoles.WarehouseKeeper, default));
        Assert.Equal("forbidden", error.Code);
        Assert.Equal(status, shipment.Status);
        Assert.Equal(version, shipment.Version);
        Assert.Equal(100, balance.PhysicalQuantity);
        Assert.Empty(fixture.Store.LabelEvents);
    }

    [Theory]
    [InlineData(SystemRoles.Retailer)]
    [InlineData(SystemRoles.Sales)]
    [InlineData(SystemRoles.SalesManager)]
    public async Task Delegated_delivery_start_still_requires_an_existing_trip(string role)
    {
        var fixture = new Fixture();
        var error = await Assert.ThrowsAsync<ShipmentOperationException>(() => fixture.Service.DispatchAsync(
            Guid.NewGuid(), new DispatchShipmentData(0), Guid.NewGuid(), role, default));
        Assert.Equal("not_found", error.Code);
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
