using FSCM.Application;
using FSCM.Application.Features.AllocationRuns;
using FSCM.Application.Features.Orders;
using FSCM.Domain.Entities;
using FSCM.Infrastructure;
using FSCM.IntegrationTests.Fixtures;
using FSCM.Persistence;
using FSCM.Persistence.DbContexts;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace FSCM.IntegrationTests.Persistence;

public sealed class DeliveryWaveAllocationCapacityPostgresTests
{
    [PostgresWorkflowFact]
    public async Task Pending_physical_waves_protect_capacity_and_DO_uses_only_its_own_physical_sources()
    {
        var target = new Npgsql.NpgsqlConnectionStringBuilder(Environment.GetEnvironmentVariable("FSCM_TEST_POSTGRES")!);
        Assert.True(target.Host is "127.0.0.1" or "localhost");
        Assert.StartsWith("fscm_e2e_", target.Database);
        target.Database += "_capacity_" + Guid.NewGuid().ToString("N")[..8];
        var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["ConnectionStrings:DefaultConnection"] = target.ConnectionString,
            ["TestFixtures:DefaultPassword"] = "Local-Capacity-Only!2049",
            ["Jwt:Secret"] = new string('c', 64), ["Jwt:Issuer"] = "FSCM.API", ["Jwt:Audience"] = "FSCM.Clients"
        }).Build();
        var services = new ServiceCollection().AddLogging().AddSingleton<IConfiguration>(config);
        services.AddApplicationServices().AddPersistenceServices(config).AddInfrastructureServices(config);
        services.AddScoped<WorkflowDatabaseFixture>();
        await using var provider = services.BuildServiceProvider();
        await using var scope = provider.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<WorkflowDatabaseFixture>().SeedAsync();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var template = await db.SalesOrderRecords.FirstAsync();
        var product = await db.ProductRecords.SingleAsync(x => x.Sku == "SKU001");
        var batch = await db.BatchRecords.FirstAsync(x => x.ProductId == product.Id);
        var balance = await db.InventoryBalanceRecords.SingleAsync(x => x.BatchId == batch.Id);
        balance.PhysicalQuantity = balance.AvailableQuantity = 100;
        balance.ReservedQuantity = 0;
        batch.ExpirationDate = DateOnly.FromDateTime(DateTime.UtcNow.AddMonths(1));
        var price = await db.ProductPriceRecords.FirstAsync(x => x.ProductId == product.Id);
        SalesOrder Order(string code, bool demand = false, SalesOrder? parent = null)
        {
            var order = (SalesOrder)db.Entry(template).CurrentValues.ToObject();
            order.Id = Guid.NewGuid(); order.OrderCode = code; order.ClientOrderKey = Guid.NewGuid();
            order.Status = OrderStatuses.Allocating; order.IsDemandOrder = demand;
            order.ParentSalesOrderId = parent?.Id; order.DeliveryWaveId = null;
            order.FulfillmentWarehouseId = parent is null ? null : batch.WarehouseId;
            db.Add(order);
            db.Add(new SalesOrderLine { Id = Guid.NewGuid(), SalesOrderId = order.Id, ProductId = product.Id,
                ProductPriceId = price.Id, ProductPriceEffectiveFrom = price.EffectiveFrom, PricedAt = DateTimeOffset.UtcNow,
                LineNumber = 1, SkuSnapshot = product.Sku, ProductNameSnapshot = product.Name, OrderedQuantity = 40,
                MlorSourceScope = "GlobalDefault", MlorSourceVersion = 1, MlorMinimumLifeRatio = 0.5m, CreatedAt = DateTimeOffset.UtcNow });
            return order;
        }
        DeliveryWave Wave(SalesOrder parent, decimal quantity, string kind)
        {
            var plan = new DeliveryPlan { Id = Guid.NewGuid(), SalesOrderId = parent.Id, Status = "AwaitingApproval",
                CreatedAt = DateTimeOffset.UtcNow, UpdatedAt = DateTimeOffset.UtcNow };
            var wave = new DeliveryWave { Id = Guid.NewGuid(), DeliveryPlanId = plan.Id, Sequence = 1,
                WarehouseId = batch.WarehouseId, DeliveryDate = DateOnly.FromDateTime(DateTime.UtcNow) };
            db.AddRange(plan, wave);
            db.Add(new DeliveryWaveLine { Id = Guid.NewGuid(), DeliveryWaveId = wave.Id,
                ProductId = product.Id, Quantity = quantity, SourceKind = kind,
                SourceKey = kind == "Inventory" ? $"Inventory:{batch.Id}" : $"Production:{Guid.NewGuid()}" });
            return wave;
        }
        var root = Order("SO-CAPACITY-A", true);
        var otherRoot = Order("SO-CAPACITY-B", true);
        var futureRoot = Order("SO-CAPACITY-C", true);
        var legacy = Order("SO-CAPACITY-LEGACY");
        var ownWave = Wave(root, 40, "Inventory");
        Wave(otherRoot, 20, "Inventory");
        var futureWave = Wave(futureRoot, 40, "Production");
        var child = Order("DO-CAPACITY-A", parent: root);
        var futureChild = Order("DO-CAPACITY-C", parent: futureRoot);
        child.DeliveryWaveId = ownWave.Id; ownWave.ExecutionOrderId = child.Id;
        futureChild.DeliveryWaveId = futureWave.Id; futureWave.ExecutionOrderId = futureChild.Id;
        await db.SaveChangesAsync();
        async Task<decimal> Issuable(Guid orderId)
        {
            db.ChangeTracker.Clear();
            var context = await scope.ServiceProvider.GetRequiredService<IRealTimeAllocationStore>().LoadForUpdateAsync(orderId, default);
            return context!.Candidates.Single(x => x.Batch.Id == batch.Id).IssuableQuantity;
        }
        Assert.Equal(100, await Issuable(root.Id)); // FCFS replanning must inspect the raw pool.
        Assert.Equal(40, await Issuable(legacy.Id)); // Both awaiting-review waves already own capacity.
        Assert.Equal(40, await Issuable(child.Id)); // Own 40, never the entire free pool.
        Assert.Equal(0, await Issuable(futureChild.Id)); // Forecast does not authorize taking an unrelated batch.
        var parentHold = await db.DeliveryPlans.SingleAsync(p => p.SalesOrderId == root.Id);
        parentHold.HoldStatus = "Expired"; parentHold.HoldExpiresAt = DateTimeOffset.UtcNow.AddHours(-1);
        await db.SaveChangesAsync();
        Assert.Equal(40, await Issuable(legacy.Id)); // A captured, unallocated DO retains its own claim after parent hold expiry.
        foreach (var status in new[] { OrderStatuses.OutOfStock, OrderStatuses.AllocationFailed, OrderStatuses.AllocationConflict })
        {
            (await db.SalesOrderRecords.SingleAsync(x => x.Id == child.Id)).Status = status;
            await db.SaveChangesAsync();
            Assert.Equal(40, await Issuable(legacy.Id));
        }
        (await db.SalesOrderRecords.SingleAsync(x => x.Id == child.Id)).Status = OrderStatuses.Quoted;
        balance = await db.InventoryBalanceRecords.SingleAsync(x => x.Id == balance.Id);
        balance.ReservedQuantity = 40; balance.AvailableQuantity = 60;
        await db.SaveChangesAsync();
        Assert.Equal(40, await Issuable(legacy.Id)); // Actual reservation replaces the wave hold.
        Assert.Equal(60, await Issuable(root.Id));
        Assert.Equal(60, (await db.InventoryBalanceRecords.AsNoTracking().SingleAsync(x => x.Id == balance.Id)).AvailableQuantity);
        (await db.SalesOrderRecords.SingleAsync(x => x.Id == otherRoot.Id)).Status = OrderStatuses.Withdrawn;
        await db.SaveChangesAsync();
        Assert.Equal(60, await Issuable(legacy.Id));
    }
}
