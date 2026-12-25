using FSCM.Application.Features.DeliveryEta;
using FSCM.Application.Features.Picking;
using FSCM.Application.Features.Complaints;
using FSCM.Application.Features.WarehouseConfiguration;
using FSCM.Application.Features.QrLabels;
using FSCM.Application.Features.Shipments;
using FSCM.Application.Features.Storage;
using FSCM.Application.Features.TransitTables;
using FSCM.Application;
using FSCM.Application.Features.DeliveryWaves;
using FSCM.Application.Features.Orders;
using FSCM.Application.Features.Payments;
using FSCM.Application.Features.Quotes;
using FSCM.Domain.Authorization;
using FSCM.Domain.Entities;
using FSCM.Infrastructure;
using FSCM.IntegrationTests.Fixtures;
using FSCM.Persistence;
using FSCM.Persistence.DbContexts;
using FSCM.Persistence.DeliveryWaves;
using FSCM.Persistence.WarehouseWork;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace FSCM.IntegrationTests.Persistence;

public sealed class DeliveryWavePostgresTests
{
    [PostgresWorkflowFact]
    public Task Demand_SO_proposes_stock_and_production_then_requires_staff_and_retailer_decisions_per_DO() => Run(false);

    [PostgresWorkflowFact]
    public Task Overdue_unallocated_DO_can_be_abandoned_by_staff_and_replanned_with_new_confirmation() => Run(true);

    [PostgresWorkflowFact]
    public Task Confirmed_PO_drives_physical_picking_dispatch_POD_invoice_and_partial_collection() =>
        Run(false, true);

    private async Task Run(bool recoverAfterDeadline, bool physicalReceipt = false)
    {
        var target = new Npgsql.NpgsqlConnectionStringBuilder(Environment.GetEnvironmentVariable("FSCM_TEST_POSTGRES")!);
        Assert.True(target.Host is "127.0.0.1" or "localhost");
        Assert.StartsWith("fscm_e2e_", target.Database);
        target.Database += $"_waves_{Guid.NewGuid():N}";
        var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["ConnectionStrings:DefaultConnection"] = target.ConnectionString,
            ["TestFixtures:DefaultPassword"] = "Local-Waves-Only!2049",
            ["Jwt:Secret"] = new string('w', 64), ["Jwt:Issuer"] = "FSCM.API", ["Jwt:Audience"] = "FSCM.Clients",
        }).Build();
        var forecast = new ForecastFactory();
        var services = new ServiceCollection().AddLogging().AddSingleton<IConfiguration>(config);
        services.AddApplicationServices().AddPersistenceServices(config).AddInfrastructureServices(config);
        var podPhotos = new PodPhotoStorage();
        services.RemoveAll<IImageStorage>(); services.AddSingleton<IImageStorage>(podPhotos);
        services.RemoveAll<IFactoryGateway>(); services.AddSingleton<IFactoryGateway>(forecast);
        services.AddScoped<WorkflowDatabaseFixture>();
        await using var provider = services.BuildServiceProvider();
        async Task<R> Call<T, R>(Func<T, Task<R>> action) where T : notnull
        { await using var scope = provider.CreateAsyncScope(); return await action(scope.ServiceProvider.GetRequiredService<T>()); }
        async Task Db(Func<AppDbContext, Task> action)
        { await using var scope = provider.CreateAsyncScope(); await action(scope.ServiceProvider.GetRequiredService<AppDbContext>()); }
        await using (var scope = provider.CreateAsyncScope())
        {
            Assert.False(await scope.ServiceProvider.GetRequiredService<AppDbContext>().Database.CanConnectAsync());
            await scope.ServiceProvider.GetRequiredService<WorkflowDatabaseFixture>().SeedAsync();
        }
        Guid keeper = default;
        Guid retailer = default, retailerUser = default, op = default, product = default, warehouse = default, unreachableWarehouse = default;
        var today = DateOnly.FromDateTime(DateTimeOffset.UtcNow.ToOffset(TimeSpan.FromHours(7)).DateTime);
        await Db(async db =>
        {
            foreach (var old in await db.SalesOrderRecords.ToArrayAsync()) old.Status = OrderStatuses.Withdrawn;
            var users = await db.UserAccountRecords.ToArrayAsync();
            op = users.Single(x => x.Email == "operator@fscm.local").Id;
            retailerUser = users.Single(x => x.Email == "retailer@fscm.local").Id;
            var store = await db.RetailerRecords.SingleAsync(x => x.Code == "10004127");
            store.CreditLimit = 100_000_000; retailer = store.Id;
            product = (await db.ProductRecords.SingleAsync(x => x.Sku == "SKU001")).Id;
            var batches = await db.BatchRecords.Where(x => x.ProductId == product).OrderByDescending(x => x.ExpirationDate).ToArrayAsync();
            keeper = users.Single(u => u.Email == "warehouse.keeper@fscm.local").Id;
            var selected = batches[0]; warehouse = selected.WarehouseId;
            if (physicalReceipt)
                foreach (var label in await db.BatchQrLabelRecords.Where(x => x.BatchId == selected.Id).ToArrayAsync())
                    label.Status = QrLabelStatuses.Invalidated;
            selected.ProductionDate = today; selected.ExpirationDate = today.AddDays(7);
            foreach (var balance in await db.InventoryBalanceRecords.Where(x => batches.Select(b => b.Id).Contains(x.BatchId)).ToArrayAsync())
            { balance.PhysicalQuantity = balance.BatchId == selected.Id ? 48 : 0; balance.ReservedQuantity = 0; balance.AvailableQuantity = balance.PhysicalQuantity; }
            (await db.SystemConfigurationRecords.SingleAsync(x => x.ConfigKey == "order.order_step_cartons" && x.IsActive)).ConfigValue = "5";
            var unreachable = await db.MapDistanceCacheRecords.FirstAsync(x => x.RetailerId == retailer && x.WarehouseId != warehouse && x.IsActive);
            unreachableWarehouse = unreachable.WarehouseId;
            unreachable.DistanceMeters = 30_000; // The published transit table ends at 20 km.
            await db.SaveChangesAsync();
        });
        await Assert.ThrowsAsync<TransitTableOperationException>(() => Call<DeliveryEtaService, EtaResult>(s =>
            s.EstimateAsync(new(unreachableWarehouse, retailer), default)));
        forecast.Supply = [new(Guid.NewGuid(), product, unreachableWarehouse, 100, today.AddDays(3)),
            new(Guid.NewGuid(), product, warehouse, 48, today.AddDays(3)) { ProductionDate = today.AddDays(2) }];
        // This scenario exercises future DO settlement; window boundaries have their own tests.
        await Call<FSCM.Application.Features.WarehouseConfiguration.WarehouseConfigurationService,
            FSCM.Application.Features.WarehouseConfiguration.ConfigurationResult>(s => s.UpdateConfigurationAsync(
                DeliveryPreparationSettings.Key, "{\"enabled\":true,\"leadHours\":168,\"retryMinutes\":15}", op, default));
        var root = await Call<OrderService, OrderDetailResult>(s => s.CreateAsync(
            new(Guid.NewGuid(), retailer, null, null, null, "Delivery waves PostgreSQL", [new(product, 150)]), retailerUser, default, SystemRoles.Retailer));
        Assert.True(root.IsDemandOrder); Assert.Equal(0, root.FinalAmount);
        await Db(async db => { (await db.DeliveryPlans.SingleAsync(x => x.SalesOrderId == root.Id)).CutoffAt = DateTimeOffset.UtcNow.AddMinutes(-1); await db.SaveChangesAsync(); });
        await Call<DeliveryPlanningStore, int>(s => s.ReconcileAsync(default));
        var plan = await Call<DeliveryPlanningStore, DeliveryPlanResult>(s => s.GetAsync(root.Id, op, SystemRoles.Operator, default));
        Assert.Equal(150, plan.Waves.Sum(w => w.Lines.Sum(l => l.Quantity)));
        Assert.Contains(plan.Waves, w => w.Lines.Any(l => l.SourceKind == "Inventory" && l.Quantity == 48));
        Assert.Contains(plan.Waves, w => w.Lines.Any(l => l.SourceKind == "Production" && l.Quantity == 48));
        Assert.All(plan.Waves, w => Assert.Null(w.OfficialAmount));
        var hidden = await Call<DeliveryPlanningStore, DeliveryPlanResult>(s => s.GetAsync(root.Id, retailerUser, SystemRoles.Retailer, default));
        Assert.Empty(hidden.Waves);
        await Assert.ThrowsAsync<OrderOperationException>(() => Call<DeliveryPlanningStore, DeliveryPlanResult>(s => s.ConfirmAsync(root.Id, plan.Version, retailerUser, SystemRoles.Retailer, default, plan.TermsAcknowledgement)));
        if (plan.Terms.LatestArrivalDate is null)
            plan = await Call<DeliveryPlanningStore, DeliveryPlanResult>(s => s.UpdateAsync(root.Id,
                new(plan.Version, "Test shortage deadline", plan.Waves.Where(w => w.Status != "Cancelled" && w.ExecutionOrderId == null)
                    .Select(w => new DeliveryWaveEdit(w.Id, w.WarehouseId, w.DeliveryDate, w.Lines)).ToArray()) {
                    Terms = plan.Terms with { LatestArrivalDate = today.AddDays(30) } }, op, SystemRoles.Operator, default));
        plan = await Call<DeliveryPlanningStore, DeliveryPlanResult>(s => s.ApproveAsync(root.Id, plan.Version, op, SystemRoles.Operator, default));
        if (plan.Status == "Approved") plan = await Call<DeliveryPlanningStore, DeliveryPlanResult>(s => s.ConfirmAsync(root.Id, plan.Version, retailerUser, SystemRoles.Retailer, default, plan.TermsAcknowledgement));
        Assert.NotNull(plan.Billing);
        Assert.Equal("Accepted", plan.Billing.QuoteStatus);
        Assert.Equal("Scheduled", plan.Billing.FulfillmentStatus);
        Assert.NotNull(plan.Billing.PurchaseOrderCode);
        Assert.False(plan.CanWithdraw);
        var signedOrder = await Call<OrderService, OrderDetailResult>(s => s.GetAsync(root.Id, retailerUser, SystemRoles.Retailer, default));
        await Assert.ThrowsAsync<OrderOperationException>(() => Call<OrderService, OrderDetailResult>(s =>
            s.CancelAsync(root.Id, signedOrder.Version, retailerUser, SystemRoles.Retailer, "Signed", default)));
        Assert.Equal(150, plan.Billing.Lines.Sum(x => x.Quantity));
        Assert.Contains(plan.Billing.Lines, l => l.SourceKind == "Production" && l.ProductionDate == today.AddDays(2));
        var stockWave = plan.Waves.Single(w => w.Lines.Any(l => l.SourceKind == "Inventory"));
        forecast.Unavailable = true; // Existing owned stock can proceed independently during factory outage.
        await Assert.ThrowsAsync<InvalidOperationException>(() => Call<DeliveryPlanningStore, Guid>(store =>
            store.PrepareAsync(root.Id, stockWave.Id, stockWave.Version, op, SystemRoles.Operator,
                (_, _, _, _) => throw new InvalidOperationException("Capture validation failed"), default)));
        var afterFailure = await Call<DeliveryPlanningStore, DeliveryPlanResult>(store => store.GetAsync(root.Id, op, SystemRoles.Operator, default));
        Assert.Equal(stockWave.Version, afterFailure.Waves.Single(x => x.Id == stockWave.Id).Version);
        Assert.Equal("Planned", afterFailure.Waves.Single(x => x.Id == stockWave.Id).Status);
        var data = new CreateAssistedOrderData(stockWave.Id, retailer, null, stockWave.DeliveryDate,
            root.DeliveryAddress, null, [new(product, 48)])
        { Execution = new(root.Id, stockWave.Id, warehouse, $"DO-{root.OrderCode}-01", null, DeferAllocation: true) };
        OrderDetailResult delivery;
        await using (var scope = provider.CreateAsyncScope())
        {
            var orderService = scope.ServiceProvider.GetRequiredService<OrderService>();
            var executionId = await scope.ServiceProvider.GetRequiredService<DeliveryPlanningStore>().PrepareAsync(
                root.Id, stockWave.Id, stockWave.Version, op, SystemRoles.Operator,
                async (_, _, _, token) => (await orderService.CreateAsync(data, retailerUser, token, SystemRoles.Admin)).Id, default);
            var captured = await orderService.GetAsync(executionId, op, SystemRoles.Operator, default);
            delivery = await orderService.RetryAllocationAsync(executionId, captured.Version, op, SystemRoles.Operator, default);
        }
        forecast.Unavailable = false;
        Assert.Equal(OrderStatuses.Quoted, delivery.Status); Assert.True(delivery.AwaitingStaffReview);
        Assert.Empty(await Call<QuoteService, IReadOnlyCollection<SalesOrderQuoteResult>>(s => s.ListForOrderAsync(delivery.Id, retailerUser, SystemRoles.Retailer, default)));
        await Assert.ThrowsAsync<OrderOperationException>(() => Call<OrderService, OrderDetailResult>(s => s.GetAsync(delivery.Id, retailerUser, SystemRoles.Retailer, default)));
        plan = await Call<DeliveryPlanningStore, DeliveryPlanResult>(s => s.GetAsync(root.Id, op, SystemRoles.Operator, default));
        stockWave = plan.Waves.Single(w => w.Id == stockWave.Id);
        plan = await Call<DeliveryPlanningStore, DeliveryPlanResult>(s => s.ApproveQuoteAsync(root.Id, stockWave.Id, stockWave.Version, op, SystemRoles.Operator, default));
        var quote = Assert.Single(await Call<QuoteService, IReadOnlyCollection<SalesOrderQuoteResult>>(s => s.ListForOrderAsync(delivery.Id, retailerUser, SystemRoles.Retailer, default)));
        await Call<QuoteService, SalesOrderQuoteResult>(s => s.AcceptAsync(quote.Id, quote.Version, OrderPaymentMethods.Credit, retailerUser, SystemRoles.Retailer, default));
        var replay = await Call<OrderService, OrderDetailResult>(s => s.CreateAsync(data, retailerUser, default, SystemRoles.Admin));
        Assert.Equal(delivery.Id, replay.Id);
        await Db(async db =>
        {
            Assert.False(await db.PurchaseOrderRecords.AnyAsync(x => x.SalesOrderId == delivery.Id));
            var po = await db.PurchaseOrderRecords.SingleAsync(x => x.SalesOrderId == root.Id);
            Assert.Equal(plan.Billing!.PurchaseOrderCode, po.PurchaseOrderCode);
            Assert.True(await db.PickingListRecords.AnyAsync(x => x.ExecutionOrderId == delivery.Id && x.PurchaseOrderId == po.Id));
            Assert.False(await db.Set<DeliveryInvoice>().AnyAsync(x => x.ExecutionOrderId == delivery.Id));
            Assert.Equal(1, await db.PaymentRecords.CountAsync(x => x.SalesOrderId == delivery.Id));
            Assert.False(await db.PaymentRecords.AnyAsync(x => x.SalesOrderId == root.Id));
            Assert.Equal(1, await db.SalesOrderRecords.CountAsync(x => x.ParentSalesOrderId == root.Id));
            if (physicalReceipt) return;
            var order = await db.SalesOrderRecords.SingleAsync(x => x.Id == delivery.Id); order.Status = OrderStatuses.Delivered;
            var payment = await db.PaymentRecords.SingleAsync(x => x.SalesOrderId == delivery.Id);
            payment.DeliveredDate = today; payment.DueDate = today.AddDays(7); await db.SaveChangesAsync();
        });
        if (physicalReceipt)
        {
            var picks = await Call<CurrentPickingService, IReadOnlyCollection<CurrentPickingResult>>(s =>
                s.ListAsync(keeper, SystemRoles.WarehouseKeeper, null, null, default));
            var pick = Assert.Single(picks, p => p.OrderId == delivery.Id);
            var codes = new List<string>();
            foreach (var item in pick.Items)
            for (var index = 0; index < item.RemainingQuantity; index++)
            {
                var label = await Call<QrLabelService, QrLabelResult>(s => s.GenerateAsync(new(item.BatchId, 1, null),
                    Guid.NewGuid().ToString(), keeper, SystemRoles.WarehouseKeeper, default));
                codes.Add(label.QrCode);
                pick = await Call<CurrentPickingService, CurrentPickingResult>(s => s.ScanAsync(pick.PickingCode,
                    new(label.QrCode, 1, pick.Version, label.Version, [new(item.AllocationId, 1)]),
                    Guid.NewGuid().ToString(), keeper, SystemRoles.WarehouseKeeper, default));
            }
            await Call<CurrentPickingService, CurrentPickingResult>(s => s.CompleteAsync(pick.PickingCode,
                new(pick.Version, null, "Confirmed PO"), keeper, SystemRoles.WarehouseKeeper, default));
            var part = Assert.Single(await Call<ShipmentService, IReadOnlyCollection<ShipmentResult>>(s =>
                s.ListAsync(op, SystemRoles.Operator, delivery.Id, null, null, default)));
            var issued = await Call<ShipmentService, ShipmentResult>(s =>
                s.ConfirmIssueAsync(part.Id, new(part.Version), keeper, SystemRoles.WarehouseKeeper, default));
            Guid driver = default, vehicle = default;
            await Db(async db =>
            {
                driver = (await db.DriverRecords.FirstAsync(d => d.WarehouseId == warehouse && d.IsActive)).Id;
                vehicle = (await db.VehicleRecords.FirstAsync(v => v.WarehouseId == warehouse && v.IsActive && v.Capacity >= part.TotalQuantity)).Id;
            });
            var assigned = await Call<ShipmentService, ShipmentResult>(s =>
                s.AssignAsync(part.Id, new(driver, vehicle, issued.Version), SystemRoles.Operator, default));
            var sent = await Call<ShipmentService, ShipmentResult>(s =>
                s.DispatchAsync(part.Id, new(assigned.Version), op, SystemRoles.Operator, default));
            var before = await Call<DeliveryPlanningStore, DeliveryBillingView?>(s =>
                s.BillingAsync(delivery.Id, retailerUser, SystemRoles.Retailer, default));
            Assert.Equal("Delivering", before!.FulfillmentStatus);
            await Db(async db => Assert.Equal("Delivering", (await db.PurchaseOrderRecords.SingleAsync(x => x.SalesOrderId == root.Id)).Status));
            Assert.Empty(before.Invoices);
            var pendingReceipt = await Call<OrderService, PagedOrderResult>(s => s.ListAsync(retailerUser, SystemRoles.Retailer,
                new("AwaitingReceipt", retailer, false, before.PurchaseOrderCode, 1, 1), default));
            Assert.Equal(root.Id, Assert.Single(pendingReceipt.Items).Id);
            await Db(async db =>
            {
                var policy = await db.SystemConfigurationRecords.SingleOrDefaultAsync(c =>
                    c.ConfigKey == BusinessConfigurationKeys.OrderCompletionGraceDays && c.IsActive);
                if (policy == null) db.SystemConfigurationRecords.Add(new SystemConfiguration { Id = Guid.NewGuid(),
                    ConfigKey = BusinessConfigurationKeys.OrderCompletionGraceDays, ConfigValue = "1", ValueType = "integer",
                    Description = "POD claims", Version = 1, IsActive = true, EffectiveFrom = DateTimeOffset.UtcNow,
                    CreatedAt = DateTimeOffset.UtcNow, UpdatedAt = DateTimeOffset.UtcNow });
                else policy.ConfigValue = "1";
                await db.SaveChangesAsync();
            });
            var received = sent.Lines.Select(l => new ConfirmShipmentReceiptLineData(l.OrderLineId, l.BatchId, l.Quantity, 0)).ToArray();
            // A damaged carton is part of the scan, but not the invoice or any return allowance.
            received[0] = received[0] with { DamagedQuantity = 1 };
            var receiptOptions = await Call<ShipmentService, ReceiptInspectionOptions>(s =>
                s.ReceiptOptionsAsync(part.Id, retailerUser, SystemRoles.Retailer, default));
            Assert.True(receiptOptions.UsesReceiptInvoice);
            var damagedCode = receiptOptions.Cartons.First(c => c.BatchId == received[0].BatchId).QrCode;
            var inspection = new PodInspectionData([damagedCode], "Driver", "Một thùng bị hỏng bao bì khi giao.");
            await using var photoStream = new MemoryStream([0xff, 0xd8, 0xff, 0xe0, 0x00, 0x00]);
            var photo = new ImageUpload(photoStream, "pod-damaged.jpg", "image/jpeg", photoStream.Length);
            var receiptKey = Guid.NewGuid().ToString();
            for (var replayIndex = 0; replayIndex < 2; replayIndex++)
                await Call<ShipmentService, ShipmentResult>(s => s.ConfirmReceiptAsync(part.Id,
                    new(codes.ToArray(), received, sent.Version, "POD", inspection), receiptKey, retailerUser, SystemRoles.Retailer, default, [photo]));
            Assert.Equal(1, podPhotos.UploadCount);
            var after = await Call<DeliveryPlanningStore, DeliveryBillingView?>(s =>
                s.BillingAsync(root.Id, retailerUser, SystemRoles.Retailer, default));
            Assert.Equal("PartiallyDelivered", after!.FulfillmentStatus);
            await Db(async db => Assert.Equal("PartiallyDelivered", (await db.PurchaseOrderRecords.SingleAsync(x => x.SalesOrderId == root.Id)).Status));
            var invoice = Assert.Single(after.Invoices);
            await Db(async db =>
            {
                var printable = await ReceiptInvoiceReader.DocumentAsync(db, delivery.Id, invoice.Id, retailerUser, SystemRoles.Retailer, default);
                Assert.NotNull(printable);
                Assert.Equal(invoice.Amount, printable.Header.Amount);
                Assert.All(printable.Lines, line => Assert.False(string.IsNullOrWhiteSpace(line.ProductName)));
                Assert.Equal(invoice.Lines.Select(l => l.Amount), printable.Lines.Select(l => l.Amount));
                Assert.Equal(invoice.DueDate, printable.DueDate);
                Assert.Equal(delivery.DeliveryAddress, printable.DeliveryAddress);
            });
            await using (var check = provider.CreateAsyncScope())
            {
                var service = check.ServiceProvider.GetRequiredService<WarehouseWorkService>();
                var shipments = check.ServiceProvider.GetRequiredService<IShipmentStore>();
                var db = check.ServiceProvider.GetRequiredService<AppDbContext>();
                var version = await db.ShipmentRecords.Where(x => x.Id == part.Id).Select(x => x.Version).SingleAsync();
                var correction = await Assert.ThrowsAsync<ShipmentOperationException>(() =>
                    service.CorrectShipmentReceiptAsync(part.Id, new(version, "After billing", "POD", codes.ToArray(), []),
                        op, SystemRoles.Admin, shipments, default));
                Assert.Contains("đã đối soát", correction.Message);
            }
            Assert.Equal(47, invoice.Lines.Sum(l => l.Quantity));
            var targets = await Call<ComplaintService, IReadOnlyCollection<ComplaintTarget>>(s =>
                s.ListTargetsAsync(retailerUser, delivery.Id, default));
            var claimTarget = Assert.Single(targets);
            Assert.Equal(47, claimTarget.ExpectedQuantity);
            Assert.Equal(47, claimTarget.RemainingReturnableQuantity);
            await Assert.ThrowsAsync<ComplaintOperationException>(() => Call<ComplaintService, ReceiptDiscrepancy>(s =>
                s.CreateAsync(retailerUser, new(sent.OrderCode, claimTarget.Sku, claimTarget.LabelCode, 47, "Already excluded", null,
                    part.Id, AllocationId: claimTarget.AllocationId, IssueType: "Shortage"), default)));
            Assert.Equal(invoice.Lines.Sum(l => l.Quantity * Math.Min(l.CeilingUnitPrice, l.ActualUnitPrice)), invoice.Amount);
            Assert.True(invoice.Amount > 0);
            var ledger = await Call<PaymentService, PaymentResult>(s => s.GetByOrderAsync(delivery.Id, op, SystemRoles.Operator, default));
            Assert.Equal(invoice.InvoiceCode, ledger.InvoiceCode);
            var half = invoice.Amount / 2;
            var partial = await Call<PaymentService, PaymentResult>(s => s.CollectAsync(delivery.Id,
                new(PaymentCollectionMethods.BankTransfer, ledger.Version, null, "partial-billing", half),
                "partial-billing", op, SystemRoles.Operator, default));
            Assert.Equal(half, partial.OutstandingAmount);
            var summary = Assert.Single(await Call<DeliveryPlanningStore, BillingSummary[]>(s =>
                s.BillingStatusesAsync([root.Id], retailerUser, SystemRoles.Retailer, default)));
            Assert.Equal("PartiallyPaid", summary.PaymentStatus);
            var page = await Call<OrderService, PagedOrderResult>(s => s.ListAsync(retailerUser, SystemRoles.Retailer,
                new("PartiallyDelivered", retailer, false, invoice.InvoiceCode, 1, 1), default));
            Assert.Equal(root.Id, Assert.Single(page.Items).Id);
            Assert.Equal("PartiallyPaid", page.Items.Single().PaymentStatus);
            Assert.Equal("PartiallyDelivered", page.Items.Single().FulfillmentStatus);
            var demand = await Call<DeliveryPlanningStore, DeliveryPlanResult>(s =>
                s.GetAsync(root.Id, retailerUser, SystemRoles.Retailer, default));
            Assert.Equal(103, demand.RemainingQuantity);
            var complaint = await Call<ComplaintService, ReceiptDiscrepancy>(s =>
                s.CreateAsync(retailerUser, new(sent.OrderCode, claimTarget.Sku, claimTarget.LabelCode, 46, "Later damage", null,
                    part.Id, AllocationId: claimTarget.AllocationId, IssueType: "Damaged", CartonCodes: [claimTarget.LabelCode]), default));
            var detail = await Call<ComplaintService, ComplaintResult>(s =>
                s.GetAsync(complaint.Id, retailerUser, SystemRoles.Retailer, default));
            Assert.Equal(invoice.Amount / 47, detail.AdjustmentAmount);
            Assert.Empty(await Call<DeliveryPlanningStore, BillingSummary[]>(s =>
                s.BillingStatusesAsync([root.Id], Guid.NewGuid(), SystemRoles.Retailer, default)));
            return;
        }
        Payment paymentRow = null!;
        await Db(async db => paymentRow = await db.PaymentRecords.AsNoTracking().SingleAsync(x => x.SalesOrderId == delivery.Id));
        await Assert.ThrowsAsync<PaymentOperationException>(() => Call<PaymentService, PaymentResult>(s => s.CollectAsync(
            delivery.Id, new(PaymentCollectionMethods.BankTransfer, paymentRow.Version, null, "waves-partial-reference", paymentRow.AdjustedAmount / 2),
            "waves-partial", op, SystemRoles.Operator, default)));
        await Call<PaymentService, PaymentResult>(s => s.CollectAsync(
            delivery.Id, new(PaymentCollectionMethods.BankTransfer, paymentRow.Version, null, "waves-full-reference", paymentRow.AdjustedAmount),
            "waves-full", op, SystemRoles.Operator, default));
        await Db(async db =>
        {
            Assert.Equal(PaymentStatuses.Paid, (await db.PaymentRecords.SingleAsync(x => x.Id == paymentRow.Id)).Status);
            Assert.NotEqual(OrderStatuses.Completed, (await db.SalesOrderRecords.SingleAsync(x => x.Id == root.Id)).Status);
        });
        plan = await Call<DeliveryPlanningStore, DeliveryPlanResult>(store => store.GetAsync(root.Id, op, SystemRoles.Operator, default));
        var productionWave = plan.Waves.Single(w => w.Lines.Any(line => line.SourceKind == "Production"));
        Assert.False(productionWave.CanPrepare);
        await Assert.ThrowsAsync<OrderOperationException>(() => Call<DeliveryPlanningStore, Guid>(s => s.PrepareAsync(
            root.Id, productionWave.Id, productionWave.Version, op, SystemRoles.Operator,
            (_, _, _, _) => throw new InvalidOperationException("Forecast must not capture a DO"), default)));
        await Db(async db =>
        {
            var position = await (from balance in db.InventoryBalanceRecords
                join batch in db.BatchRecords on balance.BatchId equals batch.Id
                where batch.ProductId == product && batch.WarehouseId == warehouse && balance.PhysicalQuantity > 0
                orderby batch.ExpirationDate descending select balance).FirstAsync();
            position.PhysicalQuantity += 48; position.AvailableQuantity += 48; position.Version++;
            await db.SaveChangesAsync();
        });
        forecast.Supply = forecast.Supply.Select(x => x.DestinationWarehouseId == warehouse ? x with { Quantity = 0 } : x).ToArray();
        await Call<DeliveryPlanningStore, int>(s => s.ReconcileAsync(default));
        plan = await Call<DeliveryPlanningStore, DeliveryPlanResult>(s => s.GetAsync(root.Id, op, SystemRoles.Operator, default));
        Assert.Equal("AwaitingApproval", plan.Status); Assert.False(plan.RequiresReconfirmation); // Source-only change retains customer commitments.
        if (plan.Terms.LatestArrivalDate is null)
            plan = await Call<DeliveryPlanningStore, DeliveryPlanResult>(s => s.UpdateAsync(root.Id,
                new(plan.Version, "Test shortage deadline", plan.Waves.Where(w => w.Status != "Cancelled" && w.ExecutionOrderId == null)
                    .Select(w => new DeliveryWaveEdit(w.Id, w.WarehouseId, w.DeliveryDate, w.Lines)).ToArray()) {
                    Terms = plan.Terms with { LatestArrivalDate = today.AddDays(30) } }, op, SystemRoles.Operator, default));
        plan = await Call<DeliveryPlanningStore, DeliveryPlanResult>(s => s.ApproveAsync(root.Id, plan.Version, op, SystemRoles.Operator, default));
        if (plan.Status == "Approved") plan = await Call<DeliveryPlanningStore, DeliveryPlanResult>(s => s.ConfirmAsync(root.Id, plan.Version, retailerUser, SystemRoles.Retailer, default, plan.TermsAcknowledgement));
        productionWave = plan.Waves.Single(w => w.Status != "Cancelled" && w.ExecutionOrderId == null && w.Lines.All(l => l.SourceKind == "Inventory"));
        Guid futureExecution;
        await using (var scope = provider.CreateAsyncScope())
        {
            var orderService = scope.ServiceProvider.GetRequiredService<OrderService>();
            futureExecution = await scope.ServiceProvider.GetRequiredService<DeliveryPlanningStore>().PrepareAsync(
                root.Id, productionWave.Id, productionWave.Version, op, SystemRoles.Operator,
                async (parent, wave, _, token) => (await orderService.CreateAsync(
                    new CreateAssistedOrderData(wave.Id, retailer, null, wave.DeliveryDate, root.DeliveryAddress, null, [new(product, 48)])
                    { Execution = new(parent.Id, wave.Id, warehouse, $"DO-{root.OrderCode}-{wave.Sequence:00}", null, DeferAllocation: true) },
                    retailerUser, token, SystemRoles.Admin)).Id, default);
            // A quality/physical correction between capture and allocation must preserve the frozen DO for recovery.
            await Db(async db =>
            {
                var position = await (from balance in db.InventoryBalanceRecords join batch in db.BatchRecords on balance.BatchId equals batch.Id
                    where batch.ProductId == product && batch.WarehouseId == warehouse && balance.AvailableQuantity > 0 select balance).FirstAsync();
                position.PhysicalQuantity -= 48; position.AvailableQuantity -= 48; position.Version++; await db.SaveChangesAsync();
            });
            var captured = await orderService.GetAsync(futureExecution, op, SystemRoles.Operator, default);
            var missing = await orderService.RetryAllocationAsync(futureExecution, captured.Version, op, SystemRoles.Operator, default);
            Assert.Equal(OrderStatuses.OutOfStock, missing.Status);
        }
        await Db(async db =>
        {
            var position = await (from balance in db.InventoryBalanceRecords
                join batch in db.BatchRecords on balance.BatchId equals batch.Id
                where batch.ProductId == product && batch.WarehouseId == warehouse && balance.PhysicalQuantity > 0
                orderby batch.ExpirationDate descending select balance).FirstAsync();
            position.PhysicalQuantity += 48; position.AvailableQuantity += 48; position.Version++;
            await db.SaveChangesAsync();
        });
        var shortage = await Call<OrderService, OrderDetailResult>(store => store.GetAsync(futureExecution, op, SystemRoles.Operator, default));
        if (recoverAfterDeadline)
        {
        // A production slip can leave a captured DO past its immutable promised date.
        await Db(async db =>
        {
            var overdue = await db.SalesOrderRecords.SingleAsync(x => x.Id == futureExecution);
            overdue.RequestedDeliveryDate = DateOnly.FromDateTime(DateTime.UtcNow.AddDays(-2));
            await db.SaveChangesAsync();
        });
        var overdueResult = await Call<OrderService, OrderDetailResult>(store => store.RetryAllocationAsync(futureExecution, shortage.Version, op, SystemRoles.Operator, default));
        Assert.Equal(OrderStatuses.OutOfStock, overdueResult.Status);
        await Assert.ThrowsAsync<OrderOperationException>(() => Call<OrderService, OrderDetailResult>(store =>
            store.CancelAsync(futureExecution, overdueResult.Version, retailerUser, SystemRoles.Retailer, "Overdue", default)));
        var abandoned = await Call<OrderService, OrderDetailResult>(store =>
            store.CancelAsync(futureExecution, overdueResult.Version, op, SystemRoles.Operator, "Production slipped; replan", default));
        Assert.Equal(OrderStatuses.Withdrawn, abandoned.Status);
        await Call<DeliveryPlanningStore, int>(s => s.ReconcileAsync(default));
        plan = await Call<DeliveryPlanningStore, DeliveryPlanResult>(store => store.GetAsync(root.Id, op, SystemRoles.Operator, default));
        Assert.Equal("AwaitingApproval", plan.Status);
        Assert.Equal(102, plan.Waves.Where(w => w.Status != "Cancelled" && w.ExecutionOrderId is null).Sum(w => w.Lines.Sum(l => l.Quantity)));
        plan = await Call<DeliveryPlanningStore, DeliveryPlanResult>(store => store.ApproveAsync(root.Id, plan.Version, op, SystemRoles.Operator, default));
        if (plan.Status == "Approved") plan = await Call<DeliveryPlanningStore, DeliveryPlanResult>(store => store.ConfirmAsync(root.Id, plan.Version, retailerUser, SystemRoles.Retailer, default, plan.TermsAcknowledgement));
        plan = await Call<DeliveryPlanningStore, DeliveryPlanResult>(store => store.GetAsync(root.Id, op, SystemRoles.Operator, default));
        var abandonedExecution = futureExecution;
        Assert.Contains(plan.Waves, w => w.ExecutionOrderId == abandonedExecution);
        var replacementWave = plan.Waves.First(w => w.Status != "Cancelled" && w.ExecutionOrderId is null && w.Lines.All(l => l.SourceKind == "Inventory"));
        await using (var scope = provider.CreateAsyncScope())
        {
            var orderService = scope.ServiceProvider.GetRequiredService<OrderService>();
            futureExecution = await scope.ServiceProvider.GetRequiredService<DeliveryPlanningStore>().PrepareAsync(
                root.Id, replacementWave.Id, replacementWave.Version, op, SystemRoles.Operator,
                async (parent, wave, lines, token) => (await orderService.CreateAsync(
                    new CreateAssistedOrderData(wave.Id, retailer, null, wave.DeliveryDate, root.DeliveryAddress, null,
                        lines.Select(l => new CreateOrderLineData(l.ProductId, checked((int)l.Quantity))).ToArray())
                    { Execution = new(parent.Id, wave.Id, warehouse, $"DO-{root.OrderCode}-{wave.Sequence:00}", null, DeferAllocation: true) },
                    retailerUser, token, SystemRoles.Admin)).Id, default);
        }
        Assert.NotEqual(abandonedExecution, futureExecution);
        }
        var replacement = await Call<OrderService, OrderDetailResult>(store => store.GetAsync(futureExecution, op, SystemRoles.Operator, default));
        var recovered = await Call<OrderService, OrderDetailResult>(store => store.RetryAllocationAsync(futureExecution, replacement.Version, op, SystemRoles.Operator, default));
        Assert.Equal(OrderStatuses.Quoted, recovered.Status);
        plan = await Call<DeliveryPlanningStore, DeliveryPlanResult>(store => store.GetAsync(root.Id, op, SystemRoles.Operator, default));
        var replanned = await Call<DeliveryPlanningStore, DeliveryPlanResult>(store => store.ProposeAsync(root.Id, plan.Version, op, SystemRoles.Operator, default));
        var remainder = replanned.Waves.Where(w => w.Status != "Cancelled" && w.ExecutionOrderId is null).SelectMany(w => w.Lines).ToArray();
        Assert.Equal(54, remainder.Sum(x => x.Quantity));
        if (!recoverAfterDeadline) Assert.All(remainder, line => Assert.Equal("Unscheduled", line.SourceKind));
    }

    private sealed class PodPhotoStorage : IImageStorage
    {
        public bool IsConfigured => true;
        public int UploadCount { get; private set; }
        public Task<StoredImage> UploadAsync(ImageCategory category, ImageUpload upload, CancellationToken ct)
        {
            Assert.Equal(ImageCategory.ClaimEvidence, category);
            UploadCount++;
            return Task.FromResult(new StoredImage("claim/pod-damaged.jpg", upload.FileName, upload.ContentType, upload.SizeBytes));
        }
        public Task DeleteAsync(ImageCategory category, string blobKey, CancellationToken ct) => throw new NotSupportedException();
        public string GetReadUrl(ImageCategory category, string blobKey) => throw new NotSupportedException();
    }

    private sealed class ForecastFactory : IFactoryGateway
    {
        public bool Unavailable { get; set; }
        public ProductionDeliverySupply[] Supply { get; set; } = [];
        public Task<ProductionDeliverySupply[]> ProductionSupplyAsync(DateOnly from, CancellationToken ct) => Unavailable ? throw FSCM.Application.Features.Picking.PickingOperationException.ServiceUnavailable("Test outage") : Task.FromResult(Supply);
        public Task<FactoryInboundPallet[]> DispatchedAsync(Guid[] ids, CancellationToken ct) => throw new NotSupportedException();
        public Task<PalletManifest> ManifestAsync(string code, CancellationToken ct) => throw new NotSupportedException();
        public Task<FactoryReplacementDispatch[]> ReplacementDispatchesAsync(Guid id, CancellationToken ct) => throw new NotSupportedException();
        public Task<FactorySourceTrace> TraceAsync(string code, CancellationToken ct) => throw new NotSupportedException();
        public Task<Guid> AcknowledgeReceiptAsync(FactoryReceiptSync receipt, CancellationToken ct) => throw new NotSupportedException();
        public Task AcknowledgeSupplementAsync(FactoryReceiptSupplementSync receipt, CancellationToken ct) => throw new NotSupportedException();
        public Task<FactoryPalletDispatchInfo[]> PalletDispatchInfoAsync(Guid[] ids, CancellationToken ct) => throw new NotSupportedException();
    }
}
