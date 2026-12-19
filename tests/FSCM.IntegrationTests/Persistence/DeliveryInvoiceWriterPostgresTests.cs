using System.Text.Json;
using FSCM.Application;
using FSCM.Application.Features.AllocationRuns;
using FSCM.Application.Features.DeliveryWaves;
using FSCM.Application.Features.Orders;
using FSCM.Application.Features.Payments;
using FSCM.Application.Features.Refunds;
using FSCM.Application.Features.ShelfLifeDiscounts;
using FSCM.Domain.Allocation;
using FSCM.Domain.Authorization;
using FSCM.Domain.Entities;
using FSCM.Infrastructure;
using FSCM.IntegrationTests.Fixtures;
using FSCM.Persistence;
using FSCM.Persistence.DbContexts;
using FSCM.Persistence.Shipments;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace FSCM.IntegrationTests.Persistence;

public sealed class DeliveryInvoiceWriterPostgresTests
{
    [PostgresWorkflowFact]
    public async Task One_PO_settles_full_partial_and_refused_DOs_once_using_only_accepted_cartons()
    {
        var target = new Npgsql.NpgsqlConnectionStringBuilder(Environment.GetEnvironmentVariable("FSCM_TEST_POSTGRES")!);
        Assert.True(target.Host is "127.0.0.1" or "localhost");
        Assert.StartsWith("fscm_e2e_", target.Database);
        target.Database = $"fscm_e2e_invoice_{Guid.NewGuid():N}";
        var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["ConnectionStrings:DefaultConnection"] = target.ConnectionString,
            ["TestFixtures:DefaultPassword"] = "Local-Invoice-Only!2049",
            ["Jwt:Secret"] = new string('w', 64), ["Jwt:Issuer"] = "FSCM.API", ["Jwt:Audience"] = "FSCM.Clients"
        }).Build();
        var services = new ServiceCollection().AddLogging().AddSingleton<IConfiguration>(config);
        services.AddApplicationServices().AddPersistenceServices(config).AddInfrastructureServices(config);
        services.AddScoped<WorkflowDatabaseFixture>();
        await using var provider = services.BuildServiceProvider();
        await using var scope = provider.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        Assert.False(await db.Database.CanConnectAsync());
        try
        {
            await scope.ServiceProvider.GetRequiredService<WorkflowDatabaseFixture>().SeedAsync();
            await VerifySettlementAsync(db, scope.ServiceProvider.GetRequiredService<PaymentService>(),
                scope.ServiceProvider.GetRequiredService<RefundService>());
        }
        finally { await db.Database.EnsureDeletedAsync(); }
    }

    private static async Task VerifySettlementAsync(AppDbContext db, PaymentService payments, RefundService refundService)
    {
        var template = await db.SalesOrderRecords.FirstAsync();
        var lineTemplate = await db.SalesOrderLineRecords.FirstAsync(x => x.SalesOrderId == template.Id);
        var product = await db.ProductRecords.SingleAsync(x => x.Id == lineTemplate.ProductId);
        product.ShelfLifeHours = 240;
        var batch = await db.BatchRecords.FirstAsync(x => x.ProductId == product.Id);
        var actor = await db.RetailerRecords.Where(x => x.Id == template.RetailerId)
            .Select(x => x.UserAccountId!.Value).SingleAsync();
        var today = DateOnly.FromDateTime(DateTimeOffset.UtcNow.ToOffset(TimeSpan.FromHours(7)).DateTime);
        var now = BatchExpiration.ExclusiveEnd(today).AddHours(-3);
        batch.ProductionDate = today.AddDays(-2);
        batch.ExpirationDate = today.AddDays(8);

        SalesOrder Order(string code)
        {
            var order = (SalesOrder)db.Entry(template).CurrentValues.ToObject();
            order.Id = Guid.NewGuid(); order.OrderCode = code; order.ClientOrderKey = Guid.NewGuid();
            order.Status = OrderStatuses.Delivered; order.FinalPricePendingAllocation = false;
            order.SubtotalAmount = 1_000_000; order.DiscountAmount = 172_000; order.FinalAmount = 828_000;
            return order;
        }
        SalesOrderLine Line(SalesOrder order, int quantity)
        {
            var line = (SalesOrderLine)db.Entry(lineTemplate).CurrentValues.ToObject();
            line.Id = Guid.NewGuid(); line.SalesOrderId = order.Id; line.OrderedQuantity = quantity;
            line.UnitPrice = 100_000; line.NetAmount = quantity * 90_000;
            line.GrossAmount = quantity * line.UnitPrice; line.DiscountAmount = line.GrossAmount - line.NetAmount;
            line.MlorMinimumLifeRatio = 0.2m; line.MlorMinimumLifeHours = null;
            return line;
        }

        var root = Order("SO-INVOICE");
        root.IsDemandOrder = true; root.Status = OrderStatuses.Delivering; root.PaymentMethod = null;
        root.SubtotalAmount = root.DiscountAmount = root.FinalAmount = 0;
        var original = Line(root, 30);
        var plan = new DeliveryPlan { Id = Guid.NewGuid(), SalesOrderId = root.Id, Status = "Confirmed",
            IsManuallyAdjusted = true, CreatedAt = now, UpdatedAt = now };
        var po = new PurchaseOrder { Id = Guid.NewGuid(), SalesOrderId = root.Id, PurchaseOrderCode = "PO-INVOICE",
            PaymentMethod = "PerDelivery", Status = "Issued", IssuedAt = now, IssuedByUserId = actor,
            CreatedAt = now, UpdatedAt = now, Version = 1 };
        var agreement = new DeliveryBillingAgreement { SalesOrderId = root.Id, PurchaseOrderId = po.Id, AcceptedRevision = 1 };
        db.AddRange(root, original, plan, po, agreement);
        await db.SaveChangesAsync();
        var table = new ShelfLifeDiscountTableView(new ShelfLifeDiscountTable { Id = Guid.NewGuid(), Version = 9 },
            [new() { Id = Guid.NewGuid(), Scope = "Sku", ProductId = product.Id, MinRemainingPercent = 0,
                MaxRemainingPercent = 50, DiscountType = "Percent", DiscountValue = 20 }]);

        // Four cartons capped at 72,000 and six at 90,000 materialize in one fresh lot (90,000).
        // One shortage and one damaged carton must never be charged or counted twice.
        var cases = new[]
        {
            (Number: 1, Received: 10, Damaged: 0, Paid: 0m, Billed: 828_000m, Refund: 0m),
            (Number: 2, Received: 8, Damaged: 1, Paid: 828_000m, Billed: 558_000m, Refund: 270_000m),
            (Number: 3, Received: 0, Damaged: 0, Paid: 828_000m, Billed: 0m, Refund: 828_000m)
        };
        foreach (var c in cases)
        {
            var wave = new DeliveryWave { Id = Guid.NewGuid(), DeliveryPlanId = plan.Id, Sequence = c.Number,
                WarehouseId = batch.WarehouseId, DeliveryDate = today, Status = "Prepared" };
            var child = Order($"DO-INVOICE-{c.Number}");
            child.ParentSalesOrderId = root.Id; child.DeliveryWaveId = wave.Id;
            child.PaymentMethod = c.Paid == 0 ? "Credit" : "Prepaid";
            child.FulfillmentWarehouseId = batch.WarehouseId;
            wave.ExecutionOrderId = child.Id;
            var line = Line(child, 10);
            DeliveryPriceProjection Quote(int quantity, int days)
            {
                var source = new DeliveryWaveLine { Id = Guid.NewGuid(), DeliveryWaveId = wave.Id,
                    ProductId = product.Id, Quantity = quantity, SourceKind = "Production", SourceKey = $"Production:{Guid.NewGuid()}" };
                db.Add(source);
                return DeliveryPriceRules.Project(wave, source, original, product,
                    today.AddDays(days - 10), today.AddDays(days), table);
            }
            var low = Quote(4, 4);
            var high = Quote(6, 8);
            var lot = new PricingPart(line.Id, batch.Id, batch.WarehouseId, product.Id, product.ProductCategoryId, product.Sku,
                10, BatchExpiration.ExclusiveEnd(batch.ExpirationDate), product.ShelfLifeHours, 100_000, 90_000);
            var price = Assert.Single(DeliveryAllocationPricing.Price(new(child.Id, child.OrderCode, [lot]), [low, high]).Parts);
            var allocation = new Allocation { Id = Guid.NewGuid(), SalesOrderLineId = line.Id, BatchId = batch.Id,
                WarehouseId = batch.WarehouseId, AllocatedQuantity = 10, AllocationSequence = 1, Status = "Issued",
                EstimatedArrivalAt = now, CreatedAt = now, UnitPrice = 100_000, GrossAmount = 1_000_000,
                NetAmount = price.Amount, DiscountAmount = 1_000_000 - price.Amount, BillingPricePartsJson = price.BillingPricePartsJson };
            var shipment = new Shipment { Id = Guid.NewGuid(), ShipmentCode = $"SHP-INVOICE-{c.Number}",
                SalesOrderId = child.Id, WarehouseId = batch.WarehouseId, Status = "Received", TotalQuantity = 10,
                ReceivedQuantity = c.Received, ReceivedAt = now, IssuedAt = now.AddHours(-5), CreatedAt = now, UpdatedAt = now };
            if (c.Number == 2)
                shipment.DeliveryOutcomeJson = JsonSerializer.Serialize(new { Attempts = new[] { new {
                    Summary = new { RecordedAt = now.AddHours(-1) },
                    Cartons = new[] { new { Disposition = "Accepted", BatchId = batch.Id, OrderLineId = line.Id, Quantity = 2 } }
                } } });
            var label = new BatchQrLabel { Id = Guid.NewGuid(), BatchId = batch.Id, CurrentWarehouseId = batch.WarehouseId,
                QrCode = $"CID-INVOICE-{c.Number}", Quantity = 10, Status = "Delivered", GeneratedAt = now, UpdatedAt = now };
            var receipt = new ReceiptConfirmation { Id = Guid.NewGuid(), SalesOrderId = child.Id, ShipmentId = shipment.Id,
                ConfirmedByRetailerUserId = actor, Status = "Confirmed", OperationKey = Guid.NewGuid().ToString(),
                RequestHash = "test-pod", ConfirmedAt = now, CreatedAt = now };
            var received = new ReceiptConfirmationItem { Id = Guid.NewGuid(), ReceiptConfirmationId = receipt.Id,
                SalesOrderLineId = line.Id, BatchId = batch.Id, BatchQrLabelId = label.Id, ExpectedQuantity = 10,
                ReceivedQuantity = c.Received, DamagedQuantity = c.Damaged, MissingQuantity = 10 - c.Received, ScannedAt = now };
            var payment = new Payment { Id = Guid.NewGuid(), SalesOrderId = child.Id, Method = child.PaymentMethod,
                Status = c.Paid == 0 ? PaymentStatuses.Unpaid : PaymentStatuses.Paid, Amount = price.Amount,
                DeliveredDate = today, DueDate = today.AddDays(7),
                AdjustedAmount = price.Amount, ConfirmedAmount = c.Paid, FinalApprovedAt = now.AddHours(-5),
                FinalApprovalReference = child.OrderCode, Version = 1, CreatedAt = now, UpdatedAt = now };
            db.AddRange(wave, child, line, allocation, shipment, label, receipt, received, payment);
            await db.SaveChangesAsync();
            for (var attempt = 0; attempt < 2; attempt++)
            {
                await db.Database.CreateExecutionStrategy().ExecuteAsync(async () =>
                {
                    db.ChangeTracker.Clear();
                    await using var transaction = await db.Database.BeginTransactionAsync();
                    await DeliveryInvoiceWriter.SettleAsync(db, child.Id, actor, now.AddMinutes(attempt), default);
                    await transaction.CommitAsync();
                });
            }

            var ledger = await db.PaymentRecords.AsNoTracking().SingleAsync(x => x.Id == payment.Id);
            Assert.Equal(c.Billed, ledger.AdjustedAmount);
            Assert.Equal(c.Paid, ledger.ConfirmedAmount);
            Assert.Equal(2, ledger.Version);
            Assert.Equal(1, await db.AuditLogRecords.CountAsync(x => x.EntityId == ledger.Id && x.Action == "DeliverySettled"));
            var refunds = await db.ManualRefundRecords.Where(x => x.PaymentId == ledger.Id).ToArrayAsync();
            Assert.Equal(c.Refund, refunds.Sum(x => x.Amount));
            if (c.Refund != 0) Assert.Equal(RefundStatuses.PendingRefund, Assert.Single(refunds).Status);
            var invoices = await db.Set<DeliveryInvoice>().Include(x => x.Lines).Where(x => x.ExecutionOrderId == child.Id).ToArrayAsync();
            if (c.Billed == 0)
            {
                Assert.Empty(invoices);
                Assert.Equal(OrderStatuses.DeliveryRejected, (await db.SalesOrderRecords.SingleAsync(x => x.Id == child.Id)).Status);
                continue;
            }
            var invoice = Assert.Single(invoices);
            Assert.Equal(po.Id, invoice.PurchaseOrderId);
            Assert.Equal(ledger.Id, invoice.PaymentId);
            Assert.Equal(c.Billed, invoice.Amount);
            Assert.Equal(c.Received - c.Damaged, invoice.Lines.Sum(x => x.Quantity));
            Assert.Equal(4, invoice.Lines.Where(x => x.WaveLineId == low.WaveLineId).Sum(x => x.Quantity));
            Assert.Equal(c.Received - c.Damaged - 4, invoice.Lines.Where(x => x.WaveLineId == high.WaveLineId).Sum(x => x.Quantity));
            Assert.All(invoice.Lines, x => Assert.Equal(Math.Min(x.ActualUnitPrice, x.CeilingUnitPrice), x.UnitPrice));
            if (c.Number == 1)
            {
                var op = await db.UserAccountRecords.FirstAsync(x => x.Role == SystemRoles.Operator);
                var collected = await payments.CollectAsync(child.Id,
                    new(PaymentCollectionMethods.BankTransfer, ledger.Version, null, "invoice-partial-payment", 200_000m),
                    "invoice-partial", op.Id, SystemRoles.Operator, default);
                Assert.Equal(PaymentStatuses.PartiallyPaid, collected.Status);
                Assert.Equal(200_000m, (await db.PaymentRecords.AsNoTracking().SingleAsync(x => x.Id == ledger.Id)).ConfirmedAmount);
                var second = await payments.CollectAsync(child.Id,
                    new(PaymentCollectionMethods.BankTransfer, collected.Version, null, "invoice-2", 100_000m),
                    "invoice-second", op.Id, SystemRoles.Operator, default);
                var delayed = await payments.CollectAsync(child.Id,
                    new(PaymentCollectionMethods.BankTransfer, ledger.Version, null, "invoice-partial-payment", 200_000m),
                    "invoice-partial", op.Id, SystemRoles.Operator, default);
                Assert.Equal(300_000m, delayed.ConfirmedAmount);
                Assert.Equal(second.Version, delayed.Version);
                Assert.Equal(2, await db.PaymentReceiptAllocationRecords.CountAsync(x => x.PaymentId == ledger.Id));
                await Assert.ThrowsAsync<PaymentOperationException>(() => payments.CollectAsync(child.Id,
                    new(PaymentCollectionMethods.BankTransfer, ledger.Version, null, "invoice-partial-payment", 200_001m),
                    "invoice-partial", op.Id, SystemRoles.Operator, default));
                var final = await payments.CollectAsync(child.Id,
                    new(PaymentCollectionMethods.BankTransfer, second.Version, null, "invoice-3", 528_000m),
                    "invoice-final", op.Id, SystemRoles.Operator, default);
                Assert.Equal(PaymentStatuses.Paid, final.Status);
            }
        }
        var updated = await db.DeliveryPlans.AsNoTracking().SingleAsync(x => x.Id == plan.Id);
        Assert.False(updated.IsManuallyAdjusted);
        Assert.Equal("Backorder", updated.ShortageDisposition);
        Assert.Equal(3, updated.Version);
        Assert.Equal(2, await db.Set<DeliveryInvoice>().CountAsync(x => x.PurchaseOrderId == po.Id));

        // 17 accepted + 13 short-closed. The last event is the refund on the rejected delivery.
        db.ChangeTracker.Clear();
        var admin = await db.UserAccountRecords.FirstAsync(x => x.Role == SystemRoles.Admin);
        var operatorId = await db.UserAccountRecords.Where(x => x.Role == SystemRoles.Operator).Select(x => x.Id).FirstAsync();
        var refundRows = await (from refund in db.ManualRefundRecords.AsNoTracking()
            join child in db.SalesOrderRecords on refund.SalesOrderId equals child.Id
            where child.ParentSalesOrderId == root.Id orderby refund.Amount select refund).ToArrayAsync();
        Assert.Equal(2, refundRows.Length);
        async Task VerifyRefund(ManualRefund refund)
        {
            var submitted = await refundService.SubmitEvidenceAsync(refund.Id,
                new(refund.Version, DateTimeOffset.UtcNow.AddMinutes(-1), $"TXN-{refund.Id}", "private://refunds/receipt"),
                $"submit-{refund.Id}", operatorId, SystemRoles.Operator, default);
            var verified = await refundService.VerifyAsync(refund.Id, new(submitted.Version, true, null),
                $"verify-{refund.Id}", admin.Id, SystemRoles.Admin, default);
            Assert.Equal(RefundStatuses.Refunded, verified.Status);
        }
        await VerifyRefund(refundRows[0]);
        db.Set<DeliveryDemandCancellation>().Add(new() { Id = Guid.NewGuid(), DeliveryPlanId = plan.Id,
            ProductId = product.Id, Quantity = 13, Reason = "Retailer accepted a short close",
            Source = "CustomerConfirmed", ActorUserId = actor, CreatedAt = now });
        await db.SaveChangesAsync();
        var completed = await db.Set<DeliveryInvoice>().Where(i => i.SalesOrderId == root.Id)
            .Select(i => i.ExecutionOrderId).ToArrayAsync();
        var completion = new FSCM.Persistence.Orders.OrderCompletionStore(db);
        foreach (var id in completed)
            await completion.CompleteAsync(id, admin.Id, now, default);
        Assert.NotEqual(OrderStatuses.Completed, (await db.SalesOrderRecords.AsNoTracking().SingleAsync(o => o.Id == root.Id)).Status);
        await VerifyRefund(refundRows[1]);
        Assert.Equal(OrderStatuses.Completed, (await db.SalesOrderRecords.AsNoTracking().SingleAsync(o => o.Id == root.Id)).Status);
        Assert.Equal("ShortClosed", (await db.PurchaseOrderRecords.AsNoTracking().SingleAsync(o => o.Id == po.Id)).Status);
    }
}
