using FSCM.Application;
using FSCM.Application.Features.DeliveryWaves;
using FSCM.Application.Features.Orders;
using FSCM.Application.Features.Picking;
using FSCM.Application.Features.QrLabels;
using FSCM.Application.Features.Quotes;
using FSCM.Application.Features.Shipments;
using FSCM.Application.Features.WarehouseConfiguration;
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

/// <summary>
/// The receipt invoice must follow the lot that physically left the warehouse. Accepting another
/// lot during picking moves the hold and the picking row, while Allocation.BatchId keeps the old lot.
/// </summary>
public sealed class PickingLotSwapReceiptPostgresTests
{
    private const int Cartons = 5;

    [PostgresWorkflowFact]
    public Task Receipt_without_a_lot_swap_is_invoiced_for_the_allocated_lot() => Run(swapLot: false);

    [PostgresWorkflowFact]
    public Task Receipt_after_an_accepted_lot_swap_is_invoiced_for_the_delivered_lot() => Run(swapLot: true);

    private static async Task Run(bool swapLot)
    {
        var target = new Npgsql.NpgsqlConnectionStringBuilder(Environment.GetEnvironmentVariable("FSCM_TEST_POSTGRES")!);
        Assert.True(target.Host is "127.0.0.1" or "localhost");
        Assert.StartsWith("fscm_e2e_", target.Database);
        target.Database = $"fscm_e2e_lotswap_{Guid.NewGuid():N}";
        var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["ConnectionStrings:DefaultConnection"] = target.ConnectionString,
            ["TestFixtures:DefaultPassword"] = "Local-LotSwap-Only!2049",
            ["Jwt:Secret"] = new string('s', 64), ["Jwt:Issuer"] = "FSCM.API", ["Jwt:Audience"] = "FSCM.Clients"
        }).Build();
        var services = new ServiceCollection().AddLogging().AddSingleton<IConfiguration>(config);
        services.AddApplicationServices().AddPersistenceServices(config).AddInfrastructureServices(config);
        services.RemoveAll<IFactoryGateway>();
        services.AddSingleton<IFactoryGateway, NoFactorySupply>();
        services.AddScoped<WorkflowDatabaseFixture>();
        await using var provider = services.BuildServiceProvider();
        async Task<R> Call<T, R>(Func<T, Task<R>> action) where T : notnull
        { await using var scope = provider.CreateAsyncScope(); return await action(scope.ServiceProvider.GetRequiredService<T>()); }
        async Task Db(Func<AppDbContext, Task> action)
        { await using var scope = provider.CreateAsyncScope(); await action(scope.ServiceProvider.GetRequiredService<AppDbContext>()); }

        await Db(async db => Assert.False(await db.Database.CanConnectAsync()));
        try
        {
            await using (var scope = provider.CreateAsyncScope())
                await scope.ServiceProvider.GetRequiredService<WorkflowDatabaseFixture>().SeedAsync();

            Guid admin = default, op = default, keeper = default, retailer = default, retailerUser = default;
            Guid product = default, warehouse = default, originalLot = default;
            var today = DateOnly.FromDateTime(DateTimeOffset.UtcNow.ToOffset(TimeSpan.FromHours(7)).DateTime);
            await Db(async db =>
            {
                foreach (var old in await db.SalesOrderRecords.ToArrayAsync()) old.Status = OrderStatuses.Withdrawn;
                var users = await db.UserAccountRecords.ToDictionaryAsync(x => x.Email, x => x.Id);
                admin = users["admin@fscm.local"]; op = users["operator@fscm.local"];
                keeper = users["warehouse.keeper@fscm.local"]; retailerUser = users["retailer@fscm.local"];
                var store = await db.RetailerRecords.SingleAsync(x => x.Code == "10004127");
                store.CreditLimit = 100_000_000; retailer = store.Id;
                product = (await db.ProductRecords.SingleAsync(x => x.Sku == "SKU001")).Id;
                var batches = await db.BatchRecords.Where(x => x.ProductId == product).OrderByDescending(x => x.ExpirationDate).ToArrayAsync();
                var batchIds = batches.Select(x => x.Id).ToArray();
                var selected = batches[0]; warehouse = selected.WarehouseId; originalLot = selected.Id;
                selected.ProductionDate = today; selected.ExpirationDate = today.AddDays(7);
                foreach (var label in await db.BatchQrLabelRecords.Where(x => x.BatchId == selected.Id).ToArrayAsync())
                    label.Status = QrLabelStatuses.Invalidated;
                foreach (var balance in await db.InventoryBalanceRecords.Where(x => batchIds.Contains(x.BatchId)).ToArrayAsync())
                {
                    balance.PhysicalQuantity = balance.BatchId == selected.Id ? 48 : 0;
                    balance.ReservedQuantity = 0; balance.AvailableQuantity = balance.PhysicalQuantity;
                }
                (await db.SystemConfigurationRecords.SingleAsync(x => x.ConfigKey == "order.order_step_cartons" && x.IsActive)).ConfigValue = "5";
                await db.SaveChangesAsync();
            });
            await Call<WarehouseConfigurationService, ConfigurationResult>(s => s.UpdateConfigurationAsync(
                DeliveryPreparationSettings.Key, "{\"enabled\":true,\"leadHours\":168,\"retryMinutes\":15}", op, default));

            // Demand SO -> confirmed plan -> DO with a real reservation and an accepted credit quote.
            var root = await Call<OrderService, OrderDetailResult>(s => s.CreateAsync(new(Guid.NewGuid(), retailer, null, null, null,
                "Lot swap receipt", [new(product, Cartons)]), retailerUser, default, SystemRoles.Retailer));
            await Db(async db =>
            {
                (await db.DeliveryPlans.SingleAsync(x => x.SalesOrderId == root.Id)).CutoffAt = DateTimeOffset.UtcNow.AddMinutes(-1);
                await db.SaveChangesAsync();
            });
            await Call<DeliveryPlanningStore, int>(s => s.ReconcileAsync(default));
            Task<DeliveryPlanResult> Plan() => Call<DeliveryPlanningStore, DeliveryPlanResult>(s =>
                s.GetAsync(root.Id, op, SystemRoles.Operator, default));
            var plan = await Plan();
            plan = await Call<DeliveryPlanningStore, DeliveryPlanResult>(s =>
                s.ApproveAsync(root.Id, plan.Version, op, SystemRoles.Operator, default));
            if (plan.Status == "Approved")
                plan = await Call<DeliveryPlanningStore, DeliveryPlanResult>(s => s.ConfirmAsync(root.Id, plan.Version,
                    retailerUser, SystemRoles.Retailer, default, plan.TermsAcknowledgement));
            plan = await Plan();
            var wave = Assert.Single(plan.Waves, w => w.Status != "Cancelled");
            Assert.Equal($"Inventory:{originalLot}", Assert.Single(wave.Lines).SourceKey);
            Guid deliveryId;
            await using (var scope = provider.CreateAsyncScope())
            {
                var orders = scope.ServiceProvider.GetRequiredService<OrderService>();
                var data = new CreateAssistedOrderData(wave.Id, retailer, null, wave.DeliveryDate, root.DeliveryAddress, null,
                    [new(product, Cartons)])
                { Execution = new(root.Id, wave.Id, warehouse, $"DO-{root.OrderCode}-01", null, DeferAllocation: true) };
                deliveryId = await scope.ServiceProvider.GetRequiredService<DeliveryPlanningStore>().PrepareAsync(root.Id, wave.Id,
                    wave.Version, op, SystemRoles.Operator, async (_, _, _, token) =>
                        (await orders.CreateAsync(data, retailerUser, token, SystemRoles.Admin)).Id, default);
                var captured = await orders.GetAsync(deliveryId, op, SystemRoles.Operator, default);
                var allocated = await orders.RetryAllocationAsync(deliveryId, captured.Version, op, SystemRoles.Operator, default);
                Assert.Equal(OrderStatuses.Quoted, allocated.Status);
            }
            wave = (await Plan()).Waves.Single(w => w.Id == wave.Id);
            await Call<DeliveryPlanningStore, DeliveryPlanResult>(s =>
                s.ApproveQuoteAsync(root.Id, wave.Id, wave.Version, op, SystemRoles.Operator, default));
            var quote = Assert.Single(await Call<QuoteService, IReadOnlyCollection<SalesOrderQuoteResult>>(s =>
                s.ListForOrderAsync(deliveryId, retailerUser, SystemRoles.Retailer, default)));
            await Call<QuoteService, SalesOrderQuoteResult>(s => s.AcceptAsync(quote.Id, quote.Version,
                OrderPaymentMethods.Credit, retailerUser, SystemRoles.Retailer, default));

            var requestId = await Call<WarehouseWorkService, Guid>(s => s.CreateRequestAsync(
                new(warehouse, null, "Order", [deliveryId], [], null), Guid.NewGuid().ToString("N"), admin, SystemRoles.Admin, default));
            var documentId = await Call<WarehouseWorkService, Guid>(s => s.CreateChildAsync(
                requestId, Guid.NewGuid().ToString("N"), admin, SystemRoles.Admin, default));
            Task<WarehouseWorkResult> Document() => Call<WarehouseWorkService, WarehouseWorkResult>(s =>
                s.GetAsync(documentId, admin, SystemRoles.Admin, default));

            var deliveredLot = originalLot;
            if (swapLot)
            {
                const string replacementCode = "B-LOT-SWAP";
                await Db(async db =>
                {
                    var original = await db.BatchRecords.SingleAsync(x => x.Id == originalLot);
                    var replacement = (Batch)db.Entry(original).CurrentValues.ToObject();
                    replacement.Id = Guid.NewGuid(); replacement.RootBatchId = replacement.Id;
                    replacement.BatchCode = replacementCode; replacement.ExpirationDate = today.AddDays(8);
                    replacement.Quantity = 8;
                    db.Add(replacement);
                    db.Add(new InventoryBalance { Id = Guid.NewGuid(), BatchId = replacement.Id, PhysicalQuantity = 8,
                        AvailableQuantity = 8, UpdatedAt = DateTimeOffset.UtcNow });
                    await db.SaveChangesAsync();
                    deliveredLot = replacement.Id;
                });
                var open = await Document();
                await Call<WarehouseWorkService, Guid>(s => s.ReportPickingShortageAsync(documentId,
                    new(Assert.Single(open.Lines).Id, Cartons, "Lô cũ không thể xuất", open.Document.Version),
                    admin, SystemRoles.Admin, default));
                await using (var scope = provider.CreateAsyncScope())
                {
                    var work = scope.ServiceProvider.GetRequiredService<WarehouseWorkService>();
                    var shortage = Assert.Single(await work.ListOpenPickingShortagesAsync(SystemRoles.Operator, default),
                        x => x.DocumentId == documentId);
                    var offer = await work.ProposePickingLotAsync(documentId, shortage.Shortage.Id,
                        new(replacementCode, shortage.DocumentVersion), admin, SystemRoles.Admin, default);
                    Assert.True(await work.DecidePickingLotAsync(deliveryId, offer.Id, new(true), retailerUser, SystemRoles.Retailer, default));
                }
            }

            var codes = new List<string>();
            for (var index = 0; index < Cartons; index++)
            {
                var label = await Call<QrLabelService, QrLabelResult>(s => s.GenerateAsync(new(deliveredLot, 1, null),
                    Guid.NewGuid().ToString(), keeper, SystemRoles.WarehouseKeeper, default));
                codes.Add(label.QrCode);
                var version = (await Document()).Document.Version;
                await Call<WarehouseWorkService, Guid>(s => s.ScanAsync(documentId, label.QrCode, version, admin, SystemRoles.Admin, default));
            }
            var prepared = await Document();
            Assert.Equal("Prepared", prepared.Document.Status);
            await Call<WarehouseWorkService, Guid>(s => s.PostAsync(documentId, prepared.Document.Version, admin, SystemRoles.Admin, default));

            var issued = Assert.Single(await Call<ShipmentService, IReadOnlyCollection<ShipmentResult>>(s =>
                s.ListAsync(op, SystemRoles.Operator, deliveryId, null, null, default)));
            Guid driver = default, vehicle = default;
            await Db(async db =>
            {
                var allocation = await db.AllocationRecords.AsNoTracking().SingleAsync(x =>
                    db.SalesOrderLineRecords.Any(line => line.Id == x.SalesOrderLineId && line.SalesOrderId == deliveryId));
                Assert.NotNull(allocation.BillingPricePartsJson);
                var pick = await db.PickingItemRecords.AsNoTracking().SingleAsync(x => x.AllocationId == allocation.Id);
                Assert.Equal(deliveredLot, pick.SourceBatchId);
                driver = (await db.DriverRecords.FirstAsync(x => x.WarehouseId == warehouse && x.IsActive)).Id;
                vehicle = (await db.VehicleRecords.FirstAsync(x => x.WarehouseId == warehouse && x.IsActive && x.Capacity >= Cartons)).Id;
            });
            var assigned = await Call<ShipmentService, ShipmentResult>(s =>
                s.AssignAsync(issued.Id, new(driver, vehicle, issued.Version), SystemRoles.Operator, default));
            var sent = await Call<ShipmentService, ShipmentResult>(s =>
                s.DispatchAsync(issued.Id, new(assigned.Version), op, SystemRoles.Operator, default));
            var sentLine = Assert.Single(sent.Lines);
            Assert.Equal(deliveredLot, sentLine.BatchId);

            // The retailer receives every carton that was sent: nothing is missing or damaged.
            var received = await Call<ShipmentService, ShipmentResult>(s => s.ConfirmReceiptAsync(issued.Id,
                new(codes.ToArray(), [new(sentLine.OrderLineId, sentLine.BatchId, sentLine.Quantity, 0)], sent.Version, "POD"),
                Guid.NewGuid().ToString(), retailerUser, SystemRoles.Retailer, default));
            Assert.Equal(ShipmentStatuses.Received, received.Status);

            await Db(async db =>
            {
                var invoice = Assert.Single(await db.Set<DeliveryInvoice>().AsNoTracking().Include(x => x.Lines)
                    .Where(x => x.ExecutionOrderId == deliveryId).ToArrayAsync());
                Assert.Equal(Cartons, invoice.Lines.Sum(x => x.Quantity));
                Assert.All(invoice.Lines, line => Assert.Equal(deliveredLot, line.BatchId));
                Assert.True(invoice.Amount > 0);
                Assert.Equal(invoice.Amount, (await db.PaymentRecords.AsNoTracking().SingleAsync(x => x.SalesOrderId == deliveryId)).AdjustedAmount);
            });
        }
        finally { await Db(db => db.Database.EnsureDeletedAsync()); }
    }

    private sealed class NoFactorySupply : IFactoryGateway
    {
        public Task<ProductionDeliverySupply[]> ProductionSupplyAsync(DateOnly from, CancellationToken ct) =>
            Task.FromResult(Array.Empty<ProductionDeliverySupply>());
        public Task<FactoryInboundPallet[]> DispatchedAsync(Guid[] ids, CancellationToken ct) => throw new NotSupportedException();
        public Task<PalletManifest> ManifestAsync(string code, CancellationToken ct) => throw new NotSupportedException();
        public Task<FactoryReplacementDispatch[]> ReplacementDispatchesAsync(Guid id, CancellationToken ct) => throw new NotSupportedException();
        public Task<FactorySourceTrace> TraceAsync(string code, CancellationToken ct) => throw new NotSupportedException();
        public Task<Guid> AcknowledgeReceiptAsync(FactoryReceiptSync receipt, CancellationToken ct) => throw new NotSupportedException();
        public Task AcknowledgeSupplementAsync(FactoryReceiptSupplementSync receipt, CancellationToken ct) => throw new NotSupportedException();
        public Task<FactoryPalletDispatchInfo[]> PalletDispatchInfoAsync(Guid[] ids, CancellationToken ct) => throw new NotSupportedException();
    }
}
