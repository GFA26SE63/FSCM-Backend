using FSCM.Application.Features.Picking;
using FSCM.Application.Features.DeliveryEta;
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

public sealed class ManualDeliveryPlanningPostgresTests
{
    [PostgresWorkflowFact]
    public async Task Admin_early_allocation_preserves_queue_existing_promises_and_review_boundaries()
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
        var today = DateOnly.FromDateTime(DateTimeOffset.UtcNow.ToOffset(TimeSpan.FromHours(7)).DateTime);
        var clock = new MutableClock(new DateTimeOffset(today.ToDateTime(new TimeOnly(8, 0)), TimeSpan.FromHours(7)).ToUniversalTime());
        var services = new ServiceCollection().AddLogging().AddSingleton<IConfiguration>(config);
        services.AddApplicationServices().AddPersistenceServices(config).AddInfrastructureServices(config);
        services.RemoveAll<TimeProvider>(); services.AddSingleton<TimeProvider>(clock);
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

        Guid retailer = default, retailerUser = default, op = default, admin = default, product = default, warehouse = default;
        await Db(async db =>
        {
            foreach (var old in await db.SalesOrderRecords.ToArrayAsync()) old.Status = OrderStatuses.Withdrawn;
            admin = (await db.UserAccountRecords.SingleAsync(x => x.Role == SystemRoles.Admin)).Id;
            op = (await db.UserAccountRecords.SingleAsync(x => x.Email == "operator@fscm.local")).Id;
            retailerUser = (await db.UserAccountRecords.SingleAsync(x => x.Email == "retailer@fscm.local")).Id;
            retailer = (await db.RetailerRecords.SingleAsync(x => x.Code == "10004127")).Id;
            product = (await db.ProductRecords.SingleAsync(x => x.Sku == "SKU001")).Id;
            var batches = await db.BatchRecords.Where(x => x.ProductId == product).OrderByDescending(x => x.ExpirationDate).ToArrayAsync();
            var selected = batches[0]; warehouse = selected.WarehouseId;
            selected.ProductionDate = today; selected.ExpirationDate = today.AddDays(14);
            foreach (var balance in await db.InventoryBalanceRecords.Where(x => batches.Select(b => b.Id).Contains(x.BatchId)).ToArrayAsync())
            { balance.PhysicalQuantity = balance.AvailableQuantity = balance.BatchId == selected.Id ? 30 : 0; balance.ReservedQuantity = 0; }
            (await db.SystemConfigurationRecords.SingleAsync(x => x.ConfigKey == "order.order_step_cartons" && x.IsActive)).ConfigValue = "5";
            await db.SaveChangesAsync();
        });
        var day1 = Guid.NewGuid(); var day2 = Guid.NewGuid(); var day3 = Guid.NewGuid();
        forecast.Supply = [new(day1, product, warehouse, 40, today.AddDays(1)) { Version = 1, ProductionDate = today.AddDays(0) },
            new(day2, product, warehouse, 30, today.AddDays(2)) { Version = 1, ProductionDate = today.AddDays(1) }];
        async Task<OrderDetailResult> Create(int quantity)
        {
            clock.Now = clock.Now.AddSeconds(1);
            return await Call<OrderService, OrderDetailResult>(s => s.CreateAsync(new(Guid.NewGuid(), retailer, null, null, null,
                "Production coordination", [new(product, quantity)]), retailerUser, default, SystemRoles.Retailer));
        }
        Task<DeliveryPlanResult> Plan(Guid id) => Call<DeliveryPlanningStore, DeliveryPlanResult>(s => s.GetAsync(id, op, SystemRoles.Operator, default));
        Task<int> Run() => Call<DeliveryPlanningStore, int>(s => s.ReconcileAsync(default));
        Task<DeliveryPlanningTrace?> Trace(Guid id, Guid? runId = null, string role = SystemRoles.Operator) =>
            Call<DeliveryPlanningStore, DeliveryPlanningTrace?>(s => s.ReadPlanningTraceAsync(id, runId, op, role, default));
        // A later SO already has a proposal (e.g. captured under an older cutoff configuration).
        // Early allocation must protect it while respecting FCFS among the still-queued prefix.
        forecast.Supply = [new(day1, product, warehouse, 20, today.AddDays(1)) { Version = 1, ProductionDate = today.AddDays(0) }];
        var first = await Create(20); var selected = await Create(20);
        var later = await Create(20); var protectedOrder = await Create(40);
        var extra1 = await Create(20); var extra2 = await Create(20);
        await Db(async db => {
            (await db.DeliveryPlans.SingleAsync(x => x.SalesOrderId == protectedOrder.Id)).CutoffAt = clock.Now.AddMinutes(-1);
            await db.SaveChangesAsync();
        });
        Assert.Equal(1, await Run());
        var protectedPlan = await Plan(protectedOrder.Id);
        var queued = await Plan(selected.Id);
        Assert.Null(await Trace(selected.Id));
        var cutoffTrace = Assert.IsType<DeliveryPlanningTrace>(await Trace(protectedOrder.Id));
        Assert.False(cutoffTrace.ManualRun);
        Assert.Equal(new DeliveryDemandBalance(40, 0, 0, 0), Assert.Single(cutoffTrace.Demand).Balance);
        Assert.Equal(30, cutoffTrace.Selections.SelectMany(s => s.Scores).Sum(x => x.SelectedQuantity));
        Assert.Equal("forbidden", (await Assert.ThrowsAsync<OrderOperationException>(() =>
            Trace(protectedOrder.Id, role: SystemRoles.Retailer))).Code);
        Task<DeliveryPlanResult> Allocate(string role = SystemRoles.Admin, int? version = null) =>
            Call<DeliveryPlanningStore, DeliveryPlanResult>(s => s.AllocateNowAsync(selected.Id, version ?? queued.Version,
                role == SystemRoles.Admin ? admin : op, role, default));
        foreach (var role in new[] { SystemRoles.Operator, SystemRoles.Retailer })
            Assert.Equal("forbidden", (await Assert.ThrowsAsync<OrderOperationException>(() => Allocate(role))).Code);
        Assert.Equal("conflict", (await Assert.ThrowsAsync<OrderOperationException>(() => Allocate(version: queued.Version + 1))).Code);
        var receiptId = Guid.NewGuid();
        await Db(async db => {
            var batchId = Guid.NewGuid(); var sourceId = Guid.NewGuid();
            db.Set<FactoryProductionBatch>().Add(new() { Id = batchId, Code = "QA-MANUAL-BATCH", FactoryCode = "QA",
                ProductionLine = "A", DailySequence = 1, ProductId = product, Sku = "SKU001", ProductName = "QA",
                ProductionDate = today, ExpirationDate = today.AddDays(14), UnitsPerCarton = 48,
                OperationKey = "QA-MANUAL", RequestHash = "qa", CreatedByUserId = admin, CreatedAt = clock.Now });
            db.Set<FactoryPallet>().Add(new() { Id = sourceId, ProductionBatchId = batchId, Code = "QA-LEGACY-SOURCE",
                DestinationWarehouseId = warehouse });
            db.Set<FactoryReceiptSupplementSync>().Add(new() { ReceiptDocumentId = receiptId, ReceivedPalletId = sourceId,
                WarehouseId = warehouse, ReceivedAt = clock.Now });
            await db.SaveChangesAsync();
        });
        Assert.Equal("conflict", (await Assert.ThrowsAsync<OrderOperationException>(() => Allocate())).Code);
        Assert.Equal("Queued", (await Plan(first.Id)).Status);
        await Db(async db => {
            (await db.Set<FactoryReceiptSupplementSync>().SingleAsync(x => x.ReceiptDocumentId == receiptId)).SyncedAt = clock.Now;
            await db.SaveChangesAsync();
        });
        forecast.Unavailable = true;
        Assert.Equal("service_unavailable", (await Assert.ThrowsAsync<PickingOperationException>(() => Allocate())).Code);
        Assert.Equal("Queued", (await Plan(first.Id)).Status);
        Assert.Equal(queued.Version, (await Plan(selected.Id)).Version);
        forecast.Unavailable = false;
        var valid = forecast.Supply;
        forecast.Supply = [valid[0], valid[0]];
        Assert.Equal("bad_gateway", (await Assert.ThrowsAsync<PickingOperationException>(() => Allocate())).Code);
        Assert.Equal("Queued", (await Plan(first.Id)).Status);
        forecast.Supply = valid;
        forecast.Supply = [valid[0] with { Quantity = 5, Version = 2 }];
        Assert.Equal("conflict", (await Assert.ThrowsAsync<OrderOperationException>(() => Allocate())).Code);
        Assert.Equal(protectedPlan.Version, (await Plan(protectedOrder.Id)).Version);
        Assert.Equal("Queued", (await Plan(selected.Id)).Status);
        forecast.Supply = valid;
        // Two clicks share the same lock and version check: exactly one plan is persisted.
        async Task<DeliveryPlanResult?> TryAllocate() {
            try { return await Allocate(); }
            catch (OrderOperationException ex) when (ex.Code == "conflict") { return null; }
        }
        var results = await Task.WhenAll(TryAllocate(), TryAllocate());
        var result = Assert.Single(results, x => x != null)!;
        Assert.Equal("AwaitingApproval", result.Status);
        Assert.Equal(queued.CutoffAt, result.CutoffAt);
        Assert.True(result.PlannedAt < result.CutoffAt);
        var firstPlan = await Plan(first.Id);
        decimal Qty(DeliveryPlanResult plan, string kind) => plan.Waves.SelectMany(x => x.Lines).Where(x => x.SourceKind == kind).Sum(x => x.Quantity);
        Assert.Equal(0, Qty(firstPlan, "Inventory"));
        Assert.Equal(10, Qty(firstPlan, "Production"));
        Assert.Equal(10, Qty(firstPlan, "Unscheduled"));
        Assert.Equal(0, Qty(result, "Inventory"));
        Assert.Equal(0, Qty(result, "Production"));
        Assert.Equal(20, Qty(result, "Unscheduled"));
        var firstTrace = Assert.IsType<DeliveryPlanningTrace>(await Trace(first.Id));
        var selectedTrace = Assert.IsType<DeliveryPlanningTrace>(await Trace(selected.Id, firstTrace.RunId));
        Assert.True(selectedTrace.ManualRun);
        Assert.Equal(2, selectedTrace.PriorityRank);
        Assert.Equal(5, selectedTrace.OrderCount);
        Assert.Equal(result.Version, Assert.Single(selectedTrace.Attempts).Version);
        Assert.Equal(10, firstTrace.Sources.Single(s => s.Kind == "Production").AvailableQuantity);
        Assert.Equal(0, selectedTrace.Sources.Single(s => s.Kind == "Production").AvailableQuantity);
        Assert.Equal("Unscheduled", Assert.Single(selectedTrace.Deliveries).SourceKind);
        Assert.Equal("not_found", (await Assert.ThrowsAsync<OrderOperationException>(() =>
            Trace(selected.Id, cutoffTrace.RunId))).Code);
        foreach (var root in new[] { first, selected, later, extra1, extra2 })
        {
            var planned = await Plan(root.Id);
            Assert.Equal("AwaitingApproval", planned.Status);
            Assert.Equal(20, planned.Waves.SelectMany(x => x.Lines).Sum(x => x.Quantity));
            Assert.True(planned.PlannedAt < planned.CutoffAt);
        }
        var afterProtected = await Plan(protectedOrder.Id);
        Assert.Equal(protectedPlan.Version, afterProtected.Version);
        Assert.Equal(protectedPlan.Waves.Select(x => x.Id), afterProtected.Waves.Select(x => x.Id));
        Assert.Equal(30, Qty(afterProtected, "Inventory"));
        Assert.Equal(10, Qty(afterProtected, "Production"));
        Assert.Equal("conflict", (await Assert.ThrowsAsync<OrderOperationException>(() => Allocate())).Code);
        await Db(async db => {
            Assert.Empty(await db.SalesOrderRecords.Where(x => x.ParentSalesOrderId == first.Id || x.ParentSalesOrderId == selected.Id).ToArrayAsync());
            var audits = await db.AuditLogRecords.Where(x => x.Action == "AdminAllocatedNow").ToArrayAsync();
            Assert.Equal(5, audits.Length);
            Assert.All(audits, x => Assert.Equal(admin, x.UserAccountId));
            Assert.All(audits, x => Assert.Contains(selected.Id.ToString(), x.NewValues));
            Assert.All(await db.DeliveryPlans.Where(x => x.SalesOrderId == first.Id || x.SalesOrderId == selected.Id).ToArrayAsync(),
                p => { Assert.Null(p.ApprovedAt); Assert.Null(p.ConfirmedAt); });
        });
    }

    private sealed class MutableClock(DateTimeOffset now) : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = now;
        public override DateTimeOffset GetUtcNow() => Now;
    }
    private sealed class ForecastFactory : IFactoryGateway
    {
        public bool Unavailable { get; set; }
        public ProductionDeliverySupply[] Supply { get; set; } = [];
        public Task<ProductionDeliverySupply[]> ProductionSupplyAsync(DateOnly from, CancellationToken ct) => Unavailable ? throw PickingOperationException.ServiceUnavailable("Test outage") : Task.FromResult(Supply);
        public Task<FactoryInboundPallet[]> DispatchedAsync(Guid[] ids, CancellationToken ct) => throw new NotSupportedException();
        public Task<PalletManifest> ManifestAsync(string code, CancellationToken ct) => throw new NotSupportedException();
        public Task<FactoryReplacementDispatch[]> ReplacementDispatchesAsync(Guid id, CancellationToken ct) => throw new NotSupportedException();
        public Task<FactorySourceTrace> TraceAsync(string code, CancellationToken ct) => throw new NotSupportedException();
        public Task<Guid> AcknowledgeReceiptAsync(FactoryReceiptSync receipt, CancellationToken ct) => throw new NotSupportedException();
        public Task AcknowledgeSupplementAsync(FactoryReceiptSupplementSync receipt, CancellationToken ct) => throw new NotSupportedException();
        public Task<FactoryPalletDispatchInfo[]> PalletDispatchInfoAsync(Guid[] ids, CancellationToken ct) => throw new NotSupportedException();
    }
}
