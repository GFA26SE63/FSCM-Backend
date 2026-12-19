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

public sealed class ProductionCoordinationPostgresTests
{
    [PostgresWorkflowFact]
    public async Task Cutoff_FCFS_revisions_outage_and_received_supply_share_one_durable_pool()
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

        Guid retailer = default, retailerUser = default, op = default, product = default, warehouse = default;
        await Db(async db =>
        {
            foreach (var old in await db.SalesOrderRecords.ToArrayAsync()) old.Status = OrderStatuses.Withdrawn;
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
        forecast.Supply = [new(day1, product, warehouse, 40, today.AddDays(1)) { Version = 1, ProductionDate = today },
            new(day2, product, warehouse, 30, today.AddDays(2)) { Version = 1, ProductionDate = today.AddDays(1) }];
        async Task<OrderDetailResult> Create(int quantity)
        {
            clock.Now = clock.Now.AddSeconds(1);
            return await Call<OrderService, OrderDetailResult>(s => s.CreateAsync(new(Guid.NewGuid(), retailer, null, null, null,
                "Production coordination", [new(product, quantity)]), retailerUser, default, SystemRoles.Retailer));
        }
        Task<DeliveryPlanResult> Plan(Guid id) => Call<DeliveryPlanningStore, DeliveryPlanResult>(s => s.GetAsync(id, op, SystemRoles.Operator, default));
        Task<int> Run() => Call<DeliveryPlanningStore, int>(s => s.ReconcileAsync(default));
        var roots = new List<OrderDetailResult>();
        for (var i = 0; i < 5; i++) roots.Add(await Create(20));
        foreach (var root in roots)
        {
            var queued = await Plan(root.Id); Assert.Equal("Queued", queued.Status); Assert.Empty(queued.Waves);
            Assert.Equal(new DateTimeOffset(today.ToDateTime(new TimeOnly(9, 0)), TimeSpan.FromHours(7)).ToUniversalTime(), queued.CutoffAt);
        }
        Assert.Equal(0, await Run());
        clock.Now = new DateTimeOffset(today.ToDateTime(new TimeOnly(9, 1)), TimeSpan.FromHours(7)).ToUniversalTime();
        var concurrent = await Task.WhenAll(Run(), Run());
        Assert.Equal(5, concurrent.Sum());
        var plans = await Task.WhenAll(roots.Select(x => Plan(x.Id)));
        Assert.Equal(new decimal[] { 20, 10, 0, 0, 0 }, plans.Select(p => p.Waves.SelectMany(w => w.Lines).Where(l => l.SourceKind == "Inventory").Sum(l => l.Quantity)));
        Assert.Equal(new decimal[] { 0, 10, 20, 10, 0 }, plans.Select(p => p.Waves.SelectMany(w => w.Lines).Where(l => l.SourceKey == $"Production:{day1}").Sum(l => l.Quantity)));
        Assert.Equal(new decimal[] { 0, 0, 0, 10, 20 }, plans.Select(p => p.Waves.SelectMany(w => w.Lines).Where(l => l.SourceKey == $"Production:{day2}").Sum(l => l.Quantity)));
        Assert.Equal(0, await Run()); // No version churn or duplicate notifications on a background replay.
        foreach (var i in new[] { 0, 4 })
        {
            plans[i] = await Call<DeliveryPlanningStore, DeliveryPlanResult>(s => s.ApproveAsync(roots[i].Id, plans[i].Version, op, SystemRoles.Operator, default));
            plans[i] = await Call<DeliveryPlanningStore, DeliveryPlanResult>(s => s.ConfirmAsync(roots[i].Id, plans[i].Version, retailerUser, SystemRoles.Retailer, default));
        }
        forecast.Supply = forecast.Supply.Select(x => x with { Version = 2 }).ToArray();
        await Run();
        Assert.Equal("Confirmed", (await Plan(roots[4].Id)).Status); // Same dates/quantities may refresh source revision without reacceptance.
        forecast.Supply = forecast.Supply.Select(x => x.Id == day1 ? x with { Quantity = 20, Version = 3 } : x).ToArray();
        await Run();
        Assert.Equal("Confirmed", (await Plan(roots[0].Id)).Status);
        var impacted = await Plan(roots[4].Id);
        Assert.Equal("AwaitingApproval", impacted.Status); Assert.True(impacted.RequiresReconfirmation); Assert.NotNull(impacted.ImpactReason);
        Assert.Equal(20, impacted.Waves.SelectMany(w => w.Lines).Where(l => l.SourceKind == "Unscheduled").Sum(l => l.Quantity));
        forecast.Unavailable = true;
        var before = (await Task.WhenAll(roots.Select(x => Plan(x.Id)))).Select(x => x.Version).ToArray();
        Assert.Equal(0, await Run());
        Assert.Equal(before, (await Task.WhenAll(roots.Select(x => Plan(x.Id)))).Select(x => x.Version));
        forecast.Unavailable = false;
        var later = await Create(20);
        Assert.Equal("Queued", (await Plan(later.Id)).Status);
        forecast.Supply = [..forecast.Supply, new(day3, product, warehouse, 20, today.AddDays(3)) { Version = 1, ProductionDate = today.AddDays(2) }];
        // This scenario exercises production capacity across days, not response expiry.
        await Db(async db => { foreach (var p in await db.DeliveryPlans.ToArrayAsync()) {
            p.HoldHours = 72; if (p.HoldExpiresAt.HasValue) p.HoldExpiresAt = clock.Now.AddHours(72);
        } await db.SaveChangesAsync(); });
        clock.Now = clock.Now.AddDays(1);
        await Run();
        var revised = await Task.WhenAll(roots.Append(later).Select(x => Plan(x.Id)));
        Assert.True(revised[4].Waves.SelectMany(w => w.Lines).Any(x => x.SourceKey == $"Production:{day3}" && x.Quantity == 20),
            System.Text.Json.JsonSerializer.Serialize(new { clock.Now, forecast.Supply, revised }));
        Assert.Equal(20, (await Plan(later.Id)).Waves.SelectMany(w => w.Lines).Where(x => x.SourceKind == "Unscheduled").Sum(x => x.Quantity));
        await Db(async db =>
        {
            var balance = await (from b in db.InventoryBalanceRecords join batch in db.BatchRecords on b.BatchId equals batch.Id
                where batch.ProductId == product && batch.WarehouseId == warehouse && b.PhysicalQuantity > 0 select b).FirstAsync();
            balance.PhysicalQuantity += 20; balance.AvailableQuantity += 20; balance.Version++; await db.SaveChangesAsync();
        });
        forecast.Supply = forecast.Supply.Select(x => x.Id == day1 ? x with { Quantity = 0, ReceivedQuantity = 20, Version = 4 } : x).ToArray();
        await Run();
        plans = await Task.WhenAll(roots.Append(later).Select(x => Plan(x.Id)));
        var lines = plans.SelectMany(p => p.Waves.Where(w => w.Status != "Cancelled")).SelectMany(w => w.Lines).ToArray();
        Assert.Equal(50, lines.Where(x => x.SourceKind == "Inventory").Sum(x => x.Quantity));
        Assert.Equal(50, lines.Where(x => x.SourceKind == "Production").Sum(x => x.Quantity));
        Assert.Equal(20, lines.Where(x => x.SourceKind == "Unscheduled").Sum(x => x.Quantity));
        await Db(async db =>
        {
            Assert.True(await db.AuditLogRecords.AnyAsync(x => x.Action == "SupplyReplanned"));
            Assert.True(await db.NotificationRecords.AnyAsync(x => x.UserAccountId == retailerUser && x.Type.StartsWith("DeliveryPlanReviewV")));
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
