using FSCM.Application.Features.DeliveryWaves;
using Microsoft.Extensions.DependencyInjection.Extensions;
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
using FSCM.Application.Features.Refunds;
using FSCM.Application.Features.Shipments;
using FSCM.Application.Features.Storage;
using FSCM.Application.Features.WarehouseConfiguration;
using FSCM.Domain.Authorization;
using FSCM.Domain.Entities;
using FSCM.Infrastructure;
using FSCM.Persistence;
using FSCM.Persistence.Complaints;
using FSCM.Persistence.DbContexts;
using FSCM.Persistence.WarehouseWork;
using FSCM.IntegrationTests.Fixtures;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Migrations.Operations;
using FSCM.Persistence.Migrations;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using System.Text.Json;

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
    [Theory]
    [InlineData("2026-12-08T08:59:59+07:00", "2026-12-08T02:00:00Z")]
    [InlineData("2026-12-08T09:00:00+07:00", "2026-12-08T02:00:00Z")]
    [InlineData("2026-12-08T09:00:01+07:00", "2026-12-08T06:00:00Z")]
    [InlineData("2026-12-08T13:00:01+07:00", "2026-12-08T10:00:00Z")]
    [InlineData("2026-12-08T17:00:01+07:00", "2026-12-09T02:00:00Z")]
    public void Purchase_order_cutoff_uses_the_next_Vietnam_time_slot(string submitted, string expected)
    {
        var cutoff = PurchaseOrderCutoffs.For(DateTimeOffset.Parse(submitted));
        Assert.Equal(DateTimeOffset.Parse(expected), cutoff);
        Assert.True(PurchaseOrderCutoffs.IsCutoff(cutoff));
    }

    private sealed class CollectionPhotoStorage : IImageStorage
    {
        public const string Key = "claim/collection-proof.jpg";
        public bool IsConfigured { get; set; }
        public int UploadCount { get; private set; }
        public string LastKey { get; private set; } = Key;

        public Task<StoredImage> UploadAsync(ImageCategory category, ImageUpload upload, CancellationToken ct)
        {
            Assert.Equal(ImageCategory.ClaimEvidence, category);
            UploadCount++;
            LastKey = UploadCount == 1 ? Key : $"claim/collection-proof-{UploadCount}.jpg";
            return Task.FromResult(new StoredImage(LastKey, upload.FileName, upload.ContentType, upload.SizeBytes));
        }

        public Task DeleteAsync(ImageCategory category, string blobKey, CancellationToken ct) => throw new NotSupportedException();
        public string GetReadUrl(ImageCategory category, string blobKey) => throw new NotSupportedException();
    }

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
        // This fixture verifies persisted legacy single-delivery execution; demand orchestration has its own PostgreSQL suite.
        services.RemoveAll<IDeliveryPlanCapture>();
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
        // Return inspection selects active configured labels, just like the receiving UI.
        foreach (var (key, labels) in new (string, string[])[]
        {
            (ReceivingReasonSettings.QuarantineReasonKey, ["Damaged packaging", "Packaging damaged", "Bao bì hỏng", "Kiểm lại đạt"]),
            (ReceivingReasonSettings.QuarantineLocationKey, ["RETURN-QA", "EXCHANGE-QA", "KHU-CACH-LY"]),
            (ReceivingReasonSettings.ReturnDiscrepancyReasonKey,
                ["Only one carton inspected", "One carton still at retailer", "Only one arrived", "Could not collect", "No goods at second attempt"])
        })
            await Call<WarehouseConfigurationService, ConfigurationResult>(s => s.UpdateConfigurationAsync(
                key, JsonSerializer.Serialize(labels), op, default));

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

        var slot = PurchaseOrderCutoffs.For(DateTimeOffset.UtcNow.AddDays(-1));
        async Task<OrderDetailResult> QueuePo(int quantity, DateTimeOffset? fixtureSlot = null)
        {
            var order = await Call<OrderService, OrderDetailResult>(service => service.CreateAsync(
                new(Guid.NewGuid(), retailer, OrderPaymentMethods.Prepaid, null, null, "Batched PO E2E", [new(product, quantity)]),
                retailerUser, default, SystemRoles.Retailer));
            Assert.StartsWith("YC-", order.OrderCode);
            Assert.Equal(OrderStatuses.Allocating, order.Status);
            await Db(async db =>
            {
                Assert.False(await db.PurchaseOrderRecords.AnyAsync(row => row.SalesOrderId == order.Id));
                Assert.Empty(await db.SalesOrderQuoteRecords.Where(row => row.SalesOrderId == order.Id).ToArrayAsync());
                var captured = await db.SalesOrderRecords.SingleAsync(row => row.Id == order.Id);
                captured.UpdatedAt = (fixtureSlot ?? slot).AddMinutes(-1);
                await db.SaveChangesAsync();
            });
            return order;
        }
        async Task<decimal> Reserved() => await Call<AppDbContext, decimal>(db => db.InventoryBalanceRecords
            .Where(balance => db.BatchRecords.Any(batch => batch.Id == balance.BatchId && batch.ProductId == product))
            .SumAsync(balance => balance.ReservedQuantity));
        var poOrder = await QueuePo(60);
        var nextPo = await QueuePo(60);
        Assert.Equal(0, await Reserved());
        await Call<WarehouseConfigurationService, ConfigurationResult>(service => service.UpdateConfigurationAsync(
            PurchaseOrderCutoffs.ConfigurationKey, "[\"08:30\",\"12:15\",\"18:45\"]", op, default));
        Assert.Equal(new[] { "08:30", "12:15", "18:45" },
            await Call<IPurchaseOrderBatches, string[]>(service => service.GetCutoffTimesAsync(default)));
        Assert.Empty(await Call<IPurchaseOrderBatches, QueuedPurchaseOrder[]>(service => service.ListDueAsync(slot, default)));
        var due = await Call<IPurchaseOrderBatches, QueuedPurchaseOrder[]>(service => service.ListDueAsync(slot.AddHours(6), default));
        Assert.Contains(due, order => order.OrderId == poOrder.Id && order.CutoffAt ==
            PurchaseOrderCutoffs.For(slot.AddMinutes(-1), ["08:30", "12:15", "18:45"]));
        await using (var scope = provider.CreateAsyncScope())
        {
            var planner = scope.ServiceProvider.GetRequiredService<IPurchaseOrderPlanner>();
            await planner.PlanPurchaseOrderAsync(poOrder.Id, retailerUser, slot, default);
            await planner.PlanPurchaseOrderAsync(nextPo.Id, retailerUser, slot, default);
        }
        Assert.Equal(0, await Reserved());
        var batch = Assert.Single(await Call<IPurchaseOrderBatches, PurchaseOrderBatch[]>(service => service.ListAsync(default)));
        Assert.True(batch.CanApprove);
        Assert.Contains(batch.Orders, row => row.OrderId == poOrder.Id && row.Status == OrderStatuses.AwaitingAllocationApproval);
        Assert.Contains(batch.Orders, row => row.OrderId == poOrder.Id && row.RequestCode == poOrder.OrderCode);
        Assert.Contains(batch.Orders, row => row.OrderId == nextPo.Id && row.Status == OrderStatuses.OutOfStock);
        var plannedRunId = batch.Orders.Single(row => row.OrderId == poOrder.Id).RunId;
        var originalTrace = await Call<IPurchaseOrderBatches, AllocationAttemptTrace>(s =>
            s.TraceAsync(plannedRunId, default));
        Assert.Equal(slot, originalTrace.CutoffAt);
        Assert.Null(originalTrace.ApprovedAt);
        Assert.Equal(plannedRunId, Assert.Single(originalTrace.Attempts).RunId);
        Assert.Equal(2, originalTrace.BatchOrders.Length);
        Assert.Contains(originalTrace.BatchOrders, member => member.RunId == plannedRunId &&
            member.Status == AllocationRunStatuses.Succeeded);
        Assert.Contains(originalTrace.BatchOrders, member => member.RequestCode == nextPo.OrderCode &&
            member.Status == AllocationRunStatuses.OutOfStock);
        Assert.NotNull(originalTrace.Audit);
        Assert.NotNull(originalTrace.Audit.Allocations);
        Assert.Equal(60m, originalTrace.Audit.Allocations.Sum(item => item.Quantity));
        Assert.DoesNotContain(slot.ToOffset(TimeSpan.FromHours(7)).ToString("HH:mm"),
            await Call<IPurchaseOrderBatches, string[]>(service => service.GetCutoffTimesAsync(default)));
        Assert.Equal(1, await Call<IPurchaseOrderBatches, int>(service => service.ApproveAsync(slot, op, default)));
        Assert.Equal(0, await Call<IPurchaseOrderBatches, int>(service => service.ApproveAsync(slot, op, default)));
        Assert.Equal(0, await Reserved());
        var quote = Assert.Single(await Call<QuoteService, IReadOnlyCollection<SalesOrderQuoteResult>>(service =>
            service.ListForOrderAsync(poOrder.Id, retailerUser, SystemRoles.Retailer, default)));
        Assert.Null(quote.PurchaseOrderCode);
        Assert.Null(quote.PurchaseOrderId);
        var acceptedPo = await Call<QuoteService, SalesOrderQuoteResult>(service => service.AcceptAsync(quote.Id,
            quote.Version, OrderPaymentMethods.Prepaid, retailerUser, SystemRoles.Retailer, default));
        Assert.StartsWith("SO-", acceptedPo.OrderCode);
        Assert.Equal("PO-" + poOrder.OrderCode[3..], acceptedPo.PurchaseOrderCode);
        Assert.Equal("SO-" + poOrder.OrderCode[3..], acceptedPo.OrderCode);
        var afterAcceptance = await Call<IPurchaseOrderBatches, AllocationAttemptTrace>(s =>
            s.TraceAsync(plannedRunId, default));
        Assert.Equal(poOrder.OrderCode, afterAcceptance.RequestCode);
        Assert.NotNull(afterAcceptance.ApprovedAt);
        Assert.Equal(JsonSerializer.Serialize(originalTrace.Audit), JsonSerializer.Serialize(afterAcceptance.Audit));
        Assert.Equal(60, await Reserved());
        await Call<QuoteService, SalesOrderQuoteResult>(service => service.AcceptAsync(quote.Id,
            quote.Version, OrderPaymentMethods.Prepaid, retailerUser, SystemRoles.Retailer, default));
        Assert.Equal(60, await Reserved());
        await Db(async db =>
        {
            var po = await db.PurchaseOrderRecords.SingleAsync(row => row.SalesOrderId == poOrder.Id);
            Assert.Equal(PurchaseOrderStatuses.Issued, po.Status);
            Assert.Equal(retailerUser, po.IssuedByUserId);
            Assert.Equal(quote.Id, po.SalesOrderQuoteId);
            Assert.Empty(await db.PickingListRecords.Where(row => row.PurchaseOrderId == po.Id).ToArrayAsync());
            var payment = await db.PaymentRecords.SingleAsync(row => row.SalesOrderId == poOrder.Id);
            payment.Status = PaymentStatuses.Paid;
            payment.ConfirmedAmount = payment.AdjustedAmount;
            await db.SaveChangesAsync();
        });
        await using (var scope = provider.CreateAsyncScope())
        {
            var gate = scope.ServiceProvider.GetRequiredService<PurchaseOrderGateService>();
            await gate.TryCreateAsync(poOrder.Id, default);
            await gate.TryCreateAsync(poOrder.Id, default);
        }
        await Db(async db =>
        {
            var po = await db.PurchaseOrderRecords.SingleAsync(row => row.SalesOrderId == poOrder.Id);
            Assert.Equal(acceptedPo.PurchaseOrderId, po.Id);
            Assert.Equal(2, await db.PickingListRecords.CountAsync(row => row.PurchaseOrderId == po.Id));
            var order = await db.SalesOrderRecords.SingleAsync(row => row.Id == poOrder.Id);
            Assert.Equal(OrderStatuses.ConvertedToPo, order.Status);
        });
        await using (var scope = provider.CreateAsyncScope())
        {
            await scope.ServiceProvider.GetRequiredService<OrderReleaseService>().ReleaseAsync(
                poOrder.Id, retailerUser, acceptedPo.OrderCode, default);
            await scope.ServiceProvider.GetRequiredService<AppDbContext>().SaveChangesAsync();
        }
        Assert.Equal(0, await Reserved());

        var driftSlot = slot.AddDays(-1);
        var driftPo = await QueuePo(12, driftSlot);
        await using (var scope = provider.CreateAsyncScope())
            await scope.ServiceProvider.GetRequiredService<IPurchaseOrderPlanner>()
                .PlanPurchaseOrderAsync(driftPo.Id, retailerUser, driftSlot, default);
        Assert.Equal(1, await Call<IPurchaseOrderBatches, int>(service => service.ApproveAsync(driftSlot, op, default)));
        var driftQuote = Assert.Single(await Call<QuoteService, IReadOnlyCollection<SalesOrderQuoteResult>>(service =>
            service.ListForOrderAsync(driftPo.Id, retailerUser, SystemRoles.Retailer, default)));
        var physical = new Dictionary<Guid, decimal>();
        await Db(async db =>
        {
            var affected = await (from allocation in db.AllocationRecords
                join line in db.SalesOrderLineRecords on allocation.SalesOrderLineId equals line.Id
                join balance in db.InventoryBalanceRecords on allocation.BatchId equals balance.BatchId
                where line.SalesOrderId == driftPo.Id
                select balance).Distinct().ToArrayAsync();
            foreach (var balance in affected)
            {
                physical.Add(balance.BatchId, balance.PhysicalQuantity);
                balance.PhysicalQuantity = balance.AvailableQuantity = 0;
                balance.Version++;
            }
            await db.SaveChangesAsync();
        });
        await Assert.ThrowsAsync<QuoteOperationException>(() =>
            Call<QuoteService, SalesOrderQuoteResult>(service => service.AcceptAsync(driftQuote.Id,
                driftQuote.Version, OrderPaymentMethods.Prepaid, retailerUser, SystemRoles.Retailer, default)));
        Assert.Equal(0, await Reserved());
        await Db(async db =>
        {
            var order = await db.SalesOrderRecords.SingleAsync(row => row.Id == driftPo.Id);
            Assert.Equal(driftPo.OrderCode, order.OrderCode);
            Assert.Equal(OrderStatuses.Allocating, order.Status);
            Assert.False(await db.PurchaseOrderRecords.AnyAsync(row => row.SalesOrderId == driftPo.Id));
            Assert.False(await db.PaymentRecords.AnyAsync(row => row.SalesOrderId == driftPo.Id));
            order.Status = OrderStatuses.Withdrawn;
            foreach (var balance in await db.InventoryBalanceRecords.Where(row => physical.Keys.Contains(row.BatchId)).ToArrayAsync())
            {
                balance.PhysicalQuantity = balance.AvailableQuantity = physical[balance.BatchId];
                balance.Version++;
            }
            await db.SaveChangesAsync();
        });

        async Task<OrderDetailResult> Create(int quantity, string expectedStatus = OrderStatuses.Quoted)
        {
            var order = await Call<OrderService, OrderDetailResult>(s => s.CreateAsync(new(Guid.NewGuid(), retailer, OrderPaymentMethods.Credit, null, null, "PostgreSQL E2E", [new(product, quantity)]), sales, default));
            Assert.Equal(expectedStatus, order.Status);
            return order;
        }
        var main = await Create(60); var late = await Create(12); var rejected = await Create(12); var expired = await Create(12);
        Assert.NotNull(main.AllocationAudit);
        var realtimeTrace = await Call<IPurchaseOrderBatches, AllocationAttemptTrace>(s =>
            s.TraceAsync(main.AllocationRunId!.Value, default));
        Assert.Null(realtimeTrace.CutoffAt);
        Assert.Empty(realtimeTrace.BatchOrders);
        Assert.Equal(main.OrderCode, realtimeTrace.RequestCode);
        Assert.NotNull(realtimeTrace.Audit);
        Assert.Equal(60m, Assert.Single(realtimeTrace.Audit.Lines).OrderedQuantity);
        Assert.Equal(30000m, main.AllocationAudit.Weights.MaximumDistanceMeters);
        Assert.Equal(.7m, main.AllocationAudit.Weights.ShelfLife);
        Assert.Equal(System.Text.Json.JsonValueKind.String, System.Text.Json.JsonSerializer.SerializeToElement(main.AllocationAudit)
            .GetProperty("Lines")[0].GetProperty("Filters")[0].GetProperty("Reason").ValueKind);
        var initialFilters = main.AllocationAudit.Lines.Single().Filters;
        Assert.Equal(2, initialFilters.Count);
        Assert.All(initialFilters, row => Assert.Equal(48m, row.AvailableQuantity));
        Assert.Contains(main.AllocationAudit.Lines.Single().Scores, s => s.Selected);
        var reread = await Call<OrderService, OrderDetailResult>(s =>
            s.GetAsync(main.Id, op, SystemRoles.Operator, default));
        Assert.NotNull(reread.AllocationAudit);
        Assert.Equal(initialFilters.ToArray(), reread.AllocationAudit.Lines.Single().Filters.ToArray());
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
        var individualCartonScanVerified = false;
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
            var collection = new CollectPaymentData("BankTransfer", payment.Version, "E2E bank transfer", $"bank:{orderId}", payment.OutstandingAmount);
            var paid = await Call<PaymentService, PaymentResult>(s => s.CollectAsync(orderId, collection, $"e2e:{orderId}", op, SystemRoles.Operator, default));
            Assert.Equal("Paid", paid.Status); Assert.Equal(0, paid.OutstandingAmount);
            // Simulate a lost collection response: the same request must replay safely.
            var replay = await Call<PaymentService, PaymentResult>(s => s.CollectAsync(orderId, collection, $"e2e:{orderId}", op, SystemRoles.Operator, default));
            Assert.Equal(paid.Version, replay.Version);
            await Db(async db =>
            {
                Assert.Equal(1, await db.PaymentReceiptAllocationRecords.CountAsync(x =>
                    db.PaymentRecords.Any(p => p.Id == x.PaymentId && p.SalesOrderId == orderId)));
            });
        }
        // Explicit historical receipt shape for compatibility regressions. Current picking never creates grouped labels.
        async Task SeedLegacyGroupedReceipt(Guid shipmentId, string code)
        {
            await Db(async db =>
            {
                var shipment = await db.ShipmentRecords.SingleAsync(row => row.Id == shipmentId);
                var receipt = await db.ReceiptConfirmationRecords.SingleAsync(row => row.ShipmentId == shipmentId);
                var orderCode = await db.SalesOrderRecords.Where(row => row.Id == shipment.SalesOrderId).Select(row => row.OrderCode).SingleAsync();
                var candidates = await (from link in db.ReceiptConfirmationQrLabelRecords
                    join label in db.BatchQrLabelRecords on link.BatchQrLabelId equals label.Id
                    where link.ReceiptConfirmationId == receipt.Id && label.Quantity == 1 && label.Status == QrLabelStatuses.Delivered &&
                        !db.ReceiptDiscrepancyItemRecords.Any(item => item.BatchQrLabelId == label.Id)
                    orderby label.QrCode select label).ToArrayAsync();
                var originals = candidates.GroupBy(row => row.BatchId).First(group => group.Count() >= 2).Take(2).ToArray();
                var ids = originals.Select(row => row.Id).ToArray();
                var events = await db.QrLabelEventRecords.Where(row => ids.Contains(row.BatchQrLabelId) &&
                    row.EventType == QrLabelEventTypes.Issued && row.ReferenceCode == shipment.ShipmentCode).ToArrayAsync();
                if (shipment.RetryOfShipmentId.HasValue) Assert.Equal(2, events.Length);
                else Assert.Empty(events);
                db.QrLabelEventRecords.RemoveRange(events);
                foreach (var original in originals) { original.Status = QrLabelStatuses.Split; original.Version++; }
                var now = DateTimeOffset.UtcNow;
                var grouped = new BatchQrLabel { Id = Guid.NewGuid(), BatchId = originals[0].BatchId,
                    CurrentWarehouseId = shipment.WarehouseId, QrCode = code, Quantity = originals.Sum(row => row.Quantity),
                    Status = QrLabelStatuses.Delivered, GeneratedAt = now, UpdatedAt = now };
                grouped.RootLabelId = grouped.Id;
                db.BatchQrLabelRecords.Add(grouped);
                db.ReceiptConfirmationQrLabelRecords.Add(new ReceiptConfirmationQrLabel { Id = Guid.NewGuid(),
                    ReceiptConfirmationId = receipt.Id, BatchQrLabelId = grouped.Id, ScannedAt = now });
                var kinds = shipment.RetryOfShipmentId.HasValue
                    ? new[] { QrLabelEventTypes.Issued, QrLabelEventTypes.RetailerReceived }
                    : new[] { QrLabelEventTypes.RetailerReceived };
                foreach (var kind in kinds)
                    db.QrLabelEventRecords.Add(new QrLabelEvent { Id = Guid.NewGuid(), BatchQrLabelId = grouped.Id,
                        WarehouseId = shipment.WarehouseId, PerformedByUserId = retailerUser, OperationKey = $"legacy:{code}:{kind}",
                        EventType = kind, FromStatus = QrLabelStatuses.Picked, ToStatus = QrLabelStatuses.Delivered,
                        Quantity = grouped.Quantity, ReferenceCode = kind == QrLabelEventTypes.Issued ? shipment.ShipmentCode : orderCode,
                        OccurredAt = now });
                await db.SaveChangesAsync();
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
                    var generatedCartons = new List<QrLabelResult>();
                    if (orderId == late.Id)
                    {
                        var capacity = await Call<QrLabelService, QrGenerationCapacityResult>(s =>
                            s.GetGenerationCapacityAsync(item.BatchId, keeper, SystemRoles.WarehouseKeeper, default));
                        for (var carton = 0; carton < capacity.UnlabelledQuantity; carton++)
                            generatedCartons.Add(await Call<QrLabelService, QrLabelResult>(s => s.GenerateAsync(new(item.BatchId, 1, null),
                                Guid.NewGuid().ToString(), keeper, SystemRoles.WarehouseKeeper, default)));
                        Assert.True(generatedCartons.Count >= item.RemainingQuantity);
                    }
                    for (var carton = 0; carton < item.RemainingQuantity; carton++)
                    {
                        QrLabelResult label;
                        if (orderId == late.Id)
                            label = generatedCartons[carton];
                        else
                            label = await Call<QrLabelService, QrLabelResult>(s => s.GenerateAsync(new(item.BatchId, 1, null),
                                Guid.NewGuid().ToString(), keeper, SystemRoles.WarehouseKeeper, default));
                        var scanKey = Guid.NewGuid().ToString();
                        var scanRequest = new ScanPickingLabelData(label.QrCode, 1, picking.Version, label.Version,
                            [new RunPickingSplitQuantityData(item.AllocationId, 1)]);
                        picking = await Call<CurrentPickingService, CurrentPickingResult>(s =>
                            s.ScanAsync(list.PickingCode, scanRequest, scanKey, keeper, SystemRoles.WarehouseKeeper, default));
                        var scan = Assert.Single(picking.Scans, s => s.OperationKey == scanKey);
                        Assert.Equal(label.QrCode, scan.QrCode);
                        Assert.Null(scan.ReplacementQrCode);
                        Assert.Equal(1, scan.Quantity);
                        var picked = await Call<QrLabelService, QrLabelDetailResult>(s =>
                            s.GetAsync(label.QrCode, keeper, SystemRoles.WarehouseKeeper, default));
                        Assert.Equal(1, picked.Label.Quantity);
                        Assert.Equal(QrLabelStatuses.Picked, picked.Label.Status);
                        Assert.DoesNotContain(picked.Lineage, row => row.ParentLabelId == label.Id);
                        var scanReplay = await Call<CurrentPickingService, CurrentPickingResult>(s =>
                            s.ScanAsync(list.PickingCode, scanRequest, scanKey, keeper, SystemRoles.WarehouseKeeper, default));
                        Assert.Equal(scan, scanReplay.Scans.Single(s => s.OperationKey == scanKey));
                        await Assert.ThrowsAsync<PickingOperationException>(() => Call<CurrentPickingService, CurrentPickingResult>(s =>
                            s.ScanAsync(list.PickingCode, scanRequest with { ExpectedPickingVersion = picking.Version,
                                ExpectedLabelVersion = picked.Label.Version }, Guid.NewGuid().ToString(), keeper, SystemRoles.WarehouseKeeper, default)));
                        individualCartonScanVerified = true;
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
                    await Assert.ThrowsAsync<ShipmentOperationException>(() => Call<ShipmentService, ShipmentResult>(s =>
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
                ShipmentResult? assigned = null;
                if (orderId == main.Id && part.Id == parts.First().Id)
                {
                    var competitor = Guid.NewGuid();
                    await Db(async db =>
                    {
                        var archivedOrder = await db.SalesOrderRecords.Where(o => o.Status == OrderStatuses.Withdrawn &&
                            !db.ShipmentRecords.Any(s => s.SalesOrderId == o.Id && s.WarehouseId == part.WarehouseId))
                            .Select(o => o.Id).FirstAsync();
                        db.ShipmentRecords.Add(new Shipment
                        {
                            Id = competitor, SalesOrderId = archivedOrder, WarehouseId = part.WarehouseId,
                            ShipmentCode = $"TEST-{competitor:N}", Status = ShipmentStatuses.Ready,
                            TotalQuantity = part.TotalQuantity, CreatedAt = DateTimeOffset.UtcNow, UpdatedAt = DateTimeOffset.UtcNow
                        });
                        await db.SaveChangesAsync();
                    });
                    async Task<ShipmentResult?> TryAssign(Guid id, int version)
                    {
                        try
                        {
                            return await Call<ShipmentService, ShipmentResult>(s =>
                                s.AssignAsync(id, new(driver, vehicle, version), SystemRoles.Operator, default, op));
                        }
                        catch (ShipmentOperationException error) when (error.Code == "conflict")
                        {
                            return null;
                        }
                    }
                    var winner = Assert.Single((await Task.WhenAll(TryAssign(part.Id, issued.Version), TryAssign(competitor, 0))).OfType<ShipmentResult>());
                    if (winner.Id == competitor)
                    {
                        await Call<ShipmentService, ShipmentResult>(s => s.AssignAsync(competitor,
                            new(null, null, winner.Version, "Kết thúc kiểm thử giữ xe"), SystemRoles.Operator, default, op));
                    }
                    else assigned = winner;
                }
                assigned ??= await Call<ShipmentService, ShipmentResult>(s => s.AssignAsync(part.Id, new(driver, vehicle, issued.Version), SystemRoles.Operator, default));
                var dispatched = await Call<ShipmentService, ShipmentResult>(s => s.DispatchAsync(part.Id, new(assigned.Version), op, SystemRoles.Operator, default));
                string[] codes = [];
                await Db(async db =>
                {
                    codes = await (from evt in db.QrLabelEventRecords
                                   join label in db.BatchQrLabelRecords on evt.BatchQrLabelId equals label.Id
                                   where evt.EventType == QrLabelEventTypes.Dispatched && evt.ReferenceCode == dispatched.OrderCode && label.CurrentWarehouseId == part.WarehouseId
                                   select label.QrCode).Distinct().ToArrayAsync();
                });
                if (orderId == main.Id && part.Id == parts.First().Id)
                {
                    var data = new RecordDeliveryOutcomeData(Guid.NewGuid(), dispatched.Version,
                        "Retailer unavailable", "Integration test proof", [], [], [], true);
                    var refused = await Call<ShipmentService, ShipmentResult>(s =>
                        s.RecordDeliveryOutcomeAsync(part.Id, data, op, SystemRoles.Operator, default));
                    Assert.Equal(part.TotalQuantity, refused.DeliveryOutcome!.OnVehicleQuantity);
                    var busy = await Call<ShipmentService, BusyTransportResult>(s => s.GetBusyTransportAsync(SystemRoles.Operator, default, op));
                    Assert.Contains(driver, busy.DriverIds);
                    Assert.Contains(vehicle, busy.VehicleIds);
                    var reload = await Call<ShipmentService, ShipmentResult>(s =>
                        s.GetAsync(part.Id, retailerUser, SystemRoles.Retailer, default));
                    Assert.Equal(data.AttemptId, reload.DeliveryOutcome!.AttemptId);
                    var planned = DateTimeOffset.UtcNow.AddSeconds(1);
                    var scheduled = await Call<ShipmentService, ShipmentResult>(s =>
                        s.ScheduleDeliveryRetryAsync(part.Id, new(refused.Version, planned), op, SystemRoles.Operator, default));
                    var wait = planned - DateTimeOffset.UtcNow;
                    if (wait > TimeSpan.Zero) await Task.Delay(wait.Add(TimeSpan.FromMilliseconds(20)));
                    dispatched = await Call<ShipmentService, ShipmentResult>(s =>
                        s.StartDeliveryRetryAsync(part.Id, scheduled.Version, op, SystemRoles.Operator, default));
                    Assert.Equal(part.TotalQuantity, dispatched.RetryQuantity);
                }
                var lines = dispatched.Lines.Select(x => new ConfirmShipmentReceiptLineData(x.OrderLineId, x.BatchId, x.Quantity, 0)).ToArray();
                if (orderId == late.Id)
                {
                    var refused = await Call<ShipmentService, ShipmentResult>(s => s.RecordDeliveryOutcomeAsync(part.Id,
                        new(Guid.NewGuid(), dispatched.Version, "Retailer refused the shipment", "POD return", [], [], [], true),
                        op, SystemRoles.Operator, default));
                    Assert.Equal(part.TotalQuantity, refused.DeliveryOutcome!.OnVehicleQuantity);
                    var opened = await Call<WarehouseWorkService, WarehouseReturnResult>(s =>
                        s.OpenReturnAsync(new("Delivery", part.Id), op, SystemRoles.Operator, default));
                    var repeat = await Call<WarehouseWorkService, WarehouseReturnResult>(s =>
                        s.OpenReturnAsync(new("Delivery", part.Id), op, SystemRoles.Operator, default));
                    Assert.Equal(opened.Id, repeat.Id);
                    Assert.Matches(@"^PNK-TRA-\d{8}-\d{4,}$", opened.Code);
                    Assert.Equal(opened.Code, repeat.Code);
                    foreach (var carton in opened.Cartons)
                        opened = await Call<WarehouseWorkService, WarehouseReturnResult>(s => s.InspectReturnAsync(opened.Id,
                            new(opened.Version, carton.QrCode, "Accepted", null, null), op, SystemRoles.Admin, default));
                    var posted = await Call<WarehouseWorkService, WarehouseReturnResult>(s =>
                        s.PostReturnAsync(opened.Id, new(opened.Version, null), op, SystemRoles.Admin, default));
                    await Call<WarehouseWorkService, WarehouseReturnResult>(s =>
                        s.PostReturnAsync(opened.Id, new(opened.Version, null), op, SystemRoles.Admin, default));
                    Assert.Equal(part.TotalQuantity, posted.ReceivedQuantity);
                    await Db(async db => Assert.Equal(part.TotalQuantity, await db.InventoryTransactionRecords
                        .Where(row => row.SourceId == posted.Id).SumAsync(row => row.PhysicalQuantityDelta)));
                    var root = await Call<ShipmentService, ShipmentResult>(s => s.GetAsync(part.Id, op, SystemRoles.Operator, default));
                    var beforeRetry = await Call<PaymentService, PaymentResult>(s => s.GetByOrderAsync(orderId, op, SystemRoles.Operator, default));
                    Assert.Equal(part.TotalQuantity, root.RedeliveryRemainingQuantity);
                    Assert.Contains(await Call<WarehouseWorkService, RedeliveryIssueCandidate[]>(s =>
                        s.ListRedeliveryIssuesAsync(keeper, SystemRoles.WarehouseKeeper, default)), row => row.ShipmentId == root.Id);
                    var firstCarton = posted.Cartons.First();
                    var firstCode = firstCarton.QrCode;
                    var remainingCodes = posted.Cartons.Skip(1).Select(row => row.QrCode).ToList();
                    if (firstCarton.Quantity > 1)
                    {
                        int labelVersion = 0;
                        await Db(async db => labelVersion = await db.BatchQrLabelRecords
                            .Where(row => row.Id == firstCarton.LabelId).Select(row => row.Version).SingleAsync());
                        var split = await Call<QrLabelService, QrLabelResult>(s => s.SplitAsync(firstCarton.QrCode, new(1, labelVersion),
                            $"e2e-redelivery-split-{part.Id:N}", op, SystemRoles.Admin, default));
                        firstCode = split.QrCode;
                        await Db(async db => remainingCodes.Add(await db.BatchQrLabelRecords
                            .Where(row => row.ParentLabelId == firstCarton.LabelId && row.Id != split.Id).Select(row => row.QrCode).SingleAsync()));
                    }
                    Assert.NotEmpty(remainingCodes);
                    var redeliveryBatchId = Guid.NewGuid();
                    await Db(async db =>
                    {
                        var label = await db.BatchQrLabelRecords.SingleAsync(row => row.QrCode == firstCode);
                        var source = await db.BatchRecords.SingleAsync(row => row.Id == label.BatchId);
                        var balance = await db.InventoryBalanceRecords.SingleAsync(row => row.BatchId == source.Id);
                        source.Quantity--;
                        balance.PhysicalQuantity--;
                        balance.AvailableQuantity--;
                        db.BatchRecords.Add(new Batch
                        {
                            Id = redeliveryBatchId, BatchCode = $"BATCH-RG-{redeliveryBatchId:N}", WarehouseId = source.WarehouseId,
                            ProductId = source.ProductId, Quantity = 1, ProductionDate = source.ProductionDate.AddDays(-100),
                            ExpirationDate = source.ExpirationDate, ExpiryStatus = source.ExpiryStatus, StockStatus = source.StockStatus,
                            CreatedAt = DateTimeOffset.UtcNow, UpdatedAt = DateTimeOffset.UtcNow
                        });
                        db.InventoryBalanceRecords.Add(new InventoryBalance { Id = Guid.NewGuid(), BatchId = redeliveryBatchId,
                            PhysicalQuantity = 1, AvailableQuantity = 1, UpdatedAt = DateTimeOffset.UtcNow });
                        label.BatchId = redeliveryBatchId;
                        await db.SaveChangesAsync();
                    });
                    var issuedRetryIds = new List<Guid>();
                    async Task IssueAndDeliver(ShipmentResult origin, string[] labels)
                    {
                        var redelivery = await Call<WarehouseWorkService, ShipmentResult>(s => s.IssueRedeliveryAsync(origin.Id,
                            new(origin.Version, labels), keeper, SystemRoles.WarehouseKeeper, default));
                        issuedRetryIds.Add(redelivery.Id);
                        Assert.Matches(@"^RG-\d{8}-\d{4,}$", redelivery.ShipmentCode);
                        Assert.Equal(origin.Id, redelivery.RetryOfShipmentId);
                        Assert.Equal(ShipmentStatuses.Issued, redelivery.Status);
                        var current = await Call<ShipmentService, ShipmentResult>(s => s.GetAsync(origin.Id, op, SystemRoles.Operator, default));
                        Assert.True(current.RedeliveryActive);
                        await Assert.ThrowsAsync<PickingOperationException>(() => Call<WarehouseWorkService, ShipmentResult>(s =>
                            s.IssueRedeliveryAsync(origin.Id, new(current.Version, labels), op, SystemRoles.Admin, default)));
                        var assignedAgain = await Call<ShipmentService, ShipmentResult>(s => s.AssignAsync(redelivery.Id,
                            new(driver, vehicle, redelivery.Version), SystemRoles.Operator, default, op));
                        var retryDispatch = await Call<ShipmentService, ShipmentResult>(s => s.DispatchAsync(redelivery.Id,
                            new(assignedAgain.Version), op, SystemRoles.Operator, default));
                        await Call<ShipmentService, ShipmentResult>(s => s.ConfirmReceiptAsync(redelivery.Id,
                            new(labels, [..retryDispatch.Lines.Select(line => new ConfirmShipmentReceiptLineData(line.OrderLineId, line.BatchId, line.Quantity, 0))],
                                retryDispatch.Version, null), $"redelivery-{redelivery.Id:N}", retailerUser, SystemRoles.Retailer, default));
                    }
                    await IssueAndDeliver(root, [firstCode]);
                    var outstanding = await Call<ShipmentService, ShipmentResult>(s => s.GetAsync(root.Id, op, SystemRoles.Operator, default));
                    Assert.Equal(ShipmentStatuses.Exception, outstanding.Status);
                    Assert.Equal(part.TotalQuantity - 1, outstanding.RedeliveryRemainingQuantity);
                    Assert.False(outstanding.RedeliveryActive);
                    await IssueAndDeliver(outstanding, remainingCodes.ToArray());
                    var completedRoot = await Call<ShipmentService, ShipmentResult>(s => s.GetAsync(root.Id, op, SystemRoles.Operator, default));
                    Assert.Equal(ShipmentStatuses.Received, completedRoot.Status);
                    Assert.Equal(root.TotalQuantity, completedRoot.ReceivedQuantity);
                    Assert.Equal(beforeRetry.AdjustedAmount, (await Call<PaymentService, PaymentResult>(s =>
                        s.GetByOrderAsync(orderId, op, SystemRoles.Operator, default))).AdjustedAmount);
                    await Db(async db => Assert.Equal(-part.TotalQuantity, await db.InventoryTransactionRecords
                        .Where(row => issuedRetryIds.Contains(row.SourceId)).SumAsync(row => row.PhysicalQuantityDelta)));
                    await SetClaimWindowDays(1);
                    var eligible = await Call<ComplaintService, IReadOnlyCollection<ComplaintTarget>>(s =>
                        s.ListTargetsAsync(retailerUser, orderId, default));
                    var redelivered = Assert.Single(eligible, row => row.ShipmentId == issuedRetryIds[0]);
                    Assert.Equal(firstCode, redelivered.LabelCode);
                    Assert.Equal(1, redelivered.ReceivedQuantity);
                    var otherRetry = eligible.Where(row => row.ShipmentId == issuedRetryIds[1]).ToArray();
                    Assert.NotEmpty(otherRetry);
                    Assert.All(otherRetry, row => Assert.Equal(redelivered.AllocationId, row.AllocationId));
                    decimal originalRate = 0;
                    await Db(async db =>
                    {
                        var original = await db.AllocationRecords.SingleAsync(row => row.Id == redelivered.AllocationId);
                        Assert.NotEqual(redeliveryBatchId, original.BatchId);
                        originalRate = original.NetAmount / original.AllocatedQuantity;
                        var oldIssues = await db.QrLabelEventRecords.Where(row => row.ReferenceCode == otherRetry[0].ShipmentCode &&
                            row.EventType == QrLabelEventTypes.Issued).ToArrayAsync();
                        Assert.All(oldIssues, row => Assert.NotNull(row.RedeliveryTraceJson));
                        foreach (var evt in oldIssues) evt.RedeliveryTraceJson = null;
                        await db.SaveChangesAsync();
                    });
                    Assert.Contains(await Call<ComplaintService, IReadOnlyCollection<ComplaintTarget>>(s =>
                        s.ListTargetsAsync(retailerUser, orderId, default)), row => row.ShipmentId == otherRetry[0].ShipmentId &&
                            row.AllocationId == redelivered.AllocationId);
                    var claimRequest = new CreateComplaintData(part.OrderCode, redelivered.Sku, redelivered.LabelCode, 0,
                        "Carton damaged on redelivery", null, redelivered.ShipmentId, AllocationId: redelivered.AllocationId,
                        IssueType: "Damaged", RequiresCollection: true, RequestId: Guid.NewGuid(),
                        CartonCodes: redelivered.CartonCodes.Count > 0 ? redelivered.CartonCodes.ToArray() : null);
                    await Assert.ThrowsAsync<ComplaintOperationException>(() => Call<ComplaintService, ReceiptDiscrepancy>(s =>
                        s.CreateAsync(retailerUser, claimRequest with { AllocationId = Guid.NewGuid() }, default)));
                    var redeliveryClaim = await Call<ComplaintService, ReceiptDiscrepancy>(s =>
                        s.CreateAsync(retailerUser, claimRequest, default));
                    await Assert.ThrowsAsync<ComplaintOperationException>(() => Call<ComplaintService, ReceiptDiscrepancy>(s =>
                        s.CreateAsync(retailerUser, claimRequest with { RequestId = Guid.NewGuid() }, default)));
                    var redeliveryResult = await Call<ComplaintService, ComplaintResult>(s =>
                        s.GetAsync(redeliveryClaim.Id, retailerUser, SystemRoles.Retailer, default));
                    Assert.Equal(firstCode, redeliveryResult.LabelCode);
                    Assert.Equal(Math.Round(originalRate, 2, MidpointRounding.AwayFromZero), redeliveryResult.FinalUnitPrice);
                    Assert.Equal(Math.Round(originalRate, 0, MidpointRounding.AwayFromZero), redeliveryResult.AdjustmentAmount);
                    var approval = await Call<ComplaintService, ComplaintResult>(s => s.ResolveAsync(redeliveryClaim.Id, op,
                        new("Confirmed damage at the shop", true, 1, ExpectedVersion: redeliveryResult.Version), default));
                    Assert.Equal(redeliveryResult.AdjustmentAmount, approval.AdjustmentAmount);
                    var pickup = await Call<WarehouseWorkService, WarehouseReturnResult>(s =>
                        s.OpenReturnAsync(new("Claim", redeliveryClaim.Id), op, SystemRoles.Operator, default));
                    var cartonForPickup = Assert.Single(pickup.Cartons);
                    Assert.Equal(firstCode, cartonForPickup.QrCode);
                    Assert.Equal(redeliveryBatchId, cartonForPickup.BatchId);
                    Assert.DoesNotContain(await Call<ComplaintService, IReadOnlyCollection<ComplaintTarget>>(s =>
                        s.ListTargetsAsync(retailerUser, orderId, default)), row => row.ShipmentId == redelivered.ShipmentId);
                    const string legacyGroupCode = "TEM-E2E-LEGACY-REDELIVERY";
                    await SeedLegacyGroupedReceipt(otherRetry[0].ShipmentId, legacyGroupCode);
                    var grouped = (await Call<ComplaintService, IReadOnlyCollection<ComplaintTarget>>(s =>
                        s.ListTargetsAsync(retailerUser, orderId, default))).Single(row => row.LabelCode == legacyGroupCode);
                    Assert.Equal(2, grouped.ReceivedQuantity);
                    var groupedClaim = await Call<ComplaintService, ReceiptDiscrepancy>(s => s.CreateAsync(retailerUser,
                        new(part.OrderCode, grouped.Sku, grouped.LabelCode, grouped.ExpectedQuantity - 1, "One carton is damaged",
                            null, grouped.ShipmentId, AllocationId: grouped.AllocationId, IssueType: "Damaged",
                            RequiresCollection: true, RequestId: Guid.NewGuid()), default));
                    await Call<ComplaintService, ComplaintResult>(s => s.ResolveAsync(groupedClaim.Id, op,
                        new("Approved one carton", true, 1, ExpectedVersion: groupedClaim.Version), default));
                    var groupedReturn = await Call<WarehouseWorkService, WarehouseReturnResult>(s =>
                        s.OpenReturnAsync(new("Claim", groupedClaim.Id), op, SystemRoles.Operator, default));
                    var groupedInspection = await Call<WarehouseWorkService, WarehouseReturnResult>(s =>
                        s.InspectReturnAsync(groupedReturn.Id, new(groupedReturn.Version, grouped.LabelCode,
                            "Accepted", null, null, Quantity: 1), op, SystemRoles.Admin, default));
                    var groupedPosted = await Call<WarehouseWorkService, WarehouseReturnResult>(s =>
                        s.PostReturnAsync(groupedReturn.Id, new(groupedInspection.Version, null), op, SystemRoles.Admin, default));
                    var newRetailerLabel = Assert.Single(groupedPosted.Cartons, row => !row.Posted);
                    var nextGroup = await Call<ComplaintService, IReadOnlyCollection<ComplaintTarget>>(s =>
                        s.ListTargetsAsync(retailerUser, orderId, default));
                    Assert.Contains(nextGroup, row => row.LabelCode == newRetailerLabel.QrCode &&
                        row.AllocationId == grouped.AllocationId && row.ReceivedQuantity == grouped.ReceivedQuantity - 1);
                    Assert.DoesNotContain(nextGroup, row => row.LabelCode == grouped.LabelCode);
                    await SetClaimWindowDays(0);
                    continue;
                }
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
                    await using (var correctionScope = provider.CreateAsyncScope())
                    {
                        var scopedServices = correctionScope.ServiceProvider;
                        var corrections = scopedServices.GetRequiredService<WarehouseWorkService>();
                        var store = scopedServices.GetRequiredService<IShipmentStore>();
                        var correction = await corrections.CorrectShipmentReceiptAsync(part.Id,
                            new(receipt.Version, "Điều chỉnh số thùng hỏng", "POD corrected", codes,
                                [new(lines[0].BatchId, 1)]), op, SystemRoles.Admin, store, default);
                        Assert.Equal(receipt.Receipt!.Id, correction.Receipt!.Id);
                        Assert.Equal(ShipmentStatuses.Exception, correction.Status);
                        Assert.Equal(1m, correction.Receipt.Lines.Sum(line => line.DamagedQuantity));
                        var restored = await corrections.CorrectShipmentReceiptAsync(part.Id,
                            new(correction.Version, "Kiểm lại bao bì", "POD rechecked", codes, []),
                            op, SystemRoles.Admin, store, default);
                        Assert.Equal(ShipmentStatuses.Received, restored.Status);
                    }
                    var targetPart = Assert.Single(await Call<ComplaintService, IReadOnlyCollection<ComplaintTarget>>(s => s.ListTargetsAsync(retailerUser, main.Id, default)));
                    earlyAllocation = targetPart.AllocationId;
                    var early = await Call<ComplaintService, ReceiptDiscrepancy>(s => s.CreateAsync(retailerUser,
                        new(main.OrderCode, targetPart.Sku, targetPart.LabelCode, 0, "Return received part before other deliveries", null,
                            targetPart.ShipmentId, AllocationId: targetPart.AllocationId, RequestType: "Return", AffectedQuantity: 1,
                            RequestId: Guid.NewGuid(), CartonCodes: [targetPart.LabelCode]), default));
                    var view = await Call<ComplaintService, ComplaintResult>(s => s.GetAsync(early.Id, op, SystemRoles.Admin, default));
                    var approved = await Call<ComplaintService, ComplaintResult>(s => s.ResolveAsync(early.Id, op, new("Approved", true, 1, ExpectedVersion: view.Version), default));
                    // This branch exercises migration compatibility for old pending approvals.
                    await Db(async db =>
                    {
                        var claim = await db.ReceiptDiscrepancyRecords.SingleAsync(row => row.Id == early.Id);
                        claim.WarehouseReceiptRequired = false;
                        (await db.ReceiptDiscrepancyItemRecords.SingleAsync(row => row.ReceiptDiscrepancyId == early.Id)).CartonCodes = null;
                        await db.SaveChangesAsync();
                    });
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
                var pending = await Call<ComplaintService, PendingComplaintHandling[]>(s => s.ListPendingHandlingAsync(default));
                await Call<ComplaintService, bool>(async s =>
                {
                    await s.ProcessPendingHandlingAsync(pending.Single(item => item.Id == earlyReturn.Id), default);
                    return true;
                });
                earlyReturn = await Call<ComplaintService, ComplaintResult>(s => s.GetAsync(earlyReturn.Id,op,SystemRoles.Admin,default));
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
        foreach (var requestType in new[] { "Return", "DamagedCollection", "Complaint" })
        foreach (var codes in new string[]?[] { null, [] })
        {
            var missingSelection = returnRequest with
            {
                RequestId = Guid.NewGuid(), RequestType = requestType, IssueType = "Damaged", CartonCodes = codes,
                ActualQuantity = requestType == "Complaint" ? returnTarget.ExpectedQuantity - 2 : 0
            };
            var error = await Assert.ThrowsAsync<ComplaintOperationException>(() =>
                Call<ComplaintService, ReceiptDiscrepancy>(s => s.CreateAsync(retailerUser, missingSelection, default)));
            Assert.Equal("validation_error", error.Code);
        }
        var originalReasons = await Call<ComplaintService, ComplaintReasonTree>(s => s.ReadReasonsAsync(default));
        var custom = new ComplaintReason("wrong-size", "Sai quy cách", "Return", "Return", true,
            [new("Replacement", "Đổi đúng quy cách")]);
        var published = await Call<ComplaintService, ComplaintReasonTree>(s => s.SaveReasonsAsync(
            originalReasons with { Reasons = [.. originalReasons.Reasons, custom] }, op, default));
        var customRequest = returnRequest with { IssueType = "Return", ReasonCode = custom.Code,
            RequestedHandling = "Replacement", ReasonVersion = published.Version };
        await Assert.ThrowsAsync<ComplaintOperationException>(() => Call<ComplaintService, ReceiptDiscrepancy>(s =>
            s.CreateAsync(retailerUser, customRequest with { RequestedHandling = "DebtOffset" }, default)));
        var createdReturn = await Call<ComplaintService, ReceiptDiscrepancy>(s => s.CreateAsync(retailerUser, customRequest, default));
        // Retiring a branch must preserve both the original preference and idempotent retries.
        await Call<ComplaintService, ComplaintReasonTree>(s => s.SaveReasonsAsync(
            originalReasons with { Version = published.Version }, op, default));
        var stale = await Assert.ThrowsAsync<ComplaintOperationException>(() => Call<ComplaintService, ReceiptDiscrepancy>(s =>
            s.CreateAsync(retailerUser, customRequest with { RequestId = Guid.NewGuid() }, default)));
        Assert.Equal("complaint_reasons_changed", stale.Code);
        var replayReturn = await Call<ComplaintService, ReceiptDiscrepancy>(s => s.CreateAsync(retailerUser, customRequest, default));
        Assert.Equal(createdReturn.Id, replayReturn.Id);
        var persistedReturn = await Call<ComplaintService, ComplaintResult>(s =>
            s.GetAsync(createdReturn.Id, retailerUser, SystemRoles.Retailer, default));
        Assert.Equal(returnTarget.ShipmentCode, persistedReturn.ShipmentCode);
        await Db(async db =>
        {
            var shipment = await db.ShipmentRecords.SingleAsync(x => x.Id == returnTarget.ShipmentId);
            var warehouse = await db.WarehouseRecords.SingleAsync(x => x.Id == shipment.WarehouseId);
            Assert.Equal(warehouse.Id, persistedReturn.ShipmentWarehouseId);
            Assert.Equal(warehouse.Code, persistedReturn.ShipmentWarehouseCode);
            Assert.Equal(warehouse.Name, persistedReturn.ShipmentWarehouseName);
        });
        Assert.Null(persistedReturn.ReturnWarehouseId);
        Assert.Null(persistedReturn.ReturnWarehouseCode);
        Assert.Null(persistedReturn.ReturnWarehouseName);
        Assert.Equal(custom.Code, persistedReturn.ReasonCode);
        Assert.Equal("Sai quy cách", persistedReturn.ReasonName);
        Assert.Equal("Đổi đúng quy cách", persistedReturn.RequestedHandlingName);
        Assert.Null(persistedReturn.ResolutionType);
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
            Assert.Null(legacy.ShipmentWarehouseId);
            Assert.Null(legacy.ShipmentWarehouseCode);
            Assert.Null(legacy.ShipmentWarehouseName);
            Assert.Empty(legacy.CartonCodes);
            Assert.NotEmpty(await store.ListTargetsAsync(retailerUser, main.Id, DateTimeOffset.UtcNow, default));
            await tx.RollbackAsync();
        }));
        await Assert.ThrowsAsync<ComplaintOperationException>(() => Call<ComplaintService, ReceiptDiscrepancy>(s =>
            s.CreateAsync(retailerUser, returnRequest with { RequestId = Guid.NewGuid() }, default)));
        await Assert.ThrowsAsync<ComplaintOperationException>(() => Call<ComplaintService, ReceiptDiscrepancy>(s =>
            s.CreateAsync(retailerUser, customRequest with { Note = "changed request" }, default)));

        // Staff can tell an unanswered evidence request from one the retailer has answered.
        async Task<DateTimeOffset?> SuppliedAt() => (await Call<ComplaintService, ComplaintResult>(s =>
            s.GetAsync(createdReturn.Id, op, SystemRoles.Admin, default))).EvidenceSuppliedAt;
        async Task<ComplaintEvidence> Upload()
        {
            var image = new ComplaintEvidence
            {
                Id = Guid.NewGuid(), ReceiptDiscrepancyId = createdReturn.Id, UploadedByUserId = retailerUser,
                FileName = "proof.jpg", ContentType = "image/jpeg", BlobKey = Guid.NewGuid().ToString("N"),
                UploadedAt = DateTimeOffset.UtcNow
            };
            await Db(db => new ComplaintStore(db).AddEvidenceAsync(image, default));
            return image;
        }
        await Upload();
        Assert.Null(await SuppliedAt());
        await Call<ComplaintService, ComplaintResult>(s => s.RequestEvidenceAsync(createdReturn.Id, op, "Need a clearer photo", default));
        Assert.Null(await SuppliedAt());
        await Upload();
        Assert.NotNull(await SuppliedAt());
        await Call<ComplaintService, ComplaintResult>(s => s.RequestEvidenceAsync(createdReturn.Id, op, "Need the label too", default));
        Assert.Null(await SuppliedAt());
        var answer = await Upload();
        Assert.NotNull(await SuppliedAt());
        await Db(db => new ComplaintStore(db).RemoveEvidenceAsync(createdReturn.Id, answer.Id, retailerUser, DateTimeOffset.UtcNow, default));
        Assert.Null(await SuppliedAt());
        var returnView = await Call<ComplaintService, ComplaintResult>(s => s.GetAsync(createdReturn.Id, retailerUser, SystemRoles.Retailer, default));
        Assert.Equal(OrderPaymentMethods.Credit, returnView.OrderPaymentMethod);
        var returnApproval = new ResolveComplaintData("Approved return", true, 2, "DebtOffset", returnView.Version);
        await Assert.ThrowsAsync<ComplaintOperationException>(() => Call<ComplaintService, ComplaintResult>(s =>
            s.ResolveAsync(createdReturn.Id, op, returnApproval with { SettlementMethod = "CashRefund" }, default)));
        var approvedReturn = await Call<ComplaintService, ComplaintResult>(s => s.ResolveAsync(createdReturn.Id, op, returnApproval, default));
        Assert.Equal("Replacement", approvedReturn.RequestedHandling);
        Assert.Equal("FinancialAdjustment", approvedReturn.ResolutionType);
        Assert.False(approvedReturn.FinancialAdjustmentApplied);
        Assert.Null(approvedReturn.RefundId);
        Assert.Equal(2, approvedReturn.Documents.Count);
        Assert.All(approvedReturn.Documents, d => Assert.Equal("Pending", d.Status));
        Assert.Equal(beforeReturn.AdjustedAmount, (await Call<PaymentService, PaymentResult>(s => s.GetByOrderAsync(main.Id,op,SystemRoles.Operator,default))).AdjustedAmount);
        await Assert.ThrowsAsync<ComplaintOperationException>(() => Call<ComplaintService, ComplaintResult>(s =>
            s.CompleteHandlingAsync(createdReturn.Id, op, new(approvedReturn.Version, 3, DateTimeOffset.UtcNow, "collected", "proof"), default)));
        var handling = new CompleteRequestHandlingData(approvedReturn.Version, 1, DateTimeOffset.UtcNow, "Collected one carton", "external-receipt-01");
        await Assert.ThrowsAsync<ComplaintOperationException>(() => Call<ComplaintService, ComplaintResult>(s =>
            s.CompleteHandlingAsync(createdReturn.Id, op, handling, default)));
        Task<WarehouseReturnResult> OpenSupplement(WarehouseReturnResult original) => Call<WarehouseWorkService, WarehouseReturnResult>(s =>
            s.OpenReturnSupplementAsync(original.Id, new(original.Version), op, SystemRoles.Admin, default));
        Task<WarehouseReturnResult> CloseCollection(WarehouseReturnResult receipt, string decision, string reason, string? evidence = null) =>
            Call<WarehouseWorkService, WarehouseReturnResult>(s => s.CloseReturnCollectionAsync(receipt.Id,
                new(receipt.Version, decision, reason, evidence), op, SystemRoles.Admin, default));
        async Task<WarehouseReturnResult> ReturnReceipt(Guid id) => Assert.Single(
            await Call<WarehouseWorkService, WarehouseReturnResult[]>(s => s.ListReturnsAsync(op, SystemRoles.Admin, default)), row => row.Id == id);
        var cartonReturn = await Call<WarehouseWorkService, WarehouseReturnResult>(s =>
            s.OpenReturnAsync(new("Claim", createdReturn.Id), op, SystemRoles.Operator, default));
        var returnWithWarehouse = await Call<ComplaintService, ComplaintResult>(s =>
            s.GetAsync(createdReturn.Id, retailerUser, SystemRoles.Retailer, default));
        Assert.Equal(cartonReturn.WarehouseId, returnWithWarehouse.ReturnWarehouseId);
        Assert.Equal(persistedReturn.ShipmentWarehouseCode, returnWithWarehouse.ReturnWarehouseCode);
        Assert.Equal(persistedReturn.ShipmentWarehouseName, returnWithWarehouse.ReturnWarehouseName);
        Assert.Equal(requestedCartons.Order(), cartonReturn.Cartons.Select(row => row.QrCode).Order());
        var unrelatedCode = returnTarget.CartonCodes.Except(requestedCartons).First();
        await Assert.ThrowsAsync<PickingOperationException>(() => Call<WarehouseWorkService, WarehouseReturnResult>(s =>
            s.InspectReturnAsync(cartonReturn.Id, new(cartonReturn.Version, unrelatedCode, "Accepted", null, null),
                op, SystemRoles.Admin, default)));
        // An open receipt saved before this fix must not bypass the carton selection either.
        WarehouseReturnCarton unrelatedCarton = null!;
        await Db(async db =>
        {
            var label = await db.BatchQrLabelRecords.SingleAsync(row => row.QrCode == unrelatedCode);
            unrelatedCarton = new(label.Id, label.BatchId, label.QrCode, label.Quantity);
            var receipt = await db.Set<WarehouseReturnReceipt>().SingleAsync(row => row.Id == cartonReturn.Id);
            receipt.CartonsJson = JsonSerializer.Serialize(cartonReturn.Cartons.Append(unrelatedCarton));
            await db.SaveChangesAsync();
        });
        await Assert.ThrowsAsync<PickingOperationException>(() => Call<WarehouseWorkService, WarehouseReturnResult>(s =>
            s.InspectReturnAsync(cartonReturn.Id, new(cartonReturn.Version, unrelatedCode, "Accepted", null, null),
                op, SystemRoles.Admin, default)));
        await Db(async db =>
        {
            var receipt = await db.Set<WarehouseReturnReceipt>().SingleAsync(row => row.Id == cartonReturn.Id);
            receipt.CartonsJson = JsonSerializer.Serialize(cartonReturn.Cartons.Append(
                unrelatedCarton with { Disposition = "Accepted", InspectedQuantity = 1 }));
            await db.SaveChangesAsync();
        });
        await Assert.ThrowsAsync<PickingOperationException>(() => Call<WarehouseWorkService, WarehouseReturnResult>(s =>
            s.PostReturnAsync(cartonReturn.Id, new(cartonReturn.Version, "Only one carton inspected"), op, SystemRoles.Admin, default)));
        await Db(async db =>
        {
            var receipt = await db.Set<WarehouseReturnReceipt>().SingleAsync(row => row.Id == cartonReturn.Id);
            receipt.CartonsJson = JsonSerializer.Serialize(cartonReturn.Cartons);
            Assert.Equal(QrLabelStatuses.Delivered, (await db.BatchQrLabelRecords.SingleAsync(row => row.QrCode == unrelatedCode)).Status);
            await db.SaveChangesAsync();
        });
        var quarantineInspection = await Call<WarehouseWorkService, WarehouseReturnResult>(s =>
            s.InspectReturnAsync(cartonReturn.Id, new(cartonReturn.Version, requestedCartons[0], "Quarantined", "Damaged packaging", "RETURN-QA"),
                op, SystemRoles.Admin, default));
        var partialCartonReturn = await Call<WarehouseWorkService, WarehouseReturnResult>(s =>
            s.PostReturnAsync(cartonReturn.Id, new(quarantineInspection.Version, "One carton still at retailer", DateTimeOffset.UtcNow.AddDays(1)),
                op, SystemRoles.Admin, default));
        // An older app may still send a pickup date; the receipt waits for a supplement instead of keeping it.
        Assert.Equal("AwaitingSupplement", partialCartonReturn.Status);
        Assert.Null(partialCartonReturn.CollectionRetryAt);
        Assert.Null(partialCartonReturn.PostedAt);
        Assert.NotNull(partialCartonReturn.FirstPostedAt);
        Assert.Equal(1m, partialCartonReturn.ReceivedQuantity);
        Assert.Equal(1m, partialCartonReturn.RemainingQuantity);
        Assert.Equal("One carton still at retailer", partialCartonReturn.DiscrepancyReason);
        await Assert.ThrowsAsync<PickingOperationException>(() => Call<WarehouseWorkService, WarehouseReturnResult>(s =>
            s.InspectReturnAsync(cartonReturn.Id, new(partialCartonReturn.Version, requestedCartons[1], "Accepted", null, null),
                op, SystemRoles.Admin, default)));
        var cartonSupplement = await OpenSupplement(partialCartonReturn);
        Assert.Equal(requestedCartons[1], Assert.Single(cartonSupplement.Cartons).QrCode);
        await Assert.ThrowsAsync<PickingOperationException>(() => Call<WarehouseWorkService, WarehouseReturnResult>(s =>
            s.InspectReturnAsync(cartonSupplement.Id, new(cartonSupplement.Version, requestedCartons[0], "Accepted", null, null),
                op, SystemRoles.Admin, default)));
        var acceptedInspection = await Call<WarehouseWorkService, WarehouseReturnResult>(s =>
            s.InspectReturnAsync(cartonSupplement.Id, new(cartonSupplement.Version, requestedCartons[1], "Accepted", null, null),
                op, SystemRoles.Admin, default));
        await Call<WarehouseWorkService, WarehouseReturnResult>(s =>
            s.PostReturnAsync(cartonSupplement.Id, new(acceptedInspection.Version, null), op, SystemRoles.Admin, default));
        await Call<WarehouseWorkService, WarehouseReturnResult>(s =>
            s.PostReturnAsync(cartonSupplement.Id, new(acceptedInspection.Version, null), op, SystemRoles.Admin, default));
        var postedCartonReturn = await ReturnReceipt(cartonReturn.Id);
        Assert.Equal("Posted", postedCartonReturn.Status);
        Assert.Equal(2m, postedCartonReturn.ReceivedQuantity);
        await Db(async db =>
        {
            Assert.False(await db.InventoryTransactionRecords.AnyAsync(row => row.SourceId == cartonReturn.Id));
            Assert.Equal(1m, await db.InventoryTransactionRecords.Where(row => row.SourceId == cartonSupplement.Id).SumAsync(row => row.PhysicalQuantityDelta));
            Assert.Equal("Quarantined", (await db.BatchQrLabelRecords.SingleAsync(row => row.QrCode == requestedCartons[0])).Status);
            Assert.Equal(QrLabelStatuses.Available, (await db.BatchQrLabelRecords.SingleAsync(row => row.QrCode == requestedCartons[1])).Status);
        });
        var currentReturn = await Call<ComplaintService, ComplaintResult>(s => s.GetAsync(createdReturn.Id, op, SystemRoles.Admin, default));
        handling = new(currentReturn.Version, 2, postedCartonReturn.PostedAt!.Value, "Warehouse received selected cartons", postedCartonReturn.Code);
        var completedReturns = await Task.WhenAll(Enumerable.Range(0,2).Select(_ => Call<ComplaintService, ComplaintResult>(s =>
            s.CompleteHandlingAsync(createdReturn.Id, op, handling, default))));
        var returned = completedReturns[0];
        Assert.Equal("Resolved", returned.Status);
        Assert.True(returned.FinancialAdjustmentApplied);
        Assert.Null(returned.RefundId);
        Assert.Equal(2 * returned.FinalUnitPrice, returned.DebtOffsetAmount);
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
        await Db(async db =>
        {
            var legacy = await db.ReceiptDiscrepancyRecords.SingleAsync(row => row.Id == collection.Id);
            legacy.WarehouseReceiptRequired = false;
            await db.SaveChangesAsync();
        });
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
        Assert.Matches(@"^KN-\d{8}-\d{4,}$", approvedClaim.Code);
        Assert.Equal(claim.Code, approvedClaim.Code);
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
        await Fulfill(late.Id, collect: false);
        Assert.True(individualCartonScanVerified, "Exercise individual carton scans, replay safety and duplicate rejection without splitting labels.");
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
        await Db(async db => await db.Database.CreateExecutionStrategy().ExecuteAsync(async () =>
        {
            await using var transaction = await db.Database.BeginTransactionAsync();
            var paymentBefore = await db.PaymentRecords.AsNoTracking().OrderBy(x => x.Id).Select(x => new {x.Id,x.AdjustedAmount,x.ConfirmedAmount,x.Version}).ToArrayAsync();
            var refundCount = await db.ManualRefundRecords.CountAsync();
            // The backfill recognizes the legacy complaint code in payment audit reasons.
            var legacyClaimCode = $"KN-{claim.Id.ToString("N")[..8].ToUpperInvariant()}";
            var currentClaimCode = approvedClaim.Code;
            var changedAudits = await db.AuditLogRecords
                .Where(x => x.EntityId == afterClaim.Id && x.Action == "ReceivableAdjusted" &&
                    x.Reason != null && x.Reason.Contains(currentClaimCode))
                .ExecuteUpdateAsync(update => update.SetProperty(x => x.Reason,
                    x => x.Reason!.Replace(currentClaimCode, legacyClaimCode)));
            Assert.Equal(1, changedAudits);
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                UPDATE "RECEIPT_DISCREPANCY" SET "Code"=NULL, "FinancialAdjustmentApplied"=FALSE,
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
            await transaction.RollbackAsync();
        }));
        await SetClaimWindowDays(1);
        async Task SetMainPaymentStatus(string status) => await Db(async db =>
        {
            var payment = await db.PaymentRecords.SingleAsync(row => row.SalesOrderId == main.Id);
            payment.Status = status;
            await db.SaveChangesAsync();
        });

        // Seed a complaint that could have been filed while the account was still unpaid.
        // The handling tests below exercise compatibility with such claims on already paid orders.
        async Task<ReceiptDiscrepancy> CreateLegacyClaim(CreateComplaintData request)
        {
            await SetMainPaymentStatus(PaymentStatuses.Unpaid);
            try
            {
                return await Call<ComplaintService, ReceiptDiscrepancy>(s => s.CreateAsync(retailerUser, request, default));
            }
            finally
            {
                await SetMainPaymentStatus(PaymentStatuses.Paid);
            }
        }

        const string exchangeCode = "TEM-E2E-EXCHANGE-RETURN";
        await SeedLegacyGroupedReceipt(returnTarget.ShipmentId, "TEM-E2E-LEGACY-EXCHANGE");
        await Db(async db =>
        {
            var receipt = await db.ReceiptConfirmationRecords.SingleAsync(row => row.ShipmentId == returnTarget.ShipmentId);
            var grouped = await (from link in db.ReceiptConfirmationQrLabelRecords
                join label in db.BatchQrLabelRecords on link.BatchQrLabelId equals label.Id
                where link.ReceiptConfirmationId == receipt.Id && label.Quantity > 1 && label.Status == QrLabelStatuses.Delivered
                select label).FirstAsync();
            var now = DateTimeOffset.UtcNow;
            var split = QrLabelSplit.Create(grouped, 1, exchangeCode, "TEM-E2E-EXCHANGE-REMAINDER",
                QrLabelStatuses.Delivered, now, QrLabelStatuses.Delivered);
            db.BatchQrLabelRecords.AddRange(split.Taken, split.Replacement);
            foreach (var label in new[] { split.Taken, split.Replacement })
            {
                db.ReceiptConfirmationQrLabelRecords.Add(new ReceiptConfirmationQrLabel { Id = Guid.NewGuid(),
                    ReceiptConfirmationId = receipt.Id, BatchQrLabelId = label.Id, ScannedAt = now });
                db.QrLabelEventRecords.Add(new QrLabelEvent { Id = Guid.NewGuid(), BatchQrLabelId = label.Id,
                    WarehouseId = label.CurrentWarehouseId, PerformedByUserId = retailerUser,
                    OperationKey = $"exchange-fixture:{label.QrCode}", EventType = QrLabelEventTypes.RetailerReceived,
                    FromStatus = QrLabelStatuses.Delivered, ToStatus = QrLabelStatuses.Delivered,
                    Quantity = label.Quantity, ReferenceCode = main.OrderCode, OccurredAt = now });
            }
            await db.SaveChangesAsync();
        });
        var replace = await CreateLegacyClaim(
            new(main.OrderCode, returnTarget.Sku, exchangeCode, 0,
                "Đổi một carton đã nhận", null, returnTarget.ShipmentId, AllocationId: returnTarget.AllocationId,
                RequestType: "Return", AffectedQuantity: 1, RequiresCollection: true,
                RequestId: Guid.NewGuid(), CartonCodes: [exchangeCode]));
        var replacement = await Call<ComplaintService, ComplaintResult>(s => s.ResolveAsync(replace.Id, op,
            new("Đồng ý đổi carton", true, 1, ExpectedVersion: replace.Version, ResolutionType: "Replacement"), default));
        Assert.Equal("Approved", replacement.ReplacementStatus);
        Assert.Equal(0, replacement.AdjustmentAmount);
        Assert.DoesNotContain(await Call<WarehouseWorkService, ReplacementIssueCandidate[]>(s =>
            s.ListReplacementIssuesAsync(op, SystemRoles.Admin, default)), row => row.ClaimId == replace.Id);
        var exchangeReturn = await Call<WarehouseWorkService, WarehouseReturnResult>(s =>
            s.OpenReturnAsync(new("Claim", replace.Id), op, SystemRoles.Operator, default));
        Assert.Equal(exchangeCode, Assert.Single(exchangeReturn.Cartons).QrCode);
        var exchangeInspection = await Call<WarehouseWorkService, WarehouseReturnResult>(s =>
            s.InspectReturnAsync(exchangeReturn.Id, new(exchangeReturn.Version, exchangeCode, "Quarantined", "Packaging damaged", "EXCHANGE-QA"),
                op, SystemRoles.Admin, default));
        await Call<WarehouseWorkService, WarehouseReturnResult>(s =>
            s.PostReturnAsync(exchangeReturn.Id, new(exchangeInspection.Version, null), op, SystemRoles.Admin, default));
        await Call<ComplaintService, bool>(async s =>
        {
            var work = await s.ListPendingHandlingAsync(default);
            await s.ProcessPendingHandlingAsync(work.Single(item => item.Id == replace.Id), default);
            return true;
        });
        replacement = await Call<ComplaintService, ComplaintResult>(s => s.GetAsync(replace.Id, op, SystemRoles.Admin, default));
        Assert.True(replacement.PhysicalHandlingCompleted);
        Assert.Equal(1m, replacement.HandledQuantity);
        Assert.Contains(await Call<WarehouseWorkService, ReplacementIssueCandidate[]>(s =>
            s.ListReplacementIssuesAsync(op, SystemRoles.Admin, default)), row => row.ClaimId == replace.Id && row.OutstandingQuantity == 1);
        var paymentBeforeReplacement = await Call<PaymentService, PaymentResult>(s => s.GetByOrderAsync(main.Id, op, SystemRoles.Operator, default));
        const string replacementCode = "TEM-E2E-REPLACEMENT";
        const string lostCode = "TEM-E2E-REPLACEMENT-LOST";
        Guid replacementDriver = default, replacementVehicle = default;
        await Db(async db =>
        {
            var part = await db.ShipmentRecords.SingleAsync(row => row.Id == returnTarget.ShipmentId);
            var batch = await db.BatchRecords.FirstAsync(row => row.WarehouseId == part.WarehouseId && row.ProductId == product &&
                row.ExpirationDate > DateOnly.FromDateTime(DateTime.UtcNow));
            var balance = await db.InventoryBalanceRecords.SingleAsync(row => row.BatchId == batch.Id);
            balance.PhysicalQuantity += 2;
            balance.AvailableQuantity += 2;
            batch.Quantity += 2;
            foreach (var code in new[] { replacementCode, lostCode })
                db.BatchQrLabelRecords.Add(new BatchQrLabel { Id = Guid.NewGuid(), BatchId = batch.Id, CurrentWarehouseId = batch.WarehouseId,
                    QrCode = code, Quantity = 1, Status = QrLabelStatuses.Available, GeneratedAt = DateTimeOffset.UtcNow, UpdatedAt = DateTimeOffset.UtcNow });
            replacementDriver = (await db.DriverRecords.FirstAsync(row => row.WarehouseId == batch.WarehouseId && row.IsActive)).Id;
            replacementVehicle = (await db.VehicleRecords.FirstAsync(row => row.WarehouseId == batch.WarehouseId && row.IsActive)).Id;
            await db.SaveChangesAsync();
        });
        async Task<ShipmentResult> PickReplacement(Guid claimId, int version, string code)
        {
            var waiting = Assert.Single(await Call<WarehouseWorkService, ReplacementIssueCandidate[]>(s =>
                s.ListReplacementIssuesAsync(op, SystemRoles.Admin, default)), row => row.ClaimId == claimId);
            Assert.Empty(waiting.PickedCartons);
            await Assert.ThrowsAsync<PickingOperationException>(() =>
                Call<WarehouseWorkService, ShipmentResult>(s => s.IssueReplacementAsync(claimId,
                    new(version, [code]), op, SystemRoles.Admin, default)));
            var saved = await Call<WarehouseWorkService, ReplacementPickingResult>(s => s.SaveReplacementPickingAsync(claimId,
                new(waiting.PickingVersion, [code]), op, SystemRoles.Admin, default));
            Assert.Equal(code, Assert.Single(saved.PickedCartons).QrCode);
            Assert.True(saved.PickingVersion > waiting.PickingVersion);
            var resumed = Assert.Single(await Call<WarehouseWorkService, ReplacementIssueCandidate[]>(s =>
                s.ListReplacementIssuesAsync(op, SystemRoles.Admin, default)), row => row.ClaimId == claimId);
            Assert.Equal(saved.PickingVersion, resumed.PickingVersion);
            Assert.Equal(code, Assert.Single(resumed.PickedCartons).QrCode);
            await Assert.ThrowsAsync<PickingOperationException>(() =>
                Call<WarehouseWorkService, ReplacementPickingResult>(s => s.SaveReplacementPickingAsync(claimId,
                    new(waiting.PickingVersion, []), op, SystemRoles.Admin, default)));
            return await Call<WarehouseWorkService, ShipmentResult>(s => s.IssueReplacementAsync(claimId,
                new(version, [code]), op, SystemRoles.Admin, default));
        }
        async Task<ShipmentResult> DispatchReplacement(int version, string code)
        {
            var issued = await PickReplacement(replace.Id, version, code);
            Assert.Matches(@"^RPL-\d{8}-\d{4,}$", issued.ShipmentCode);
            var assigned = await Call<ShipmentService, ShipmentResult>(s => s.AssignAsync(issued.Id,
                new(replacementDriver, replacementVehicle, issued.Version), SystemRoles.Operator, default, op));
            return await Call<ShipmentService, ShipmentResult>(s => s.DispatchAsync(issued.Id, new(assigned.Version), op, SystemRoles.Operator, default));
        }
        var firstReplacement = await DispatchReplacement(replacement.Version, lostCode);
        var missing = await Call<ShipmentService, ShipmentResult>(s => s.RecordDeliveryOutcomeAsync(firstReplacement.Id,
            new(Guid.NewGuid(), firstReplacement.Version, "Carton missing", "Replacement POD", [], [], [lostCode], false),
            op, SystemRoles.Operator, default));
        Assert.Contains(replacementVehicle, (await Call<ShipmentService, BusyTransportResult>(s =>
            s.GetBusyTransportAsync(SystemRoles.Operator, default, op))).VehicleIds);
        var report = await Call<WarehouseWorkService, WarehouseReturnResult>(s => s.ReportDeliveryLossAsync(firstReplacement.Id,
            new(missing.Version, "Missing carton confirmed by driver", "Replacement POD"), op, SystemRoles.Operator, default));
        Assert.Equal("Pending", report.Status);
        Assert.Equal(lostCode, Assert.Single(report.Cartons).QrCode);
        var proof = (await Call<ShipmentService, ShipmentResult>(s =>
            s.GetAsync(firstReplacement.Id, op, SystemRoles.Admin, default))).LossReport;
        Assert.NotNull(proof);
        Assert.Equal("Replacement POD", proof.Evidence);
        Assert.Equal(lostCode, Assert.Single(proof.QrCodes));
        await Assert.ThrowsAsync<PickingOperationException>(() => Call<WarehouseWorkService, WarehouseReturnResult>(s =>
            s.ConfirmDeliveryLossAsync(report.Id, new(report.Version, true), op, SystemRoles.Operator, default)));
        var postedReturn = await Call<WarehouseWorkService, WarehouseReturnResult>(s =>
            s.ConfirmDeliveryLossAsync(report.Id, new(report.Version, true), op, SystemRoles.Admin, default));
        Assert.DoesNotContain(replacementVehicle, (await Call<ShipmentService, BusyTransportResult>(s =>
            s.GetBusyTransportAsync(SystemRoles.Operator, default, op))).VehicleIds);
        Assert.Equal(0, postedReturn.ReceivedQuantity);
        await Db(async db => Assert.False(await db.InventoryTransactionRecords.AnyAsync(row => row.SourceId == postedReturn.Id)));
        await using (var retryScope = provider.CreateAsyncScope())
        {
            var sp = retryScope.ServiceProvider;
            await sp.GetRequiredService<WarehouseWorkService>().CloseUndeliveredReturnAsync(postedReturn.Id,
                new(postedReturn.Version, "Reopen replacement after return"), op, SystemRoles.Operator,
                sp.GetRequiredService<PaymentService>(), sp.GetRequiredService<IPaymentPlanService>(), sp.GetRequiredService<RefundService>(), default);
        }
        var reopened = await Call<ComplaintService, ComplaintResult>(s => s.GetAsync(replace.Id, retailerUser, SystemRoles.Retailer, default));
        Assert.Equal("Approved", reopened.ReplacementStatus);
        var nextReplacement = await DispatchReplacement(reopened.Version, replacementCode);
        var replacementLine = Assert.Single(nextReplacement.Lines);
        await Call<ShipmentService, ShipmentResult>(s => s.ConfirmReceiptAsync(nextReplacement.Id,
            new([replacementCode], [new(replacementLine.OrderLineId, replacementLine.BatchId, 1, 0)], nextReplacement.Version, null),
            "receipt-replacement-e2e", retailerUser, SystemRoles.Retailer, default));
        var completedReplacement = await Call<ComplaintService, ComplaintResult>(s => s.GetAsync(replace.Id, retailerUser, SystemRoles.Retailer, default));
        Assert.Equal("Resolved", completedReplacement.Status);
        Assert.Equal("Received", completedReplacement.ReplacementStatus);
        Assert.Equal(paymentBeforeReplacement.AdjustedAmount,
            (await Call<PaymentService, PaymentResult>(s => s.GetByOrderAsync(main.Id, op, SystemRoles.Operator, default))).AdjustedAmount);

        const string returnedCartonCode = "TEM-E2E-PAID-RETURN";
        await Db(async db =>
        {
            var part = await db.ShipmentRecords.SingleAsync(row => row.Id == returnTarget.ShipmentId);
            var receipt = await db.ReceiptConfirmationRecords.SingleAsync(row => row.ShipmentId == part.Id);
            var receiptLine = await db.ReceiptConfirmationItemRecords.SingleAsync(row => row.ReceiptConfirmationId == receipt.Id);
            var carton = new BatchQrLabel { Id = Guid.NewGuid(), BatchId = receiptLine.BatchId, CurrentWarehouseId = part.WarehouseId,
                QrCode = returnedCartonCode, Quantity = 3, Status = QrLabelStatuses.Delivered, GeneratedAt = DateTimeOffset.UtcNow, UpdatedAt = DateTimeOffset.UtcNow };
            db.BatchQrLabelRecords.Add(carton);
            db.ReceiptConfirmationQrLabelRecords.Add(new ReceiptConfirmationQrLabel { Id = Guid.NewGuid(),
                ReceiptConfirmationId = receipt.Id, BatchQrLabelId = carton.Id, ScannedAt = DateTimeOffset.UtcNow });
            db.QrLabelEventRecords.Add(new QrLabelEvent { Id = Guid.NewGuid(), BatchQrLabelId = carton.Id, WarehouseId = part.WarehouseId,
                PerformedByUserId = retailerUser, OperationKey = returnedCartonCode, EventType = QrLabelEventTypes.RetailerReceived,
                FromStatus = QrLabelStatuses.InTransit, ToStatus = QrLabelStatuses.Delivered, Quantity = 3,
                ReferenceCode = main.OrderCode, OccurredAt = DateTimeOffset.UtcNow });
            await db.SaveChangesAsync();
        });
        var creditReturn = await CreateLegacyClaim(
            returnRequest with { LabelCode = returnedCartonCode, CartonCodes = null, RequestId = Guid.NewGuid(), AffectedQuantity = 2 });
        await Call<ComplaintService, ComplaintResult>(s => s.ResolveAsync(creditReturn.Id, op,
            new("Đồng ý thu hồi hai thùng", true, 2, ExpectedVersion: creditReturn.Version), default));
        var toReceive = await Call<WarehouseWorkService, WarehouseReturnResult>(s => s.OpenReturnAsync(new("Claim", creditReturn.Id),
            op, SystemRoles.Operator, default));
        var collectionStorage = new CollectionPhotoStorage();
        var collectionImages = new ImageUploadService(collectionStorage);
        await using var collectionPhotoStream = new MemoryStream([0xff, 0xd8, 0xff, 0xe0, 0x00, 0x00]);
        var collectionPhoto = new ImageUpload(collectionPhotoStream, "pickup.jpg", "image/jpeg", collectionPhotoStream.Length);
        Task<WarehouseReturnResult> CollectPhoto(int version, string role) =>
            Call<WarehouseWorkService, WarehouseReturnResult>(s => s.CollectReturnWithPhotoAsync(
                toReceive.Id, version, op, role, collectionPhoto, collectionImages, default));
        Task<string?> CollectionPhotoKey() => Call<WarehouseWorkService, string?>(s =>
            s.GetReturnCollectionPhotoAsync(toReceive.Id, op, SystemRoles.Operator, default));
        async Task<WarehouseReturnResult> ReplacePhoto(int version, string role)
        {
            await using var stream = new MemoryStream([0xff, 0xd8, 0xff, 0xe0, 0x00, 0x00]);
            var image = new ImageUpload(stream, "replacement.jpg", "image/jpeg", stream.Length);
            return await Call<WarehouseWorkService, WarehouseReturnResult>(s => s.CollectReturnWithPhotoAsync(
                toReceive.Id, version, op, role, image, collectionImages, default, replacePhoto: true));
        }
        await Assert.ThrowsAsync<ImageStorageException>(() => CollectPhoto(toReceive.Version, SystemRoles.Operator));
        Assert.Null(await CollectionPhotoKey());
        await Db(async db => Assert.Equal("Open", (await db.Set<WarehouseReturnReceipt>().SingleAsync(row => row.Id == toReceive.Id)).Status));
        collectionStorage.IsConfigured = true;
        await Assert.ThrowsAsync<PickingOperationException>(() => ReplacePhoto(toReceive.Version, SystemRoles.Operator));
        await Assert.ThrowsAsync<PickingOperationException>(() => CollectPhoto(toReceive.Version, SystemRoles.WarehouseKeeper));
        await Assert.ThrowsAsync<PickingOperationException>(() => CollectPhoto(toReceive.Version + 1, SystemRoles.Operator));
        Assert.Equal(0, collectionStorage.UploadCount);

        var pickedUp = await CollectPhoto(toReceive.Version, SystemRoles.Operator);
        Assert.Equal("Collected", pickedUp.Status);
        Assert.Equal(CollectionPhotoStorage.Key, await CollectionPhotoKey());
        Assert.Equal(pickedUp.Version, (await CollectPhoto(toReceive.Version, SystemRoles.Operator)).Version);
        Assert.Equal(1, collectionStorage.UploadCount);
        await Assert.ThrowsAsync<PickingOperationException>(() => ReplacePhoto(pickedUp.Version, SystemRoles.WarehouseKeeper));
        await Assert.ThrowsAsync<PickingOperationException>(() => ReplacePhoto(toReceive.Version, SystemRoles.Operator));
        collectionStorage.IsConfigured = false;
        await Assert.ThrowsAsync<ImageStorageException>(() => ReplacePhoto(pickedUp.Version, SystemRoles.Operator));
        Assert.Equal(CollectionPhotoStorage.Key, await CollectionPhotoKey());
        collectionStorage.IsConfigured = true;
        var updatedPhoto = await ReplacePhoto(pickedUp.Version, SystemRoles.Operator);
        Assert.Equal(pickedUp.Version + 1, updatedPhoto.Version);
        Assert.Equal(pickedUp.Status, updatedPhoto.Status);
        Assert.Equal(pickedUp.ReceivedQuantity, updatedPhoto.ReceivedQuantity);
        Assert.Equal(collectionStorage.LastKey, await CollectionPhotoKey());
        Assert.Equal(2, collectionStorage.UploadCount);
        await Db(async db =>
        {
            var history = await db.AuditLogRecords.AsNoTracking()
                .Where(row => row.EntityId == toReceive.Id &&
                    (row.Action == "Collected" || row.Action == "CollectionPhotoUpdated"))
                .ToArrayAsync();
            Assert.Equal(2, history.Length);
            Assert.Contains(CollectionPhotoStorage.Key, Assert.Single(history, row => row.Action == "Collected").NewValues!);
        });
        await Assert.ThrowsAsync<PickingOperationException>(() => ReplacePhoto(pickedUp.Version, SystemRoles.Operator));
        Assert.Equal(updatedPhoto.Version, (await CollectPhoto(toReceive.Version, SystemRoles.Operator)).Version);
        var isolated = await Call<WarehouseWorkService, WarehouseReturnResult>(s => s.InspectReturnAsync(toReceive.Id,
            new(updatedPhoto.Version, returnedCartonCode, "Quarantined", "Bao bì hỏng", "KHU-CACH-LY", Quantity: 1), op, SystemRoles.Admin, default));
        var incompleteReturn = await Call<WarehouseWorkService, WarehouseReturnResult>(s => s.PostReturnAsync(toReceive.Id,
            new(isolated.Version, "Only one arrived", DateTimeOffset.UtcNow.AddDays(1)), op, SystemRoles.Admin, default));
        Assert.Equal("AwaitingSupplement", incompleteReturn.Status);
        Assert.Equal(1, incompleteReturn.ReceivedQuantity);
        var remainder = Assert.Single(incompleteReturn.Cartons, row => row.SourceQrCode == returnedCartonCode && !row.Posted);
        Assert.Equal(2, remainder.Quantity);
        var quarantineCode = Assert.Single(incompleteReturn.Cartons, row => row.Posted).QrCode;
        var fromClaim = await Call<ComplaintService, ComplaintResult>(s => s.GetAsync(creditReturn.Id, retailerUser, SystemRoles.Retailer, default));
        Assert.Contains(remainder.QrCode, fromClaim.ReturnRemainingQrCodes);
        // The worker must not settle the request while part of it is still outstanding.
        Assert.DoesNotContain(await Call<ComplaintService, PendingComplaintHandling[]>(s => s.ListPendingHandlingAsync(default)),
            item => item.Id == creditReturn.Id);
        var laterPickup = await OpenSupplement(incompleteReturn);
        var secondPickup = await Call<WarehouseWorkService, WarehouseReturnResult>(s => s.InspectReturnAsync(laterPickup.Id,
            new(laterPickup.Version, remainder.QrCode, "Accepted", null, null, Quantity: 1), op, SystemRoles.Admin, default));
        await Call<WarehouseWorkService, WarehouseReturnResult>(s => s.PostReturnAsync(laterPickup.Id,
            new(secondPickup.Version, null), op, SystemRoles.Admin, default));
        var confirmedReturn = await ReturnReceipt(toReceive.Id);
        Assert.Equal("Posted", confirmedReturn.Status);
        Assert.Equal(2, confirmedReturn.ReceivedQuantity);
        await Assert.ThrowsAsync<PickingOperationException>(() => ReplacePhoto(confirmedReturn.Version, SystemRoles.Operator));
        Assert.Equal(2, collectionStorage.UploadCount);
        await Call<WarehouseWorkService, WarehouseReturnResult>(s => s.PostReturnAsync(laterPickup.Id,
            new(secondPickup.Version, null), op, SystemRoles.Admin, default));
        await Db(async db => Assert.Equal(1m, await db.InventoryTransactionRecords
            .Where(row => row.SourceId == toReceive.Id || row.SourceId == laterPickup.Id).SumAsync(row => row.PhysicalQuantityDelta)));
        var work = await Call<ComplaintService, PendingComplaintHandling[]>(s => s.ListPendingHandlingAsync(default));
        await Call<ComplaintService, bool>(async s =>
        {
            await s.ProcessPendingHandlingAsync(work.Single(item => item.Id == creditReturn.Id), default);
            return true;
        });
        var paidReturnResult = await Call<ComplaintService, ComplaintResult>(s => s.GetAsync(creditReturn.Id, retailerUser, SystemRoles.Retailer, default));
        Assert.Equal("Resolved", paidReturnResult.Status);
        Assert.Equal(2, paidReturnResult.HandledQuantity);
        Assert.Equal(0, paidReturnResult.DebtOffsetAmount);
        Assert.Equal(2 * paidReturnResult.FinalUnitPrice, paidReturnResult.RefundAmount);
        Assert.Equal(RefundStatuses.PendingRefund, paidReturnResult.RefundStatus);
        var disposed = await Call<WarehouseWorkService, WarehouseReturnResult>(s => s.DisposeReturnAsync(confirmedReturn.Id,
            new(confirmedReturn.Version, quarantineCode, "Kiểm lại đạt", ReleaseToStock: true), op, SystemRoles.Admin, default));
        Assert.Contains(disposed.Cartons, row => row.QrCode == quarantineCode && row.Disposition == "Released");
        await Call<WarehouseWorkService, WarehouseReturnResult>(s => s.DisposeReturnAsync(confirmedReturn.Id,
            new(confirmedReturn.Version, quarantineCode, "Kiểm lại đạt", ReleaseToStock: true), op, SystemRoles.Admin, default));
        await Db(async db =>
        {
            Assert.Equal(1m, await db.InventoryTransactionRecords.Where(row => row.SourceId == toReceive.Id).SumAsync(row => row.PhysicalQuantityDelta));
            Assert.Equal(QrLabelStatuses.Available, await db.BatchQrLabelRecords.Where(row => row.QrCode == quarantineCode).Select(row => row.Status).SingleAsync());
        });

        async Task<(ComplaintResult Claim, WarehouseReturnResult Receipt)> ZeroExchange(string code)
        {
            await Db(async db =>
            {
                var receipt = await db.ReceiptConfirmationRecords.SingleAsync(row => row.ShipmentId == returnTarget.ShipmentId);
                var line = await db.ReceiptConfirmationItemRecords.SingleAsync(row => row.ReceiptConfirmationId == receipt.Id);
                var part = await db.ShipmentRecords.SingleAsync(row => row.Id == receipt.ShipmentId);
                var id = Guid.NewGuid();
                db.BatchQrLabelRecords.Add(new BatchQrLabel { Id = id, BatchId = line.BatchId, CurrentWarehouseId = part.WarehouseId,
                    QrCode = code, Quantity = 1, Status = QrLabelStatuses.Delivered, GeneratedAt = DateTimeOffset.UtcNow, UpdatedAt = DateTimeOffset.UtcNow });
                db.ReceiptConfirmationQrLabelRecords.Add(new ReceiptConfirmationQrLabel { Id = Guid.NewGuid(),
                    ReceiptConfirmationId = receipt.Id, BatchQrLabelId = id, ScannedAt = DateTimeOffset.UtcNow });
                await db.SaveChangesAsync();
            });
            var claim = await CreateLegacyClaim(
                returnRequest with { LabelCode = code, CartonCodes = [code], RequestId = Guid.NewGuid(), AffectedQuantity = 1 });
            var approval = await Call<ComplaintService, ComplaintResult>(s => s.ResolveAsync(claim.Id, op,
                new("Approved exchange", true, 1, ExpectedVersion: claim.Version, ResolutionType: "Replacement"), default));
            var receipt = await Call<WarehouseWorkService, WarehouseReturnResult>(s => s.OpenReturnAsync(new("Claim", claim.Id),
                op, SystemRoles.Operator, default));
            var posted = await Call<WarehouseWorkService, WarehouseReturnResult>(s => s.PostReturnAsync(receipt.Id,
                new(receipt.Version, "Could not collect"), op, SystemRoles.Admin, default));
            Assert.Equal(("AwaitingSupplement", 0m), (posted.Status, posted.ReceivedQuantity));
            // Receipts posted before collections could be closed ended here, and still use the old decisions.
            await Db(async db =>
            {
                var saved = await db.Set<WarehouseReturnReceipt>().SingleAsync(row => row.Id == posted.Id);
                saved.Status = "Posted";
                saved.PostedAt = DateTimeOffset.UtcNow;
                saved.PostedByUserId = op;
                await db.SaveChangesAsync();
            });
            return (approval, await ReturnReceipt(posted.Id));
        }

        var zero = await ZeroExchange("TEM-E2E-ZERO-CLOSE");
        var retryAt = DateTimeOffset.UtcNow.AddDays(1).ToOffset(TimeSpan.FromHours(7));
        await Assert.ThrowsAsync<PickingOperationException>(() => Call<WarehouseWorkService, WarehouseReturnResult>(s =>
            s.ResolveZeroCollectionAsync(zero.Receipt.Id, new(zero.Receipt.Version, "Close", "Retailer declined", null, null),
                op, SystemRoles.Operator, default)));
        var retryCollection = await Call<WarehouseWorkService, WarehouseReturnResult>(s => s.ResolveZeroCollectionAsync(zero.Receipt.Id,
            new(zero.Receipt.Version, "Retry", "Retailer requested another pickup", null, retryAt), op, SystemRoles.Operator, default));
        Assert.Equal("Open", retryCollection.Status);
        var reopenedZero = await Call<ComplaintService, ComplaintResult>(s => s.GetAsync(zero.Claim.Id, op, SystemRoles.Admin, default));
        Assert.NotNull(reopenedZero.CollectionRetryAt);
        Assert.Equal(retryAt.ToUnixTimeSeconds(), reopenedZero.CollectionRetryAt!.Value.ToUnixTimeSeconds());
        Assert.False(reopenedZero.PhysicalHandlingCompleted);
        var rechecked = await Call<WarehouseWorkService, WarehouseReturnResult>(s => s.PostReturnAsync(zero.Receipt.Id,
            new(retryCollection.Version, "No goods at second attempt"), op, SystemRoles.Admin, default));
        await CloseCollection(rechecked, "ReceivedQuantity", "Retailer declined further collection");
        var closedZero = await Call<ComplaintService, ComplaintResult>(s => s.GetAsync(zero.Claim.Id, op, SystemRoles.Admin, default));
        Assert.Equal("Resolved", closedZero.Status);
        Assert.Equal("Cancelled", closedZero.ReplacementStatus);
        Assert.Equal(0m, closedZero.HandledQuantity);
        Assert.Equal(0m, closedZero.WarehouseReturnReceivedQuantity);

        var waived = await ZeroExchange("TEM-E2E-ZERO-WAIVE");
        await Assert.ThrowsAsync<PickingOperationException>(() => Call<WarehouseWorkService, WarehouseReturnResult>(s =>
            s.ResolveZeroCollectionAsync(waived.Receipt.Id, new(waived.Receipt.Version, "Waive", "Damaged goods documented", null, null),
                op, SystemRoles.Admin, default)));
        await Call<WarehouseWorkService, WarehouseReturnResult>(s => s.ResolveZeroCollectionAsync(waived.Receipt.Id,
            new(waived.Receipt.Version, "Waive", "Damaged goods documented", "POD waiver", null), op, SystemRoles.Admin, default));
        var waivedClaim = await Call<ComplaintService, ComplaintResult>(s => s.GetAsync(waived.Claim.Id, op, SystemRoles.Admin, default));
        Assert.True(waivedClaim.ZeroCollectionWaived);
        Assert.Equal(0m, waivedClaim.HandledQuantity);
        Assert.Equal(0m, waivedClaim.WarehouseReturnReceivedQuantity);
        Assert.Contains(await Call<WarehouseWorkService, ReplacementIssueCandidate[]>(s =>
            s.ListReplacementIssuesAsync(op, SystemRoles.Admin, default)), row => row.ClaimId == waivedClaim.Id && row.OutstandingQuantity == 1);
        var waivedStock = "TEM-E2E-ZERO-WAIVED-STOCK";
        var nextWaivedStock = "TEM-E2E-ZERO-WAIVED-STOCK-NEXT";
        await Db(async db =>
        {
            var reference = await db.BatchQrLabelRecords.SingleAsync(row => row.QrCode == replacementCode);
            var batch = await db.BatchRecords.SingleAsync(row => row.Id == reference.BatchId);
            var balance = await db.InventoryBalanceRecords.SingleAsync(row => row.BatchId == batch.Id);
            balance.PhysicalQuantity += 2;
            balance.AvailableQuantity += 2;
            batch.Quantity += 2;
            foreach (var code in new[] { waivedStock, nextWaivedStock })
                db.BatchQrLabelRecords.Add(new BatchQrLabel { Id = Guid.NewGuid(), BatchId = batch.Id, CurrentWarehouseId = batch.WarehouseId,
                    QrCode = code, Quantity = 1, Status = QrLabelStatuses.Available, GeneratedAt = DateTimeOffset.UtcNow, UpdatedAt = DateTimeOffset.UtcNow });
            var partialClaim = await db.ReceiptDiscrepancyRecords.SingleAsync(row => row.Id == waived.Claim.Id);
            partialClaim.RequestedQuantity = 2;
            partialClaim.ApprovedQuantity = 2;
            await db.SaveChangesAsync();
        });
        var waivedIssue = await PickReplacement(waivedClaim.Id, waivedClaim.Version, waivedStock);
        Assert.Equal(1m, waivedIssue.TotalQuantity);
        async Task ReceiveWaived(ShipmentResult issued, string code)
        {
            var assigned = await Call<ShipmentService, ShipmentResult>(s => s.AssignAsync(issued.Id,
                new(replacementDriver, replacementVehicle, issued.Version), SystemRoles.Operator, default, op));
            var dispatch = await Call<ShipmentService, ShipmentResult>(s =>
                s.DispatchAsync(issued.Id, new(assigned.Version), op, SystemRoles.Operator, default));
            var line = Assert.Single(dispatch.Lines);
            await Call<ShipmentService, ShipmentResult>(s => s.ConfirmReceiptAsync(dispatch.Id,
                new([code], [new(line.OrderLineId, line.BatchId, 1, 0)], dispatch.Version, null),
                $"partial-replacement-{issued.Id:N}", retailerUser, SystemRoles.Retailer, default));
        }
        await ReceiveWaived(waivedIssue, waivedStock);
        var partialReplacement = Assert.Single(await Call<WarehouseWorkService, ReplacementIssueCandidate[]>(s =>
            s.ListReplacementIssuesAsync(op, SystemRoles.Admin, default)), row => row.ClaimId == waived.Claim.Id);
        Assert.Equal(1m, partialReplacement.OutstandingQuantity);
        var nextWaivedIssue = await PickReplacement(waived.Claim.Id, partialReplacement.Version, nextWaivedStock);
        await ReceiveWaived(nextWaivedIssue, nextWaivedStock);
        var completedWaiver = await Call<ComplaintService, ComplaintResult>(s => s.GetAsync(waived.Claim.Id, retailerUser, SystemRoles.Retailer, default));
        Assert.Equal("Resolved", completedWaiver.Status);
        await Db(async db => Assert.False(await db.InventoryTransactionRecords.AnyAsync(row => row.SourceId == waived.Receipt.Id)));

        // Four approved cartons under one label arrive as 2 + 1 + 1.
        const string splitCode = "TEM-E2E-SUPPLEMENT-4";
        await Db(async db =>
        {
            var receipt = await db.ReceiptConfirmationRecords.SingleAsync(row => row.ShipmentId == returnTarget.ShipmentId);
            var line = await db.ReceiptConfirmationItemRecords.SingleAsync(row => row.ReceiptConfirmationId == receipt.Id);
            var part = await db.ShipmentRecords.SingleAsync(row => row.Id == receipt.ShipmentId);
            var label = new BatchQrLabel { Id = Guid.NewGuid(), BatchId = line.BatchId, CurrentWarehouseId = part.WarehouseId, QrCode = splitCode,
                Quantity = 4, Status = QrLabelStatuses.Delivered, GeneratedAt = DateTimeOffset.UtcNow, UpdatedAt = DateTimeOffset.UtcNow };
            db.BatchQrLabelRecords.Add(label);
            db.ReceiptConfirmationQrLabelRecords.Add(new ReceiptConfirmationQrLabel { Id = Guid.NewGuid(),
                ReceiptConfirmationId = receipt.Id, BatchQrLabelId = label.Id, ScannedAt = DateTimeOffset.UtcNow });
            db.QrLabelEventRecords.Add(new QrLabelEvent { Id = Guid.NewGuid(), BatchQrLabelId = label.Id, WarehouseId = part.WarehouseId,
                PerformedByUserId = retailerUser, OperationKey = splitCode, EventType = QrLabelEventTypes.RetailerReceived,
                FromStatus = QrLabelStatuses.InTransit, ToStatus = QrLabelStatuses.Delivered, Quantity = 4,
                ReferenceCode = main.OrderCode, OccurredAt = DateTimeOffset.UtcNow });
            await db.SaveChangesAsync();
        });
        var splitClaim = await CreateLegacyClaim(
            returnRequest with { LabelCode = splitCode, CartonCodes = null, RequestId = Guid.NewGuid(), AffectedQuantity = 1 });
        await Call<ComplaintService, ComplaintResult>(s => s.ResolveAsync(splitClaim.Id, op,
            new("Approved exchange", true, 1, ExpectedVersion: splitClaim.Version, ResolutionType: "Replacement"), default));
        await Db(async db =>
        {
            var claim = await db.ReceiptDiscrepancyRecords.SingleAsync(row => row.Id == splitClaim.Id);
            claim.RequestedQuantity = 4;
            claim.ApprovedQuantity = 4;
            foreach (var document in await db.ReturnHandlingDocumentRecords.Where(row => row.ReceiptDiscrepancyId == claim.Id).ToArrayAsync())
                document.ApprovedQuantity = 4;
            await db.SaveChangesAsync();
        });
        Task<WarehouseReturnResult> InspectPart(WarehouseReturnResult receipt, decimal quantity, string disposition = "Accepted") =>
            Call<WarehouseWorkService, WarehouseReturnResult>(s => s.InspectReturnAsync(receipt.Id, new(receipt.Version,
                Assert.Single(receipt.Cartons, row => !row.Posted && (row.QrCode == splitCode || row.SourceQrCode != null)).QrCode, disposition,
                disposition == "Accepted" ? null : "Bao bì hỏng", disposition == "Accepted" ? null : "KHU-CACH-LY", quantity),
                op, SystemRoles.Admin, default));
        Task<WarehouseReturnResult> PostPart(WarehouseReturnResult receipt, string? reason) =>
            Call<WarehouseWorkService, WarehouseReturnResult>(s =>
                s.PostReturnAsync(receipt.Id, new(receipt.Version, reason), op, SystemRoles.Admin, default));
        async Task<bool> SettlementPending() => (await Call<ComplaintService, PendingComplaintHandling[]>(s =>
            s.ListPendingHandlingAsync(default))).Any(row => row.Id == splitClaim.Id);

        var splitReturn = await Call<WarehouseWorkService, WarehouseReturnResult>(s =>
            s.OpenReturnAsync(new("Claim", splitClaim.Id), op, SystemRoles.Operator, default));
        await Assert.ThrowsAsync<PickingOperationException>(() => OpenSupplement(splitReturn));
        var firstPart = await PostPart(await InspectPart(splitReturn, 2, "Quarantined"), "Only one arrived");
        Assert.Equal("AwaitingSupplement", firstPart.Status);
        Assert.False(await SettlementPending());
        // Repeating a request whose response was lost returns the same result.
        Assert.Equal(firstPart.Version, (await PostPart(firstPart, "Only one arrived")).Version);

        // Two people opening at the same time end up with one open document.
        var attempts = await Task.WhenAll(Enumerable.Range(0, 2).Select(async _ =>
        {
            try { return await OpenSupplement(firstPart); }
            catch (PickingOperationException) { return null; }
        }));
        var second = Assert.Single(attempts.OfType<WarehouseReturnResult>().DistinctBy(row => row.Id));
        Assert.Equal(second.Id, (await OpenSupplement(firstPart)).Id);
        Assert.Equal("ClaimSupplement", second.SourceKind);
        Assert.Equal(new WarehouseReturnOrigin(splitReturn.Id, splitReturn.Code, splitClaim.Id, 1), second.Original);
        Assert.Equal(2m, second.ExpectedQuantity);
        await Assert.ThrowsAsync<PickingOperationException>(() => PostPart(second, "Only one arrived"));

        // Quarantined goods of the first receipt can be resolved while a supplement is open.
        var quarantined = Assert.Single(firstPart.Cartons, row => row.Posted);
        var waiting = await ReturnReceipt(splitReturn.Id);
        await Call<WarehouseWorkService, WarehouseReturnResult>(s => s.DisposeReturnAsync(waiting.Id,
            new(waiting.Version, quarantined.QrCode, "Kiểm lại đạt", ReleaseToStock: true), op, SystemRoles.Admin, default));

        var inspectedSecond = await InspectPart(second, 1);
        await Assert.ThrowsAsync<PickingOperationException>(() => PostPart(inspectedSecond, null));
        var postedSecond = await PostPart(inspectedSecond, "One carton still at retailer");
        Assert.Equal("Posted", postedSecond.Status);
        Assert.Equal(1m, postedSecond.ReceivedQuantity);
        waiting = await ReturnReceipt(splitReturn.Id);
        Assert.Equal(("AwaitingSupplement", 3m, 1m), (waiting.Status, waiting.ReceivedQuantity, waiting.RemainingQuantity));
        Assert.Equal("One carton still at retailer", Assert.Single(waiting.Supplements).DiscrepancyReason);
        Assert.False(await SettlementPending());

        var third = await OpenSupplement(waiting);
        Assert.Equal(2, third.Original!.Number);
        var inspectedThird = await InspectPart(third, 1);
        await Task.WhenAll(Enumerable.Range(0, 2).Select(async _ =>
        {
            try { await PostPart(inspectedThird, null); }
            catch (PickingOperationException) { }
        }));
        var fullReturn = await ReturnReceipt(splitReturn.Id);
        Assert.Equal(("Posted", 4m, 0m), (fullReturn.Status, fullReturn.ReceivedQuantity, fullReturn.RemainingQuantity));
        Assert.True(fullReturn.FirstPostedAt < fullReturn.PostedAt);
        Assert.Equal([1, 2], fullReturn.Supplements.Select(row => row.Number));
        Assert.DoesNotContain(fullReturn.Cartons, row => !row.Posted && row.SourceQrCode != null);
        await Assert.ThrowsAsync<PickingOperationException>(() => OpenSupplement(fullReturn));
        await Db(async db =>
        {
            var receipts = new[] { splitReturn.Id, second.Id, third.Id };
            Assert.Equal(4m, await db.InventoryTransactionRecords.Where(row => receipts.Contains(row.SourceId)).SumAsync(row => row.PhysicalQuantityDelta));
        });
        var splitWork = Assert.Single(await Call<ComplaintService, PendingComplaintHandling[]>(s => s.ListPendingHandlingAsync(default)),
            row => row.Id == splitClaim.Id);
        await Call<ComplaintService, bool>(async s => { await s.ProcessPendingHandlingAsync(splitWork, default); return true; });
        Assert.Equal(4m, (await Call<ComplaintService, ComplaintResult>(s =>
            s.GetAsync(splitClaim.Id, op, SystemRoles.Admin, default))).HandledQuantity);
        Assert.Contains(await Call<WarehouseWorkService, ReplacementIssueCandidate[]>(s =>
            s.ListReplacementIssuesAsync(op, SystemRoles.Admin, default)), row => row.ClaimId == splitClaim.Id && row.OutstandingQuantity == 4);
        Assert.False(await SettlementPending());

        // Requests that never become complete are ended by an administrator.
        async Task<(ComplaintResult Claim, WarehouseReturnResult Receipt)> ShortReturn(string code, decimal approved, decimal received,
            string? resolution)
        {
            await Db(async db =>
            {
                var receipt = await db.ReceiptConfirmationRecords.SingleAsync(row => row.ShipmentId == returnTarget.ShipmentId);
                var line = await db.ReceiptConfirmationItemRecords.SingleAsync(row => row.ReceiptConfirmationId == receipt.Id);
                var part = await db.ShipmentRecords.SingleAsync(row => row.Id == receipt.ShipmentId);
                var label = new BatchQrLabel { Id = Guid.NewGuid(), BatchId = line.BatchId, CurrentWarehouseId = part.WarehouseId, QrCode = code,
                    Quantity = approved, Status = QrLabelStatuses.Delivered, GeneratedAt = DateTimeOffset.UtcNow, UpdatedAt = DateTimeOffset.UtcNow };
                db.BatchQrLabelRecords.Add(label);
                db.ReceiptConfirmationQrLabelRecords.Add(new ReceiptConfirmationQrLabel { Id = Guid.NewGuid(),
                    ReceiptConfirmationId = receipt.Id, BatchQrLabelId = label.Id, ScannedAt = DateTimeOffset.UtcNow });
                db.QrLabelEventRecords.Add(new QrLabelEvent { Id = Guid.NewGuid(), BatchQrLabelId = label.Id, WarehouseId = part.WarehouseId,
                    PerformedByUserId = retailerUser, OperationKey = code, EventType = QrLabelEventTypes.RetailerReceived,
                    FromStatus = QrLabelStatuses.InTransit, ToStatus = QrLabelStatuses.Delivered, Quantity = approved,
                    ReferenceCode = main.OrderCode, OccurredAt = DateTimeOffset.UtcNow });
                await db.SaveChangesAsync();
            });
            var claim = await CreateLegacyClaim(
                returnRequest with { LabelCode = code, CartonCodes = null, RequestId = Guid.NewGuid(), AffectedQuantity = 1 });
            await Call<ComplaintService, ComplaintResult>(s => s.ResolveAsync(claim.Id, op,
                resolution is null ? new("Approved return", true, 1, ExpectedVersion: claim.Version)
                    : new("Approved exchange", true, 1, ExpectedVersion: claim.Version, ResolutionType: resolution), default));
            await Db(async db =>
            {
                var saved = await db.ReceiptDiscrepancyRecords.SingleAsync(row => row.Id == claim.Id);
                saved.RequestedQuantity = approved;
                saved.ApprovedQuantity = approved;
                foreach (var document in await db.ReturnHandlingDocumentRecords.Where(row => row.ReceiptDiscrepancyId == claim.Id).ToArrayAsync())
                    document.ApprovedQuantity = approved;
                await db.SaveChangesAsync();
            });
            var opened = await Call<WarehouseWorkService, WarehouseReturnResult>(s =>
                s.OpenReturnAsync(new("Claim", claim.Id), op, SystemRoles.Operator, default));
            if (received > 0)
                opened = await Call<WarehouseWorkService, WarehouseReturnResult>(s => s.InspectReturnAsync(opened.Id,
                    new(opened.Version, code, "Accepted", null, null, Quantity: received), op, SystemRoles.Admin, default));
            var posted = await PostPart(opened, "Only one arrived");
            Assert.Equal("AwaitingSupplement", posted.Status);
            return (await Claim(claim.Id), posted);
        }
        Task<ComplaintResult> Claim(Guid id) =>
            Call<ComplaintService, ComplaintResult>(s => s.GetAsync(id, op, SystemRoles.Admin, default));
        async Task<ComplaintResult> Settle(Guid claimId)
        {
            var pending = Assert.Single(await Call<ComplaintService, PendingComplaintHandling[]>(s => s.ListPendingHandlingAsync(default)),
                row => row.Id == claimId);
            await Call<ComplaintService, bool>(async s => { await s.ProcessPendingHandlingAsync(pending, default); return true; });
            return await Claim(claimId);
        }
        async Task<decimal> ToReplace(Guid claimId) => (await Call<WarehouseWorkService, ReplacementIssueCandidate[]>(s =>
            s.ListReplacementIssuesAsync(op, SystemRoles.Admin, default))).Where(row => row.ClaimId == claimId).Sum(row => row.OutstandingQuantity);
        async Task<decimal> Restocked(WarehouseReturnResult receipt)
        {
            decimal total = 0;
            await Db(async db => total = await db.InventoryTransactionRecords.Where(row => row.SourceId == receipt.Id)
                .SumAsync(row => row.PhysicalQuantityDelta));
            return total;
        }

        // The fixture order is small: free the claimed cartons again once a scenario has been checked.
        Task Release(Guid claimId) => Db(async db =>
        {
            (await db.ReceiptDiscrepancyRecords.SingleAsync(row => row.Id == claimId)).Status = "Cancelled";
            await db.SaveChangesAsync();
        });
        await Release(splitClaim.Id);

        // Exchange everything although two of four came back; an unposted scan blocks closing.
        var fullExchange = await ShortReturn("TEM-E2E-CLOSE-FULL", 4, 2, "Replacement");
        await Assert.ThrowsAsync<PickingOperationException>(() => Call<WarehouseWorkService, WarehouseReturnResult>(s =>
            s.CloseReturnCollectionAsync(fullExchange.Receipt.Id, new(fullExchange.Receipt.Version, "ApprovedQuantity", "Lost"),
                op, SystemRoles.WarehouseKeeper, default)));
        await Assert.ThrowsAsync<PickingOperationException>(() => CloseCollection(fullExchange.Receipt, "ApprovedQuantity", " "));
        await Assert.ThrowsAsync<PickingOperationException>(() => CloseCollection(fullExchange.Receipt, "Other", "Lost"));
        var extra = await OpenSupplement(fullExchange.Receipt);
        var remainingCode = Assert.Single(extra.Cartons, row => row.SourceQrCode == "TEM-E2E-CLOSE-FULL").QrCode;
        var scanned = await Call<WarehouseWorkService, WarehouseReturnResult>(s => s.InspectReturnAsync(extra.Id,
            new(extra.Version, remainingCode, "Accepted", null, null, Quantity: 1), op, SystemRoles.Admin, default));
        var waitingExchange = await ReturnReceipt(fullExchange.Receipt.Id);
        await Assert.ThrowsAsync<PickingOperationException>(() => CloseCollection(waitingExchange, "ApprovedQuantity", "Lost"));
        await PostPart(scanned, "Only one arrived");
        // An empty draft is dropped when the collection is closed.
        var emptyDraft = await OpenSupplement(await ReturnReceipt(fullExchange.Receipt.Id));
        waitingExchange = await ReturnReceipt(fullExchange.Receipt.Id);
        await Assert.ThrowsAsync<PickingOperationException>(() => CloseCollection(fullExchange.Receipt, "ApprovedQuantity", "Lost"));
        var closures = await Task.WhenAll(Enumerable.Range(0, 2).Select(async _ =>
        {
            try { return await CloseCollection(waitingExchange, "ApprovedQuantity", "Lost"); }
            catch (PickingOperationException) { return null; }
        }));
        Assert.NotEmpty(closures.OfType<WarehouseReturnResult>());
        var closedExchange = await CloseCollection(waitingExchange, "ApprovedQuantity", "Lost");
        Assert.Equal(("Posted", 3m, 1m), (closedExchange.Status, closedExchange.ReceivedQuantity, closedExchange.RemainingQuantity));
        Assert.Equal(("ApprovedQuantity", "Lost"), (closedExchange.Closure!.Decision, closedExchange.Closure.Reason));
        Assert.Equal(1, Assert.Single(closedExchange.Supplements).Number);
        await Assert.ThrowsAsync<PickingOperationException>(() => CloseCollection(closedExchange, "ReceivedQuantity", "Changed my mind"));
        await Assert.ThrowsAsync<PickingOperationException>(() => OpenSupplement(closedExchange));
        await Db(async db =>
        {
            Assert.False(await db.Set<WarehouseReturnReceipt>().AnyAsync(row => row.Id == emptyDraft.Id));
            Assert.Equal(1, await db.AuditLogRecords.CountAsync(row => row.EntityId == closedExchange.Id && row.Action == "CollectionClosed"));
        });
        Assert.Equal(3m, (await Settle(fullExchange.Claim.Id)).HandledQuantity);
        Assert.Equal(4m, await ToReplace(fullExchange.Claim.Id));
        Assert.Equal(3m, await Restocked(closedExchange) + await Restocked(extra));
        await Release(fullExchange.Claim.Id);

        var reducedExchange = await ShortReturn("TEM-E2E-CLOSE-REDUCED", 4, 2, "Replacement");
        await CloseCollection(reducedExchange.Receipt, "ReceivedQuantity", "Retailer keeps the rest");
        await Settle(reducedExchange.Claim.Id);
        Assert.Equal(2m, await ToReplace(reducedExchange.Claim.Id));
        await Release(reducedExchange.Claim.Id);

        // Nothing came back: exchanging anyway needs evidence.
        var emptyExchange = await ShortReturn("TEM-E2E-CLOSE-EMPTY", 2, 0, "Replacement");
        await Assert.ThrowsAsync<PickingOperationException>(() => CloseCollection(emptyExchange.Receipt, "ApprovedQuantity", "Damaged on site"));
        await CloseCollection(emptyExchange.Receipt, "ApprovedQuantity", "Damaged on site", "Biên bản tại cửa hàng");
        Assert.Equal(0m, (await Settle(emptyExchange.Claim.Id)).HandledQuantity);
        Assert.Equal(2m, await ToReplace(emptyExchange.Claim.Id));
        await Release(emptyExchange.Claim.Id);

        // Credits follow the chosen cause, and stock only ever counts what arrived.
        var keptCredit = await ShortReturn("TEM-E2E-CLOSE-KEPT", 2, 1, null);
        await CloseCollection(keptCredit.Receipt, "ReceivedQuantity", "Retailer keeps the rest");
        var keptResult = await Settle(keptCredit.Claim.Id);
        Assert.Equal(("Resolved", 1m, keptResult.FinalUnitPrice), (keptResult.Status, keptResult.HandledQuantity, keptResult.AdjustmentAmount));
        var lostCredit = await ShortReturn("TEM-E2E-CLOSE-LOST", 2, 1, null);
        await Assert.ThrowsAsync<PickingOperationException>(() => CloseCollection(lostCredit.Receipt, "ApprovedQuantity", "Lost in transit"));
        await CloseCollection(lostCredit.Receipt, "ApprovedQuantity", "Lost in transit", "Biên bản bàn giao");
        var lostResult = await Settle(lostCredit.Claim.Id);
        Assert.Equal(("Resolved", 1m, 2 * lostResult.FinalUnitPrice), (lostResult.Status, lostResult.HandledQuantity, lostResult.AdjustmentAmount));
        Assert.Equal(lostResult.AdjustmentAmount, lostResult.DebtOffsetAmount + lostResult.RefundAmount);
        Assert.Equal(1m, await Restocked(lostCredit.Receipt));
        Assert.DoesNotContain(await Call<ComplaintService, PendingComplaintHandling[]>(s => s.ListPendingHandlingAsync(default)),
            row => row.Id == lostCredit.Claim.Id);

        var mixedId = Guid.NewGuid();
        var onVehicleCode = $"MIX-RETURN-{mixedId:N}";
        var missingCode = $"MIX-MISSING-{mixedId:N}";
        await Db(async db =>
        {
            var now = DateTimeOffset.UtcNow;
            var source = await db.BatchQrLabelRecords.SingleAsync(row => row.QrCode == replacementCode);
            var onVehicle = new BatchQrLabel { Id = Guid.NewGuid(), BatchId = source.BatchId,
                CurrentWarehouseId = source.CurrentWarehouseId, QrCode = onVehicleCode, Quantity = 1,
                Status = QrLabelStatuses.InTransit, GeneratedAt = now, UpdatedAt = now };
            var lost = new BatchQrLabel { Id = Guid.NewGuid(), BatchId = source.BatchId,
                CurrentWarehouseId = source.CurrentWarehouseId, QrCode = missingCode, Quantity = 1,
                Status = QrLabelStatuses.Missing, GeneratedAt = now, UpdatedAt = now };
            db.BatchQrLabelRecords.AddRange(onVehicle, lost);
            db.ShipmentRecords.Add(new Shipment
            {
                Id = mixedId, SalesOrderId = main.Id, WarehouseId = source.CurrentWarehouseId,
                ReplacementCaseId = waivedIssue.ReplacementCaseId, ShipmentCode = $"MIX-{mixedId:N}",
                Status = ShipmentStatuses.Exception, TotalQuantity = 2, DispatchedAt = now,
                DriverId = replacementDriver, VehicleId = replacementVehicle, CreatedAt = now, UpdatedAt = now,
                DeliveryOutcomeJson = System.Text.Json.JsonSerializer.Serialize(new
                {
                    Attempts = new[] { new { Cartons = new[]
                    {
                        new { LabelId = onVehicle.Id, onVehicle.BatchId, onVehicle.QrCode, onVehicle.Quantity, Disposition = "OnVehicle" },
                        new { LabelId = lost.Id, lost.BatchId, lost.QrCode, lost.Quantity, Disposition = "Missing" }
                    }}}
                })
            });
            await db.SaveChangesAsync();
        });
        var mixedReturn = await Call<WarehouseWorkService, WarehouseReturnResult>(s =>
            s.OpenReturnAsync(new("Delivery", mixedId), op, SystemRoles.Operator, default));
        var mixedLoss = await Call<WarehouseWorkService, WarehouseReturnResult>(s =>
            s.ReportDeliveryLossAsync(mixedId, new(1, "Tìm không thấy một thùng", "POD mixed"), op, SystemRoles.Operator, default));
        Assert.Equal(onVehicleCode, Assert.Single(mixedReturn.Cartons).QrCode);
        Assert.Equal(missingCode, Assert.Single(mixedLoss.Cartons).QrCode);
        await Assert.ThrowsAsync<PickingOperationException>(() => Call<WarehouseWorkService, WarehouseReturnResult>(s =>
            s.ConfirmDeliveryLossAsync(mixedLoss.Id, new(mixedLoss.Version, true), op, SystemRoles.Admin, default)));
        var inspectedMixed = await Call<WarehouseWorkService, WarehouseReturnResult>(s =>
            s.InspectReturnAsync(mixedReturn.Id, new(mixedReturn.Version, onVehicleCode, "Accepted", null, null), op, SystemRoles.Admin, default));
        var postedMixed = await Call<WarehouseWorkService, WarehouseReturnResult>(s =>
            s.PostReturnAsync(mixedReturn.Id, new(inspectedMixed.Version, null), op, SystemRoles.Admin, default));
        Assert.Equal(1, postedMixed.ReceivedQuantity);
        Assert.Contains(replacementVehicle, (await Call<ShipmentService, BusyTransportResult>(s =>
            s.GetBusyTransportAsync(SystemRoles.Operator, default, op))).VehicleIds);
        await Call<WarehouseWorkService, WarehouseReturnResult>(s =>
            s.ConfirmDeliveryLossAsync(mixedLoss.Id, new(mixedLoss.Version, true), op, SystemRoles.Admin, default));
        Assert.DoesNotContain(replacementVehicle, (await Call<ShipmentService, BusyTransportResult>(s =>
            s.GetBusyTransportAsync(SystemRoles.Operator, default, op))).VehicleIds);
        await Db(async db =>
        {
            Assert.Equal(1m, await db.InventoryTransactionRecords.Where(row => row.SourceId == mixedReturn.Id).SumAsync(row => row.PhysicalQuantityDelta));
            Assert.False(await db.InventoryTransactionRecords.AnyAsync(row => row.SourceId == mixedLoss.Id));
        });

    }
}
