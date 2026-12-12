using FSCM.Application.Features.DeliveryWaves;
using Microsoft.Extensions.DependencyInjection.Extensions;
using System.Text.Json;
using FSCM.Application;
using FSCM.Application.Features.Inventory;
using FSCM.Application.Features.InventoryLocks;
using FSCM.Application.Features.Orders;
using FSCM.Application.Features.Payments;
using FSCM.Application.Features.Quotes;
using FSCM.Application.Features.Reports;
using FSCM.Application.Features.Shipments;
using FSCM.Application.Features.Refunds;
using FSCM.Persistence.WarehouseWork;
using FSCM.Domain.Authorization;
using FSCM.Domain.Entities;
using FSCM.Infrastructure;
using FSCM.IntegrationTests.Fixtures;
using FSCM.Persistence;
using FSCM.Persistence.DbContexts;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;

namespace FSCM.IntegrationTests.Persistence;

public sealed class LockedAllocationRecoveryPostgresTests
{
    [PostgresWorkflowFact]
    public async Task Locked_allocations_preserve_price_caps_reduce_debt_refund_surplus_and_cancel_unfillable_orders()
    {
        var connection = new NpgsqlConnectionStringBuilder(Environment.GetEnvironmentVariable("FSCM_TEST_POSTGRES"));
        Assert.Contains(connection.Host, new[] { "127.0.0.1", "localhost" });
        Assert.Matches("^fscm_e2e_[a-z0-9_]+$", connection.Database!);
        connection.Database += "_locked_" + Guid.NewGuid().ToString("N")[..8];
        var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["ConnectionStrings:DefaultConnection"] = connection.ConnectionString,
            ["TestFixtures:DefaultPassword"] = "Local-E2e-Only!2049",
            ["Jwt:Secret"] = new string('l', 64), ["Jwt:Issuer"] = "FSCM.API", ["Jwt:Audience"] = "FSCM.Clients"
        }).Build();
        var services = new ServiceCollection().AddLogging().AddSingleton<IConfiguration>(config);
        services.AddApplicationServices().AddPersistenceServices(config).AddInfrastructureServices(config);
        // This fixture verifies persisted legacy single-delivery execution; demand orchestration has its own PostgreSQL suite.
        services.RemoveAll<IDeliveryPlanCapture>();
        services.AddSingleton<IPayOsGateway, LocalPayOsGateway>();
        services.AddScoped<WorkflowDatabaseFixture>();
        await using var provider = services.BuildServiceProvider();
        await using var scope = provider.CreateAsyncScope();
        var sp = scope.ServiceProvider;
        await sp.GetRequiredService<WorkflowDatabaseFixture>().SeedAsync();
        var db = sp.GetRequiredService<AppDbContext>();
        var users = await db.UserAccountRecords.ToDictionaryAsync(row => row.Email, row => row.Id);
        var admin = users["admin@fscm.local"];
        var retailerUser = users["retailer@fscm.local"];
        var retailer = await db.RetailerRecords.SingleAsync(row => row.Code == "10004127");
        retailer.CreditLimit = 100_000_000;
        var product = await db.ProductRecords.SingleAsync(row => row.Sku == "SKU001");
        var template = await db.BatchRecords.FirstAsync(row => row.ProductId == product.Id);
        var warehouseId = template.WarehouseId;
        var today = DateOnly.FromDateTime(DateTimeOffset.UtcNow.ToOffset(TimeSpan.FromHours(7)).DateTime);
        var now = DateTimeOffset.UtcNow;
        foreach (var oldTable in await db.ShelfLifeDiscountTableRecords.ToArrayAsync())
        { oldTable.IsActive = false; oldTable.EffectiveTo = now.AddDays(-1); }
        var table = new ShelfLifeDiscountTable { Id = Guid.NewGuid(), Version = 999,
            EffectiveFrom = now.AddHours(-1), IsActive = true, CreatedByUserId = admin, CreatedAt = now, UpdatedAt = now };
        var tier = new ShelfLifeDiscountTier { Id = Guid.NewGuid(), ShelfLifeDiscountTableId = table.Id,
            Scope = "Sku", ProductId = product.Id, MinRemainingPercent = 0, MaxRemainingPercent = 100,
            DiscountType = "FixedPerUnit", DiscountValue = 0, CreatedAt = now };
        db.AddRange(table, tier);
        await db.SaveChangesAsync();

        // Literal expectations: old unit 50,000; market unit 100,000 / 50,000 / 40,000.
        var cases = new[]
        {
            (Method: "Prepaid", Discount: 0m, Collected: 100_000m, Expected: 100_000m, Refund: 0m, Supply: 8m, Locked: 2m),
            (Method: "Credit", Discount: 0m, Collected: 0m, Expected: 100_000m, Refund: 0m, Supply: 8m, Locked: 2m),
            (Method: "Prepaid", Discount: 50_000m, Collected: 100_000m, Expected: 100_000m, Refund: 0m, Supply: 8m, Locked: 2m),
            (Method: "Prepaid", Discount: 60_000m, Collected: 100_000m, Expected: 80_000m, Refund: 20_000m, Supply: 8m, Locked: 2m),
            (Method: "Credit", Discount: 60_000m, Collected: 0m, Expected: 80_000m, Refund: 0m, Supply: 8m, Locked: 2m),
            (Method: "Credit", Discount: 60_000m, Collected: 90_000m, Expected: 80_000m, Refund: 10_000m, Supply: 8m, Locked: 2m),
            (Method: "Prepaid", Discount: 60_000m, Collected: 100_000m, Expected: 90_000m, Refund: 10_000m, Supply: 8m, Locked: 1m),
            (Method: "Prepaid", Discount: 60_000m, Collected: 100_000m, Expected: 80_000m, Refund: 20_000m, Supply: 1m, Locked: 2m),
            (Method: "Prepaid", Discount: 60_000m, Collected: 100_000m, Expected: 80_000m, Refund: 20_000m, Supply: 2m, Locked: 2m),
            (Method: "Prepaid", Discount: 60_000m, Collected: 0m, Expected: 80_000m, Refund: 0m, Supply: 3m, Locked: 2m),
            (Method: "Prepaid", Discount: 60_000m, Collected: 100_000m, Expected: 90_000m, Refund: 10_000m, Supply: 6m, Locked: 2m),
            (Method: "Prepaid", Discount: 60_000m, Collected: 100_000m, Expected: 100_000m, Refund: 0m, Supply: 4m, Locked: 2m),
            (Method: "Prepaid", Discount: 60_000m, Collected: 100_000m, Expected: 80_000m, Refund: 20_000m, Supply: 5m, Locked: 2m),
            (Method: "Credit", Discount: 60_000m, Collected: 0m, Expected: 80_000m, Refund: 0m, Supply: 7m, Locked: 2m),
            (Method: "Prepaid", Discount: 0m, Collected: 100_000m, Expected: 0m, Refund: 100_000m, Supply: 0m, Locked: 2m)
        };
        var createdBatches = 0;
        foreach (var test in cases)
        {
            db.ChangeTracker.Clear();
            product = await db.ProductRecords.SingleAsync(row => row.Id == product.Id);
            product.ShelfLifeHours = 2400;
            tier = await db.ShelfLifeDiscountTierRecords.SingleAsync(row => row.Id == tier.Id);
            tier.DiscountValue = test.Discount;
            // Isolate available inventory without touching reservations of previous cases.
            foreach (var balance in await db.InventoryBalanceRecords.Where(row => db.BatchRecords.Any(batch =>
                         batch.Id == row.BatchId && batch.ProductId == product.Id)).ToArrayAsync())
            { balance.PhysicalQuantity = balance.ReservedQuantity; balance.AvailableQuantity = 0; balance.Version++; }
            Batch AddBatch(string prefix, decimal quantity)
            {
                var batch = (Batch)db.Entry(template).CurrentValues.ToObject();
                batch.Id = Guid.NewGuid(); batch.RootBatchId = batch.Id;
                batch.BatchCode = prefix + batch.Id.ToString("N")[..12];
                batch.ProductionDate = today.AddDays(-40 - ++createdBatches); batch.ExpirationDate = today.AddDays(60);
                batch.ExpiryStatus = "Valid"; batch.Quantity = quantity;
                db.Add(batch);
                db.Add(new InventoryBalance { Id = Guid.NewGuid(), BatchId = batch.Id,
                    PhysicalQuantity = quantity, AvailableQuantity = quantity, UpdatedAt = now });
                return batch;
            }
            var original = AddBatch("ORIG-", 2);
            await db.SaveChangesAsync();
            var order = await sp.GetRequiredService<OrderService>().CreateAsync(
                new(Guid.NewGuid(), retailer.Id, test.Method, null, null, "Lock recovery", [new(product.Id, 2)]),
                users["sales@fscm.local"], default);
            Assert.Equal(OrderStatuses.Quoted, order.Status);
            db.ChangeTracker.Clear();
            var line = await db.SalesOrderLineRecords.SingleAsync(row => row.SalesOrderId == order.Id);
            var allocation = await db.AllocationRecords.SingleAsync(row => row.SalesOrderLineId == line.Id);
            Assert.Equal(original.Id, allocation.BatchId);
            allocation.UnitPrice = 100_000; allocation.PostPromotionUnitPrice = 100_000;
            allocation.GrossAmount = 200_000; allocation.NetAmount = 100_000; allocation.DiscountAmount = 100_000;
            allocation.ShelfLifeDiscountPerUnit = 50_000;
            allocation.DiscountSourceType = "ShelfLife"; allocation.DiscountSourceCode = "HSD-V1";
            line.UnitPrice = 100_000; line.GrossAmount = 200_000; line.NetAmount = 100_000; line.DiscountAmount = 100_000;
            var entity = await db.SalesOrderRecords.SingleAsync(row => row.Id == order.Id);
            entity.SubtotalAmount = 200_000; entity.FinalAmount = 100_000; entity.DiscountAmount = 100_000;
            var quote = await db.SalesOrderQuoteRecords.SingleAsync(row => row.SalesOrderId == order.Id);
            quote.TotalAmount = 100_000;
            await db.SaveChangesAsync();
            if (test.Supply == 7)
            {
                AddBatch("PENDING-", test.Supply);
                await db.SaveChangesAsync();
                await sp.GetRequiredService<InventoryLockService>().CreateAsync(admin, SystemRoles.Admin,
                    new(original.Id, test.Locked, "Damaged", null), default);
                var orders = sp.GetRequiredService<OrderService>();
                var pending = await orders.GetAsync(order.Id, retailerUser, SystemRoles.Retailer, default);
                Assert.Equal(test.Expected, pending.OfficialAmount);
                Assert.Equal(test.Expected, Assert.Single(pending.Lines).OfficialNetAmount);
                Assert.Equal(0, pending.AllocationRecoveryPriceReduction);
                var revisedQuote = Assert.Single(await sp.GetRequiredService<QuoteService>()
                    .ListForOrderAsync(order.Id, retailerUser, SystemRoles.Retailer, default));
                await sp.GetRequiredService<QuoteService>().AcceptAsync(quote.Id, revisedQuote.Version, test.Method,
                    retailerUser, SystemRoles.Retailer, default);
                var accepted = await orders.GetAsync(order.Id, retailerUser, SystemRoles.Retailer, default);
                Assert.Equal(test.Expected, accepted.OfficialAmount);
                Assert.Equal(0, accepted.AllocationRecoveryPriceReduction);
                continue;
            }
            await sp.GetRequiredService<QuoteService>().AcceptAsync(quote.Id, quote.Version, test.Method,
                retailerUser, SystemRoles.Retailer, default);
            db.ChangeTracker.Clear();
            var payment = await db.PaymentRecords.SingleAsync(row => row.SalesOrderId == order.Id);
            payment.ConfirmedAmount = test.Collected;
            payment.Status = test.Collected >= 100_000 ? PaymentStatuses.Paid :
                test.Collected > 0 ? PaymentStatuses.PartiallyPaid : PaymentStatuses.Unpaid;
            if (test.Method == "Prepaid") payment.CollectionMethod = "PayOS";
            var replacement = test.Supply > 0 ? AddBatch("NEW-", test.Supply) : null;
            if (test.Supply is 2 or 6)
                replacement!.WarehouseId = await db.MapDistanceCacheRecords.Where(row => row.RetailerId == retailer.Id &&
                        row.WarehouseId != warehouseId && row.DistanceMeters > 0)
                    .Select(row => row.WarehouseId).FirstAsync();
            var secondReplacement = test.Supply == 1 ? AddBatch("SPLIT-", 1) : null;
            var unaffectedId = Guid.Empty;
            if (test.Supply == 6)
            {
                allocation = await db.AllocationRecords.SingleAsync(row => row.Id == allocation.Id);
                var other = (Allocation)db.Entry(allocation).CurrentValues.ToObject();
                other.Id = Guid.NewGuid(); other.BatchId = replacement!.Id; other.WarehouseId = replacement.WarehouseId;
                other.AllocationSequence = 2; other.AllocatedQuantity = 1; other.GrossAmount = 100_000;
                other.NetAmount = 50_000; other.DiscountAmount = 50_000;
                unaffectedId = other.Id;
                db.Add(other);
                allocation.AllocatedQuantity = 1; allocation.GrossAmount = 100_000;
                allocation.NetAmount = 50_000; allocation.DiscountAmount = 50_000;
                var hold = await db.ReservationRecords.SingleAsync(row => row.AllocationId == allocation.Id);
                hold.Quantity = 1;
                var originalBalance = await db.InventoryBalanceRecords.SingleAsync(row => row.BatchId == original.Id);
                originalBalance.ReservedQuantity = 1; originalBalance.AvailableQuantity = 1;
                var targetBalance = db.InventoryBalanceRecords.Local.Single(row => row.BatchId == replacement.Id);
                targetBalance.ReservedQuantity = 1; targetBalance.AvailableQuantity = 5;
                db.Add(new Reservation { Id = Guid.NewGuid(), AllocationId = other.Id, BatchId = replacement.Id,
                    Quantity = 1, Status = ReservationStatuses.Active, ReservedAt = now });
            }
            await db.SaveChangesAsync();
            await sp.GetRequiredService<PurchaseOrderGateService>().TryCreateAsync(order.Id, default);
            var warehouse = sp.GetRequiredService<WarehouseWorkService>();
            Guid? otherOrderId = null;
            if (test.Supply == 5)
            {
                var other = await sp.GetRequiredService<OrderService>().CreateAsync(
                    new(Guid.NewGuid(), retailer.Id, "Credit", null, null, "Unaffected order in shared document", [new(product.Id, 1)]),
                    users["sales@fscm.local"], default);
                var otherQuote = Assert.Single(await sp.GetRequiredService<QuoteService>().ListForOrderAsync(other.Id,
                    retailerUser, SystemRoles.Retailer, default));
                var otherEntity = await db.SalesOrderRecords.SingleAsync(row => row.Id == other.Id);
                otherEntity.FinalAmount = 40_000; otherEntity.SubtotalAmount = 100_000; otherEntity.DiscountAmount = 60_000;
                var otherLine = await db.SalesOrderLineRecords.SingleAsync(row => row.SalesOrderId == other.Id);
                otherLine.UnitPrice = 100_000; otherLine.GrossAmount = 100_000; otherLine.NetAmount = 40_000; otherLine.DiscountAmount = 60_000;
                var otherAllocation = await db.AllocationRecords.SingleAsync(row => row.SalesOrderLineId == otherLine.Id);
                otherAllocation.UnitPrice = 100_000; otherAllocation.PostPromotionUnitPrice = 100_000;
                otherAllocation.GrossAmount = 100_000; otherAllocation.NetAmount = 40_000; otherAllocation.DiscountAmount = 60_000;
                otherAllocation.ShelfLifeDiscountPerUnit = 60_000;
                (await db.SalesOrderQuoteRecords.SingleAsync(row => row.Id == otherQuote.Id)).TotalAmount = 40_000;
                await db.SaveChangesAsync();
                await sp.GetRequiredService<QuoteService>().AcceptAsync(otherQuote.Id, otherQuote.Version, "Credit",
                    retailerUser, SystemRoles.Retailer, default);
                otherOrderId = other.Id;
            }
            var issueId = Guid.Empty;
            if (test.Method == "Credit" || test.Collected > 0)
            {
                var requestId = await warehouse.CreateRequestAsync(new(warehouseId, null, "Order",
                    otherOrderId.HasValue ? [order.Id, otherOrderId.Value] : [order.Id], [], null),
                    Guid.NewGuid().ToString("N"), admin, SystemRoles.Admin, default);
                issueId = await warehouse.CreateChildAsync(requestId, Guid.NewGuid().ToString("N"), admin, SystemRoles.Admin, default);
                if (test.Supply == 6)
                {
                    var otherRequest = await warehouse.CreateRequestAsync(new(replacement!.WarehouseId, null, "Order", [order.Id], [], null),
                        Guid.NewGuid().ToString("N"), admin, SystemRoles.Admin, default);
                    await warehouse.CreateChildAsync(otherRequest, Guid.NewGuid().ToString("N"), admin, SystemRoles.Admin, default);
                }
            }
            if (test.Supply == 4)
            {
                var picked = await db.PickingItemRecords.SingleAsync(row => row.AllocationId == allocation.Id);
                picked.PickedQuantity = 1;
                await db.SaveChangesAsync();
            }

            var locked = await sp.GetRequiredService<InventoryLockService>().CreateAsync(admin, SystemRoles.Admin,
                new(original.Id, test.Locked, "Damaged", "Batch không thể giao"), default);

            var saved = await db.PaymentRecords.AsNoTracking().SingleAsync(row => row.SalesOrderId == order.Id);
            Assert.Equal(test.Expected, saved.AdjustedAmount);
            Assert.Equal(100_000, saved.Amount); // Original invoice remains the delivery invariant.
            Assert.Equal(test.Collected, saved.ConfirmedAmount);
            var active = await db.ReservationRecords.AsNoTracking().Where(row => row.Status == ReservationStatuses.Active &&
                db.AllocationRecords.Any(a => a.Id == row.AllocationId && a.SalesOrderLineId == line.Id)).ToArrayAsync();
            if (test.Supply == 4)
            {
                Assert.Equal(original.Id, Assert.Single(active).BatchId);
                Assert.True((await db.InventoryLockRecords.AsNoTracking().SingleAsync(row => row.Id == locked.Id)).RequiresResolution);
                var blocked = Assert.Single(await sp.GetRequiredService<IInventoryAllocationRecovery>().ListAsync(locked.Id, admin, SystemRoles.Admin, default));
                Assert.Equal("NeedsHandling", blocked.Outcome);
                var detail = await sp.GetRequiredService<OrderService>().GetAsync(order.Id, retailerUser, SystemRoles.Retailer, default);
                Assert.Contains(detail.History, row => row.ToStatus == "AllocationNeedsHandling" &&
                    row.Reason!.Contains("SKU001"));
                Assert.Empty(await db.ManualRefundRecords.Where(row => row.SalesOrderId == order.Id).ToArrayAsync());
                continue;
            }
            Assert.Equal(test.Supply == 0 ? 0 : 2 - test.Locked, active.Where(row => row.BatchId == original.Id).Sum(row => row.Quantity));
            if (replacement is not null)
            {
                Assert.Equal(2, active.Sum(row => row.Quantity));
                Assert.All(active, row => Assert.Contains(row.BatchId, new[] { original.Id, replacement.Id, secondReplacement?.Id ?? Guid.Empty }));
                var detail = await sp.GetRequiredService<OrderService>().GetAsync(order.Id, admin, SystemRoles.Admin, default);
                Assert.Equal(2, detail.Lines.Sum(row => row.Allocations.Sum(a => a.Quantity)));
                if (issueId != Guid.Empty)
                {
                    var work = await warehouse.GetAsync(issueId, admin, SystemRoles.Admin, default);
                    Assert.Equal(test.Supply is 2 or 6 ? 0 : otherOrderId.HasValue ? 3 : 2, work.Lines.Sum(row => row.Quantity));
                    Assert.Equal(2 - test.Locked, work.Lines.Where(row => row.BatchId == original.Id).Sum(row => row.Quantity));
                    if (otherOrderId.HasValue)
                    {
                        Assert.Equal(1, Assert.Single(work.Lines, row => row.SalesOrderId == otherOrderId).Quantity);
                        Assert.Equal(40_000, (await db.PaymentRecords.AsNoTracking().SingleAsync(row => row.SalesOrderId == otherOrderId)).AdjustedAmount);
                    }
                }
                Assert.Equal(test.Expected, detail.Lines.Sum(row => row.Allocations.Sum(a => a.NetAmount)));
                Assert.Contains(detail.History, row => row.ToStatus == "AllocationReplaced" &&
                    row.Reason!.Contains($"SKU001: {original.BatchCode} → {replacement.BatchCode}"));
                Assert.Equal(100_000, detail.OfficialAmount);
                Assert.Equal(test.Expected, detail.Lines.SelectMany(row => row.AllocationFragments).Sum(row => row.NetAmount));
                Assert.Equal(100_000 - test.Expected, detail.AllocationRecoveryPriceReduction);
                Assert.False(detail.CancelledByAllocationRecovery);
                var currentPrices = await db.AllocationRecords.AsNoTracking().Where(row => row.SalesOrderLineId == line.Id &&
                    row.Status == AllocationInventoryStatuses.Reserved && row.BatchId != original.Id && row.Id != unaffectedId).ToArrayAsync();
                Assert.All(currentPrices, row => Assert.Equal(test.Discount > 0 ? "HSD-V999" : null, row.DiscountSourceCode));
                var expected = await sp.GetRequiredService<IShipmentStore>().ListExpectedWarehousesAsync(order.Id, default);
                Assert.DoesNotContain(expected, row => row.PickingStatus == "Exception");
                if (test.Supply == 2)
                {
                    Assert.Equal(replacement.WarehouseId, Assert.Single(expected).WarehouseId);
                    var nextRequest = await warehouse.CreateRequestAsync(new(replacement.WarehouseId, null, "Order", [order.Id], [], null),
                        Guid.NewGuid().ToString("N"), admin, SystemRoles.Admin, default);
                    Assert.NotEqual(Guid.Empty, await warehouse.CreateChildAsync(nextRequest, Guid.NewGuid().ToString("N"), admin, SystemRoles.Admin, default));
                    AddBatch("RETURN-", 2);
                    await db.SaveChangesAsync();
                    await sp.GetRequiredService<InventoryLockService>().CreateAsync(admin, SystemRoles.Admin,
                        new(replacement.Id, 2, "QualityHold", "Thay lô lần hai về kho ban đầu"), default);
                    var returned = await sp.GetRequiredService<IShipmentStore>().ListExpectedWarehousesAsync(order.Id, default);
                    Assert.Equal(warehouseId, Assert.Single(returned).WarehouseId);
                }
                if (test.Supply == 6)
                {
                    var newPart = await db.PickingListRecords.AsNoTracking().SingleAsync(row => row.BackorderPart > 0 &&
                        db.PurchaseOrderRecords.Any(po => po.Id == row.PurchaseOrderId && po.SalesOrderId == order.Id));
                    Assert.True(await db.ShipmentRecords.AnyAsync(row => row.PickingListId == newPart.Id &&
                        row.BackorderPart == newPart.BackorderPart && row.Status == ShipmentStatuses.WaitingToPick));
                }
                else
                {
                    var promotionReport = await sp.GetRequiredService<IBusinessReportStore>().GetPromotionsAsync(
                        new(today, today, Program: order.OrderCode), admin, SystemRoles.Admin, default);
                    Assert.Equal(2, promotionReport.Summary.TotalQuantity);
                    Assert.Equal(test.Expected, promotionReport.Summary.NetAmount);
                }
                // Receipt must still accept the original contractual total after a reduction.
                entity = await db.SalesOrderRecords.SingleAsync(row => row.Id == order.Id);
                if (test.Method == "Credit" || test.Collected > 0)
                    await sp.GetRequiredService<IPaymentPlanService>().CreateForDeliveredOrderAsync(entity, admin, now, default);
                await db.SaveChangesAsync();
            }
            else
            {
                Assert.Empty(active);
                var orders = sp.GetRequiredService<OrderService>();
                var detail = await orders.GetAsync(order.Id, retailerUser, SystemRoles.Retailer, default);
                Assert.True(detail.CancelledByAllocationRecovery);
                Assert.Empty(detail.Lines.SelectMany(row => row.AllocationFragments));
                Assert.Contains(detail.History, row => row.ToStatus == "AllocationCancelled" && row.Reason!.Contains("SKU001"));

                // Older cancellation events did not snapshot the SKU, but still refer to the inventory lock.
                var legacyAudit = await db.AuditLogRecords.SingleAsync(row => row.EntityId == order.Id &&
                    row.Action == "LockedAllocationRecovered");
                var oldReport = JsonSerializer.Deserialize<AllocationRecoveryResult>(legacyAudit.NewValues!)!;
                legacyAudit.NewValues = JsonSerializer.Serialize(oldReport with { AffectedSkus = [] });
                await db.SaveChangesAsync();
                var timeline = await orders.GetTimelineAsync(order.Id, retailerUser, SystemRoles.Retailer, default);
                Assert.Contains(timeline.Events, row => row.ToStatus == "AllocationCancelled" && row.Reason!.Contains("SKU001"));
            }
            var refunds = await db.ManualRefundRecords.AsNoTracking().Where(row => row.SalesOrderId == order.Id).ToArrayAsync();
            Assert.Equal(test.Refund, refunds.Sum(row => row.Amount));
            Assert.All(refunds, row => Assert.Equal("PendingRefund", row.Status));
            var notices = await db.NotificationRecords.AsNoTracking().Where(row => row.SalesOrderId == order.Id).ToArrayAsync();
            Assert.Contains(notices, row => row.Type == (replacement is null ? "AllocationCancelled" : "AllocationReplaced") &&
                row.Message.Contains("SKU001"));
            if (test.Refund > 0) Assert.Contains(notices, row => row.Type == "AllocationRefundCreated");
            Assert.False((await db.InventoryLockRecords.AsNoTracking().SingleAsync(row => row.Id == locked.Id)).RequiresResolution);
            var recovery = sp.GetRequiredService<IInventoryAllocationRecovery>();
            var history = await recovery.ListAsync(locked.Id, admin, SystemRoles.Admin, default);
            Assert.All(Assert.Single(history).Parts, part =>
            {
                Assert.Equal(original.ExpirationDate, part.OriginalExpirationDate);
                Assert.NotNull(part.ReplacementExpirationDate);
                Assert.Equal(50_000, part.OriginalShelfLifeDiscountPerUnit);
                Assert.Equal(test.Discount, part.ReplacementShelfLifeDiscountPerUnit);
            });
            var eventId = Assert.Single(history).Id;
            var replay = await recovery.RecoverAsync(locked.Id, admin, SystemRoles.Admin, default);
            Assert.Equal(eventId, Assert.Single(replay).Id);
            Assert.Equal(refunds.Length, await db.ManualRefundRecords.CountAsync(row => row.SalesOrderId == order.Id));
            Assert.Equal(notices.Length, await db.NotificationRecords.CountAsync(row => row.SalesOrderId == order.Id));
            if (test.Supply == 3)
            {
                var payments = sp.GetRequiredService<PaymentService>();
                saved = await db.PaymentRecords.AsNoTracking().SingleAsync(row => row.SalesOrderId == order.Id);
                var checkout = await payments.CreatePayOsCheckoutAsync(order.Id, new(saved.Version), retailerUser, SystemRoles.Retailer, default);
                var payload = new PayOsWebhookPayload(checkout.OrderCode, 100_000, "Old accepted invoice", "",
                    "PAYOS-LOCK-" + order.Id.ToString("N"), "2026-12-05 12:00:00", "VND", checkout.PaymentLinkId,
                    "00", "", null, null, null, null, null, null);
                var webhook = new PayOsWebhookEnvelope("00", "", true, payload, "local-test-signature");
                await payments.HandlePayOsWebhookAsync(webhook, default);
                await payments.HandlePayOsWebhookAsync(webhook, default);
                var lateRefund = Assert.Single(await db.ManualRefundRecords.AsNoTracking().Where(row => row.SalesOrderId == order.Id).ToArrayAsync());
                Assert.Equal(20_000, lateRefund.Amount);
                var finalReport = Assert.Single(await recovery.ListAsync(locked.Id, admin, SystemRoles.Admin, default));
                Assert.Equal(lateRefund.Id, finalReport.RefundId);
                Assert.Equal(20_000, finalReport.RefundAmount);
                Assert.Equal(0, finalReport.DebtReduction);
                Assert.Single(await db.NotificationRecords.Where(row => row.SalesOrderId == order.Id && row.Type == "AllocationRefundCreated").ToArrayAsync());
                var refundService = sp.GetRequiredService<RefundService>();
                var evidence = await refundService.SubmitEvidenceAsync(lateRefund.Id,
                    new(lateRefund.Version, DateTimeOffset.UtcNow.AddMinutes(-1), "REFUND-TXN", "private://test/refund"),
                    "late-refund-evidence", admin, SystemRoles.Admin, default);
                await refundService.VerifyAsync(lateRefund.Id, new(evidence.Version, true, "Đã xử lý xong"),
                    "late-refund-verified", admin, SystemRoles.Admin, default);
                Assert.Single(await db.NotificationRecords.Where(row => row.SalesOrderId == order.Id &&
                    row.Type == "RefundCompleted" && row.RelatedEntityId == lateRefund.Id).ToArrayAsync());
            }
        }
    }

    private sealed class LocalPayOsGateway : IPayOsGateway
    {
        public Task<PayOsLinkData> CreatePaymentLinkAsync(PayOsCreateLinkData data, CancellationToken ct) =>
            Task.FromResult(new PayOsLinkData(data.OrderCode, data.Amount, "local-" + data.OrderCode,
                "https://payos.local.test/checkout", "local-qr", "PENDING", null));
        public Task<PayOsVerifiedWebhook> VerifyWebhookAsync(PayOsWebhookEnvelope webhook, CancellationToken ct) =>
            Task.FromResult(new PayOsVerifiedWebhook(webhook.Code, webhook.Success, webhook.Data));
        public Task<PayOsPaymentLinkStatus> GetPaymentLinkStatusAsync(long code, CancellationToken ct) => throw new NotSupportedException();
        public Task<PayOsPaymentLinkStatus> CancelPaymentLinkAsync(long code, string reason, CancellationToken ct) => throw new NotSupportedException();
    }
}
