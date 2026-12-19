using System.Net;
using System.Net.Http.Json;
using FSCM.Application;
using FSCM.Application.Features.DeliveryWaves;
using FSCM.Application.Features.Orders;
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

namespace FSCM.IntegrationTests.Persistence;

public sealed class DeliveryQuotePricingPostgresTests
{
    [PostgresWorkflowFact]
    public async Task Uses_each_source_date_at_the_existing_delivery_ETA_and_rejects_stale_or_ineligible_lots()
    {
        var target = new Npgsql.NpgsqlConnectionStringBuilder(Environment.GetEnvironmentVariable("FSCM_TEST_POSTGRES")!);
        Assert.True(target.Host is "127.0.0.1" or "localhost");
        Assert.StartsWith("fscm_e2e_", target.Database);
        target.Database += "_price_" + Guid.NewGuid().ToString("N")[..8];
        var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["ConnectionStrings:DefaultConnection"] = target.ConnectionString,
            ["TestFixtures:DefaultPassword"] = "Local-Price-Only!2049",
            ["Jwt:Secret"] = new string('c', 64), ["Jwt:Issuer"] = "FSCM.API", ["Jwt:Audience"] = "FSCM.Clients"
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
            var now = DateTimeOffset.UtcNow;
            var today = DateOnly.FromDateTime(now.ToOffset(TimeSpan.FromHours(7)).DateTime);
            var product = await db.ProductRecords.SingleAsync(x => x.Sku == "SKU001");
            product.ShelfLifeHours = 240;
            var batch = await db.BatchRecords.FirstAsync(x => x.ProductId == product.Id);
            batch.ProductionDate = today.AddDays(-3);
            batch.ExpirationDate = today.AddDays(7);
            var template = await db.SalesOrderRecords.FirstAsync();
            var root = (SalesOrder)db.Entry(template).CurrentValues.ToObject();
            root.Id = Guid.NewGuid(); root.OrderCode = "SO-PROJECT"; root.ClientOrderKey = Guid.NewGuid();
            root.Status = OrderStatuses.Allocating; root.IsDemandOrder = true;
            var price = await db.ProductPriceRecords.FirstAsync(x => x.ProductId == product.Id);
            var line = new SalesOrderLine { Id = Guid.NewGuid(), SalesOrderId = root.Id, ProductId = product.Id,
                ProductPriceId = price.Id, ProductPriceEffectiveFrom = price.EffectiveFrom, PricedAt = now,
                LineNumber = 1, SkuSnapshot = product.Sku, ProductNameSnapshot = product.Name, OrderedQuantity = 10,
                MlorSourceScope = "GlobalDefault", MlorSourceVersion = 1, MlorMinimumLifeRatio = 0.4m, CreatedAt = now,
                GrossAmount = 1_000_000m, DiscountAmount = 100_000m, NetAmount = 900_000m, UnitPrice = 100_000m };
            var plan = new DeliveryPlan { Id = Guid.NewGuid(), SalesOrderId = root.Id, CreatedAt = now, UpdatedAt = now };
            var wave = new DeliveryWave { Id = Guid.NewGuid(), DeliveryPlanId = plan.Id, Sequence = 1,
                WarehouseId = batch.WarehouseId, DeliveryDate = today.AddDays(3) };
            var supply = new ProductionDeliverySupply(Guid.NewGuid(), product.Id, batch.WarehouseId, 6, today.AddDays(2))
                { ProductionDate = today.AddDays(1), Version = 2 };
            var stock = new DeliveryWaveLine { Id = Guid.NewGuid(), DeliveryWaveId = wave.Id, ProductId = product.Id,
                Quantity = 4, SourceKind = "Inventory", SourceKey = $"Inventory:{batch.Id}" };
            var forecast = new DeliveryWaveLine { Id = Guid.NewGuid(), DeliveryWaveId = wave.Id, ProductId = product.Id,
                Quantity = 6, SourceKind = "Production", SourceKey = $"Production:{supply.Id}", SourceVersion = 2 };
            db.AddRange(root, line, plan, wave, stock, forecast);
            await db.SaveChangesAsync();
            using var client = new HttpClient(new SupplyHandler(supply)) { BaseAddress = new Uri("https://factory.test/") };
            var pricing = new DeliveryQuotePricing(db, new FactoryHttpGateway(client));
            var prices = await pricing.ProjectAsync(root.Id, now, default);
            Assert.Equal(2, prices.Length);
            Assert.All(prices, x => { Assert.True(x.MlorEligible); Assert.Equal(90_000m, x.BaseUnitPrice); });
            Assert.Equal(40m, prices.Single(x => x.WaveLineId == stock.Id).RemainingPercent);
            var future = prices.Single(x => x.WaveLineId == forecast.Id);
            Assert.Equal(80m, future.RemainingPercent);
            Assert.Equal(today.AddDays(11), future.ExpirationDate);
            forecast.SourceVersion = 3;
            await db.SaveChangesAsync();
            await Assert.ThrowsAsync<OrderOperationException>(() => pricing.ProjectAsync(root.Id, now, default));
            forecast.SourceVersion = 2;
            wave.DeliveryDate = today.AddDays(4);
            await db.SaveChangesAsync();
            await Assert.ThrowsAsync<OrderOperationException>(() => pricing.ProjectAsync(root.Id, now, default));
        }
        finally { await db.Database.EnsureDeletedAsync(); }
    }

    private sealed class SupplyHandler(ProductionDeliverySupply row) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = JsonContent.Create(new[] { row }) });
    }
}
