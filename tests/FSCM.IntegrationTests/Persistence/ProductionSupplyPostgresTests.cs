using System.Net;
using System.Net.Http.Json;
using FSCM.Application;
using FSCM.Application.Features.InternalTransfers;
using FSCM.Application.Features.InventoryLocks;
using FSCM.Domain.Entities;
using FSCM.Infrastructure;
using FSCM.IntegrationTests.Fixtures;
using FSCM.Persistence;
using FSCM.Persistence.DbContexts;
using FSCM.Persistence.ProductionPlanning;
using FSCM.Persistence.WarehouseWork;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace FSCM.IntegrationTests.Persistence;

public sealed class ProductionSupplyPostgresTests
{
    [PostgresWorkflowFact]
    public async Task Uses_issuable_balance_and_distinct_unreceived_dispatches_only()
    {
        var target = new Npgsql.NpgsqlConnectionStringBuilder(Environment.GetEnvironmentVariable("FSCM_TEST_POSTGRES"));
        Assert.True(target.Host is "localhost" or "127.0.0.1");
        Assert.StartsWith("fscm_e2e_", target.Database);
        target.Database = $"fscm_e2e_supply_{Guid.NewGuid():N}";
        var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["ConnectionStrings:DefaultConnection"] = target.ConnectionString,
            ["TestFixtures:DefaultPassword"] = "Local-E2e-Only!2049",
            ["Jwt:Secret"] = new string('r', 64), ["Jwt:Issuer"] = "FSCM.API", ["Jwt:Audience"] = "FSCM.Clients"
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
            var inventory = await (from batch in db.BatchRecords
                                   join product in db.ProductRecords on batch.ProductId equals product.Id
                                   join warehouse in db.WarehouseRecords on batch.WarehouseId equals warehouse.Id
                                   where product.Sku == "SKU001"
                                   select new { batch, warehouse.Code }).ToDictionaryAsync(x => x.Code, x => x.batch);
            var origin = inventory["WH-HCM-01"];
            var dest = inventory["WH-TD"];
            var now = DateTimeOffset.UtcNow;
            var today = DateOnly.FromDateTime(now.ToOffset(TimeSpan.FromHours(7)).DateTime);
            var transfer = new WarehouseTransfer
            {
                Id = Guid.NewGuid(), TransferCode = "TR-001", SourceWarehouseId = origin.WarehouseId,
                DestinationWarehouseId = dest.WarehouseId, CreatedByUserId = await db.UserAccountRecords.Select(x => x.Id).FirstAsync(),
                Status = InternalTransferStatuses.InTransit, DispatchedAt = now, Version = 1,
                CreatedAt = now, UpdatedAt = now, RequestedAt = now
            };
            db.AddRange(new InventoryLock
            {
                Id = Guid.NewGuid(), BatchId = origin.Id, WarehouseId = origin.WarehouseId, ProductId = origin.ProductId,
                LockedQuantity = 2, Reason = "Damaged", Status = InventoryLockStatuses.Active, Version = 1,
                CreatedAt = now, UpdatedAt = now
            }, transfer, new WarehouseTransferItem
            {
                Id = Guid.NewGuid(), WarehouseTransferId = transfer.Id, SourceBatchId = origin.Id,
                RequestedQuantity = 20, DispatchedQuantity = 20, ReceivedQuantity = 12,
                Status = InternalTransferStatuses.InTransit, CreatedAt = now, UpdatedAt = now
            });
            await db.SaveChangesAsync();
            var open = new FactoryInboundPallet(Guid.NewGuid(), "P-1", origin.WarehouseId, now,
                "FACTORY-1", "SKU001", "Milk", 15, today.AddDays(7));
            var handler = new DispatchHandler([
                open, open,
                open with { PalletId = Guid.NewGuid(), ReceiptDocumentId = Guid.NewGuid() },
                open with { PalletId = Guid.NewGuid(), DestinationWarehouseId = Guid.NewGuid() },
                open with { PalletId = Guid.NewGuid(), ExpirationDate = today.AddDays(-1) }
            ]);
            using var http = new HttpClient(handler) { BaseAddress = new Uri("https://factory.invalid/") };
            var reader = new ProductionSupplyReader(db, new FactoryHttpGateway(http));
            var snapshot = await reader.ReadAsync(today, today.AddMonths(1), default);
            Assert.Empty(snapshot.Warnings);
            Assert.Equal(1, handler.Calls);
            Assert.Equal(7, snapshot.ShelfLife[origin.ProductId].ShelfLifeDays);
            var sku = snapshot.Lots.Where(x => x.ProductId == origin.ProductId).ToArray();
            Assert.Equal(500 - 60 - 2, Assert.Single(sku, x => x.WarehouseId == origin.WarehouseId && x.DispatchedOn == null).Cartons);
            Assert.Equal(15, Assert.Single(sku, x => x.WarehouseId == origin.WarehouseId && x.DispatchedOn == today).Cartons);
            Assert.Equal(8, Assert.Single(sku, x => x.WarehouseId == dest.WarehouseId && x.DispatchedOn == today).Cartons);

            handler.Offline = true;
            transfer.ReceivedAt = now;
            await db.SaveChangesAsync();
            var fallback = await reader.ReadAsync(today, today.AddMonths(1), default);
            Assert.NotEmpty(fallback.Warnings);
            Assert.DoesNotContain(fallback.Lots, x => x.DispatchedOn != null);
        }
        finally
        {
            await db.Database.EnsureDeletedAsync();
        }
    }

    private sealed class DispatchHandler(FactoryInboundPallet[] rows) : HttpMessageHandler
    {
        public int Calls { get; private set; }
        public bool Offline { get; set; }
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Assert.Equal("/api/integration/dispatches", request.RequestUri!.AbsolutePath);
            Calls++;
            return Task.FromResult(new HttpResponseMessage(Offline ? HttpStatusCode.ServiceUnavailable : HttpStatusCode.OK)
            {
                Content = JsonContent.Create(rows)
            });
        }
    }
}
