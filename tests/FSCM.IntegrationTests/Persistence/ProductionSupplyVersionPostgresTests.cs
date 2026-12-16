using FSCM.Application;
using FSCM.Domain.Entities;
using FSCM.Infrastructure;
using FSCM.IntegrationTests.Fixtures;
using FSCM.Persistence;
using FSCM.Persistence.DbContexts;
using FSCM.Persistence.WarehouseWork;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;

namespace FSCM.IntegrationTests.Persistence;

public sealed class ProductionSupplyVersionPostgresTests
{
    [PostgresWorkflowFact]
    public async Task Version_tracks_published_revisions_and_acknowledged_receipts_only()
    {
        var target = new NpgsqlConnectionStringBuilder(Environment.GetEnvironmentVariable("FSCM_TEST_POSTGRES"));
        Assert.True(target.Host is "localhost" or "127.0.0.1");
        Assert.StartsWith("fscm_e2e_", target.Database);
        target.Database = $"fscm_e2e_supply_{Guid.NewGuid():N}";
        var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["ConnectionStrings:DefaultConnection"] = target.ConnectionString,
            ["TestFixtures:DefaultPassword"] = "Local-Supply-Only!2049",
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
            var reader = new ProductionSupplyVersion(db);
            Task<string> Version() => reader.ReadAsync(default);
            var now = DateTimeOffset.UtcNow;
            var month = new DateOnly(now.Year, now.Month, 1);
            var product = await db.ProductRecords.SingleAsync(x => x.Sku == "SKU001");
            var warehouse = await db.WarehouseRecords.SingleAsync(x => x.Code == "WH-HCM-01");
            var actor = await db.UserAccountRecords.SingleAsync(x => x.Email == "operator@fscm.local");

            ProductionPlan Draft(int revision)
            {
                var plan = new ProductionPlan { Id = Guid.NewGuid(), Period = "month", Revision = revision,
                    StartDate = month, EndDate = month.AddMonths(1).AddDays(-1), CreatedAt = now,
                    HistoryStart = month.AddMonths(-1), HistoryEnd = month.AddDays(-1), PlannedCartons = revision };
                db.Add(plan);
                db.Add(new ProductionPlanLine { PlanId = plan.Id, ProductId = product.Id, WarehouseId = warehouse.Id,
                    Sku = product.Sku, Month = month, HistoryMonth = plan.HistoryStart, PlannedCartons = revision,
                    DailyCartons = [revision] });
                return plan;
            }

            var initial = await Version();
            var first = Draft(1);
            await db.SaveChangesAsync();
            Assert.Equal(initial, await Version());
            first.Status = ProductionPlan.Published;
            await db.SaveChangesAsync();
            var published = await Version();
            Assert.NotEqual(initial, published);
            var next = Draft(2);
            await db.SaveChangesAsync();
            Assert.Equal(published, await Version());
            first.Status = ProductionPlan.Superseded;
            await db.SaveChangesAsync();
            Assert.NotEqual(published, await Version());
            next.Status = ProductionPlan.Published;
            await db.SaveChangesAsync();
            var revised = await Version();
            Assert.NotEqual(published, revised);

            var receipt = new WarehouseDocument { Id = Guid.NewGuid(), Code = "PNK-SUPPLY", WarehouseId = warehouse.Id,
                Kind = "Receipt", Reason = "Factory", Status = "Posted", OperationKey = "receive-supply",
                CreatedByUserId = actor.Id, CreatedAt = now, PostedAt = now };
            var batch = new FactoryProductionBatch { Id = Guid.NewGuid(), Code = "BID-SUPPLY", FactoryCode = "QA",
                ProductionLine = "A", DailySequence = 1, ProductId = product.Id, Sku = product.Sku, ProductName = product.Name,
                ProductionDate = month, ExpirationDate = month.AddDays(30), UnitsPerCarton = 48,
                OperationKey = "produce-supply", CreatedByUserId = actor.Id, CreatedAt = now };
            var pallet = new FactoryPallet { Id = Guid.NewGuid(), Code = "PID-SUPPLY", ProductionBatchId = batch.Id,
                DestinationWarehouseId = warehouse.Id, Status = "Received", ReceiptDocumentId = receipt.Id, ReceivedAt = now };
            var ack = new FactoryReceiptSync { PalletId = pallet.Id, ReceiptDocumentId = receipt.Id,
                WarehouseId = warehouse.Id, ReceivedAt = now };
            db.AddRange(receipt, batch, pallet, ack);
            await db.SaveChangesAsync();
            Assert.Equal(revised, await Version());
            ack.SyncedAt = now;
            await db.SaveChangesAsync();
            var received = await Version();
            Assert.NotEqual(revised, received);

            var supplement = new FactoryReceiptSupplementSync { ReceiptDocumentId = Guid.NewGuid(), ReceiptCode = "PNK-SUPP",
                OriginalReceiptDocumentId = receipt.Id, OriginalPalletId = pallet.Id, ReceivedPalletId = pallet.Id,
                WarehouseId = warehouse.Id, ReceivedAt = now, CoveredCartonCodes = ["CID-2"], ReceivedCartonCodes = ["CID-2"] };
            db.Add(supplement);
            await db.SaveChangesAsync();
            Assert.Equal(received, await Version());
            supplement.SyncedAt = now;
            await db.SaveChangesAsync();
            var supplemented = await Version();
            Assert.NotEqual(received, supplemented);
            Assert.Equal(supplemented, await Version());
        }
        finally { await db.Database.EnsureDeletedAsync(); }
    }
}
