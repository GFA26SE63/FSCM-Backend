using FSCM.Application;
using FSCM.Application.Features.AllocationRuns;
using FSCM.Application.Features.Complaints;
using FSCM.Application.Features.Loyalty;
using FSCM.Application.Features.Orders;
using FSCM.Application.Features.Payments;
using FSCM.Application.Features.Picking;
using FSCM.Application.Features.QrLabels;
using FSCM.Application.Features.Quotes;
using FSCM.Application.Features.Reports;
using FSCM.Application.Features.Shipments;
using FSCM.Application.Features.WarehouseConfiguration;
using FSCM.Domain.Authorization;
using FSCM.Domain.Entities;
using FSCM.Infrastructure;
using FSCM.Persistence;
using FSCM.Persistence.Complaints;
using FSCM.Persistence.DbContexts;
using FSCM.IntegrationTests.Fixtures;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Migrations.Operations;
using FSCM.Persistence.Migrations;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace FSCM.IntegrationTests.Persistence;

public sealed class PostgresWorkflowFactAttribute : FactAttribute
{
    public PostgresWorkflowFactAttribute()
    {
        if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("FSCM_TEST_POSTGRES")))
            Skip = "Set FSCM_TEST_POSTGRES to a disposable PostgreSQL database connection string.";
    }
}

public sealed class RealTimePostgresWorkflowTests
{
    private sealed class CrashAllocator : IRealTimeAllocationService
    {
        public Task AllocateAsync(Guid order, Guid actor, CancellationToken ct) => throw new InvalidOperationException("Simulated process interruption after SO commit.");
    }
    [PostgresWorkflowFact]
    public async Task Real_time_order_quote_po_picking_receipt_and_collection_use_real_Postgres()
    {
        var connection = Environment.GetEnvironmentVariable("FSCM_TEST_POSTGRES")!;
        var target = new Npgsql.NpgsqlConnectionStringBuilder(connection);
        Assert.True(target.Host is "127.0.0.1" or "localhost");
        Assert.StartsWith("fscm_e2e_", target.Database);
        target.Database += $"_realtime_{Guid.NewGuid().ToString("N")[..12]}";
        // This suite creates, migrates and seeds a new database. It never deletes a database.
        var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["ConnectionStrings:DefaultConnection"] = target.ConnectionString,
            ["TestFixtures:DefaultPassword"] = "Local-E2e-Only!2049",
            ["Jwt:Secret"] = new string('e', 64),
            ["Jwt:Issuer"] = "FSCM.API",
            ["Jwt:Audience"] = "FSCM.Clients"
        }).Build();
        var services = new ServiceCollection().AddLogging().AddSingleton<IConfiguration>(config);
        services.AddApplicationServices().AddPersistenceServices(config).AddInfrastructureServices(config);
        services.AddScoped<WorkflowDatabaseFixture>();
        await using var provider = services.BuildServiceProvider();
        async Task<R> Call<T, R>(Func<T, Task<R>> action) where T : notnull
        { await using var scope = provider.CreateAsyncScope(); return await action(scope.ServiceProvider.GetRequiredService<T>()); }
        async Task Db(Func<AppDbContext, Task> action)
        { await using var scope = provider.CreateAsyncScope(); await action(scope.ServiceProvider.GetRequiredService<AppDbContext>()); }
        await using (var scope = provider.CreateAsyncScope())
        {
            Assert.False(await scope.ServiceProvider.GetRequiredService<AppDbContext>().Database.CanConnectAsync(),
                "Supply a new fscm_e2e_ database name; an existing database must not be modified.");
            await scope.ServiceProvider.GetRequiredService<WorkflowDatabaseFixture>().SeedAsync();
        }
        Guid sales = default, op = default, retailerUser = default, keeper = default, retailer = default, product = default;
        await Db(async db =>
        {
            var users = await db.UserAccountRecords.ToArrayAsync();
            sales = users.Single(u => u.Email == "sales@fscm.local").Id;
            op = users.Single(u => u.Email == "operator@fscm.local").Id;
            retailerUser = users.Single(u => u.Email == "retailer@fscm.local").Id;
            keeper = users.Single(u => u.Email == "warehouse.keeper@fscm.local").Id;
            var creditRetailer = await db.RetailerRecords.SingleAsync(r => r.Code == "10004127");
            creditRetailer.CreditLimit = 100_000_000m;
            retailer = creditRetailer.Id;
            product = (await db.ProductRecords.SingleAsync(p => p.Sku == "SKU001")).Id;
            foreach (var order in await db.SalesOrderRecords.ToArrayAsync()) order.Status = OrderStatuses.Withdrawn;
            var batches = await db.BatchRecords.Where(b => b.ProductId == product).OrderByDescending(b => b.ExpirationDate).ToArrayAsync();
            var selected = batches.GroupBy(b => b.WarehouseId).Take(2).Select(g => g.First().Id).ToHashSet();
            Assert.Equal(2, selected.Count);
            foreach (var batch in batches.Where(b => selected.Contains(b.Id)))
            {
                batch.ProductionDate = DateOnly.FromDateTime(DateTime.UtcNow);
                batch.ExpirationDate = batch.ProductionDate.AddDays(7);
            }
            var destination = await db.MapLocationRecords.SingleAsync(l => l.RetailerId == retailer);
            foreach (var warehouse in batches.Where(b => selected.Contains(b.Id)).Select(b => b.WarehouseId))
            {
                var origin = await db.MapLocationRecords.SingleAsync(l => l.WarehouseId == warehouse);
                // Real-time allocation uses coordinates and a 20 km service radius.
                origin.Latitude = destination.Latitude + 0.01m;
                origin.Longitude = destination.Longitude + 0.01m;
            }
            foreach (var balance in await db.InventoryBalanceRecords.Where(b => batches.Select(x => x.Id).Contains(b.BatchId)).ToArrayAsync())
            { balance.PhysicalQuantity = selected.Contains(balance.BatchId) ? 48m : 0m; balance.ReservedQuantity = 0; balance.AvailableQuantity = balance.PhysicalQuantity; }
            foreach (var label in await db.BatchQrLabelRecords.Where(l => selected.Contains(l.BatchId)).ToArrayAsync()) label.Status = QrLabelStatuses.Invalidated;
            await db.SaveChangesAsync();
        });
        await Db(async db =>
        {
            (await db.SystemConfigurationRecords.SingleAsync(c => c.ConfigKey == "allocation.service_radius_meters" && c.IsActive)).ConfigValue = "30000";
            (await db.SystemConfigurationRecords.SingleAsync(c => c.ConfigKey == "allocation.weights" && c.IsActive)).ConfigValue = "{\"expiry\":0.7,\"distance\":0.2,\"coverage\":0.1}";
            var table = await db.TransitTableRecords.SingleAsync(t => t.IsActive);
            table.MaxServingDistanceMeters = 30000;
            (await db.TransitTableBandRecords.Where(b => b.TransitTableId == table.Id).OrderByDescending(b => b.MaxDistanceMeters).FirstAsync()).MaxDistanceMeters = 30001;
            var route = await db.MapDistanceCacheRecords.FirstAsync(r => r.RetailerId == retailer && r.IsActive);
            route.DistanceMeters = 25000; // Must use cached road distance and the configured radius, not 20 km/default coordinates.
            await db.SaveChangesAsync();
        });
        var availability = await Call<OrderAvailabilityService, OrderAvailabilityResult>(s =>
            s.CheckAsync(retailer, [product], sales, SystemRoles.Sales, default));
        var availableProduct = Assert.Single(availability.Items);
        Assert.Equal(96m, availableProduct.EligibleQuantity);
        Assert.Equal(2, availableProduct.Warehouses.Count(w => w.EligibleQuantity > 0));
        Assert.Equal(availableProduct.EligibleQuantity, availableProduct.Warehouses.Sum(w => w.EligibleQuantity));
        var retailerAvailability = await Call<OrderAvailabilityService, OrderAvailabilityResult>(s =>
            s.CheckAsync(retailer, [product], retailerUser, SystemRoles.Retailer, default));
        Assert.Equal(96m, Assert.Single(retailerAvailability.Items).EligibleQuantity);
        Assert.Empty(Assert.Single(retailerAvailability.Items).Warehouses);

        async Task<OrderDetailResult> Create(int quantity, string expectedStatus = OrderStatuses.Quoted)
        {
            var order = await Call<OrderService, OrderDetailResult>(s => s.CreateAsync(new(Guid.NewGuid(), retailer, OrderPaymentMethods.Credit, null, null, "PostgreSQL E2E", [new(product, quantity)]), sales, default));
            Assert.Equal(expectedStatus, order.Status);
            return order;
        }
        var main = await Create(60); var late = await Create(12); var rejected = await Create(12); var expired = await Create(12);
        Assert.NotNull(main.AllocationAudit);
        Assert.Equal(30000m, main.AllocationAudit.Weights.MaximumDistanceMeters);
        Assert.Equal(.7m, main.AllocationAudit.Weights.ShelfLife);
        Assert.Equal(System.Text.Json.JsonValueKind.String, System.Text.Json.JsonSerializer.SerializeToElement(main.AllocationAudit)
            .GetProperty("Lines")[0].GetProperty("Filters")[0].GetProperty("Reason").ValueKind);
        Assert.NotEmpty(main.AllocationAudit.Lines.Single().Filters);
        Assert.Contains(main.AllocationAudit.Lines.Single().Scores, s => s.Selected);
        var shortage = await Create(1, OrderStatuses.OutOfStock);
        await Db(async db =>
        {
            Assert.Empty(await db.SalesOrderQuoteRecords.Where(x => x.SalesOrderId == shortage.Id).ToArrayAsync());
            Assert.Equal(96m, await db.InventoryBalanceRecords.Where(b => db.BatchRecords.Any(x => x.Id == b.BatchId && x.ProductId == product)).SumAsync(b => b.ReservedQuantity));
        });
        async Task<SalesOrderQuoteResult> Quote(Guid order) => (await Call<QuoteService, IReadOnlyCollection<SalesOrderQuoteResult>>(s => s.ListForOrderAsync(order, retailerUser, SystemRoles.Retailer, default))).Single();
        var q = await Quote(main.Id);
        await Call<QuoteService, SalesOrderQuoteResult>(s => s.AcceptAsync(q.Id, q.Version, OrderPaymentMethods.Credit, retailerUser, SystemRoles.Retailer, default));
        var businessDate = DateOnly.FromDateTime(DateTimeOffset.UtcNow.ToOffset(TimeSpan.FromHours(7)).DateTime);
        var promotionReport = await Call<IBusinessReportStore, PromotionsReportResult>(s => s.GetPromotionsAsync(
            new(businessDate.AddDays(-1), businessDate.AddDays(1), Program: main.OrderCode), op, SystemRoles.Operator, default));
        decimal actualDiscount = 0;
        await Db(async db => actualDiscount = await db.AllocationRecords.Where(allocation =>
            db.SalesOrderLineRecords.Any(line => line.Id == allocation.SalesOrderLineId && line.SalesOrderId == main.Id))
            .SumAsync(allocation => allocation.DiscountAmount));
        Assert.True(actualDiscount > 0);
        Assert.Equal(1, promotionReport.Summary.AppliedOrderCount);
        Assert.Equal(actualDiscount, promotionReport.Summary.TotalDiscountAmount);
        var qr = await Quote(rejected.Id);
        await Call<QuoteService, SalesOrderQuoteResult>(s => s.RejectAsync(qr.Id, qr.Version, "E2E reject", retailerUser, SystemRoles.Retailer, default));
        var qe = await Quote(expired.Id);
        await Db(async db => { var row = await db.SalesOrderQuoteRecords.SingleAsync(x => x.Id == qe.Id); row.ExpiresAt = DateTimeOffset.UtcNow.AddMinutes(-1); await db.SaveChangesAsync(); });
        await using (var scope = provider.CreateAsyncScope()) await scope.ServiceProvider.GetRequiredService<OrderDeadlineService>().SweepAsync(1, default);
        Assert.Equal(SalesOrderQuoteStatuses.Expired, (await Quote(expired.Id)).Status);
        await Db(async db =>
        {
            Assert.Equal(72m, await db.InventoryBalanceRecords.Where(b => db.BatchRecords.Any(x => x.Id == b.BatchId && x.ProductId == product)).SumAsync(b => b.ReservedQuantity));
        });
        var qrGenerationAfterIssueVerified = false;
        ComplaintResult? earlyReturn = null;
        Guid earlyAllocation = default;
        var twoChildSplitVerified = false;
        // The claim window shares order.completion_grace_days; 0 closes requests at receipt confirmation.
        async Task SetClaimWindowDays(int days) => await Db(async db =>
        {
            var row = await db.SystemConfigurationRecords.SingleOrDefaultAsync(c => c.ConfigKey == BusinessConfigurationKeys.OrderCompletionGraceDays && c.IsActive);
            var now = DateTimeOffset.UtcNow;
            if (row is null)
                db.SystemConfigurationRecords.Add(new SystemConfiguration { Id = Guid.NewGuid(), ConfigKey = BusinessConfigurationKeys.OrderCompletionGraceDays,
                    ConfigValue = days.ToString(), ValueType = "integer", Description = "E2E claim window", Version = 1, IsActive = true,
                    EffectiveFrom = now, CreatedAt = now, UpdatedAt = now });
            else row.ConfigValue = days.ToString();
            await db.SaveChangesAsync();
        });
        async Task Collect(Guid orderId)
        {
            var payment = await Call<PaymentService, PaymentResult>(s => s.GetByOrderAsync(orderId, op, SystemRoles.Operator, default));
            Assert.NotNull(payment.DeliveredDate); Assert.Equal(payment.DeliveredDate.Value.AddDays(14), payment.DueDate);
            var receiptCount = 1;
            if (orderId == late.Id)
            {
                var partialAmount = Math.Floor(payment.OutstandingAmount / 2);
                var request = new ConfirmPaymentReceiptData(payment.RetailerId, partialAmount, $"partial:{orderId}",
                    null, [new ReceiptAllocationData(payment.Id, partialAmount)]);
                var receipt = await Call<PaymentReceiptService, PaymentReceiptResult>(s => s.ConfirmAsync(request,
                    $"e2e:partial:{orderId}", op, SystemRoles.Operator, default));
                var receiptReplay = await Call<PaymentReceiptService, PaymentReceiptResult>(s => s.ConfirmAsync(request,
                    $"e2e:partial:{orderId}", op, SystemRoles.Operator, default));
                Assert.Equal(receipt.Id, receiptReplay.Id);
                payment = await Call<PaymentService, PaymentResult>(s => s.GetByOrderAsync(orderId, op, SystemRoles.Operator, default));
                Assert.Equal(PaymentStatuses.PartiallyPaid, payment.Status);
                Assert.Equal(partialAmount, payment.ConfirmedAmount);
                receiptCount++;
            }
            var paid = await Call<PaymentService, PaymentResult>(s => s.CollectAsync(orderId, new("BankTransfer", payment.Version, "E2E bank transfer"), $"e2e:{orderId}", op, SystemRoles.Operator, default));
            Assert.Equal("Paid", paid.Status); Assert.Equal(0, paid.OutstandingAmount);
            // Simulate a lost collection response: the same request must replay safely.
            var replay = await Call<PaymentService, PaymentResult>(s => s.CollectAsync(orderId, new("BankTransfer", payment.Version, "E2E bank transfer"), $"e2e:{orderId}", op, SystemRoles.Operator, default));
            Assert.Equal(paid.Version, replay.Version);
            await Db(async db =>
            {
                Assert.Equal(receiptCount, await db.PaymentReceiptAllocationRecords.CountAsync(x =>
                    db.PaymentRecords.Any(p => p.Id == x.PaymentId && p.SalesOrderId == orderId)));
            });
        }
        async Task Fulfill(Guid orderId, bool collect = true)
        {
            var lists = await Call<CurrentPickingService, IReadOnlyCollection<CurrentPickingResult>>(s => s.ListAsync(keeper, SystemRoles.WarehouseKeeper, null, null, default));
            foreach (var list in lists.Where(l => l.OrderId == orderId))
            {
                var picking = await Call<CurrentPickingService, CurrentPickingResult>(s => s.GetAsync(list.PickingCode, keeper, SystemRoles.WarehouseKeeper, default));
                foreach (var item in picking.Items.Where(i => i.RemainingQuantity > 0))
                {
                    var remaining = item.RemainingQuantity;
                    if (orderId == main.Id && remaining >= 3)
                    {
                        for (var carton = 0; carton < 3; carton++)
                        {
                            var single = await Call<QrLabelService, QrLabelResult>(s => s.GenerateAsync(
                                new(item.BatchId, 1, null), Guid.NewGuid().ToString(), keeper, SystemRoles.WarehouseKeeper, default));
                            picking = await Call<CurrentPickingService, CurrentPickingResult>(s => s.ScanAsync(
                                list.PickingCode, new(single.QrCode, 1, picking.Version, single.Version,
                                    [new(item.AllocationId, 1)]), Guid.NewGuid().ToString(), keeper, SystemRoles.WarehouseKeeper, default));
                            remaining--;
                        }
                    }
                    if (remaining == 0) continue;
                    var labelQuantity = remaining;
                    if (orderId == late.Id)
                        labelQuantity = (await Call<QrLabelService, QrGenerationCapacityResult>(s =>
                            s.GetGenerationCapacityAsync(item.BatchId, keeper, SystemRoles.WarehouseKeeper, default))).UnlabelledQuantity;
                    var label = await Call<QrLabelService, QrLabelResult>(s => s.GenerateAsync(new(item.BatchId, labelQuantity, null), Guid.NewGuid().ToString(), keeper, SystemRoles.WarehouseKeeper, default));
                    var scanKey = Guid.NewGuid().ToString();
                    var scanRequest = new ScanPickingLabelData(label.QrCode, remaining, picking.Version, label.Version,
                        [new RunPickingSplitQuantityData(item.AllocationId, remaining)]);
                    picking = await Call<CurrentPickingService, CurrentPickingResult>(s => s.ScanAsync(list.PickingCode, scanRequest, scanKey, keeper, SystemRoles.WarehouseKeeper, default));
                    var scan = Assert.Single(picking.Scans, s => s.OperationKey == scanKey);
                    if (labelQuantity > remaining)
                    {
                        Assert.Equal(label.QrCode, scan.SourceQrCode);
                        Assert.NotEqual(label.QrCode, scan.QrCode);
                        Assert.NotNull(scan.ReplacementQrCode);
                        Assert.NotEqual(scan.QrCode, scan.ReplacementQrCode);
                        var source = await Call<QrLabelService, QrLabelDetailResult>(s => s.GetAsync(label.QrCode, keeper, SystemRoles.WarehouseKeeper, default));
                        Assert.Equal(labelQuantity, source.Label.Quantity);
                        Assert.Equal(QrLabelStatuses.Split, source.Label.Status);
                        var children = source.Lineage.Where(l => l.ParentLabelId == label.Id).ToArray();
                        Assert.Equal(2, children.Length);
                        Assert.Equal(labelQuantity, children.Sum(l => l.Quantity));
                        Assert.Equal(QrLabelStatuses.Picked, children.Single(l => l.QrCode == scan.QrCode).Status);
                        Assert.Equal(QrLabelStatuses.Available, children.Single(l => l.QrCode == scan.ReplacementQrCode).Status);
                        var scanReplay = await Call<CurrentPickingService, CurrentPickingResult>(s => s.ScanAsync(list.PickingCode, scanRequest, scanKey, keeper, SystemRoles.WarehouseKeeper, default));
                        Assert.Equal(scan, scanReplay.Scans.Single(s => s.OperationKey == scanKey));
                        await Assert.ThrowsAsync<PickingOperationException>(() => Call<CurrentPickingService, CurrentPickingResult>(s =>
                            s.ScanAsync(list.PickingCode, scanRequest with { ExpectedPickingVersion = picking.Version, ExpectedLabelVersion = source.Label.Version }, Guid.NewGuid().ToString(), keeper, SystemRoles.WarehouseKeeper, default)));
                        twoChildSplitVerified = true;
                    }
                }
                await Call<CurrentPickingService, CurrentPickingResult>(s => s.CompleteAsync(list.PickingCode, new(picking.Version, null, "E2E complete"), keeper, SystemRoles.WarehouseKeeper, default));
            }
            var parts = await Call<ShipmentService, IReadOnlyCollection<ShipmentResult>>(s => s.ListAsync(op, SystemRoles.Operator, orderId, null, null, default));
            Assert.NotEmpty(parts);
            if (orderId == main.Id) Assert.Equal(2, parts.Count);
            foreach (var part in parts)
            {
                if (orderId == main.Id && part.Id == parts.First().Id)
                {
                    await Db(async db => { foreach (var batch in await db.BatchRecords.Where(b =>
                        db.AllocationRecords.Any(a => a.BatchId == b.Id && main.Lines.Select(l => l.Id).Contains(a.SalesOrderLineId))).ToArrayAsync())
                        batch.ExpirationDate = DateOnly.FromDateTime(DateTime.UtcNow).AddDays(1); await db.SaveChangesAsync(); });
                    await Assert.ThrowsAsync<OrderOperationException>(() => Call<ShipmentService, ShipmentResult>(s =>
                        s.ConfirmIssueAsync(part.Id, new(part.Version), keeper, SystemRoles.WarehouseKeeper, default)));
                    await Db(async db => { foreach (var batch in await db.BatchRecords.Where(b =>
                        db.AllocationRecords.Any(a => a.BatchId == b.Id && main.Lines.Select(l => l.Id).Contains(a.SalesOrderLineId))).ToArrayAsync())
                        batch.ExpirationDate = DateOnly.FromDateTime(DateTime.UtcNow).AddDays(7); await db.SaveChangesAsync(); });
                }
                foreach (var group in part.Lines.GroupBy(l => l.BatchId))
                {
                    var beforeIssue = await Call<QrLabelService, QrGenerationCapacityResult>(s =>
                        s.GetGenerationCapacityAsync(group.Key, keeper, SystemRoles.WarehouseKeeper, default));
                    Assert.True(beforeIssue.LabelledQuantity >= group.Sum(l => l.Quantity));
                }
                var issued = await Call<ShipmentService, ShipmentResult>(s => s.ConfirmIssueAsync(part.Id, new(part.Version), keeper, SystemRoles.WarehouseKeeper, default));
                // Regression: stock has left, but its labels stay Picked until dispatch.
                foreach (var batchId in issued.Lines.Select(l => l.BatchId).Distinct())
                {
                    var capacity = await Call<QrLabelService, QrGenerationCapacityResult>(s =>
                        s.GetGenerationCapacityAsync(batchId, keeper, SystemRoles.WarehouseKeeper, default));
                    Assert.Equal(capacity.PhysicalQuantity - capacity.LabelledQuantity, capacity.UnlabelledQuantity);
                    if (orderId == main.Id) Assert.Equal(0, capacity.LabelledQuantity);
                    if (orderId == late.Id) Assert.Equal(capacity.PhysicalQuantity, capacity.LabelledQuantity);
                    if (capacity.UnlabelledQuantity >= 11)
                    {
                        var generated = new List<Guid>();
                        foreach (var quantity in new[] { 5m, 6m })
                        {
                            var key = Guid.NewGuid().ToString();
                            var label = await Call<QrLabelService, QrLabelResult>(s => s.GenerateAsync(
                                new(batchId, quantity, null), key, keeper, SystemRoles.WarehouseKeeper, default));
                            var labelReplay = await Call<QrLabelService, QrLabelResult>(s => s.GenerateAsync(
                                new(batchId, quantity, null), key, keeper, SystemRoles.WarehouseKeeper, default));
                            Assert.Equal(label.Id, labelReplay.Id);
                            generated.Add(label.Id);
                        }
                        var after = await Call<QrLabelService, QrGenerationCapacityResult>(s =>
                            s.GetGenerationCapacityAsync(batchId, keeper, SystemRoles.WarehouseKeeper, default));
                        Assert.Equal(capacity.PhysicalQuantity, after.PhysicalQuantity);
                        Assert.Equal(capacity.UnlabelledQuantity - 11, after.UnlabelledQuantity);
                        qrGenerationAfterIssueVerified = true;
                        await Assert.ThrowsAsync<QrLabelOperationException>(() => Call<QrLabelService, QrLabelResult>(s =>
                            s.GenerateAsync(new(batchId, after.UnlabelledQuantity + 1, null), Guid.NewGuid().ToString(), keeper, SystemRoles.WarehouseKeeper, default)));
                        // Retire these test-only labels so the later picking scenarios create their own labels.
                        await Db(async db => { foreach (var label in await db.BatchQrLabelRecords.Where(l => generated.Contains(l.Id)).ToArrayAsync())
                            label.Status = QrLabelStatuses.Invalidated; await db.SaveChangesAsync(); });
                    }
                }
                Guid driver = default, vehicle = default;
                await Db(async db =>
                {
                    driver = (await db.DriverRecords.FirstAsync(x => x.WarehouseId == part.WarehouseId && x.IsActive)).Id;
                    vehicle = (await db.VehicleRecords.FirstAsync(x => x.WarehouseId == part.WarehouseId && x.IsActive && x.Capacity >= part.TotalQuantity)).Id;
                });
                var assigned = await Call<ShipmentService, ShipmentResult>(s => s.AssignAsync(part.Id, new(driver, vehicle, issued.Version), SystemRoles.Operator, default));
                var dispatched = await Call<ShipmentService, ShipmentResult>(s => s.DispatchAsync(part.Id, new(assigned.Version), op, SystemRoles.Operator, default));
                string[] codes = [];
                await Db(async db =>
                {
                    codes = await (from evt in db.QrLabelEventRecords
                                   join label in db.BatchQrLabelRecords on evt.BatchQrLabelId equals label.Id
                                   where evt.EventType == QrLabelEventTypes.Dispatched && evt.ReferenceCode == dispatched.OrderCode && label.CurrentWarehouseId == part.WarehouseId
                                   select label.QrCode).Distinct().ToArrayAsync();
                });
                var lines = dispatched.Lines.Select(x => new ConfirmShipmentReceiptLineData(x.OrderLineId, x.BatchId, x.Quantity, 0)).ToArray();
                if (orderId == main.Id && part.Id == parts.Last().Id)
                    lines[0] = lines[0] with { ReceivedQuantity = lines[0].ReceivedQuantity - 1 };
                var receipt = await Call<ShipmentService, ShipmentResult>(s => s.ConfirmReceiptAsync(part.Id, new(codes, lines, dispatched.Version, "E2E receipt"), Guid.NewGuid().ToString(), retailerUser, SystemRoles.Retailer, default));
                if (receipt.Status == ShipmentStatuses.Exception)
                {
                    var resolved = await Call<ShipmentService, ShipmentResult>(s => s.ResolveExceptionAsync(part.Id,
                        new("Shortage recorded for complaint handling", receipt.Version), op, SystemRoles.Operator, default));
                    Assert.Equal(ShipmentStatuses.Received, resolved.Status);
                }
                if (orderId == main.Id && part.Id == parts.First().Id)
                {
                    var targetPart = Assert.Single(await Call<ComplaintService, IReadOnlyCollection<ComplaintTarget>>(s => s.ListTargetsAsync(retailerUser, main.Id, default)));
                    earlyAllocation = targetPart.AllocationId;
                    var early = await Call<ComplaintService, ReceiptDiscrepancy>(s => s.CreateAsync(retailerUser,
                        new(main.OrderCode, targetPart.Sku, targetPart.LabelCode, 0, "Return received part before other deliveries", null,
                            targetPart.ShipmentId, AllocationId: targetPart.AllocationId, RequestType: "Return", AffectedQuantity: 1, RequestId: Guid.NewGuid()), default));
                    var view = await Call<ComplaintService, ComplaintResult>(s => s.GetAsync(early.Id, op, SystemRoles.Admin, default));
                    var approved = await Call<ComplaintService, ComplaintResult>(s => s.ResolveAsync(early.Id, op, new("Approved", true, 1, ExpectedVersion: view.Version), default));
                    earlyReturn = await Call<ComplaintService, ComplaintResult>(s => s.CompleteHandlingAsync(early.Id,op,
                        new(approved.Version,1,DateTimeOffset.UtcNow,"Received externally","early-return-proof"),default));
                    Assert.True(earlyReturn.PhysicalHandlingCompleted);
                    Assert.Equal("Approved",earlyReturn.Status);
                    Assert.False(earlyReturn.FinancialAdjustmentApplied);
                    Assert.Null(earlyReturn.RefundId);
                }
            }
            OrderDetailResult detail;
            detail = await Call<OrderService, OrderDetailResult>(s => s.GetAsync(orderId, retailerUser, SystemRoles.Retailer, default));
            Assert.Equal(OrderStatuses.Delivered, detail.Status);
            if (orderId == main.Id && earlyReturn is not null)
            {
                earlyReturn = await Call<ComplaintService, ComplaintResult>(s => s.ResolveAsync(earlyReturn.Id,op,
                    new("Finalize after whole order delivery",true,1,ExpectedVersion:earlyReturn.Version),default));
                Assert.Equal("Resolved",earlyReturn.Status);
                Assert.True(earlyReturn.FinancialAdjustmentApplied);
                Assert.Equal(earlyReturn.AdjustmentAmount,earlyReturn.DebtOffsetAmount);
                Assert.Null(earlyReturn.RefundId);
            }
            if (collect) await Collect(orderId);
        }
        await SetClaimWindowDays(1);
        // A credit order accepts requests only while nothing is collected, so main is paid after its requests.
        await Fulfill(main.Id, collect: false);
        Assert.NotNull(earlyReturn);
        Assert.Equal("Resolved",earlyReturn.Status);
        Assert.True(qrGenerationAfterIssueVerified, "Exercise 5- and 6-carton generation between issue and dispatch.");
        var targets = await Call<ComplaintService, IReadOnlyCollection<ComplaintTarget>>(s => s.ListTargetsAsync(retailerUser, main.Id, default));
        Assert.Equal(2, targets.Count);
        Assert.All(targets, t => Assert.NotNull(t.ClaimDeadline));
        var returnTarget = targets.Single(t => t.AllocationId == earlyAllocation);
        var requestedCartons = returnTarget.CartonCodes.Take(2).ToArray();
        Assert.Equal(2, requestedCartons.Length);
        var beforeReturn = await Call<PaymentService, PaymentResult>(s => s.GetByOrderAsync(main.Id, op, SystemRoles.Operator, default));
        var returnRequest = new CreateComplaintData(main.OrderCode, returnTarget.Sku, requestedCartons[0], 0,
            "Return received goods", null, returnTarget.ShipmentId, AllocationId: returnTarget.AllocationId,
            RequestType: "Return", SettlementMethod: "DebtOffset", AffectedQuantity: 2, RequiresCollection: true,
            RequestId: Guid.NewGuid(), CartonCodes: requestedCartons);
        await Assert.ThrowsAsync<ComplaintOperationException>(() => Call<ComplaintService, ReceiptDiscrepancy>(s =>
            s.CreateAsync(retailerUser, returnRequest with { CartonCodes = [requestedCartons[0], "NOT-IN-RECEIPT"] }, default)));
        // Credit compensation only reduces debt, and collect-only requests are no longer accepted.
        await Assert.ThrowsAsync<ComplaintOperationException>(() => Call<ComplaintService, ReceiptDiscrepancy>(s =>
            s.CreateAsync(retailerUser, returnRequest with { RequestId = Guid.NewGuid(), SettlementMethod = "CashRefund" }, default)));
        await Assert.ThrowsAsync<ComplaintOperationException>(() => Call<ComplaintService, ReceiptDiscrepancy>(s =>
            s.CreateAsync(retailerUser, returnRequest with { RequestId = Guid.NewGuid(), RequestType = "DamagedCollection", SettlementMethod = "None" }, default)));
        var createdReturn = await Call<ComplaintService, ReceiptDiscrepancy>(s => s.CreateAsync(retailerUser, returnRequest, default));
        var replayReturn = await Call<ComplaintService, ReceiptDiscrepancy>(s => s.CreateAsync(retailerUser, returnRequest, default));
        Assert.Equal(createdReturn.Id, replayReturn.Id);
        var persistedReturn = await Call<ComplaintService, ComplaintResult>(s =>
            s.GetAsync(createdReturn.Id, retailerUser, SystemRoles.Retailer, default));
        Assert.Equal(returnTarget.ShipmentCode, persistedReturn.ShipmentCode);
        Assert.Equal(requestedCartons, persistedReturn.CartonCodes);
        var mixedComplaints = await Call<ComplaintService, IReadOnlyCollection<ComplaintResult>>(s =>
            s.ListAsync(retailerUser, SystemRoles.Retailer, default));
        Assert.Empty(Assert.Single(mixedComplaints, c => c.Id == earlyReturn.Id).CartonCodes);
        Assert.Equal(requestedCartons, Assert.Single(mixedComplaints, c => c.Id == createdReturn.Id).CartonCodes);

        // Reproduce a backend rollout where the database has yet to run the optional QR migration.
        await Db(async db => await db.Database.CreateExecutionStrategy().ExecuteAsync(async () =>
        {
            await using var tx = await db.Database.BeginTransactionAsync();
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                UPDATE "RECEIPT_DISCREPANCY_ITEM" SET "ShipmentId" = NULL
                WHERE "ReceiptDiscrepancyId" = {earlyReturn.Id}
                """);
            await db.Database.ExecuteSqlRawAsync("""
                ALTER TABLE "RECEIPT_DISCREPANCY_ITEM" DROP COLUMN "CartonCodes"
                """);
            var store = new ComplaintStore(db);
            var readable = await store.ListAsync(retailerUser, SystemRoles.Retailer, default);
            var legacy = Assert.Single(readable, c => c.Id == earlyReturn.Id);
            Assert.Equal(returnTarget.Sku, legacy.Sku);
            Assert.Null(legacy.ShipmentCode);
            Assert.Empty(legacy.CartonCodes);
            Assert.NotEmpty(await store.ListTargetsAsync(retailerUser, main.Id, DateTimeOffset.UtcNow, default));
            await tx.RollbackAsync();
        }));
        await Assert.ThrowsAsync<ComplaintOperationException>(() => Call<ComplaintService, ReceiptDiscrepancy>(s =>
            s.CreateAsync(retailerUser, returnRequest with { RequestId = Guid.NewGuid() }, default)));
        await Assert.ThrowsAsync<ComplaintOperationException>(() => Call<ComplaintService, ReceiptDiscrepancy>(s =>
            s.CreateAsync(retailerUser, returnRequest with { Note = "changed request" }, default)));
        var returnView = await Call<ComplaintService, ComplaintResult>(s => s.GetAsync(createdReturn.Id, retailerUser, SystemRoles.Retailer, default));
        Assert.Equal(OrderPaymentMethods.Credit, returnView.OrderPaymentMethod);
        var returnApproval = new ResolveComplaintData("Approved return", true, 2, "DebtOffset", returnView.Version);
        await Assert.ThrowsAsync<ComplaintOperationException>(() => Call<ComplaintService, ComplaintResult>(s =>
            s.ResolveAsync(createdReturn.Id, op, returnApproval with { SettlementMethod = "CashRefund" }, default)));
        var approvedReturn = await Call<ComplaintService, ComplaintResult>(s => s.ResolveAsync(createdReturn.Id, op, returnApproval, default));
        Assert.False(approvedReturn.FinancialAdjustmentApplied);
        Assert.Null(approvedReturn.RefundId);
        Assert.Equal(2, approvedReturn.Documents.Count);
        Assert.All(approvedReturn.Documents, d => Assert.Equal("Pending", d.Status));
        Assert.Equal(beforeReturn.AdjustedAmount, (await Call<PaymentService, PaymentResult>(s => s.GetByOrderAsync(main.Id,op,SystemRoles.Operator,default))).AdjustedAmount);
        await Assert.ThrowsAsync<ComplaintOperationException>(() => Call<ComplaintService, ComplaintResult>(s =>
            s.CompleteHandlingAsync(createdReturn.Id, op, new(approvedReturn.Version, 3, DateTimeOffset.UtcNow, "collected", "proof"), default)));
        var handling = new CompleteRequestHandlingData(approvedReturn.Version, 1, DateTimeOffset.UtcNow, "Collected one carton", "external-receipt-01");
        var completedReturns = await Task.WhenAll(Enumerable.Range(0,2).Select(_ => Call<ComplaintService, ComplaintResult>(s =>
            s.CompleteHandlingAsync(createdReturn.Id, op, handling, default))));
        var returned = completedReturns[0];
        Assert.Equal("Resolved", returned.Status);
        Assert.True(returned.FinancialAdjustmentApplied);
        Assert.Null(returned.RefundId);
        Assert.Equal(returned.FinalUnitPrice, returned.DebtOffsetAmount);
        Assert.Equal(returned.DebtOffsetAmount, completedReturns[1].DebtOffsetAmount);
        Assert.Equal(0, returned.RefundAmount);
        await Db(async db => Assert.Empty(await db.ManualRefundRecords.Where(r => r.ReceiptDiscrepancyId == createdReturn.Id).ToArrayAsync()));
        var collectionCarton = returnTarget.CartonCodes.Except(requestedCartons).First();
        var collection = await Call<ComplaintService, ReceiptDiscrepancy>(s => s.CreateAsync(retailerUser,
            returnRequest with { RequestId = Guid.NewGuid(), RequestType = "DamagedCollection", AffectedQuantity = 1,
                LabelCode = collectionCarton, CartonCodes = [collectionCarton] }, default));
        var collectionView = await Call<ComplaintService, ComplaintResult>(s => s.GetAsync(collection.Id,retailerUser,SystemRoles.Retailer,default));
        var collectionApproval = await Call<ComplaintService, ComplaintResult>(s => s.ResolveAsync(collection.Id, op, new("Collect damaged",true,1,"DebtOffset",collectionView.Version),default));
        Assert.Contains(collectionApproval.Documents, d => d.Kind == "CollectionOrder");
        var collected = await Call<ComplaintService, ComplaintResult>(s => s.CompleteHandlingAsync(collection.Id,op,
            new(collectionApproval.Version,1,DateTimeOffset.UtcNow,"Disposed externally","disposal-proof-01"),default));
        Assert.Equal("Resolved", collected.Status);
        Assert.Null(collected.RefundId);
        Assert.True(collected.FinancialAdjustmentApplied);
        Assert.Equal(collected.AdjustmentAmount, collected.DebtOffsetAmount);
        var complaintTarget = targets.Single(t => t.AllocationId != returnTarget.AllocationId);
        var rejectedClaim = await Call<ComplaintService, ReceiptDiscrepancy>(s => s.CreateAsync(retailerUser,
            new(main.OrderCode, complaintTarget.Sku, complaintTarget.LabelCode, complaintTarget.ExpectedQuantity - 1, "reject test", null, complaintTarget.ShipmentId, AllocationId: complaintTarget.AllocationId), default));
        await Call<ComplaintService, ComplaintResult>(s => s.ResolveAsync(rejectedClaim.Id, op, new("Rejected", false), default));
        await Assert.ThrowsAsync<ComplaintOperationException>(() => Call<ComplaintService, ComplaintResult>(s =>
            s.ResolveAsync(rejectedClaim.Id, op, new("Changed decision", true), default)));
        var claim = await Call<ComplaintService, ReceiptDiscrepancy>(s => s.CreateAsync(retailerUser,
            new(main.OrderCode, complaintTarget.Sku, complaintTarget.LabelCode, complaintTarget.ExpectedQuantity - 1, "missing one", null, complaintTarget.ShipmentId, AllocationId: complaintTarget.AllocationId), default));
        await Assert.ThrowsAsync<ComplaintOperationException>(() => Call<ComplaintService, ReceiptDiscrepancy>(s => s.CreateAsync(retailerUser,
            new(main.OrderCode, complaintTarget.Sku, complaintTarget.LabelCode, complaintTarget.ExpectedQuantity - 1, "different note", null, complaintTarget.ShipmentId, AllocationId: complaintTarget.AllocationId), default)));
        var approvedClaim = await Call<ComplaintService, ComplaintResult>(s => s.ResolveAsync(claim.Id, op, new("Approved", true), default));
        Assert.True(approvedClaim.FinancialAdjustmentApplied);
        var afterClaim = await Call<PaymentService, PaymentResult>(s => s.GetByOrderAsync(main.Id, op, SystemRoles.Operator, default));
        await Call<ComplaintService, ComplaintResult>(s => s.ResolveAsync(claim.Id, op, new("Replay with different note", true), default));
        Assert.Equal(afterClaim.Version, (await Call<PaymentService, PaymentResult>(s => s.GetByOrderAsync(main.Id, op, SystemRoles.Operator, default))).Version);
        // Claim window: a part confirmed longer ago than the window, and a 0-day window, both close requests.
        var lateRequest = new CreateComplaintData(main.OrderCode, complaintTarget.Sku, complaintTarget.LabelCode, complaintTarget.ExpectedQuantity - 1,
            "after window", null, complaintTarget.ShipmentId, AllocationId: complaintTarget.AllocationId, RequestId: Guid.NewGuid());
        await Db(async db =>
        {
            foreach (var receipt in await db.ReceiptConfirmationRecords.Where(r => r.SalesOrderId == main.Id && r.ShipmentId == complaintTarget.ShipmentId).ToArrayAsync())
                receipt.ConfirmedAt = receipt.ConfirmedAt.AddDays(-2);
            await db.SaveChangesAsync();
        });
        Assert.DoesNotContain(await Call<ComplaintService, IReadOnlyCollection<ComplaintTarget>>(s => s.ListTargetsAsync(retailerUser, main.Id, default)),
            t => t.ShipmentId == complaintTarget.ShipmentId);
        await Assert.ThrowsAsync<ComplaintOperationException>(() => Call<ComplaintService, ReceiptDiscrepancy>(s => s.CreateAsync(retailerUser, lateRequest, default)));
        await SetClaimWindowDays(0);
        Assert.Empty(await Call<ComplaintService, IReadOnlyCollection<ComplaintTarget>>(s => s.ListTargetsAsync(retailerUser, main.Id, default)));
        await Assert.ThrowsAsync<ComplaintOperationException>(() => Call<ComplaintService, ReceiptDiscrepancy>(s =>
            s.CreateAsync(retailerUser, returnRequest with { RequestId = Guid.NewGuid(), AffectedQuantity = 1, CartonCodes = null }, default)));
        await Db(async db =>
        {
            db.LoyaltyProgramRecords.Add(new LoyaltyProgram { Id = Guid.NewGuid(), Code = "LP-E2E", Name = "E2E earning snapshot",
                SpendAmountPerPoint = 10000, MinimumRedeemPoints = 1, StartAt = DateTimeOffset.UtcNow.AddDays(-1),
                EndAt = DateTimeOffset.UtcNow.AddDays(10), IsActive = true, CreatedByUserId = op,
                CreatedAt = DateTimeOffset.UtcNow, UpdatedAt = DateTimeOffset.UtcNow });
            await db.SaveChangesAsync();
        });
        // A 0-day window also means no completion hold, so collecting completes the order and earns points.
        await Collect(main.Id);
        await SetClaimWindowDays(1);
        // Any collected money on a credit order closes it to new requests, even inside the window.
        Assert.Empty(await Call<ComplaintService, IReadOnlyCollection<ComplaintTarget>>(s => s.ListTargetsAsync(retailerUser, main.Id, default)));
        await Assert.ThrowsAsync<ComplaintOperationException>(() => Call<ComplaintService, ReceiptDiscrepancy>(s =>
            s.CreateAsync(retailerUser, returnRequest with { RequestId = Guid.NewGuid(), AffectedQuantity = 1, CartonCodes = null }, default)));
        await SetClaimWindowDays(0);
        await Db(async db => { var program = await db.LoyaltyProgramRecords.SingleAsync(p => p.Code == "LP-E2E");
            program.SpendAmountPerPoint = 1; program.IsActive = false; program.EndAt = DateTimeOffset.UtcNow.AddMinutes(-1);
            program.UpdatedAt = DateTimeOffset.UtcNow; await db.SaveChangesAsync(); });
        var paidMain = await Call<PaymentService, PaymentResult>(s => s.GetByOrderAsync(main.Id, op, SystemRoles.Operator, default));
        var adjusted = await Call<PaymentService, PaymentResult>(s => s.AdjustReceivableAsync(main.Id,
            new(10000, "direct adjustment", paidMain.Version), "e2e-direct-adjust", op, SystemRoles.Operator, default));
        await Db(async db =>
        {
            var ledger = await db.LoyaltyTransactionRecords.Where(l => l.SalesOrderId == main.Id &&
                (l.TransactionType == LoyaltyTransactionTypes.Earned || l.TransactionType == LoyaltyTransactionTypes.EarnedAdjusted)).ToArrayAsync();
            Assert.Equal((int)decimal.Floor(adjusted.AdjustedAmount / 10000m), ledger.Sum(l => l.Points));
            Assert.All(ledger, l => Assert.Equal(10000m, l.SpendAmountPerPointSnapshot));
        });
        var ql = await Quote(late.Id);
        await Call<QuoteService, SalesOrderQuoteResult>(s => s.AcceptAsync(ql.Id, ql.Version, OrderPaymentMethods.Credit, retailerUser, SystemRoles.Retailer, default));
        await Fulfill(late.Id);
        Assert.True(twoChildSplitVerified, "Exercise immutable source A and distinct picked/replacement labels B/C.");
        var interruptedRequest = new CreateAssistedOrderData(Guid.NewGuid(), retailer, OrderPaymentMethods.Credit,
            null, null, "Recovery E2E", [new(product, 1)]);
        await using (var scope = provider.CreateAsyncScope())
        {
            var interrupted = ActivatorUtilities.CreateInstance<OrderService>(scope.ServiceProvider, new CrashAllocator());
            await Assert.ThrowsAsync<InvalidOperationException>(() => interrupted.CreateAsync(interruptedRequest, sales, default));
        }
        Guid interruptedId = default;
        await Db(async db => { var row = await db.SalesOrderRecords.SingleAsync(o => o.ClientOrderKey == interruptedRequest.ClientOrderKey);
            interruptedId = row.Id; Assert.Equal(OrderStatuses.Allocating, row.Status); });
        await using (var scope = provider.CreateAsyncScope())
        {
            var recoveryStore = scope.ServiceProvider.GetRequiredService<IRealTimeAllocationStore>();
            Assert.Contains(await recoveryStore.ListRecoverableAsync(DateTimeOffset.UtcNow.AddMinutes(1), default), r => r.Id == interruptedId);
            await recoveryStore.MarkFailedAsync(interruptedId, sales, OrderStatuses.AllocationFailed, "Interrupted", DateTimeOffset.UtcNow, default);
        }
        var failedOrder = await Call<OrderService, OrderDetailResult>(s => s.GetAsync(interruptedId, sales, SystemRoles.Sales, default));
        var recovered = await Call<OrderService, OrderDetailResult>(s => s.RetryAllocationAsync(interruptedId, failedOrder.Version, sales, SystemRoles.Sales, default));
        Assert.Equal(OrderStatuses.Quoted, recovered.Status);
        var replayedOrder = await Call<OrderService, OrderDetailResult>(s => s.CreateAsync(interruptedRequest, sales, default));
        Assert.Equal(recovered.Version, replayedOrder.Version);
        await Db(async db => { Assert.Equal(2, await db.AllocationRunRecords.CountAsync(r => r.SalesOrderId == interruptedId));
            Assert.Single(await db.SalesOrderRecords.Where(o => o.ClientOrderKey == interruptedRequest.ClientOrderKey).ToArrayAsync()); });
        var recoveredQuote = await Quote(interruptedId);
        await Call<QuoteService, SalesOrderQuoteResult>(s => s.RejectAsync(recoveredQuote.Id, recoveredQuote.Version, "Release recovery test stock", retailerUser, SystemRoles.Retailer, default));
        await Db(async db => { Assert.All(await db.InventoryBalanceRecords.Where(b => db.BatchRecords.Any(x => x.Id == b.BatchId && x.ProductId == product)).ToArrayAsync(), b => Assert.Equal(0m, b.ReservedQuantity)); });
        // Replay the historical data backfill over legacy-shaped records without downgrading
        // the database through newer forward-only RBAC migrations. It must never post money.
        await Db(async db =>
        {
            var paymentBefore = await db.PaymentRecords.AsNoTracking().OrderBy(x => x.Id).Select(x => new {x.Id,x.AdjustedAmount,x.ConfirmedAmount,x.Version}).ToArrayAsync();
            var refundCount = await db.ManualRefundRecords.CountAsync();
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                UPDATE "RECEIPT_DISCREPANCY" SET "FinancialAdjustmentApplied"=FALSE,
                    "PhysicalHandlingCompleted"=FALSE, "ApprovedQuantity"=NULL, "HandledQuantity"=NULL
                WHERE "Id" IN ({claim.Id}, {rejectedClaim.Id})
                """);
            await db.Database.ExecuteSqlInterpolatedAsync($"UPDATE \"RECEIPT_DISCREPANCY\" SET \"Status\"=3, \"ResolutionType\"=1, \"ResolvedAt\"=NOW() WHERE \"Id\"={rejectedClaim.Id}");
            var backfill = new AddReturnCollectionRequests().UpOperations.OfType<SqlOperation>().ToArray();
            Assert.NotEmpty(backfill);
            foreach (var operation in backfill)
                await db.Database.ExecuteSqlRawAsync(operation.Sql);
            db.ChangeTracker.Clear();
            var posted = await db.ReceiptDiscrepancyRecords.SingleAsync(x=>x.Id==claim.Id);
            Assert.True(posted.FinancialAdjustmentApplied);
            Assert.Equal("Resolved",posted.Status);
            var unposted = await db.ReceiptDiscrepancyRecords.SingleAsync(x=>x.Id==rejectedClaim.Id);
            Assert.False(unposted.FinancialAdjustmentApplied);
            Assert.True(unposted.PhysicalHandlingCompleted);
            Assert.Equal("Approved",unposted.Status);
            Assert.Null(unposted.ResolvedAt);
            Assert.Equal(paymentBefore,await db.PaymentRecords.AsNoTracking().OrderBy(x=>x.Id).Select(x=>new {x.Id,x.AdjustedAmount,x.ConfirmedAmount,x.Version}).ToArrayAsync());
            Assert.Equal(refundCount,await db.ManualRefundRecords.CountAsync());
        });
    }
}
