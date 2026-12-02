using FSCM.Application;
using System.Net.Http.Json;
using FactoryDbContext = Fscm.Traceability.Data.FactoryDbContext;
using FactoryProductUnit = Fscm.Traceability.Models.FactoryProductUnit;
using FactoryCarton = Fscm.Traceability.Models.FactoryCarton;
using FactoryPallet = Fscm.Traceability.Models.FactoryPallet;
using FSCM.Application.Features.Inventory;
using FSCM.Application.Features.Picking;
using FSCM.Application.Features.QrLabels;
using FSCM.Application.Features.Orders;
using FSCM.Application.Features.Payments;
using FSCM.Application.Features.Quotes;
using FSCM.Application.Features.Refunds;
using FSCM.Application.Features.Shipments;
using FSCM.Domain.Authorization;
using FSCM.Domain.Entities;
using FSCM.Infrastructure;
using FSCM.Persistence;
using FSCM.Persistence.DbContexts;
using FSCM.Persistence.Shipments;
using FSCM.IntegrationTests.Fixtures;
using FSCM.Persistence.WarehouseWork;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace FSCM.IntegrationTests.Persistence;

public sealed class WarehouseDocumentsPostgresTests
{
    [PostgresWorkflowFact]
    [Trait("Report5Case", "UT-QR Label Service-UTCID01")]
    [Trait("Report5Case", "UT-QR Label Service-UTCID02")]
    [Trait("Report5Case", "UT-QR Label Service-UTCID03")]
    [Trait("Report5Case", "UT-QR Label Service-UTCID04")]
    public async Task Cartons_receive_transfer_and_grouped_order_issue_are_atomic_and_traceable()
    {
        var target = new Npgsql.NpgsqlConnectionStringBuilder(Environment.GetEnvironmentVariable("FSCM_TEST_POSTGRES"));
        // Remote runs require the runner to explicitly allow this host AND a fresh test database.
        var allowedRemoteHost = Environment.GetEnvironmentVariable("FSCM_TEST_POSTGRES_ALLOWED_HOST");
        Assert.True(target.Host is "127.0.0.1" or "localhost" ||
            !string.IsNullOrWhiteSpace(allowedRemoteHost) && target.Host == allowedRemoteHost,
            "Remote tests require FSCM_TEST_POSTGRES_ALLOWED_HOST matching the test server.");
        Assert.StartsWith("fscm_e2e_", target.Database);
        Assert.Matches("^fscm_e2e_[a-z0-9_]+$", target.Database!);
        target.Database += $"_warehouse_{Guid.NewGuid().ToString("N")[..12]}";
        var traceTarget = new Npgsql.NpgsqlConnectionStringBuilder(target.ConnectionString) { Database = target.Database + "_trace" };
        foreach (var database in new[] { target, traceTarget })
        {
            Assert.Matches("^fscm_e2e_[a-z0-9_]+$", database.Database!);
            var maintenanceTarget = new Npgsql.NpgsqlConnectionStringBuilder(database.ConnectionString) { Database = "postgres", Pooling = false };
            await using var maintenance = new Npgsql.NpgsqlConnection(maintenanceTarget.ConnectionString);
            await maintenance.OpenAsync();
            await using var exists = new Npgsql.NpgsqlCommand("SELECT EXISTS (SELECT 1 FROM pg_database WHERE datname = @name)", maintenance);
            exists.Parameters.AddWithValue("name", database.Database!);
            Assert.False((bool)(await exists.ExecuteScalarAsync())!, "Workflow tests require fresh databases; existing databases are never reused/deleted.");
            await using var create = new Npgsql.NpgsqlCommand($"CREATE DATABASE \"{database.Database}\"", maintenance) { CommandTimeout = 120 };
            await create.ExecuteNonQueryAsync();
        }
        var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> {
            ["ConnectionStrings:DefaultConnection"] = target.ConnectionString,
            ["ConnectionStrings:TraceabilityConnection"] = traceTarget.ConnectionString,
            ["TestFixtures:DefaultPassword"] = "Local-E2e-Only!2049", ["Jwt:Secret"] = new string('w', 64),
            ["Jwt:Issuer"] = "FSCM.API", ["Jwt:Audience"] = "FSCM.Clients"
        }).Build();
        var services = new ServiceCollection().AddLogging().AddSingleton<IConfiguration>(config);
        services.AddApplicationServices().AddPersistenceServices(config).AddInfrastructureServices(config);
        services.AddScoped<WorkflowDatabaseFixture>();
        // Source service runs in-process through its real HTTP pipeline and its own database.
        IServiceProvider? providerForFactory = null;
        await using var factoryApp = new StandaloneFactoryFixture(traceTarget.ConnectionString, new TestFactoryFscmGateway(() => providerForFactory!));
        var integrationClient = factoryApp.CreateClient();
        await using (var sourceScope = factoryApp.Services.CreateAsyncScope())
            Assert.Equal(traceTarget.Database, sourceScope.ServiceProvider.GetRequiredService<FactoryDbContext>().Database.GetDbConnection().Database);
        integrationClient.DefaultRequestHeaders.Add("X-Traceability-Key", StandaloneFactoryFixture.IntegrationKey);
        services.AddSingleton<IFactoryGateway>(new FactoryHttpGateway(integrationClient));
        await using var provider = services.BuildServiceProvider();
        providerForFactory = provider;
        await using (var scope = provider.CreateAsyncScope())
        {
            Assert.True(await scope.ServiceProvider.GetRequiredService<AppDbContext>().Database.CanConnectAsync(),
                "The freshly created test database must be reachable before migration/seeding.");
            await using var sourceContext = new FactoryDbContext(new DbContextOptionsBuilder<FactoryDbContext>().UseNpgsql(traceTarget.ConnectionString).Options);
            await sourceContext.Database.MigrateAsync();
            await scope.ServiceProvider.GetRequiredService<WorkflowDatabaseFixture>().SeedAsync();
        }
        async Task<T> Call<T>(Func<WarehouseWorkService, Task<T>> action)
        { await using var scope = provider.CreateAsyncScope(); return await action(scope.ServiceProvider.GetRequiredService<WarehouseWorkService>()); }
        async Task<T> Db<T>(Func<AppDbContext, Task<T>> action)
        { await using var scope = provider.CreateAsyncScope(); return await action(scope.ServiceProvider.GetRequiredService<AppDbContext>()); }
        async Task<T> FactoryDb<T>(Func<FactoryDbContext, Task<T>> action)
        { await using var context = new FactoryDbContext(new DbContextOptionsBuilder<FactoryDbContext>().UseNpgsql(traceTarget.ConnectionString).Options); return await action(context); }
        var keeper = await Db(db => db.UserAccountRecords.Where(u => u.Email == "warehouse.keeper@fscm.local").Select(u => u.Id).SingleAsync());
        var admin = await Db(db => db.UserAccountRecords.Where(u => u.Email == "admin@fscm.local").Select(u => u.Id).SingleAsync());
        Assert.True(await Db(db => (from permission in db.RolePermissionRecords
            join role in db.RoleDefinitionRecords on permission.RoleId equals role.Id
            where role.Code == SystemRoles.WarehouseKeeper && role.IsSystem &&
                permission.PermissionKey == "api:WarehouseDocuments.ListDocumentQuarantine"
            select permission).AnyAsync()));
        Assert.False(await Db(db => db.ScreenApiMappings.AnyAsync(mapping =>
            mapping.BusinessRole == SystemRoles.WarehouseKeeper &&
            mapping.ApiCode == "api:WarehouseDocuments.ResolveDocumentQuarantine")));
        var product = await Db(db => db.ProductRecords.Where(p => p.Sku == "SKU001").Select(p => p.Id).SingleAsync());
        var source = await Db(db => db.WarehouseRecords.Where(w => w.Code == "WH-HCM-01").Select(w => w.Id).SingleAsync());
        var destination = await Db(db => db.WarehouseRecords.Where(w => w.Id != source).Select(w => w.Id).FirstAsync());
        using var factoryUi = factoryApp.CreateClient();
        factoryUi.DefaultRequestHeaders.Add("X-Requested-With", "Traceability");
        using var login = await factoryUi.PostAsJsonAsync("/api/session/login", new { identifier = "admin-test", password = "test-only" });
        login.EnsureSuccessStatusCode();
        var factoryClient = new FactoryTestClient(factoryUi, provider);
        Task<T> Factory<T>(Func<FactoryTestClient, Task<T>> action) => action(factoryClient);
        async Task SetPackagingAsync(int cartonsPerPallet)
        {
            using var response = await factoryUi.PostAsJsonAsync("/api/standards/packaging", new
            { productId = product, cartonsPerPallet, unitsPerCarton = 12 });
            response.EnsureSuccessStatusCode();
        }
        await Db(async db => {
            if (!await db.UserWarehouseAssignmentRecords.AnyAsync(a => a.UserAccountId == keeper && a.WarehouseId == destination && a.IsActive))
            {
                var assignment = await db.UserWarehouseAssignmentRecords.SingleOrDefaultAsync(a => a.UserAccountId == keeper && a.WarehouseId == destination);
                if (assignment is null) db.UserWarehouseAssignmentRecords.Add(new() { Id = Guid.NewGuid(), UserAccountId = keeper,
                    WarehouseId = destination, AssignedAt = DateTimeOffset.UtcNow, IsActive = true });
                else assignment.IsActive = true;
                await db.SaveChangesAsync();
            }
            return 0;
        });
        var today = FactoryTraceabilityService.VietnamDate(DateTimeOffset.UtcNow);
        await SetPackagingAsync(3);
        var productionData = new SimulateProductionRequest("F01", "A", product, today.AddDays(-1), today.AddDays(6), 2, 3, 12);
        var productionId = await Factory(s => s.SimulateAsync(productionData, "production-key", admin, default));
        Assert.Equal(productionId, await Factory(s => s.SimulateAsync(productionData, "production-key", admin, default)));
        var produced = (await Factory(s => s.ListAsync(default))).Single(x => x.Batch.Id == productionId);
        Assert.Equal(6, produced.CartonCount); Assert.Equal(72, produced.UnitCount);
        var batchDetail = await Factory(s => s.DetailAsync(productionId, default));
        Assert.Equal(6, batchDetail.CartonCount); Assert.Equal(72, batchDetail.UnitCount);
        Assert.All(batchDetail.Pallets, p => { Assert.Equal(3, p.CartonCount); Assert.Equal(36, p.UnitCount); });
        var cartonPage1 = await Factory(s => s.MappingAsync(productionId, "cartons", 1, 2));
        var cartonPage2 = await Factory(s => s.MappingAsync(productionId, "cartons", 2, 2));
        Assert.Equal(6, cartonPage1.TotalCount); Assert.Equal(2, cartonPage1.Items.Length);
        Assert.Empty(cartonPage1.Items.Select(x => x.CartonCode).Intersect(cartonPage2.Items.Select(x => x.CartonCode)));
        var cartonForSerials = cartonPage1.Items[0];
        var serialPage = await Factory(s => s.MappingAsync(productionId, "units", 1, 50, cartonForSerials.PalletCode, cartonForSerials.CartonCode));
        Assert.Equal(12, serialPage.TotalCount); Assert.Equal(12, serialPage.Items.Length);
        Assert.All(serialPage.Items, x => { Assert.Equal(cartonForSerials.CartonCode, x.CartonCode); Assert.Equal(produced.Batch.Code, x.BatchCode); Assert.Equal("SKU001", x.Sku); Assert.NotNull(x.UnitCode); });
        Assert.Equal(0, await Db(db => db.BatchRecords.CountAsync(b => b.FactoryProductionBatchId == productionId)));
        var factoryData = new FactoryReceiptRequest(source, Note: "Nhà máy test");
        var receiptId = await Call(s => s.CreateFactoryAsync(factoryData, "factory-key", keeper, SystemRoles.WarehouseKeeper, default));
        Assert.Equal(receiptId, await Call(s => s.CreateFactoryAsync(factoryData, "factory-key", keeper, SystemRoles.WarehouseKeeper, default)));
        var receipt = await Call(s => s.GetAsync(receiptId, keeper, SystemRoles.WarehouseKeeper, default));
        Assert.Empty(receipt.Cartons); Assert.Empty(receipt.Lines);
        await Assert.ThrowsAsync<PickingOperationException>(() => Call(s => s.PostAsync(receiptId, receipt.Document.Version, keeper, SystemRoles.WarehouseKeeper, default)));
        await Assert.ThrowsAsync<PickingOperationException>(() => Call(s => s.ScanAsync(receiptId, "WRONG", receipt.Document.Version, keeper, SystemRoles.WarehouseKeeper, default)));
        await Assert.ThrowsAsync<PickingOperationException>(() => Call(s => s.ScanAsync(receiptId, produced.Pallets[0].Code, receipt.Document.Version, keeper, SystemRoles.WarehouseKeeper, default)));
        await Factory(s => s.DispatchAsync(productionId, source, default));
        var pendingFactory = await Call(s => s.PendingFactoryAsync(keeper, SystemRoles.WarehouseKeeper, default));
        Assert.Equal(2, pendingFactory.Count(p => produced.Pallets.Any(x => x.Id == p.PalletId)));
        Assert.All(pendingFactory, p => Assert.Equal(source, p.DestinationWarehouseId));
        Assert.Empty(await Call(s => s.PendingFactoryAsync(Guid.NewGuid(), SystemRoles.WarehouseKeeper, default)));
        var prepareData = new PrepareFactoryReceiptRequest(produced.Pallets[0].Code);
        await Assert.ThrowsAsync<PickingOperationException>(() => Call(s => s.PrepareFactoryAsync(prepareData, Guid.NewGuid(), SystemRoles.WarehouseKeeper, default)));
        var preparedReceipt = await Call(s => s.PrepareFactoryAsync(prepareData, keeper, SystemRoles.WarehouseKeeper, default));
        Assert.Equal(preparedReceipt, await Call(s => s.PrepareFactoryAsync(prepareData, keeper, SystemRoles.WarehouseKeeper, default)));
        var preparedWork = await Call(s => s.GetAsync(preparedReceipt, keeper, SystemRoles.WarehouseKeeper, default));
        Assert.Equal(source, preparedWork.Document.WarehouseId);
        Assert.Empty(preparedWork.Cartons);
        Assert.Equal(0, await Db(db => db.BatchRecords.CountAsync(b => b.FactoryProductionBatchId == productionId)));
        Assert.Equal(preparedReceipt, (await Call(s => s.PendingFactoryAsync(keeper, SystemRoles.WarehouseKeeper, default)))
            .Single(p => p.PalletId == produced.Pallets[0].Id).ReceiptDocumentId);
        await Assert.ThrowsAsync<PickingOperationException>(() => Call(s => s.PreviewPalletAsync(preparedReceipt, produced.Pallets[1].Code, keeper, SystemRoles.WarehouseKeeper, default)));
        await Assert.ThrowsAsync<PickingOperationException>(() => Call(s => s.ScanReceiptPalletAsync(preparedReceipt,
            new(produced.Pallets[1].Code, 1, "Camera"), keeper, SystemRoles.WarehouseKeeper, "Integration phone", default)));
        Assert.Empty(await Call(s => s.ReceiptScansAsync(preparedReceipt, keeper, SystemRoles.WarehouseKeeper, default)));
        await Assert.ThrowsAsync<PickingOperationException>(() => Call(s => s.ScanAsync(preparedReceipt, produced.Pallets[1].Code, 1, keeper, SystemRoles.WarehouseKeeper, default)));
        var wrongWarehouseReceipt = await Call(s => s.CreateFactoryAsync(new(destination), "wrong-wh-receipt", keeper, SystemRoles.WarehouseKeeper, default));
        await Assert.ThrowsAsync<PickingOperationException>(() => Call(s => s.ScanReceiptPalletAsync(wrongWarehouseReceipt,
            new(produced.Pallets[0].Code, 1, "Camera"), keeper, SystemRoles.WarehouseKeeper, "Integration phone", default)));
        await Assert.ThrowsAsync<PickingOperationException>(() => Call(s => s.ScanAsync(wrongWarehouseReceipt, produced.Pallets[0].Code, 1, keeper, SystemRoles.WarehouseKeeper, default)));
        foreach (var pallet in produced.Pallets)
        {
            receipt = await Call(s => s.GetAsync(receiptId, keeper, SystemRoles.WarehouseKeeper, default));
            var scan = await Call(s => s.ScanReceiptPalletAsync(receiptId, new(pallet.Code, receipt.Document.Version, "Camera"), keeper, SystemRoles.WarehouseKeeper, "Integration phone", default));
            var request = new InspectedPalletRequest(pallet.Code, scan.DocumentVersion,
                scan.Manifest!.Cartons.Select(c => new FSCM.Domain.Entities.ReceiptCartonInspection(c.Code, "Accepted", null, null)).ToArray(), scan.Id);
            await Call(s => s.ReceiveInspectedPalletAsync(receiptId, request, keeper, SystemRoles.WarehouseKeeper, default));
            await Call(s => s.ReceiveInspectedPalletAsync(receiptId, request, keeper, SystemRoles.WarehouseKeeper, default));
        }
        receipt = await Call(s => s.GetAsync(receiptId, keeper, SystemRoles.WarehouseKeeper, default));
        Assert.Equal(6, receipt.Cartons.Count);
        // Local receipt is authoritative while the external acknowledgement is still pending.
        Assert.Empty(await Call(s => s.PendingFactoryAsync(keeper, SystemRoles.WarehouseKeeper, default)));
        Assert.Equal(72, await FactoryDb(db => db.Set<FactoryProductUnit>().CountAsync()));
        Assert.Equal(0, await Db(db => db.Set<FSCM.Domain.Entities.FactoryProductUnit>().CountAsync()));
        Assert.Equal(2, await Db(db => db.Set<FSCM.Domain.Entities.FactoryReceiptSync>().CountAsync(x => x.SyncedAt == null)));
        var stockBeforeAck = await Db(db => new FactoryQrInventoryService(db).ListAsync(keeper, SystemRoles.WarehouseKeeper,
            source, produced.Batch.Code.ToLowerInvariant(), null, "Pending", 1, 2, default));
        Assert.Equal(6, stockBeforeAck.TotalCount);
        Assert.Equal(2, stockBeforeAck.Items.Length);
        Assert.All(stockBeforeAck.Items, row => {
            Assert.Equal(produced.Batch.Code, row.ProductionBatchCode);
            Assert.Equal(12, row.UnitsPerCarton);
            Assert.True(row.HasAcknowledgement);
            Assert.Null(row.SyncedAt);
            Assert.Equal(receipt.Document.Code, row.ReceiptCode);
        });
        Assert.Equal(0, (await Db(db => new FactoryQrInventoryService(db).ListAsync(Guid.NewGuid(), SystemRoles.WarehouseKeeper,
            null, null, null, null, 1, 50, default))).TotalCount);
        Assert.All(await FactoryDb(db => db.Set<FactoryPallet>().Where(x => x.ProductionBatchId == productionId).ToArrayAsync()), p => Assert.Equal("Dispatched", p.Status));
        await using (var syncScope = provider.CreateAsyncScope())
        {
            var dispatcher = syncScope.ServiceProvider.GetRequiredService<FactoryReceiptSyncDispatcher>();
            Assert.Equal(2, await dispatcher.DispatchAsync(default));
            Assert.Equal(0, await dispatcher.DispatchAsync(default));
        }
        Assert.All(await FactoryDb(db => db.Set<FactoryPallet>().Where(x => x.ProductionBatchId == productionId).ToArrayAsync()), p => Assert.Equal("Received", p.Status));
        Assert.Equal(6, (await Db(db => new FactoryQrInventoryService(db).ListAsync(admin, SystemRoles.Admin,
            source, produced.Batch.Code, null, "Synced", 1, 50, default))).TotalCount);
        var receivedBatchId = receipt.Lines.Single().BatchId!.Value;
        Assert.Equal(6, await Db(db => db.InventoryBalanceRecords.Where(b => b.BatchId == receivedBatchId).Select(b => b.PhysicalQuantity).SingleAsync()));
        await Call(s => s.PostAsync(receiptId, receipt.Document.Version, keeper, SystemRoles.WarehouseKeeper, default));
        await Call(s => s.PostAsync(receiptId, receipt.Document.Version, keeper, SystemRoles.WarehouseKeeper, default));
        // Another production batch with identical SKU and dates must remain distinct.
        await SetPackagingAsync(1);
        var secondProductionId = await Factory(s => s.SimulateAsync(productionData with { PalletCount = 1, CartonsPerPallet = 1 }, "production-key-2", admin, default));
        var second = (await Factory(s => s.ListAsync(default))).Single(x => x.Batch.Id == secondProductionId);
        Assert.NotEqual(produced.Batch.Code, second.Batch.Code);
        await Factory(s => s.DispatchAsync(secondProductionId, source, default));
        var receipt2 = await Call(s => s.CreateFactoryAsync(new(source), "factory-key-2", keeper, SystemRoles.WarehouseKeeper, default));
        var secondScan = await Call(s => s.ScanReceiptPalletAsync(receipt2, new(second.Pallets[0].Code, 1, "Camera"), keeper, SystemRoles.WarehouseKeeper, "Integration phone", default));
        await Call(s => s.ReceiveInspectedPalletAsync(receipt2, new(second.Pallets[0].Code, secondScan.DocumentVersion,
            secondScan.Manifest!.Cartons.Select(c => new FSCM.Domain.Entities.ReceiptCartonInspection(c.Code, "Accepted", null, null)).ToArray(), secondScan.Id), keeper, SystemRoles.WarehouseKeeper, default));
        Assert.Equal(2, await Db(db => db.BatchRecords.CountAsync(b => b.FactoryProductionBatchId == productionId || b.FactoryProductionBatchId == secondProductionId)));
        var traceUnit = await FactoryDb(db => db.Set<FactoryProductUnit>().Where(u => db.Set<FactoryCarton>()
            .Any(c => c.Id == u.CartonId && db.Set<FactoryPallet>().Any(p => p.Id == c.PalletId && p.ProductionBatchId == productionId))).FirstAsync());
        var trace = await Factory(s => s.TraceAsync(traceUnit.Code, admin, SystemRoles.Admin, default));
        Assert.Equal(productionId, trace.Batch.Id); Assert.Equal(12, trace.Units.Length);
        Assert.Single(trace.CurrentStock); Assert.Equal(source, trace.CurrentStock[0].WarehouseId);
        receipt = await Call(s => s.GetAsync(receiptId, keeper, SystemRoles.WarehouseKeeper, default));
        var batchId = receipt.Lines.Single().BatchId!.Value;
        Assert.Equal(6, await Db(db => db.InventoryBalanceRecords.Where(b => b.BatchId == batchId).Select(b => b.PhysicalQuantity).SingleAsync()));

        var cancelledRequestId = await Call(s => s.CreateRequestAsync(
            new(source, destination, "Transfer", [], [new(batchId, 2)], null), "cancel-transfer-request", admin, SystemRoles.Admin, default));
        var cancelledIssueId = await Call(s => s.CreateChildAsync(cancelledRequestId, "cancel-transfer-issue", keeper, SystemRoles.WarehouseKeeper, default));
        var cancelledIssue = await Call(s => s.GetAsync(cancelledIssueId, admin, SystemRoles.Admin, default));
        var staleVersion = cancelledIssue.Document.Version;
        var cancelledCartonCodes = receipt.Cartons.Take(2).Select(carton => carton.CartonId).ToArray();
        foreach (var cartonCode in cancelledCartonCodes)
        {
            await Call(s => s.ScanAsync(cancelledIssueId, cartonCode, cancelledIssue.Document.Version, keeper, SystemRoles.WarehouseKeeper, default));
            cancelledIssue = await Call(s => s.GetAsync(cancelledIssueId, admin, SystemRoles.Admin, default));
        }
        await Assert.ThrowsAsync<PickingOperationException>(() => Call(s => s.CancelRequestAsync(
            cancelledIssueId, cancelledIssue.Document.Version, keeper, SystemRoles.WarehouseKeeper, default)));
        await Assert.ThrowsAsync<PickingOperationException>(() => Call(s => s.CancelRequestAsync(
            cancelledIssueId, staleVersion, admin, SystemRoles.Admin, default)));
        for (var replay = 0; replay < 2; replay++)
            Assert.Equal(cancelledIssueId, await Call(s => s.CancelRequestAsync(
                cancelledIssueId, cancelledIssue.Document.Version, admin, SystemRoles.Admin, default)));

        var cancelledRequest = await Call(s => s.GetAsync(cancelledRequestId, admin, SystemRoles.Admin, default));
        cancelledIssue = await Call(s => s.GetAsync(cancelledIssueId, admin, SystemRoles.Admin, default));
        Assert.Equal("Cancelled", cancelledRequest.Document.Status);
        Assert.Equal("Cancelled", cancelledIssue.Document.Status);
        Assert.Equal(cancelledCartonCodes.Order(), cancelledIssue.Cartons.Select(c => c.CartonId).Order());
        Assert.All(cancelledIssue.Cartons, carton => Assert.NotNull(carton.ScannedAt));
        foreach (var attemptedVersion in new[] { cancelledIssue.Document.Version, staleVersion })
        {
            await Assert.ThrowsAsync<PickingOperationException>(() => Call(s =>
                s.PostAsync(cancelledIssueId, attemptedVersion, keeper, SystemRoles.WarehouseKeeper, default)));
            await Assert.ThrowsAsync<PickingOperationException>(() => Call(s =>
                s.ScanAsync(cancelledIssueId, cancelledCartonCodes[0], attemptedVersion, keeper, SystemRoles.WarehouseKeeper, default)));
        }
        var releasedBalance = await Db(db => db.InventoryBalanceRecords.SingleAsync(b => b.BatchId == batchId));
        Assert.Equal(6, releasedBalance.PhysicalQuantity);
        Assert.Equal(6, releasedBalance.AvailableQuantity);
        Assert.Equal(0, releasedBalance.ReservedQuantity);
        Assert.All(await Db(db => db.BatchQrLabelRecords.Where(l => cancelledCartonCodes.Contains(l.QrCode)).ToArrayAsync()),
            label => Assert.Equal("Available", label.Status));
        Assert.Equal(2, await Db(db => db.QrLabelEventRecords.CountAsync(
            e => e.ReferenceCode == cancelledIssue.Document.Code && e.EventType == "Unpicked")));

        var req = await Call(s => s.CreateRequestAsync(new(source, destination, "Transfer", [], [new(batchId, 2)], null), "transfer-key", admin, SystemRoles.Admin, default));
        Assert.Equal(2, await Db(db => db.InventoryBalanceRecords.Where(b => b.BatchId == batchId).Select(b => b.ReservedQuantity).SingleAsync()));
        var issueId = await Call(s => s.CreateChildAsync(req, "issue-key", keeper, SystemRoles.WarehouseKeeper, default));
        var draftIssue = await Call(s => s.GetAsync(issueId, keeper, SystemRoles.WarehouseKeeper, default));
        Assert.Equal("Issue", draftIssue.Document.Kind);
        Assert.StartsWith("PXK-", draftIssue.Document.Code);
        Assert.Empty(draftIssue.Cartons);
        await Assert.ThrowsAsync<PickingOperationException>(() => Call(s => s.PostAsync(issueId, draftIssue.Document.Version, keeper, SystemRoles.WarehouseKeeper, default)));

        await Assert.ThrowsAsync<PickingOperationException>(() => Call(s => s.CreateChildAsync(req, "issue-other", keeper, SystemRoles.WarehouseKeeper, default)));
        foreach (var carton in receipt.Cartons.Take(2))
        {
            var issue = await Call(s => s.GetAsync(issueId, keeper, SystemRoles.WarehouseKeeper, default));
            await Call(s => s.ScanAsync(issueId, carton.CartonId, issue.Document.Version, keeper, SystemRoles.WarehouseKeeper, default));
        }
        var ready = await Call(s => s.GetAsync(issueId, keeper, SystemRoles.WarehouseKeeper, default));
        issueId = await Call(s => s.PostAsync(issueId, ready.Document.Version, keeper, SystemRoles.WarehouseKeeper, default));
        var postedTransferIssue = await Call(s => s.GetAsync(issueId, admin, SystemRoles.Admin, default));
        await Assert.ThrowsAsync<PickingOperationException>(() => Call(s => s.CancelRequestAsync(
            issueId, postedTransferIssue.Document.Version, admin, SystemRoles.Admin, default)));
        Assert.Equal(4, await Db(db => db.InventoryBalanceRecords.Where(b => b.BatchId == batchId).Select(b => b.PhysicalQuantity).SingleAsync()));
        var dispatch = await Db(db => db.Set<WarehouseTransfer>().SingleAsync(x => x.SourceIssueDocumentId == issueId));
        Assert.Equal("Approved", dispatch.Status);
        var dispatchDate = dispatch.CreatedAt.ToOffset(TimeSpan.FromHours(7));
        Assert.Matches($"^DPL-{dispatchDate:yyyyMMdd}-[0-9]{{4,}}$", dispatch.TransferCode);
        Assert.Equal("Approved", (await Call(s => s.GetAsync(issueId, keeper, SystemRoles.WarehouseKeeper, default))).TransportStatus);
        await Assert.ThrowsAsync<PickingOperationException>(() =>
            Call(s => s.CreateChildAsync(issueId, "inbound-before-assignment", keeper, SystemRoles.WarehouseKeeper, default)));
        var driver = await Db(db => db.DriverRecords.SingleAsync(x => x.WarehouseId == source && x.IsActive));
        var vehicle = await Db(db => db.VehicleRecords.SingleAsync(x => x.WarehouseId == source && x.IsActive));
        Assert.True(await Call(s => s.AssignTransferTransportAsync(
            dispatch.Id, driver.Id, vehicle.Id, dispatch.Version, admin, SystemRoles.Admin, default)));
        Assert.Equal("InTransit", (await Call(s => s.GetAsync(issueId, keeper, SystemRoles.WarehouseKeeper, default))).TransportStatus);
        var inboundId = await Call(s => s.CreateChildAsync(issueId, "inbound-key", keeper, SystemRoles.WarehouseKeeper, default));
        var inbound = await Call(s => s.GetAsync(inboundId, keeper, SystemRoles.WarehouseKeeper, default));
        var firstArrival = true;
        var movedCarton = inbound.Cartons.First().CartonId;
        foreach (var carton in inbound.Cartons)
        {
            inbound = await Call(s => s.GetAsync(inboundId, keeper, SystemRoles.WarehouseKeeper, default));
            await Call(s => s.ScanAsync(inboundId, carton.CartonId, inbound.Document.Version, keeper, SystemRoles.WarehouseKeeper, default));
            if (!firstArrival) continue;
            firstArrival = false;
            var scanned = await Call(s => s.GetAsync(inboundId, keeper, SystemRoles.WarehouseKeeper, default));
            await Call(s => s.PostAsync(inboundId, scanned.Document.Version, keeper, SystemRoles.WarehouseKeeper, default));
            await Call(s => s.PostAsync(inboundId, scanned.Document.Version, keeper, SystemRoles.WarehouseKeeper, default));
            var partial = await Call(s => s.GetAsync(inboundId, keeper, SystemRoles.WarehouseKeeper, default));
            Assert.Equal("Open", partial.Document.Status);
            Assert.Equal("InTransit", partial.TransportStatus);
            Assert.Single(partial.Cartons, c => c.ReceiptDisposition == "Accepted");
            Assert.Single(partial.Cartons, c => c.ResolvedAt is null);
            Assert.Equal(1, await Db(db => db.InventoryBalanceRecords.Where(b => b.BatchId == partial.Lines.Single().BatchId)
                .Select(b => b.PhysicalQuantity).SingleAsync()));
        }
        inbound = await Call(s => s.GetAsync(inboundId, keeper, SystemRoles.WarehouseKeeper, default));
        await Call(s => s.PostAsync(inboundId, inbound.Document.Version, keeper, SystemRoles.WarehouseKeeper, default));
        inbound = await Call(s => s.GetAsync(inboundId, keeper, SystemRoles.WarehouseKeeper, default));
        Assert.Equal("Received", inbound.TransportStatus);
        Assert.Equal(today.AddDays(-1), inbound.Lines.Single().ProductionDate);
        var movedId = inbound.Lines.Single().BatchId!.Value;
        Assert.Equal(2, await Db(db => db.InventoryBalanceRecords.Where(b => b.BatchId == movedId).Select(b => b.PhysicalQuantity).SingleAsync()));
        Assert.All(await Db(db => db.BatchQrLabelRecords.Where(l => l.BatchId == movedId && l.QrCode.StartsWith("CID-")).ToArrayAsync()), l => Assert.Equal(1, l.Quantity));
        Assert.Equal(productionId, await Db(db => db.BatchRecords.Where(b => b.Id == movedId).Select(b => b.FactoryProductionBatchId).SingleAsync()));
        var movedTrace = await Factory(s => s.TraceAsync(movedCarton, admin, SystemRoles.Admin, default));
        Assert.Equal(destination, movedTrace.CurrentStock.Single().WarehouseId);
        Assert.Collection(movedTrace.History,
            entry => Assert.Equal((receipt.Document.Code, "Posted"), (entry.Code, entry.Status)),
            entry => Assert.Equal((cancelledIssue.Document.Code, "Cancelled"), (entry.Code, entry.Status)),
            entry => Assert.Equal((postedTransferIssue.Document.Code, "Posted"), (entry.Code, entry.Status)),
            entry => Assert.Equal((inbound.Document.Code, "Posted"), (entry.Code, entry.Status)));
        var movedInventory = await Db(db => new FactoryQrInventoryService(db).ListAsync(admin, SystemRoles.Admin,
            destination, movedCarton, "Available", null, 1, 50, default));
        var movedRow = Assert.Single(movedInventory.Items);
        Assert.Equal(movedId, movedRow.StockBatchId);
        Assert.Equal(produced.Batch.Code, movedRow.ProductionBatchCode);
        Assert.Contains(movedRow.PalletCode, produced.Pallets.Select(p => p.Code));
        // Use real allocation/quote/PO creation for two orders; isolate this product to the source warehouse.
        await Db(async db => {
            foreach (var b in await db.InventoryBalanceRecords.Where(b => db.BatchRecords.Any(x => x.Id == b.BatchId && x.ProductId == product)).ToArrayAsync())
            { b.PhysicalQuantity = b.BatchId == batchId ? 4 : 0; b.ReservedQuantity = 0; b.AvailableQuantity = b.PhysicalQuantity; b.Version++; }
            var retailer = await db.RetailerRecords.SingleAsync(r => r.Code == "10004127");
            retailer.CreditLimit = 100_000_000m;
            var destinationMap = await db.MapLocationRecords.SingleAsync(l => l.RetailerId == retailer.Id);
            var sourceMap = await db.MapLocationRecords.SingleAsync(l => l.WarehouseId == source);
            sourceMap.Latitude = destinationMap.Latitude + 0.001m; sourceMap.Longitude = destinationMap.Longitude + 0.001m;
            foreach (var route in await db.MapDistanceCacheRecords.Where(r => r.RetailerId == retailer.Id && r.WarehouseId == source && r.IsActive).ToArrayAsync())
                route.DistanceMeters = 1000;
            await db.SaveChangesAsync(); return 0;
        });
        var orderIds = new List<Guid>();
        for (var i = 0; i < 2; i++)
        {
            await using var scope = provider.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var sales = await db.UserAccountRecords.SingleAsync(u => u.Email == "sales@fscm.local");
            var retailer = await db.RetailerRecords.SingleAsync(r => r.Code == "10004127");
            var order = await scope.ServiceProvider.GetRequiredService<OrderService>().CreateAsync(new(Guid.NewGuid(), retailer.Id,
                OrderPaymentMethods.Credit, null, null, "Grouped work test", [new(product, 1)]), sales.Id, default);
            Assert.Equal(OrderStatuses.Quoted, order.Status);
            var quoteService = scope.ServiceProvider.GetRequiredService<QuoteService>();
            var quote = (await quoteService.ListForOrderAsync(order.Id, retailer.UserAccountId!.Value, SystemRoles.Retailer, default)).Single();
            await Assert.ThrowsAsync<PickingOperationException>(() => Call(s => s.CreateRequestAsync(
                new(source, null, "Order", [order.Id], [], null), $"before-accept-{i}", admin, SystemRoles.Admin, default)));
            await quoteService.AcceptAsync(quote.Id, quote.Version, OrderPaymentMethods.Credit, retailer.UserAccountId.Value, SystemRoles.Retailer, default);
            orderIds.Add(order.Id);
        }
        var grouped = await Call(s => s.CreateRequestAsync(new(source, null, "Order", orderIds.ToArray(), [], null), "orders-key", admin, SystemRoles.Admin, default));
        var groupedIssueId = await Call(s => s.CreateChildAsync(grouped, "grouped-issue", keeper, SystemRoles.WarehouseKeeper, default));
        var openBeforeInvalidScan = await Call(s => s.GetAsync(groupedIssueId, keeper, SystemRoles.WarehouseKeeper, default));
        var shortageLine = openBeforeInvalidScan.Lines.First();
        var shortageOrder = shortageLine.SalesOrderId!.Value;
        var retailerOwner = await Db(db => db.UserAccountRecords.Where(row => row.Email == "retailer@fscm.local")
            .Select(row => row.Id).SingleAsync());
        var original = await Db(db => db.BatchRecords.SingleAsync(row => row.Id == shortageLine.BatchId));
        var alternateCode = "LOT-E2E-SUBSTITUTE";
        await Db(async db =>
        {
            var alternateId = Guid.NewGuid();
            // A different code alone is not a different lot: the database also
            // requires a unique warehouse/product/production/expiration tuple.
            var alternateExpiration = original.ExpirationDate.AddDays(1);
            while (await db.BatchRecords.AnyAsync(row => row.WarehouseId == source && row.ProductId == product &&
                row.ProductionDate == original.ProductionDate && row.ExpirationDate == alternateExpiration))
                alternateExpiration = alternateExpiration.AddDays(1);
            db.BatchRecords.Add(new Batch { Id = alternateId, BatchCode = alternateCode, WarehouseId = source,
                ProductId = product, Quantity = 1, ProductionDate = original.ProductionDate, ExpirationDate = alternateExpiration,
                StockStatus = original.StockStatus, ExpiryStatus = original.ExpiryStatus, CreatedAt = DateTimeOffset.UtcNow,
                UpdatedAt = DateTimeOffset.UtcNow });
            db.InventoryBalanceRecords.Add(new InventoryBalance { Id = Guid.NewGuid(), BatchId = alternateId, PhysicalQuantity = 1,
                AvailableQuantity = 1, UpdatedAt = DateTimeOffset.UtcNow });
            return await db.SaveChangesAsync();
        });
        await Call(s => s.ReportPickingShortageAsync(groupedIssueId, new(shortageLine.Id, 1, "Thiếu tại vị trí soạn",
            openBeforeInvalidScan.Document.Version), keeper, SystemRoles.WarehouseKeeper, default));
        var shortage = Assert.Single(await Call(s => s.ListOpenPickingShortagesAsync(SystemRoles.Admin, default)));
        var offer = await Call(s => s.ProposePickingLotAsync(groupedIssueId, shortage.Shortage.Id,
            new(alternateCode, shortage.DocumentVersion), admin, SystemRoles.Admin, default));
        Assert.Equal(offer, Assert.Single(await Call(s => s.ListPickingLotOffersAsync(shortageOrder, retailerOwner, SystemRoles.Retailer, default))));
        await Assert.ThrowsAsync<PickingOperationException>(() => Call(s =>
            s.DecidePickingLotAsync(shortageOrder, offer.Id, new(true), admin, SystemRoles.Admin, default)));
        Assert.Equal(original.Id, (await Call(s => s.GetAsync(groupedIssueId, keeper, SystemRoles.WarehouseKeeper, default)))
            .Lines.Single(row => row.Id == shortageLine.Id).BatchId);
        Assert.True(await Call(s => s.DecidePickingLotAsync(shortageOrder, offer.Id, new(true), retailerOwner, SystemRoles.Retailer, default)));
        Assert.True(await Call(s => s.DecidePickingLotAsync(shortageOrder, offer.Id, new(true), retailerOwner, SystemRoles.Retailer, default)));
        var swapped = await Call(s => s.GetAsync(groupedIssueId, keeper, SystemRoles.WarehouseKeeper, default));
        Assert.Equal(alternateCode, swapped.Lines.Single(row => row.Id == shortageLine.Id).BatchCode);
        var restoreOffer = await Call(s => s.ProposePickingLotAsync(groupedIssueId, shortage.Shortage.Id,
            new(original.BatchCode, swapped.Document.Version), admin, SystemRoles.Admin, default));
        Assert.Equal(offer.LockedAmount, restoreOffer.LockedAmount);
        Assert.True(await Call(s => s.DecidePickingLotAsync(shortageOrder, restoreOffer.Id, new(true), retailerOwner, SystemRoles.Retailer, default)));
        openBeforeInvalidScan = await Call(s => s.GetAsync(groupedIssueId, keeper, SystemRoles.WarehouseKeeper, default));
        var physicalBeforeInvalidScan = await Db(db => db.InventoryBalanceRecords.Where(b => b.BatchId == batchId)
            .Select(b => b.PhysicalQuantity).SingleAsync());
        await Assert.ThrowsAsync<PickingOperationException>(() => Call(s => s.ScanAsync(groupedIssueId,
            "CID-NOT-IN-PXK", openBeforeInvalidScan.Document.Version, keeper, SystemRoles.WarehouseKeeper, default)));
        var openAfterInvalidScan = await Call(s => s.GetAsync(groupedIssueId, keeper, SystemRoles.WarehouseKeeper, default));
        Assert.Equal(groupedIssueId, openAfterInvalidScan.Document.Id);
        Assert.Equal("Open", openAfterInvalidScan.Document.Status);
        Assert.Empty(openAfterInvalidScan.Cartons);
        Assert.Equal(physicalBeforeInvalidScan, await Db(db => db.InventoryBalanceRecords.Where(b => b.BatchId == batchId)
            .Select(b => b.PhysicalQuantity).SingleAsync()));
        // Regroup exact factory cartons, then exercise both pallet modes through real sales allocations.
        var orderPallet = await Call(s => s.CreateWarehousePalletAsync(new(Guid.NewGuid(), source), keeper, SystemRoles.WarehouseKeeper, default));
        var orderCartonCodes = receipt.Cartons.Skip(2).Take(2).Select(c => c.CartonId).ToArray();
        async Task MoveOrderCarton(string code)
        {
            var sourceCode = await Db(db => (from label in db.BatchQrLabelRecords
                join pallet in db.Set<WarehousePallet>() on label.CurrentPalletId equals (Guid?)pallet.Id
                where label.QrCode == code select pallet.Code).SingleAsync());
            var sourcePallet = await Call(s => s.WarehousePalletDetailAsync(source, sourceCode, keeper, SystemRoles.WarehouseKeeper, default));
            orderPallet = await Call(s => s.WarehousePalletDetailAsync(source, orderPallet.Code, keeper, SystemRoles.WarehouseKeeper, default));
            orderPallet = await Call(s => s.MoveWarehousePalletAsync(new(Guid.NewGuid(), source, sourceCode, orderPallet.Code,
                sourcePallet.ContentToken, orderPallet.ContentToken, [code], false), keeper, SystemRoles.WarehouseKeeper, default));
        }
        foreach (var code in orderCartonCodes) await MoveOrderCarton(code);
        var fullOrderPick = new PickWarehousePalletRequest(Guid.NewGuid(), orderPallet.Code, orderPallet.ContentToken,
            "Full", 2, [], openAfterInvalidScan.Document.Version);
        await Call(s => s.PickWarehousePalletAsync(groupedIssueId, fullOrderPick, keeper, SystemRoles.WarehouseKeeper, default));
        foreach (var code in orderCartonCodes)
        {
            var current = await Call(s => s.GetAsync(groupedIssueId, keeper, SystemRoles.WarehouseKeeper, default));
            await Call(s => s.RemoveCartonAsync(groupedIssueId, code, null, "Kiểm thử soạn lại pallet", current.Document.Version,
                keeper, SystemRoles.WarehouseKeeper, default));
        }
        var retainedOrderCode = receipt.Cartons.Skip(4).First().CartonId;
        await MoveOrderCarton(retainedOrderCode);
        var beforeNegativeOrder = await Call(s => s.GetAsync(groupedIssueId, keeper, SystemRoles.WarehouseKeeper, default));
        orderPallet = await Call(s => s.PickingPalletAsync(groupedIssueId, orderPallet.Code, keeper, SystemRoles.WarehouseKeeper, default));
        var negativeOrderPick = new PickWarehousePalletRequest(Guid.NewGuid(), orderPallet.Code, orderPallet.ContentToken,
            "Negative", 2, [retainedOrderCode], beforeNegativeOrder.Document.Version);
        await Call(s => s.PickWarehousePalletAsync(groupedIssueId, negativeOrderPick, keeper, SystemRoles.WarehouseKeeper, default));
        await Call(s => s.PickWarehousePalletAsync(groupedIssueId, negativeOrderPick, keeper, SystemRoles.WarehouseKeeper, default));
        var afterNegativeOrder = await Call(s => s.GetAsync(groupedIssueId, keeper, SystemRoles.WarehouseKeeper, default));
        Assert.Equal(orderCartonCodes.Order(), afterNegativeOrder.Cartons.Select(c => c.CartonId).Order());
        Assert.All(afterNegativeOrder.Cartons, c => Assert.Equal("NegativePallet", c.ScanMethod));
        Assert.Equal(retainedOrderCode, Assert.Single((await Call(s => s.WarehousePalletDetailAsync(source, orderPallet.Code,
            keeper, SystemRoles.WarehouseKeeper, default))).Cartons).Code);
        Assert.Equal(physicalBeforeInvalidScan, await Db(db => db.InventoryBalanceRecords.Where(b => b.BatchId == batchId)
            .Select(b => b.PhysicalQuantity).SingleAsync()));
        foreach (var carton in receipt.Cartons.Skip(2).Take(2))
        {
            var issue = await Call(s => s.GetAsync(groupedIssueId, keeper, SystemRoles.WarehouseKeeper, default));
            await Call(s => s.ScanAsync(groupedIssueId, carton.CartonId, issue.Document.Version, keeper, SystemRoles.WarehouseKeeper, default));
            await Call(s => s.ScanAsync(groupedIssueId, carton.CartonId, issue.Document.Version, keeper, SystemRoles.WarehouseKeeper, default));
        }
        var prepared = await Call(s => s.GetAsync(groupedIssueId, keeper, SystemRoles.WarehouseKeeper, default));
        Assert.Equal("Prepared", prepared.Document.Status);
        Assert.Equal("Issue", prepared.Document.Kind);
        Assert.StartsWith("PXK-", prepared.Document.Code);
        Assert.Equal(2, prepared.Cartons.Count);
        var originalCarton = prepared.Cartons.First().CartonId;
        await Assert.ThrowsAsync<PickingOperationException>(() => Call(s => s.RemoveCartonAsync(groupedIssueId,
            originalCarton, "CID-NOT-FOUND", "Invalid replacement", prepared.Document.Version, keeper, SystemRoles.WarehouseKeeper, default)));
        await Call(s => s.RemoveCartonAsync(groupedIssueId, originalCarton, null, "Recount", prepared.Document.Version, keeper, SystemRoles.WarehouseKeeper, default));
        var reopened = await Call(s => s.GetAsync(groupedIssueId, keeper, SystemRoles.WarehouseKeeper, default));
        Assert.Equal("Open", reopened.Document.Status);
        Assert.DoesNotContain(reopened.Cartons, c => c.CartonId == originalCarton);
        await using (var readScope = provider.CreateAsyncScope())
        {
            var listId = prepared.Lines.Single(l => l.Id == prepared.Cartons.Single(c => c.CartonId == originalCarton).LineId).PickingListId;
            var shipmentId = await Db(db => db.ShipmentRecords.Where(x => x.PickingListId == listId).Select(x => x.Id).SingleAsync());
            var shipmentStore = readScope.ServiceProvider.GetRequiredService<FSCM.Application.Features.Shipments.IShipmentStore>();
            var labels = await shipmentStore.ListLabelsAsync(shipmentId, false, default);
            Assert.DoesNotContain(labels, x => x.Label.QrCode == originalCarton);
        }

        await Call(s => s.ScanAsync(groupedIssueId, originalCarton, reopened.Document.Version, keeper, SystemRoles.WarehouseKeeper, default));
        prepared = await Call(s => s.GetAsync(groupedIssueId, keeper, SystemRoles.WarehouseKeeper, default));
        Assert.Equal("Prepared", prepared.Document.Status);

        var replacementCode = receipt.Cartons.Skip(4).First().CartonId;
        await Call(s => s.RemoveCartonAsync(groupedIssueId, originalCarton, replacementCode, "Replace carton",
            prepared.Document.Version, keeper, SystemRoles.WarehouseKeeper, default));
        prepared = await Call(s => s.GetAsync(groupedIssueId, keeper, SystemRoles.WarehouseKeeper, default));
        Assert.Equal("Prepared", prepared.Document.Status);
        Assert.DoesNotContain(prepared.Cartons, c => c.CartonId == originalCarton);
        Assert.Contains(prepared.Cartons, c => c.CartonId == replacementCode);
        Assert.Equal("Available", await Db(db => db.BatchQrLabelRecords.Where(l => l.QrCode == originalCarton).Select(l => l.Status).SingleAsync()));
        Assert.Equal(4, await Db(db => db.InventoryBalanceRecords.Where(b => b.BatchId == batchId).Select(b => b.PhysicalQuantity).SingleAsync()));

        await Call(s => s.RemoveCartonAsync(groupedIssueId, replacementCode, null, "Damaged carton",
            prepared.Document.Version, keeper, SystemRoles.WarehouseKeeper, default, "Q-PICK"));
        var heldPicking = await Call(s => s.GetAsync(groupedIssueId, keeper, SystemRoles.WarehouseKeeper, default));
        var held = Assert.Single(await Call(s => s.ListDocumentQuarantineAsync(groupedIssueId, keeper, SystemRoles.WarehouseKeeper, default)));
        Assert.Equal("Q-PICK", held.Location);
        Assert.Equal(QrLabelStatuses.Quarantined, await Db(db => db.BatchQrLabelRecords
            .Where(l => l.QrCode == replacementCode).Select(l => l.Status).SingleAsync()));
        var release = new ResolveDocumentQuarantineRequest(heldPicking.Document.Version, held.Id, true, "QA inspection passed");
        await Assert.ThrowsAsync<PickingOperationException>(() =>
            Call(s => s.ResolveDocumentQuarantineAsync(groupedIssueId, release, keeper, SystemRoles.WarehouseKeeper, default)));
        await Call(s => s.ResolveDocumentQuarantineAsync(groupedIssueId, release, admin, SystemRoles.Admin, default));
        await Call(s => s.ResolveDocumentQuarantineAsync(groupedIssueId, release, admin, SystemRoles.Admin, default));
        heldPicking = await Call(s => s.GetAsync(groupedIssueId, keeper, SystemRoles.WarehouseKeeper, default));
        await Call(s => s.ScanAsync(groupedIssueId, replacementCode, heldPicking.Document.Version, keeper, SystemRoles.WarehouseKeeper, default));
        prepared = await Call(s => s.GetAsync(groupedIssueId, keeper, SystemRoles.WarehouseKeeper, default));

        Assert.Equal(2, prepared.Lines.Select(l => l.SalesOrderId).Distinct().Count());
        var postedIssue = await Call(s => s.PostAsync(groupedIssueId, prepared.Document.Version, keeper, SystemRoles.WarehouseKeeper, default));
        Assert.Equal(groupedIssueId, postedIssue);
        Assert.Equal("Issue", (await Call(s => s.GetAsync(postedIssue, keeper, SystemRoles.WarehouseKeeper, default))).Document.Kind);
        await Assert.ThrowsAsync<PickingOperationException>(() => Call(s => s.RemoveCartonAsync(groupedIssueId,
            originalCarton, null, "Too late", prepared.Document.Version, keeper, SystemRoles.WarehouseKeeper, default)));

        await Call(s => s.PostAsync(groupedIssueId, prepared.Document.Version, keeper, SystemRoles.WarehouseKeeper, default));
        Assert.Equal(2, await Db(db => db.InventoryBalanceRecords.Where(b => b.BatchId == batchId).Select(b => b.PhysicalQuantity).SingleAsync()));
        Assert.All(await Db(db => db.SalesOrderRecords.Where(o => orderIds.Contains(o.Id)).ToArrayAsync()), o => Assert.Equal(OrderStatuses.Issued, o.Status));
        await Db(async db => {
            foreach (var orderId in orderIds)
            {
                var expectedLine = Assert.Single(prepared.Lines, l => l.SalesOrderId == orderId);
                var expectedCarton = Assert.Single(prepared.Cartons, c => c.LineId == expectedLine.Id);
                var result = await ShipmentCartonReader.ReadAsync(db, new ShipmentStore(db),
                    db.ShipmentRecords.AsNoTracking().Where(s => s.WarehouseId == source), orderId, default);
                var shipment = Assert.Single(result.Shipments);
                var carton = Assert.Single(result.Cartons);
                Assert.Equal(shipment.Id, carton.ShipmentId);
                Assert.Equal(expectedCarton.CartonId, carton.CartonId);
                Assert.Equal(prepared.Document.Code, carton.DocumentCode);
            }
            return 0;
        });
        // A second trip closes with an explicit missing carton and a scanned carton in quarantine.
        var exceptionCodes = await Db(db => db.BatchQrLabelRecords
            .Where(l => l.BatchId == batchId && l.Status == QrLabelStatuses.Available).OrderBy(l => l.QrCode)
            .Select(l => l.QrCode).ToArrayAsync());
        Assert.Equal(2, exceptionCodes.Length);
        var exceptionRequest = await Call(s => s.CreateRequestAsync(
            new(source, destination, "Transfer", [], [new(batchId, 2)], null), "transfer-exceptions", admin, SystemRoles.Admin, default));
        var exceptionIssue = await Call(s => s.CreateChildAsync(exceptionRequest, "transfer-exception-issue", keeper, SystemRoles.WarehouseKeeper, default));
        foreach (var code in exceptionCodes)
        {
            var work = await Call(s => s.GetAsync(exceptionIssue, keeper, SystemRoles.WarehouseKeeper, default));
            await Call(s => s.ScanAsync(exceptionIssue, code, work.Document.Version, keeper, SystemRoles.WarehouseKeeper, default));
        }
        var readyExceptionIssue = await Call(s => s.GetAsync(exceptionIssue, keeper, SystemRoles.WarehouseKeeper, default));
        await Call(s => s.PostAsync(exceptionIssue, readyExceptionIssue.Document.Version, keeper, SystemRoles.WarehouseKeeper, default));
        var exceptionDispatch = await Db(db => db.Set<WarehouseTransfer>().SingleAsync(x => x.SourceIssueDocumentId == exceptionIssue));
        Assert.True(await Call(s => s.AssignTransferTransportAsync(
            exceptionDispatch.Id, driver.Id, vehicle.Id, exceptionDispatch.Version, admin, SystemRoles.Admin, default)));
        var exceptionReceipt = await Call(s => s.CreateChildAsync(exceptionIssue, "transfer-exception-receipt", keeper, SystemRoles.WarehouseKeeper, default));
        var workWithExceptions = await Call(s => s.GetAsync(exceptionReceipt, keeper, SystemRoles.WarehouseKeeper, default));
        var damaged = new ReceiptCartonInspection(exceptionCodes[0], "Damaged", "Wet carton", "QUARANTINE-01");
        var missing = new ReceiptCartonInspection(exceptionCodes[1], "Missing", "Missing after recount", null);
        await Assert.ThrowsAsync<PickingOperationException>(() => Call(s => s.PostAsync(exceptionReceipt,
            workWithExceptions.Document.Version, keeper, SystemRoles.WarehouseKeeper, default, [damaged])));
        await Call(s => s.ScanAsync(exceptionReceipt, damaged.CartonCode, workWithExceptions.Document.Version, keeper, SystemRoles.WarehouseKeeper, default));
        var exceptionVersion = (await Call(s => s.GetAsync(exceptionReceipt, keeper, SystemRoles.WarehouseKeeper, default))).Document.Version;
        await Assert.ThrowsAsync<PickingOperationException>(() => Call(s => s.PostAsync(exceptionReceipt, exceptionVersion,
            keeper, SystemRoles.WarehouseKeeper, default, [damaged, missing with { CartonCode = damaged.CartonCode }])));
        await Call(s => s.PostAsync(exceptionReceipt, exceptionVersion, keeper, SystemRoles.WarehouseKeeper, default, [damaged]));
        await Call(s => s.PostAsync(exceptionReceipt, exceptionVersion, keeper, SystemRoles.WarehouseKeeper, default, [damaged]));
        await Assert.ThrowsAsync<PickingOperationException>(() => Call(s => s.PostAsync(exceptionReceipt, exceptionVersion,
            keeper, SystemRoles.WarehouseKeeper, default, [damaged with { Reason = "Different request" }])));
        var quarantined = await Db(db => db.BatchQrLabelRecords.SingleAsync(l => l.QrCode == damaged.CartonCode));
        Assert.Equal(destination, quarantined.CurrentWarehouseId);
        Assert.Equal(QrLabelStatuses.Quarantined, quarantined.Status);
        var afterDamage = await Call(s => s.GetAsync(exceptionReceipt, keeper, SystemRoles.WarehouseKeeper, default));
        Assert.Equal("InTransit", afterDamage.TransportStatus);
        Assert.Equal("QUARANTINE-01", Assert.Single(afterDamage.Cartons, c => c.ReceiptDisposition == "Damaged").QuarantineLocation);
        Assert.Equal(QrLabelStatuses.InTransit, await Db(db => db.BatchQrLabelRecords.Where(l => l.QrCode == missing.CartonCode).Select(l => l.Status).SingleAsync()));
        await Call(s => s.PostAsync(exceptionReceipt, afterDamage.Document.Version, keeper, SystemRoles.WarehouseKeeper, default, [missing]));
        await Call(s => s.PostAsync(exceptionReceipt, afterDamage.Document.Version, keeper, SystemRoles.WarehouseKeeper, default, [missing]));
        var closedExceptions = await Call(s => s.GetAsync(exceptionReceipt, keeper, SystemRoles.WarehouseKeeper, default));
        Assert.Equal("Posted", closedExceptions.Document.Status);
        Assert.Equal("Received", closedExceptions.TransportStatus);
        Assert.Equal(missing.Reason, Assert.Single(closedExceptions.Cartons, c => c.ReceiptDisposition == "Missing").ReceiptReason);
        var missingLabel = await Db(db => db.BatchQrLabelRecords.SingleAsync(l => l.QrCode == missing.CartonCode));
        Assert.Equal(QrLabelStatuses.Missing, missingLabel.Status);
        Assert.Equal(source, missingLabel.CurrentWarehouseId);
        Assert.Equal(0, await Db(db => db.InventoryTransactionRecords.CountAsync(tx => tx.SourceId == exceptionReceipt)));
        Assert.Equal(0, await Db(db => db.Set<WarehouseTransferItem>().Where(i => i.WarehouseTransferId == exceptionDispatch.Id)
            .Select(i => i.ReceivedQuantity).SingleAsync()));

        var lateVersion = closedExceptions.Document.Version;
        var lateCarton = new TransferReceiptSupplementRequest(missing.CartonCode, "Tìm thấy thùng trên xe");
        await Assert.ThrowsAsync<PickingOperationException>(() => Call(s => s.ReceiveTransferSupplementAsync(
            exceptionReceipt, lateVersion, lateCarton with { CartonCode = damaged.CartonCode }, keeper, SystemRoles.WarehouseKeeper, default)));
        var lateReceiptId = await Call(s => s.ReceiveTransferSupplementAsync(
            exceptionReceipt, lateVersion, lateCarton, keeper, SystemRoles.WarehouseKeeper, default));
        Assert.NotEqual(exceptionReceipt, lateReceiptId);
        Assert.Equal(lateReceiptId, await Call(s => s.ReceiveTransferSupplementAsync(
            exceptionReceipt, lateVersion, lateCarton, keeper, SystemRoles.WarehouseKeeper, default)));
        await Assert.ThrowsAsync<PickingOperationException>(() => Call(s => s.ReceiveTransferSupplementAsync(
            exceptionReceipt, lateVersion, lateCarton with { Reason = "Kết quả khác" }, keeper, SystemRoles.WarehouseKeeper, default)));
        var originalAfterLate = await Call(s => s.GetAsync(exceptionReceipt, keeper, SystemRoles.WarehouseKeeper, default));
        Assert.Equal(missing.Reason, Assert.Single(originalAfterLate.Cartons, c => c.ReceiptDisposition == "Missing").ReceiptReason);
        Assert.Equal(lateReceiptId, Assert.Single(originalAfterLate.TransferSupplements!).ReceiptId);
        var lateReceipt = await Call(s => s.GetAsync(lateReceiptId, keeper, SystemRoles.WarehouseKeeper, default));
        Assert.Equal("Posted", lateReceipt.Document.Status);
        Assert.Equal(missingLabel.Id, Assert.Single(lateReceipt.Cartons).LabelId);
        var receivedLabel = await Db(db => db.BatchQrLabelRecords.SingleAsync(l => l.Id == missingLabel.Id));
        Assert.Equal(destination, receivedLabel.CurrentWarehouseId);
        Assert.Equal(QrLabelStatuses.Available, receivedLabel.Status);
        Assert.Equal(1, await Db(db => db.InventoryTransactionRecords.Where(tx => tx.SourceId == lateReceiptId)
            .Select(tx => tx.PhysicalQuantityDelta).SingleAsync()));
        Assert.Equal(1, await Db(db => db.Set<WarehouseTransferItem>().Where(i => i.WarehouseTransferId == exceptionDispatch.Id)
            .Select(i => i.ReceivedQuantity).SingleAsync()));
        await Assert.ThrowsAsync<PickingOperationException>(() => Call(s => s.ReceiveTransferSupplementAsync(
            exceptionReceipt, originalAfterLate.Document.Version, lateCarton, keeper, SystemRoles.WarehouseKeeper, default)));
        var quarantinedTransfer = Assert.Single(await Call(s =>
            s.ListDocumentQuarantineAsync(exceptionReceipt, keeper, SystemRoles.WarehouseKeeper, default)));
        var disposeTransfer = new ResolveDocumentQuarantineRequest(originalAfterLate.Document.Version,
            quarantinedTransfer.Id, false, "Thùng hỏng đã tiêu hủy");
        await Call(s => s.ResolveDocumentQuarantineAsync(exceptionReceipt, disposeTransfer, admin, SystemRoles.Admin, default));
        await Call(s => s.ResolveDocumentQuarantineAsync(exceptionReceipt, disposeTransfer, admin, SystemRoles.Admin, default));
        Assert.Equal(QrLabelStatuses.Invalidated, await Db(db => db.BatchQrLabelRecords
            .Where(label => label.QrCode == damaged.CartonCode).Select(label => label.Status).SingleAsync()));
        Assert.Equal(0, await Db(db => db.InventoryTransactionRecords.CountAsync(tx => tx.SourceId == exceptionReceipt)));

        // Receive mixed quality and an entirely missing pallet without creating sellable stock for exceptions.
        await SetPackagingAsync(3);
        var inspectedProduction = await Factory(s => s.SimulateAsync(productionData with { PalletCount = 2, CartonsPerPallet = 3 }, "inspection-production", admin, default));
        await Factory(s => s.DispatchAsync(inspectedProduction, source, default));
        var inspectionBatch = (await Factory(s => s.ListAsync(default))).Single(x => x.Batch.Id == inspectedProduction);
        var inspectionReceipt = await Call(s => s.CreateFactoryAsync(new(source), "inspection-receipt", keeper, SystemRoles.WarehouseKeeper, default));
        var manifest = await Call(s => s.PreviewPalletAsync(inspectionReceipt, inspectionBatch.Pallets[0].Code, keeper, SystemRoles.WarehouseKeeper, default));
        FSCM.Domain.Entities.ReceiptCartonInspection[] inspected = [
            new(manifest.Cartons[0].Code, "Accepted", null, null),
            new(manifest.Cartons[1].Code, "Damaged", "Wet carton", "QUARANTINE-01"),
            new(manifest.Cartons[2].Code, "Missing", "Not on truck", null)];
        await Assert.ThrowsAsync<PickingOperationException>(() => Call(s => s.ReceiveInspectedPalletAsync(inspectionReceipt,
            new(manifest.Pallet.Code, 1, inspected), keeper, SystemRoles.WarehouseKeeper, default)));
        await Assert.ThrowsAsync<PickingOperationException>(() => Call(s => s.ScanReceiptPalletAsync(inspectionReceipt,
            new(manifest.Pallet.Code, 1, "Manual"), keeper, SystemRoles.WarehouseKeeper, null, default)));
        var inspectionScan = await Call(s => s.ScanReceiptPalletAsync(inspectionReceipt, new(manifest.Pallet.Code, 1, "Camera"), keeper, SystemRoles.WarehouseKeeper, "Integration phone", default));
        Assert.Equal(keeper, inspectionScan.ScannedByUserId);
        Assert.Equal(manifest.Pallet.Code, inspectionScan.PalletCode);
        Assert.Empty((await Call(s => s.GetAsync(inspectionReceipt, keeper, SystemRoles.WarehouseKeeper, default))).Cartons);
        Assert.Single(await Call(s => s.ReceiptScansAsync(inspectionReceipt, keeper, SystemRoles.WarehouseKeeper, default)));
        Assert.Equal(0, await Db(db => db.BatchRecords.CountAsync(b => b.FactoryProductionBatchId == inspectedProduction)));
        var inspectedRequest = new InspectedPalletRequest(manifest.Pallet.Code, inspectionScan.DocumentVersion, inspected, inspectionScan.Id);
        await Assert.ThrowsAsync<PickingOperationException>(() => Call(s => s.ReceiveInspectedPalletAsync(inspectionReceipt,
            inspectedRequest with { ScanId = Guid.NewGuid() }, keeper, SystemRoles.WarehouseKeeper, default)));
        await Assert.ThrowsAsync<PickingOperationException>(() => Call(s => s.ReceiveInspectedPalletAsync(receipt2,
            inspectedRequest, keeper, SystemRoles.WarehouseKeeper, default)));
        await Call(s => s.ReceiveInspectedPalletAsync(inspectionReceipt, inspectedRequest, keeper, SystemRoles.WarehouseKeeper, default));
        await Call(s => s.ReceiveInspectedPalletAsync(inspectionReceipt, inspectedRequest, keeper, SystemRoles.WarehouseKeeper, default));
        await Assert.ThrowsAsync<PickingOperationException>(() => Call(s => s.ReceiveInspectedPalletAsync(inspectionReceipt,
            inspectedRequest with { Cartons = inspected.Select(x => x with { Disposition = "Accepted" }).ToArray() }, keeper, SystemRoles.WarehouseKeeper, default)));
        var receiptView = await Call(s => s.GetAsync(inspectionReceipt, keeper, SystemRoles.WarehouseKeeper, default));
        var missingManifest = await Call(s => s.PreviewPalletAsync(inspectionReceipt, inspectionBatch.Pallets[1].Code, keeper, SystemRoles.WarehouseKeeper, default));
        var missingScan = await Call(s => s.ScanReceiptPalletAsync(inspectionReceipt, new(missingManifest.Pallet.Code, receiptView.Document.Version, "Camera"), keeper, SystemRoles.WarehouseKeeper, "Integration phone", default));
        await Call(s => s.ReceiveInspectedPalletAsync(inspectionReceipt, new(missingManifest.Pallet.Code, missingScan.DocumentVersion,
            missingManifest.Cartons.Select(c => new FSCM.Domain.Entities.ReceiptCartonInspection(c.Code, "Missing", "Pallet absent", null)).ToArray(), missingScan.Id), keeper, SystemRoles.WarehouseKeeper, default));
        receiptView = await Call(s => s.GetAsync(inspectionReceipt, keeper, SystemRoles.WarehouseKeeper, default));
        Assert.Single(receiptView.Cartons);
        var inspectedBatchId = receiptView.Lines.Single().BatchId;
        Assert.Equal(1, await Db(db => db.InventoryBalanceRecords.Where(b => b.BatchId == inspectedBatchId).Select(b => b.AvailableQuantity).SingleAsync()));
        Assert.Equal(0, await Db(db => db.BatchQrLabelRecords.CountAsync(l => l.QrCode == inspected[1].CartonCode || l.QrCode == inspected[2].CartonCode)));
        Assert.Equal(2, (await Call(s => s.ReceiptReportsAsync(inspectionReceipt, keeper, SystemRoles.WarehouseKeeper, default))).Length);
        await Call(s => s.PostAsync(inspectionReceipt, receiptView.Document.Version, keeper, SystemRoles.WarehouseKeeper, default));
        await using (var syncScope = provider.CreateAsyncScope())
            await syncScope.ServiceProvider.GetRequiredService<FactoryReceiptSyncDispatcher>().DispatchAsync(default);
        var acknowledged = await FactoryDb(db => db.Set<FactoryPallet>().SingleAsync(p => p.Id == manifest.Pallet.Id));
        Assert.Equal("Received", acknowledged.Status);
        Assert.Contains("Damaged", acknowledged.ReceiptInspectionJson!);
        Assert.Contains("Missing", acknowledged.ReceiptInspectionJson!);
        await SetPackagingAsync(1);
        var postedSource = await Call(s => s.GetAsync(inspectionReceipt, keeper, SystemRoles.WarehouseKeeper, default));
        var lateCode = missingManifest.Cartons[0].Code;
        var supplementRequest = new InspectedPalletRequest(missingManifest.Pallet.Code, postedSource.Document.Version, [],
            Supplement: new(Guid.NewGuid(), missingManifest.Pallet.Code, [lateCode], "Late carton"));
        var supplementalReceipt = await Call(s => s.ReceiveFactorySupplementAsync(inspectionReceipt,
            supplementRequest, keeper, SystemRoles.WarehouseKeeper, default));
        Assert.Equal(supplementalReceipt, await Call(s => s.ReceiveFactorySupplementAsync(inspectionReceipt,
            supplementRequest, keeper, SystemRoles.WarehouseKeeper, default)));
        Assert.Single((await Call(s => s.GetAsync(supplementalReceipt, keeper, SystemRoles.WarehouseKeeper, default))).Cartons);
        var originalReports = await Call(s => s.ReceiptReportsAsync(inspectionReceipt, keeper, SystemRoles.WarehouseKeeper, default));
        var supplemented = Assert.Single(originalReports, row => row.PalletCode == missingManifest.Pallet.Code);
        Assert.Equal(3, supplemented.Cartons.Count(row => row.Disposition == "Missing"));
        Assert.Equal(2, supplemented.MissingCartonCodes!.Length);
        Assert.Equal("Pending", Assert.Single(supplemented.Supplements!).TraceabilitySyncStatus);
        async Task<int> DeliverReceiptNotifications()
        {
            await using var scope = provider.CreateAsyncScope();
            return await scope.ServiceProvider.GetRequiredService<FactoryReceiptSyncDispatcher>().DispatchAsync(default);
        }
        var firstNotification = await Db(db => db.Set<FactoryReceiptSupplementSync>().AsNoTracking()
            .SingleAsync(row => row.ReceiptDocumentId == supplementalReceipt));
        Assert.Null(firstNotification.SyncedAt);
        Assert.Equal(0, firstNotification.Attempts);
        integrationClient.DefaultRequestHeaders.Remove("X-Traceability-Key");
        try
        {
            Assert.Equal(0, await DeliverReceiptNotifications());
        }
        finally
        {
            integrationClient.DefaultRequestHeaders.Add("X-Traceability-Key", StandaloneFactoryFixture.IntegrationKey);
        }
        var retryNotification = await Db(db => db.Set<FactoryReceiptSupplementSync>().SingleAsync(row => row.ReceiptDocumentId == supplementalReceipt));
        Assert.Null(retryNotification.SyncedAt);
        Assert.NotNull(retryNotification.NextAttemptAt);
        Assert.Equal(1, retryNotification.Attempts);
        Assert.Equal("Retrying", Assert.Single(Assert.Single(
            await Call(s => s.ReceiptReportsAsync(inspectionReceipt, keeper, SystemRoles.WarehouseKeeper, default)),
            row => row.PalletCode == missingManifest.Pallet.Code).Supplements!).TraceabilitySyncStatus);
        await Db(db => db.Set<FactoryReceiptSupplementSync>().Where(row => row.ReceiptDocumentId == supplementalReceipt)
            .ExecuteUpdateAsync(update => update.SetProperty(row => row.NextAttemptAt, (DateTimeOffset?)null)));
        Assert.Equal(1, await DeliverReceiptNotifications());
        Assert.Equal(0, await DeliverReceiptNotifications());
        Assert.Equal("Synced", Assert.Single(Assert.Single(
            await Call(s => s.ReceiptReportsAsync(inspectionReceipt, keeper, SystemRoles.WarehouseKeeper, default)),
            row => row.PalletCode == missingManifest.Pallet.Code).Supplements!).TraceabilitySyncStatus);
        var replayGateway = new FactoryHttpGateway(integrationClient);
        await replayGateway.AcknowledgeSupplementAsync(firstNotification, default);
        firstNotification.ReceiptCode += "-wrong";
        await Assert.ThrowsAsync<PickingOperationException>(() => replayGateway.AcknowledgeSupplementAsync(firstNotification, default));
        var afterLate = Assert.Single((await Factory(s => s.DetailAsync(inspectedProduction, default))).Pallets,
            row => row.Pallet.Id == missingManifest.Pallet.Id);
        Assert.Equal(3, afterLate.ReceiptReconciliation!.InitialMissingCount);
        Assert.Equal(2, afterLate.ReceiptReconciliation.OutstandingCartonCodes.Length);
        Assert.Single(afterLate.ReceiptReconciliation.Supplements);
        await SetPackagingAsync(2);
        var freshProduction = await Factory(s => s.SimulateAsync(productionData with { PalletCount = 1, CartonsPerPallet = 2 },
            "replacement-pallet", admin, default));
        await Factory(s => s.DispatchAsync(freshProduction, source, default));
        var fresh = (await Factory(s => s.ListAsync(default))).Single(row => row.Batch.Id == freshProduction).Pallets.Single();
        var previewReceipt = await Call(s => s.CreateFactoryAsync(new(source), "replacement-preview", keeper, SystemRoles.WarehouseKeeper, default));
        var replacementManifest = await Call(s => s.PreviewPalletAsync(previewReceipt, fresh.Code, keeper, SystemRoles.WarehouseKeeper, default));
        postedSource = await Call(s => s.GetAsync(inspectionReceipt, keeper, SystemRoles.WarehouseKeeper, default));
        var receivedReplacement = await Call(s => s.ReceiveFactorySupplementAsync(inspectionReceipt,
            supplementRequest with { PalletCode = fresh.Code, ExpectedVersion = postedSource.Document.Version,
                Supplement = new(Guid.NewGuid(), missingManifest.Pallet.Code, [replacementManifest.Cartons[0].Code], "Replacement carton") },
            keeper, SystemRoles.WarehouseKeeper, default));
        Assert.NotEqual(supplementalReceipt, receivedReplacement);
        var latestReport = Assert.Single(await Call(s => s.ReceiptReportsAsync(inspectionReceipt, keeper, SystemRoles.WarehouseKeeper, default)),
            row => row.PalletCode == missingManifest.Pallet.Code);
        Assert.Single(latestReport.MissingCartonCodes!);
        Assert.Equal(2, latestReport.Supplements!.Length);
        Assert.Equal(2, await DeliverReceiptNotifications());
        var afterFirstReplacement = Assert.Single((await Factory(s => s.DetailAsync(freshProduction, default))).Pallets);
        Assert.Equal(1, afterFirstReplacement.ReceiptReconciliation!.InitialMissingCount);
        Assert.Single(afterFirstReplacement.ReceiptReconciliation.OutstandingCartonCodes);
        Assert.Single(afterFirstReplacement.ReceiptReconciliation.Supplements);
        postedSource = await Call(s => s.GetAsync(inspectionReceipt, keeper, SystemRoles.WarehouseKeeper, default));
        await Call(s => s.ReceiveFactorySupplementAsync(inspectionReceipt,
            supplementRequest with { PalletCode = fresh.Code, ExpectedVersion = postedSource.Document.Version,
                Supplement = new(Guid.NewGuid(), missingManifest.Pallet.Code, [replacementManifest.Cartons[1].Code], "Replacement carton arrived later") },
            keeper, SystemRoles.WarehouseKeeper, default));
        Assert.Empty(Assert.Single(await Call(s => s.ReceiptReportsAsync(inspectionReceipt, keeper, SystemRoles.WarehouseKeeper, default)),
            row => row.PalletCode == missingManifest.Pallet.Code).MissingCartonCodes!);
        Assert.Equal(1, await DeliverReceiptNotifications());
        var resolvedOriginal = Assert.Single((await Factory(s => s.DetailAsync(inspectedProduction, default))).Pallets,
            row => row.Pallet.Id == missingManifest.Pallet.Id);
        Assert.Empty(resolvedOriginal.ReceiptReconciliation!.OutstandingCartonCodes);
        Assert.Equal(3, resolvedOriginal.ReceiptReconciliation.Supplements.Length);
        Assert.Equal(afterLate.Pallet.ReceiptInspectionJson, resolvedOriginal.Pallet.ReceiptInspectionJson);
        var resolvedReplacement = Assert.Single((await Factory(s => s.DetailAsync(freshProduction, default))).Pallets);
        Assert.Empty(resolvedReplacement.ReceiptReconciliation!.OutstandingCartonCodes);
        Assert.Equal(2, resolvedReplacement.ReceiptReconciliation.Supplements.Length);
        var factoryDispatch = await factoryUi.GetFromJsonAsync<Fscm.Traceability.Models.FactoryDispatchNoteDetail>(
            $"/api/dispatches/{resolvedOriginal.Pallet.DispatchNoteId}");
        Assert.Empty(Assert.Single(factoryDispatch!.Pallets, row => row.PalletId == missingManifest.Pallet.Id)
            .ReceiptReconciliation!.OutstandingCartonCodes);
        var factoryHold = Assert.Single(await Call(s =>
            s.ListDocumentQuarantineAsync(inspectionReceipt, keeper, SystemRoles.WarehouseKeeper, default)));
        var latestInspection = await Call(s => s.GetAsync(inspectionReceipt, keeper, SystemRoles.WarehouseKeeper, default));
        var releaseFactory = new ResolveDocumentQuarantineRequest(latestInspection.Document.Version, factoryHold.Id, true, "Hàng đạt sau kiểm định");
        await Call(s => s.ResolveDocumentQuarantineAsync(inspectionReceipt, releaseFactory, admin, SystemRoles.Admin, default));
        await Call(s => s.ResolveDocumentQuarantineAsync(inspectionReceipt, releaseFactory, admin, SystemRoles.Admin, default));
        Assert.Equal(QrLabelStatuses.Available, await Db(db => db.BatchQrLabelRecords
            .Where(label => label.QrCode == factoryHold.CartonCode).Select(label => label.Status).SingleAsync()));
        Assert.Equal(1, await Db(db => db.InventoryTransactionRecords
            .Where(tx => tx.SourceId == inspectionReceipt && tx.TransactionType == InventoryTransactionTypes.AdjustmentIncrease)
            .Select(tx => tx.PhysicalQuantityDelta).SingleAsync()));
        var originalInspection = Assert.Single(await Call(s => s.ReceiptReportsAsync(inspectionReceipt, keeper, SystemRoles.WarehouseKeeper, default)),
            row => row.PalletCode == manifest.Pallet.Code);
        Assert.Equal("Damaged", Assert.Single(originalInspection.Cartons, row => row.CartonCode == factoryHold.CartonCode).Disposition);

        await SetPackagingAsync(1);
        var splitProduction = await Factory(s => s.SimulateAsync(productionData with { PalletCount = 2, CartonsPerPallet = 1 }, "split-dispatch-production", admin, default));
        var split = (await Factory(s => s.ListAsync(default))).Single(x => x.Batch.Id == splitProduction);
        await Factory(s => s.DispatchAsync(splitProduction, source, default, [split.Pallets[0].Id]));
        await Factory(s => s.DispatchAsync(splitProduction, source, default, [split.Pallets[0].Id]));
        await Factory(s => s.DispatchAsync(splitProduction, destination, default, [split.Pallets[1].Id]));
        await Assert.ThrowsAsync<HttpRequestException>(() => Factory(s => s.DispatchAsync(splitProduction, destination, default, [split.Pallets[0].Id])));
        Assert.Equal(source, await FactoryDb(db => db.Set<FactoryPallet>().Where(p => p.Id == split.Pallets[0].Id).Select(p => p.DestinationWarehouseId).SingleAsync()));
        Assert.Equal(destination, await FactoryDb(db => db.Set<FactoryPallet>().Where(p => p.Id == split.Pallets[1].Id).Select(p => p.DestinationWarehouseId).SingleAsync()));

        var recalledProduction = await Factory(s => s.SimulateAsync(productionData with { PalletCount = 2, CartonsPerPallet = 1 },
            "recalled-production", admin, default));
        var recalled = (await Factory(s => s.ListAsync(default))).Single(row => row.Batch.Id == recalledProduction);
        var departedPallet = recalled.Pallets[0];
        var packedPallet = recalled.Pallets[1];
        await Factory(s => s.DispatchAsync(recalledProduction, source, default, [departedPallet.Id]));
        await using var recallScope = provider.CreateAsyncScope();
        var recalls = recallScope.ServiceProvider.GetRequiredService<ProductionRecallService>();
        var recall = await recalls.CreateAsync(new(recalled.Batch.Code, "Kiểm thử giữ lô khi pallet đang đi"), admin, default);
        Assert.Equal(2, recall.Case.PendingCount);
        var deniedDispatch = await Assert.ThrowsAsync<HttpRequestException>(() =>
            Factory(s => s.DispatchAsync(recalledProduction, source, default, [packedPallet.Id])));
        Assert.Equal(System.Net.HttpStatusCode.Conflict, deniedDispatch.StatusCode);
        Assert.Equal("Packed", await FactoryDb(db => db.Set<FactoryPallet>().Where(p => p.Id == packedPallet.Id).Select(p => p.Status).SingleAsync()));

        var heldReceipt = await Call(s => s.CreateFactoryAsync(new(source), "recalled-receipt", keeper, SystemRoles.WarehouseKeeper, default));
        var heldScan = await Call(s => s.ScanReceiptPalletAsync(heldReceipt, new(departedPallet.Code, 1, "Camera"), keeper,
            SystemRoles.WarehouseKeeper, "Integration phone", default));
        Assert.True(heldScan.ProductionRecallHeld);
        var heldCarton = Assert.Single(heldScan.Manifest!.Cartons);
        await Call(s => s.ReceiveInspectedPalletAsync(heldReceipt, new(departedPallet.Code, heldScan.DocumentVersion,
            [new(heldCarton.Code, "Accepted", null, null)], heldScan.Id), keeper, SystemRoles.WarehouseKeeper, default));
        var heldStock = await Db(db => db.RecallHeldBatches.SingleAsync(batch => batch.FactoryProductionBatchId == recalledProduction));
        Assert.Equal(1, heldStock.Quantity);
        recall = await recalls.RefreshAsync(recall.Case.Id, recall.Case.Version, admin, default);
        Assert.Equal(heldStock.Id, Assert.Single(recall.Targets, row => row.QrCode == heldCarton.Code).BatchId);
        Assert.Single(recall.Targets, row => row.LabelStatus == "FactoryPending");

        // A single PO and warehouse can now have an issued part and an independent backorder.
        await SetPackagingAsync(6);
        var backorderProduction = await Factory(s => s.SimulateAsync(productionData with
            { PalletCount = 1, CartonsPerPallet = 6 }, "backorder-stock", admin, default));
        await Factory(s => s.DispatchAsync(backorderProduction, source, default));
        var backorderPallet = (await Factory(s => s.ListAsync(default))).Single(row => row.Batch.Id == backorderProduction).Pallets.Single();
        var stockReceipt = await Call(s => s.CreateFactoryAsync(new(source), "backorder-stock-receipt", keeper, SystemRoles.WarehouseKeeper, default));
        var stockScan = await Call(s => s.ScanReceiptPalletAsync(stockReceipt, new(backorderPallet.Code, 1, "Camera"),
            keeper, SystemRoles.WarehouseKeeper, null, default));
        var stockManifest = await Call(s => s.PreviewPalletAsync(stockReceipt, backorderPallet.Code, keeper, SystemRoles.WarehouseKeeper, default));
        var acceptedStock = stockManifest.Cartons.Select(row => new ReceiptCartonInspection(row.Code, "Accepted", null, null)).ToArray();
        await Call(s => s.ReceiveInspectedPalletAsync(stockReceipt,
            new(backorderPallet.Code, stockScan.DocumentVersion, acceptedStock, stockScan.Id), keeper, SystemRoles.WarehouseKeeper, default));
        var stock = await Call(s => s.GetAsync(stockReceipt, keeper, SystemRoles.WarehouseKeeper, default));
        await Call(s => s.PostAsync(stockReceipt, stock.Document.Version, keeper, SystemRoles.WarehouseKeeper, default));
        var stockBatch = Assert.Single(stock.Lines).BatchId;
        await Db(async db =>
        {
            var otherBalances = await db.InventoryBalanceRecords.Where(balance => balance.BatchId != stockBatch &&
                db.BatchRecords.Any(batch => batch.Id == balance.BatchId && batch.ProductId == product)).ToArrayAsync();
            foreach (var balance in otherBalances)
            {
                balance.PhysicalQuantity = balance.ReservedQuantity;
                balance.AvailableQuantity = 0;
                balance.Version++;
            }
            return await db.SaveChangesAsync();
        });

        foreach (var scenario in new[] { "deliver", "credit", "refund" })
        {
            await using var scope = provider.CreateAsyncScope();
            var servicesForOrder = scope.ServiceProvider;
            var salesDb = servicesForOrder.GetRequiredService<AppDbContext>();
            var salesId = await salesDb.UserAccountRecords.Where(row => row.Email == "sales@fscm.local").Select(row => row.Id).SingleAsync();
            var retailerId = await salesDb.RetailerRecords.Where(row => row.Code == "10004127").Select(row => row.Id).SingleAsync();
            var order = await servicesForOrder.GetRequiredService<OrderService>().CreateAsync(new(Guid.NewGuid(), retailerId,
                OrderPaymentMethods.Credit, null, null, $"Backorder test {scenario}", [new(product, 2)]), salesId, default);
            var quotes = servicesForOrder.GetRequiredService<QuoteService>();
            var quote = Assert.Single(await quotes.ListForOrderAsync(order.Id, retailerOwner, SystemRoles.Retailer, default));
            await quotes.AcceptAsync(quote.Id, quote.Version, OrderPaymentMethods.Credit, retailerOwner, SystemRoles.Retailer, default);
            if (scenario == "refund")
                await Db(async db =>
                {
                    var payment = await db.PaymentRecords.SingleAsync(row => row.SalesOrderId == order.Id);
                    payment.ConfirmedAmount = payment.Amount;
                    payment.Status = PaymentStatuses.Paid;
                    payment.Version++;
                    return await db.SaveChangesAsync();
                });
            var requestId = await Call(s => s.CreateRequestAsync(new(source, null, "Order", [order.Id], [], null),
                $"backorder-request-{scenario}", admin, SystemRoles.Admin, default));
            var pickId = await Call(s => s.CreateChildAsync(requestId, $"backorder-issue-{scenario}", keeper, SystemRoles.WarehouseKeeper, default));
            Task<WarehouseWorkResult> Work(Guid id) => Call(s => s.GetAsync(id, keeper, SystemRoles.WarehouseKeeper, default));
            var work = await Work(pickId);
            var line = Assert.Single(work.Lines);
            var available = await Db(db => db.BatchQrLabelRecords.Where(row => row.BatchId == line.BatchId && row.Status == QrLabelStatuses.Available)
                .OrderBy(row => row.QrCode).Take(2).Select(row => row.QrCode).ToArrayAsync());
            await Call(s => s.ScanAsync(pickId, available[0], work.Document.Version, keeper, SystemRoles.WarehouseKeeper, default));
            work = await Work(pickId);
            await Assert.ThrowsAsync<PickingOperationException>(() => Call(s =>
                s.SplitPickingBackorderAsync(pickId, new(work.Document.Version), admin, SystemRoles.Admin, default)));
            await Call(s => s.ReportPickingShortageAsync(pickId, new(line.Id, 1, "Thiếu khi soạn", work.Document.Version),
                keeper, SystemRoles.WarehouseKeeper, default));
            work = await Work(pickId);
            var version = work.Document.Version;
            var backorderId = Assert.Single(await Call(s => s.SplitPickingBackorderAsync(pickId, new(version), admin, SystemRoles.Admin, default)));
            Assert.Equal(backorderId, Assert.Single(await Call(s => s.SplitPickingBackorderAsync(pickId, new(version), admin, SystemRoles.Admin, default))));
            var remaining = await Work(backorderId);
            work = await Work(pickId);
            Assert.Equal("Prepared", work.Document.Status);
            Assert.Equal("Open", remaining.Document.Status);
            Assert.Equal(source, remaining.Document.WarehouseId);
            Assert.Equal(1, Assert.Single(work.Lines).Quantity);
            Assert.Equal(1, Assert.Single(remaining.Lines).Quantity);
            await Call(s => s.PostAsync(pickId, work.Document.Version, keeper, SystemRoles.WarehouseKeeper, default));
            var first = await Db(db => db.ShipmentRecords.SingleAsync(row => row.SalesOrderId == order.Id && row.BackorderPart == 0));
            Assert.Equal(ShipmentStatuses.Issued, first.Status);
            Assert.Equal(1, first.TotalQuantity);
            var deferred = await Db(db => db.ShipmentRecords.SingleAsync(row => row.SalesOrderId == order.Id && row.BackorderPart > 0));
            Assert.Equal(source, deferred.WarehouseId);
            Assert.Equal(ShipmentStatuses.WaitingToPick, deferred.Status);
            Assert.Equal(1, deferred.TotalQuantity);
            var driverId = await Db(db => db.DriverRecords.Where(row => row.WarehouseId == source && row.IsActive)
                .Select(row => row.Id).FirstAsync());
            var vehicleId = await Db(db => db.VehicleRecords.Where(row => row.WarehouseId == source && row.IsActive)
                .Select(row => row.Id).FirstAsync());
            async Task Receive(Shipment shipment, string cartonCode)
            {
                await using var deliveryScope = provider.CreateAsyncScope();
                var delivery = deliveryScope.ServiceProvider.GetRequiredService<ShipmentService>();
                var assigned = await delivery.AssignAsync(shipment.Id, new(driverId, vehicleId, shipment.Version), SystemRoles.Admin, default);
                var dispatched = await delivery.DispatchAsync(shipment.Id, new(assigned.Version), admin, SystemRoles.Admin, default);
                var items = dispatched.Lines.Select(row => new ConfirmShipmentReceiptLineData(row.OrderLineId, row.BatchId, row.Quantity, 0)).ToArray();
                await delivery.ConfirmReceiptAsync(shipment.Id, new([cartonCode], items, dispatched.Version, null),
                    Guid.NewGuid().ToString("N"), retailerOwner, SystemRoles.Retailer, default);
            }
            await Receive(first, available[0]);
            Assert.NotEqual(OrderStatuses.Delivered, await Db(db => db.SalesOrderRecords.Where(row => row.Id == order.Id).Select(row => row.Status).SingleAsync()));
            Assert.Null(await Db(db => db.PaymentRecords.Where(row => row.SalesOrderId == order.Id).Select(row => row.DeliveredDate).SingleAsync()));

            var amountBefore = await Db(db => db.PaymentRecords.Where(row => row.SalesOrderId == order.Id).Select(row => row.AdjustedAmount).SingleAsync());
            var offerToStop = await Call(s => s.ProposeBackorderStopAsync(backorderId,
                new(remaining.Document.Version, "Xác nhận với retailer"), admin, SystemRoles.Admin, default));
            Assert.Equal(amountBefore, await Db(db => db.PaymentRecords.Where(row => row.SalesOrderId == order.Id).Select(row => row.AdjustedAmount).SingleAsync()));
            var listed = Assert.Single(await Call(s => s.ListBackorderStopsAsync(order.Id, retailerOwner, SystemRoles.Retailer, default)));
            Assert.Equal(offerToStop.Id, listed.Id);
            Assert.Equal(1, Assert.Single(listed.Lines).Quantity);
            var queued = Assert.Single(await Call(s => s.ListOpenPickingShortagesAsync(SystemRoles.Operator, default)),
                row => row.DocumentId == backorderId);
            Assert.True(queued.WaitingForRetailer);
            async Task<BackorderStopDecision> Decide(bool accept, Guid actor, string role)
            {
                await using var actionScope = provider.CreateAsyncScope();
                var svcs = actionScope.ServiceProvider;
                return await svcs.GetRequiredService<WarehouseWorkService>().DecideBackorderStopAsync(order.Id, offerToStop.Id,
                    new(accept), actor, role, svcs.GetRequiredService<PaymentService>(), svcs.GetRequiredService<IPaymentPlanService>(),
                    svcs.GetRequiredService<RefundService>(), default);
            }
            await Assert.ThrowsAsync<PickingOperationException>(() => Decide(true, admin, SystemRoles.Admin));
            await Assert.ThrowsAsync<PickingOperationException>(() => Decide(true, Guid.NewGuid(), SystemRoles.Retailer));
            if (scenario == "deliver")
            {
                Assert.False((await Decide(false, retailerOwner, SystemRoles.Retailer)).Accepted);
                await Assert.ThrowsAsync<PickingOperationException>(() => Decide(true, retailerOwner, SystemRoles.Retailer));
                remaining = await Work(backorderId);
                offerToStop = await Call(s => s.ProposeBackorderStopAsync(backorderId,
                    new(remaining.Document.Version, "Đề nghị gửi lại"), admin, SystemRoles.Admin, default));
                remaining = await Work(backorderId);
                await Call(s => s.ScanAsync(backorderId, available[1], remaining.Document.Version, keeper, SystemRoles.WarehouseKeeper, default));
                await Assert.ThrowsAsync<PickingOperationException>(() => Decide(true, retailerOwner, SystemRoles.Retailer));
                remaining = await Work(backorderId);
                await Call(s => s.PostAsync(backorderId, remaining.Document.Version, keeper, SystemRoles.WarehouseKeeper, default));
                var resupplied = await Db(db => db.ShipmentRecords.SingleAsync(row => row.Id == deferred.Id));
                Assert.Equal(ShipmentStatuses.Issued, resupplied.Status);
                await Receive(resupplied, available[1]);
                Assert.NotNull(await Db(db => db.PaymentRecords.Where(row => row.SalesOrderId == order.Id).Select(row => row.DeliveredDate).SingleAsync()));
                Assert.Equal(amountBefore, await Db(db => db.PaymentRecords.Where(row => row.SalesOrderId == order.Id).Select(row => row.AdjustedAmount).SingleAsync()));
                continue;
            }
            var beforeStop = await Db(db => db.InventoryBalanceRecords.SingleAsync(row => row.BatchId == stockBatch));
            var decision = await Decide(true, retailerOwner, SystemRoles.Retailer);
            Assert.Equal(decision, await Decide(true, retailerOwner, SystemRoles.Retailer));
            var credited = Assert.Single(listed.Lines).LockedAmount;
            Assert.Equal(credited, decision.DebtOffset + decision.Refund);
            Assert.Equal(scenario == "refund" ? credited : 0, decision.Refund);
            Assert.Equal(scenario == "refund", decision.RefundId.HasValue);
            Assert.Equal(amountBefore - credited, await Db(db => db.PaymentRecords.Where(row => row.SalesOrderId == order.Id).Select(row => row.AdjustedAmount).SingleAsync()));
            var afterStop = await Db(db => db.InventoryBalanceRecords.SingleAsync(row => row.BatchId == stockBatch));
            Assert.Equal(beforeStop.PhysicalQuantity, afterStop.PhysicalQuantity);
            Assert.Equal(beforeStop.ReservedQuantity - 1, afterStop.ReservedQuantity);
            Assert.Equal("Cancelled", (await Work(backorderId)).Document.Status);
            Assert.Equal(ShipmentStatuses.ClosedUndelivered, await Db(db => db.ShipmentRecords.Where(row => row.Id == deferred.Id).Select(row => row.Status).SingleAsync()));
            Assert.NotNull(await Db(db => db.PaymentRecords.Where(row => row.SalesOrderId == order.Id).Select(row => row.DeliveredDate).SingleAsync()));
        }

    }
}
