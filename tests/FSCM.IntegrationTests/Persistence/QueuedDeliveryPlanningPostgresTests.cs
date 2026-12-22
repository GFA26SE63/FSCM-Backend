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

public sealed class QueuedDeliveryPlanningPostgresTests
{
    [PostgresWorkflowFact]
    public async Task Manual_queue_run_allocates_all_five_before_cutoff_and_repeated_runs_do_not_duplicate_supply()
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
        Task<int> Allocate() => Call<DeliveryPlanningStore, int>(s => s.AllocateQueuedNowAsync(admin, SystemRoles.Admin, default));
        var roots = new List<OrderDetailResult>();
        for (var i = 0; i < 5; i++) roots.Add(await Create(20));
        await Db(async db => {
            (await db.DeliveryPlans.SingleAsync(p => p.SalesOrderId == roots[2].Id)).CutoffAt = clock.Now.AddHours(9);
            (await db.DeliveryPlans.SingleAsync(p => p.SalesOrderId == roots[4].Id)).CutoffAt = clock.Now.AddDays(1);
            await db.SaveChangesAsync();
        });
        var captured = await Task.WhenAll(roots.Select(x => Plan(x.Id)));
        Assert.All(captured, p => { Assert.Equal("Queued", p.Status); Assert.Empty(p.Waves); });
        Assert.Equal(0, await Run()); // Ordinary run retains its due-only contract.
        foreach (var role in new[] { SystemRoles.Operator, SystemRoles.Retailer })
            Assert.Equal("forbidden", (await Assert.ThrowsAsync<OrderOperationException>(() =>
                Call<DeliveryPlanningStore, int>(s => s.AllocateQueuedNowAsync(op, role, default)))).Code);
        var runs = await Task.WhenAll(Allocate(), Allocate());
        Assert.Equal(new[] { 0, 5 }, runs.Order());
        var plans = await Task.WhenAll(roots.Select(x => Plan(x.Id)));
        Assert.Equal(new decimal[] { 20, 10, 0, 0, 0 }, plans.Select(p => p.Waves.SelectMany(w => w.Lines).Where(l => l.SourceKind == "Inventory").Sum(l => l.Quantity)));
        Assert.Equal(new decimal[] { 0, 10, 20, 10, 0 }, plans.Select(p => p.Waves.SelectMany(w => w.Lines).Where(l => l.SourceKey == $"Production:{day1}").Sum(l => l.Quantity)));
        Assert.Equal(new decimal[] { 0, 0, 0, 10, 20 }, plans.Select(p => p.Waves.SelectMany(w => w.Lines).Where(l => l.SourceKey == $"Production:{day2}").Sum(l => l.Quantity)));
        for (var i = 0; i < plans.Length; i++) {
            Assert.Equal("AwaitingApproval", plans[i].Status);
            Assert.Equal(captured[i].CutoffAt, plans[i].CutoffAt);
            Assert.True(plans[i].PlannedAt < plans[i].CutoffAt);
        }
        Assert.Equal(0, await Allocate()); Assert.Equal(0, await Run());
        Assert.Equal(plans.Select(p => p.Version), (await Task.WhenAll(roots.Select(x => Plan(x.Id)))).Select(p => p.Version));
        var next = await Create(20); var newest = await Create(20);
        Assert.Equal(2, await Allocate());
        foreach (var root in new[] { next, newest })
            Assert.Equal(20, (await Plan(root.Id)).Waves.SelectMany(w => w.Lines).Where(l => l.SourceKind == "Unscheduled").Sum(l => l.Quantity));
        Assert.Equal(plans.Select(p => p.Version), (await Task.WhenAll(roots.Select(x => Plan(x.Id)))).Select(p => p.Version));
        Assert.Equal(0, await Allocate());
        var allIds = roots.Append(next).Append(newest).Select(x => x.Id).ToArray();
        await Db(async db => {
            Assert.False(await db.SalesOrderRecords.AnyAsync(x => x.ParentSalesOrderId.HasValue && allIds.Contains(x.ParentSalesOrderId.Value)));
            var audits = await db.AuditLogRecords.Where(x => x.Action == "AdminAllocatedNow").ToArrayAsync();
            Assert.Equal(7, audits.Length);
            Assert.All(audits, x => { Assert.Equal(admin, x.UserAccountId); Assert.Contains("AllQueued", x.NewValues); });
            var runIds = audits.Select(x => System.Text.Json.JsonDocument.Parse(x.NewValues!).RootElement.GetProperty("runId").GetGuid()).ToArray();
            Assert.Equal(new[] { 2, 5 }, runIds.GroupBy(x => x).Select(g => g.Count()).Order());
            Assert.All(await db.DeliveryPlans.Where(x => allIds.Contains(x.SalesOrderId)).ToArrayAsync(), p => { Assert.Null(p.ApprovedAt); Assert.Null(p.ConfirmedAt); });
        });
        Task<DeliveryPlanningTrace?> History(Guid? runId = null) =>
            Call<DeliveryPlanningStore, DeliveryPlanningTrace?>(s => s.ReadPlanningTraceAsync(roots[4].Id, runId, op, SystemRoles.Operator, default));
        var original = Assert.IsType<DeliveryPlanningTrace>(await History());
        Assert.Single(original.Attempts);
        Assert.Equal(20, original.Deliveries.Sum(d => d.SourceKind == "Production" ? d.Quantity : 0));
        forecast.Supply = [];
        clock.Now = clock.Now.AddMinutes(1);
        Assert.True(await Run() > 0);
        var updated = Assert.IsType<DeliveryPlanningTrace>(await History());
        Assert.Equal(2, updated.Attempts.Count);
        Assert.Equal(updated.RunId, updated.Attempts[0].RunId);
        Assert.Equal(original.RunId, updated.Attempts[1].RunId);
        Assert.Equal("Unscheduled", Assert.Single(updated.Deliveries).SourceKind);
        var replay = Assert.IsType<DeliveryPlanningTrace>(await History(original.RunId));
        Assert.Equal(original.Deliveries.ToArray(), replay.Deliveries.ToArray());
        Assert.Equal(original.Sources.ToArray(), replay.Sources.ToArray());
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
