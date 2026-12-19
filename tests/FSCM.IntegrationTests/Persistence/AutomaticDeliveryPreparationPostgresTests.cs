using FSCM.Application;
using FSCM.Application.Features.AllocationRuns;
using FSCM.Application.Features.DeliveryWaves;
using FSCM.Application.Features.Orders;
using FSCM.Application.Features.Picking;
using FSCM.Application.Features.Quotes;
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
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace FSCM.IntegrationTests.Persistence;

public sealed class AutomaticDeliveryPreparationPostgresTests
{
    [PostgresWorkflowFact]
    public Task Automatic_and_bulk_preparation_protect_windows_sources_quotes_and_retry_without_duplicate_DOs() =>
        Run(checkSupplyPolling: false);

    [PostgresWorkflowFact]
    public Task Reconciliation_stops_fetching_factory_supply_after_all_demand_has_execution_orders() =>
        Run(checkSupplyPolling: true);

    private static async Task Run(bool checkSupplyPolling)
    {
        var target = new Npgsql.NpgsqlConnectionStringBuilder(Environment.GetEnvironmentVariable("FSCM_TEST_POSTGRES")!);
        Assert.True(target.Host is "127.0.0.1" or "localhost");
        Assert.StartsWith("fscm_e2e_", target.Database);
        target.Database += $"_auto_{Guid.NewGuid():N}";
        var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> {
            ["ConnectionStrings:DefaultConnection"] = target.ConnectionString,
            ["TestFixtures:DefaultPassword"] = "Local-Auto-Only!2049", ["Jwt:Secret"] = new string('w', 64),
            ["Jwt:Issuer"] = "FSCM.API", ["Jwt:Audience"] = "FSCM.Clients" }).Build();
        var today = DateOnly.FromDateTime(DateTimeOffset.UtcNow.ToOffset(TimeSpan.FromHours(7)).DateTime);
        var clock = new MutableClock(new DateTimeOffset(today.ToDateTime(new TimeOnly(8, 0)), TimeSpan.FromHours(7)));
        var forecast = new ForecastFactory();
        var failure = new FailureSwitch();
        var services = new ServiceCollection().AddLogging().AddSingleton<IConfiguration>(config);
        services.AddApplicationServices().AddPersistenceServices(config).AddInfrastructureServices(config);
        services.RemoveAll<TimeProvider>(); services.AddSingleton<TimeProvider>(clock);
        services.RemoveAll<IFactoryGateway>(); services.AddSingleton<IFactoryGateway>(forecast);
        services.AddScoped<RealTimeAllocationService>(); services.RemoveAll<IRealTimeAllocationService>();
        services.AddScoped<IRealTimeAllocationService>(sp => new InterruptOnce(sp.GetRequiredService<RealTimeAllocationService>(), failure));
        services.AddScoped<WorkflowDatabaseFixture>();
        await using var provider = services.BuildServiceProvider();
        async Task<R> Call<T, R>(Func<T, Task<R>> action) where T : notnull
        { await using var scope = provider.CreateAsyncScope(); return await action(scope.ServiceProvider.GetRequiredService<T>()); }
        async Task Db(Func<AppDbContext, Task> action)
        { await using var scope = provider.CreateAsyncScope(); await action(scope.ServiceProvider.GetRequiredService<AppDbContext>()); }
        await using (var scope = provider.CreateAsyncScope())
            await scope.ServiceProvider.GetRequiredService<WorkflowDatabaseFixture>().SeedAsync();
        // Verify an upgrade of existing roles, as well as clean database installation.
        await Db(async db => {
            var applied = (await db.Database.GetAppliedMigrationsAsync()).ToArray();
            var migrator = db.GetService<Microsoft.EntityFrameworkCore.Migrations.IMigrator>();
            await migrator.MigrateAsync(applied[^2]);
            await migrator.MigrateAsync();
            Assert.True(await db.ScreenApiMappings.AnyAsync(m => m.BusinessRole == SystemRoles.Operator && m.ApiCode == "api:DeliveryPlanning.PrepareReady"));
            Assert.False(await db.ScreenApiMappings.AnyAsync(m => m.BusinessRole == SystemRoles.Retailer && m.ApiCode == "api:DeliveryPlanning.PrepareReady"));
        });
        Guid retailer = default, retailerUser = default, op = default, product = default, warehouse = default;
        await Db(async db => {
            foreach (var old in await db.SalesOrderRecords.ToArrayAsync()) old.Status = OrderStatuses.Withdrawn;
            op = (await db.UserAccountRecords.SingleAsync(u => u.Email == "operator@fscm.local")).Id;
            retailerUser = (await db.UserAccountRecords.SingleAsync(u => u.Email == "retailer@fscm.local")).Id;
            retailer = (await db.RetailerRecords.SingleAsync(r => r.Code == "10004127")).Id;
            product = (await db.ProductRecords.SingleAsync(p => p.Sku == "SKU001")).Id;
            var batches = await db.BatchRecords.Where(b => b.ProductId == product).OrderByDescending(b => b.ExpirationDate).ToArrayAsync();
            var batch = batches[0]; warehouse = batch.WarehouseId;
            batch.ProductionDate = today; batch.ExpirationDate = today.AddDays(14);
            foreach (var balance in await db.InventoryBalanceRecords.Where(b => batches.Select(x => x.Id).Contains(b.BatchId)).ToArrayAsync()) {
                balance.PhysicalQuantity = balance.BatchId == batch.Id ? 200 : 0;
                balance.ReservedQuantity = 0; balance.AvailableQuantity = balance.PhysicalQuantity;
            }
            (await db.SystemConfigurationRecords.SingleAsync(c => c.ConfigKey == "order.order_step_cartons" && c.IsActive)).ConfigValue = "5";
            await db.SaveChangesAsync();
        });
        Task<DeliveryPlanResult> Plan(Guid id) => Call<DeliveryPlanningStore, DeliveryPlanResult>(s => s.GetAsync(id, op, SystemRoles.Operator, default));
        Task<DeliveryPreparationBatch> Auto(Guid? id = null) => Call<IDeliveryPreparationService, DeliveryPreparationBatch>(s => s.RunAutomaticAsync(id, default));
        Task<DeliveryPreparationBatch> Bulk() => Call<IDeliveryPreparationService, DeliveryPreparationBatch>(s => s.PrepareReadyAsync(null, op, SystemRoles.Operator, default));
        async Task<OrderDetailResult> Create(DateOnly? date = null) => await Call<OrderService, OrderDetailResult>(s => s.CreateAsync(
            new(Guid.NewGuid(), retailer, null, date, null, "Automatic preparation test", [new(product, 20)]), retailerUser, default, SystemRoles.Retailer));
        async Task<DeliveryPlanResult> Approve(Guid id) {
            var p = await Plan(id);
            return await Call<DeliveryPlanningStore, DeliveryPlanResult>(s => s.ApproveAsync(id, p.Version, op, SystemRoles.Operator, default));
        }
        async Task Confirm(Guid id) {
            var p = await Plan(id);
            await Call<DeliveryPlanningStore, DeliveryPlanResult>(s => s.ConfirmAsync(id, p.Version, retailerUser, SystemRoles.Retailer, default, p.TermsAcknowledgement));
        }
        var roots = new List<OrderDetailResult>();
        for (var i = 0; i < 5; i++) roots.Add(await Create());
        Assert.Empty((await Auto()).Results); // queued orders do not execute
        await Call<DeliveryPlanningStore, int>(s => s.AllocateQueuedNowAsync(op, SystemRoles.Admin, default));
        foreach (var root in roots) await Approve(root.Id);
        Assert.Empty((await Auto()).Results); // staff approval is not customer confirmation
        foreach (var root in roots) await Confirm(root.Id);
        if (checkSupplyPolling)
        {
            Task<int> Reconcile() => Call<DeliveryPlanningStore, int>(s => s.ReconcileAsync(default));
            var before = forecast.SupplyCalls;
            await Reconcile();
            Assert.Equal(before + 1, forecast.SupplyCalls);

            var beforeBatch = forecast.SupplyCalls;
            Assert.Equal(roots.Count, (await Auto()).Prepared);
            // One reconciliation per batch, even when five DOs are created.
            Assert.Equal(beforeBatch + 1, forecast.SupplyCalls);
            foreach (var root in roots)
                Assert.NotNull(Assert.Single((await Plan(root.Id)).Waves).ExecutionOrderId);

            var afterCapture = forecast.SupplyCalls;
            await Reconcile();
            Assert.Empty((await Auto()).Results);
            Assert.Equal(afterCapture, forecast.SupplyCalls);
            return;
        }
        failure.Enabled = true;
        var first = await Auto();
        Assert.Equal(4, first.Prepared); Assert.Equal(1, first.Failed);
        var failed = Assert.Single(first.Results, r => !r.Prepared);
        var failedPlan = await Plan(failed.SalesOrderId);
        var failedWave = Assert.Single(failedPlan.Waves);
        Assert.NotNull(failedWave.PreparationError); Assert.NotNull(failedWave.NextPreparationAttemptAt);
        var recoverable = await Call<IRealTimeAllocationStore, IReadOnlyCollection<(Guid Id, Guid Actor)>>(s => s.ListRecoverableAsync(clock.Now.AddDays(1), default));
        Assert.DoesNotContain(recoverable, r => r.Id == failedWave.ExecutionOrderId);
        Assert.Empty((await Auto()).Results); // automatic retry delay is persisted
        var retried = await Call<IDeliveryPreparationService, DeliveryPlanResult>(s => s.PrepareAsync(failed.SalesOrderId,
            failedWave.Id, failedWave.Version, op, SystemRoles.Operator, default));
        Assert.Equal(failedWave.ExecutionOrderId, Assert.Single(retried.Waves).ExecutionOrderId);
        Assert.Null(Assert.Single(retried.Waves).PreparationError);
        Assert.Empty((await Bulk()).Results);
        await Db(async db => {
            Assert.Equal(5, await db.SalesOrderRecords.CountAsync(o => roots.Select(r => r.Id).Contains(o.ParentSalesOrderId ?? Guid.Empty)));
            Assert.Equal(100, await db.InventoryBalanceRecords.Where(b => db.BatchRecords.Any(batch => batch.Id == b.BatchId && batch.ProductId == product)).SumAsync(b => b.ReservedQuantity));
            Assert.Equal(200, await db.InventoryBalanceRecords.Where(b => db.BatchRecords.Any(batch => batch.Id == b.BatchId && batch.ProductId == product)).SumAsync(b => b.PhysicalQuantity));
            Assert.False(await db.PurchaseOrderRecords.AnyAsync(po => db.SalesOrderRecords.Any(o => o.Id == po.SalesOrderId && o.ParentSalesOrderId != null)));
            foreach (var quote in await db.SalesOrderQuoteRecords.Where(q => db.SalesOrderRecords.Any(o => o.Id == q.SalesOrderId && o.ParentSalesOrderId != null)).ToArrayAsync()) {
                quote.IssuedAt = clock.Now.AddDays(-2); quote.ExpiresAt = clock.Now.AddDays(-1);
            }
            await db.SaveChangesAsync();
        });
        var sample = await Plan(roots[1].Id); var quotedWave = Assert.Single(sample.Waves);
        Assert.Empty(await Call<QuoteService, IReadOnlyCollection<SalesOrderQuoteResult>>(s => s.ListForOrderAsync(quotedWave.ExecutionOrderId!.Value, retailerUser, SystemRoles.Retailer, default)));
        Assert.Equal(0, (await Call<OrderDeadlineService, OrderDeadlineSweepResult>(s => s.SweepAsync(3, default))).ExpiredQuotes);
        await Call<DeliveryPlanningStore, DeliveryPlanResult>(s => s.ApproveQuoteAsync(sample.SalesOrderId, quotedWave.Id, quotedWave.Version, op, SystemRoles.Operator, default));
        var visible = Assert.Single(await Call<QuoteService, IReadOnlyCollection<SalesOrderQuoteResult>>(s => s.ListForOrderAsync(quotedWave.ExecutionOrderId!.Value, retailerUser, SystemRoles.Retailer, default)));
        Assert.True(visible.ExpiresAt > clock.Now);

        var immediate = await Create();
        await Call<DeliveryPlanningStore, int>(s => s.AllocateQueuedNowAsync(op, SystemRoles.Admin, default));
        var immediatePlan = await Approve(immediate.Id);
        await using (var scope = provider.CreateAsyncScope()) {
            var controller = new FSCM.API.Controllers.DeliveryPlansController(scope.ServiceProvider.GetRequiredService<DeliveryPlanningStore>(),
                scope.ServiceProvider.GetRequiredService<IDeliveryPreparationService>()) {
                ControllerContext = new Microsoft.AspNetCore.Mvc.ControllerContext { HttpContext = new Microsoft.AspNetCore.Http.DefaultHttpContext {
                    User = new System.Security.Claims.ClaimsPrincipal(new System.Security.Claims.ClaimsIdentity([
                        new(System.Security.Claims.ClaimTypes.NameIdentifier, retailerUser.ToString()),
                        new(System.Security.Claims.ClaimTypes.Role, SystemRoles.Retailer)], "test")) } }
            };
            var confirmed = await controller.Confirm(immediate.Id, new(immediatePlan.Version), default);
            Assert.Null(Assert.Single(confirmed.Waves).ExecutionOrderId); // unreviewed DO remains hidden from retailer
        }
        Assert.Equal(1, (await Auto(immediate.Id)).Prepared); // the next background sweep needs no staff click
        Assert.Equal(OrderStatuses.Quoted, Assert.Single((await Plan(immediate.Id)).Waves).ExecutionStatus);

        var future = await Create(today.AddDays(4));
        await Call<DeliveryPlanningStore, int>(s => s.AllocateQueuedNowAsync(op, SystemRoles.Admin, default));
        await Approve(future.Id); await Confirm(future.Id);
        var futurePlan = await Plan(future.Id); var futureWave = Assert.Single(futurePlan.Waves);
        Assert.False(futureWave.CanPrepare); Assert.Contains("thời điểm", futureWave.PreparationBlockReason);
        Assert.Empty((await Auto(future.Id)).Results); Assert.Empty((await Bulk()).Results);
        await Assert.ThrowsAsync<OrderOperationException>(() => Call<IDeliveryPreparationService, DeliveryPlanResult>(s =>
            s.PrepareAsync(future.Id, futureWave.Id, futureWave.Version, op, SystemRoles.Operator, default)));
        await Assert.ThrowsAsync<OrderOperationException>(() => Call<IDeliveryPreparationService, DeliveryPreparationBatch>(s =>
            s.PrepareReadyAsync(null, retailerUser, SystemRoles.Retailer, default)));
        await Call<WarehouseConfigurationService, ConfigurationResult>(s => s.UpdateConfigurationAsync(DeliveryPreparationSettings.Key,
            "{\"enabled\":false,\"leadHours\":168,\"retryMinutes\":15}", op, default));
        var beforeDisabled = forecast.SupplyCalls;
        Assert.Empty((await Auto(future.Id)).Results);
        Assert.Equal(beforeDisabled + 1, forecast.SupplyCalls); // Planning continues independently.
        Assert.Equal(1, (await Bulk()).Prepared); // disabled automation retains the manual fallback

        var parallel = await Create();
        await Call<DeliveryPlanningStore, int>(s => s.AllocateQueuedNowAsync(op, SystemRoles.Admin, default));
        await Approve(parallel.Id); await Confirm(parallel.Id);
        await Task.WhenAll(Bulk(), Bulk());
        await Db(async db => Assert.Equal(1, await db.SalesOrderRecords.CountAsync(o => o.ParentSalesOrderId == parallel.Id)));

        // A production-backed promise cannot become a physical DO.
        await Db(async db => {
            foreach (var balance in await db.InventoryBalanceRecords.Where(b => db.BatchRecords.Any(batch => batch.Id == b.BatchId && batch.ProductId == product)).ToArrayAsync()) {
                balance.PhysicalQuantity = balance.ReservedQuantity; balance.AvailableQuantity = 0;
            }
            await db.SaveChangesAsync();
        });
        forecast.Supply = [new(Guid.NewGuid(), product, warehouse, 20, today.AddDays(1)) { ProductionDate = today }];
        var production = await Create();
        await Call<DeliveryPlanningStore, int>(s => s.AllocateQueuedNowAsync(op, SystemRoles.Admin, default));
        await Approve(production.Id); await Confirm(production.Id);
        Assert.Empty((await Bulk()).Results);
        Assert.All((await Plan(production.Id)).Waves, w => Assert.Null(w.ExecutionOrderId));
    }

    private sealed class MutableClock(DateTimeOffset now) : TimeProvider {
        public DateTimeOffset Now { get; set; } = now.ToUniversalTime();
        public override DateTimeOffset GetUtcNow() => Now;
    }
    private sealed class FailureSwitch { public bool Enabled; }
    private sealed class InterruptOnce(RealTimeAllocationService inner, FailureSwitch failure) : IRealTimeAllocationService {
        public Task AllocateAsync(Guid id, Guid actor, CancellationToken ct) {
            if (failure.Enabled) { failure.Enabled = false; throw new InvalidOperationException("Injected interruption after durable capture"); }
            return inner.AllocateAsync(id, actor, ct);
        }
    }
    private sealed class ForecastFactory : IFactoryGateway {
        public ProductionDeliverySupply[] Supply { get; set; } = [];
        private int supplyCalls;
        public int SupplyCalls => Volatile.Read(ref supplyCalls);
        public Task<ProductionDeliverySupply[]> ProductionSupplyAsync(DateOnly from, CancellationToken ct)
        {
            Interlocked.Increment(ref supplyCalls);
            return Task.FromResult(Supply);
        }
        public Task<FactoryInboundPallet[]> DispatchedAsync(Guid[] ids, CancellationToken ct) => throw new NotSupportedException();
        public Task<PalletManifest> ManifestAsync(string code, CancellationToken ct) => throw new NotSupportedException();
        public Task<FactoryReplacementDispatch[]> ReplacementDispatchesAsync(Guid id, CancellationToken ct) => throw new NotSupportedException();
        public Task<FactorySourceTrace> TraceAsync(string code, CancellationToken ct) => throw new NotSupportedException();
        public Task<Guid> AcknowledgeReceiptAsync(FactoryReceiptSync receipt, CancellationToken ct) => throw new NotSupportedException();
        public Task AcknowledgeSupplementAsync(FactoryReceiptSupplementSync receipt, CancellationToken ct) => throw new NotSupportedException();
        public Task<FactoryPalletDispatchInfo[]> PalletDispatchInfoAsync(Guid[] ids, CancellationToken ct) => throw new NotSupportedException();
    }
}
