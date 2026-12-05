using FSCM.Application;
using FSCM.Application.Features.QrLabels;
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

public sealed class ShipmentCartonReaderPostgresTests
{
    [PostgresWorkflowFact]
    public async Task Replacement_cartons_use_scoped_issue_history_without_a_picking_list()
    {
        var target = new Npgsql.NpgsqlConnectionStringBuilder(Environment.GetEnvironmentVariable("FSCM_TEST_POSTGRES"));
        Assert.True(target.Host is "localhost" or "127.0.0.1");
        Assert.StartsWith("fscm_e2e_", target.Database);
        target.Database = $"fscm_e2e_cartons_{Guid.NewGuid():N}";
        var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["ConnectionStrings:DefaultConnection"] = target.ConnectionString,
            ["TestFixtures:DefaultPassword"] = "Local-E2e-Only!2049",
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
            var order = await db.SalesOrderRecords.FirstAsync();
            var line = await db.SalesOrderLineRecords.FirstAsync(row => row.SalesOrderId == order.Id);
            var sourceLabel = await (from qr in db.BatchQrLabelRecords
                               join batch in db.BatchRecords on qr.BatchId equals batch.Id
                               where batch.ProductId == line.ProductId select qr).FirstAsync();
            var admin = await db.UserAccountRecords.FirstAsync(row => row.Role == SystemRoles.Admin);
            var actor = await db.RetailerRecords.Where(row => row.Id == order.RetailerId)
                .Select(row => row.UserAccountId!.Value).SingleAsync();
            var now = DateTimeOffset.UtcNow;
            var label = new BatchQrLabel { Id = Guid.NewGuid(), BatchId = sourceLabel.BatchId,
                CurrentWarehouseId = sourceLabel.CurrentWarehouseId, QrCode = "CID-RPL-READER-TEST",
                Quantity = 1, Status = QrLabelStatuses.Delivered, GeneratedAt = now, UpdatedAt = now };
            var receipt = new ReceiptConfirmation { Id = Guid.NewGuid(), SalesOrderId = order.Id,
                ConfirmedByRetailerUserId = actor, Status = "Confirmed", OperationKey = Guid.NewGuid().ToString(),
                RequestHash = "carton-reader", ConfirmedAt = now, CreatedAt = now };
            var claim = new ReceiptDiscrepancy { Id = Guid.NewGuid(), SalesOrderId = order.Id,
                ReceiptConfirmationId = receipt.Id, ReportedByRetailerUserId = actor, Status = "Approved",
                ResolutionType = "Replacement", RequestedQuantity = 2, ApprovedQuantity = 2, ReportedAt = now };
            var replacement = new ReplacementCase { Id = Guid.NewGuid(), ReceiptDiscrepancyId = claim.Id,
                WarehouseId = label.CurrentWarehouseId, ApprovedAt = now, CreatedAt = now, UpdatedAt = now };
            var shipment = new Shipment { Id = Guid.NewGuid(), ShipmentCode = "RPL-TEST-0001",
                SalesOrderId = order.Id, WarehouseId = label.CurrentWarehouseId, ReplacementCaseId = replacement.Id,
                Status = "Received", TotalQuantity = 2, ReceivedQuantity = 2, IssuedAt = now,
                CreatedAt = now, UpdatedAt = now };
            var store = new ShipmentStore(db);
            var before = await ShipmentCartonReader.ReadAsync(db, store, db.ShipmentRecords, order.Id, default);
            db.AddRange(receipt, claim, replacement, shipment, label);
            // Mutable label quantity/status must not replace the historical issued quantity.
            QrLabelEvent Issued(string reference, string type) => new()
            {
                Id = Guid.NewGuid(), BatchQrLabelId = label.Id, WarehouseId = shipment.WarehouseId,
                PerformedByUserId = admin.Id, OperationKey = Guid.NewGuid().ToString(), EventType = type,
                FromStatus = QrLabelStatuses.Available, ToStatus = QrLabelStatuses.Picked,
                Quantity = 2, ReferenceCode = reference, OccurredAt = now
            };
            db.AddRange(Issued(shipment.ShipmentCode, QrLabelEventTypes.Issued),
                Issued("RPL-OTHER", QrLabelEventTypes.Issued),
                Issued(shipment.ShipmentCode, QrLabelEventTypes.Picked));
            await db.SaveChangesAsync();
            var result = await ShipmentCartonReader.ReadAsync(db, store, db.ShipmentRecords, order.Id, default);
            var carton = Assert.Single(result.Cartons, row => row.ShipmentId == shipment.Id);
            Assert.Equal(label.QrCode, carton.CartonId);
            Assert.Equal(2m, carton.Quantity);
            Assert.Equal(line.SkuSnapshot, carton.Sku);
            Assert.Equal(line.ProductNameSnapshot, carton.ProductName);
            Assert.Equal(shipment.ShipmentCode, carton.DocumentCode);
            Assert.Equal(shipment.WarehouseId, carton.WarehouseId);
            Assert.NotNull(carton.ScannedAt);
            Assert.Equal(before.Cartons.OrderBy(row => row.Id),
                result.Cartons.Where(row => row.ShipmentId != shipment.Id).OrderBy(row => row.Id));
            var hidden = await ShipmentCartonReader.ReadAsync(db, store,
                db.ShipmentRecords.Where(row => row.Id != shipment.Id), order.Id, default);
            Assert.DoesNotContain(hidden.Cartons, row => row.ShipmentId == shipment.Id);
        }
        finally
        {
            await db.Database.EnsureDeletedAsync();
        }
    }
}
