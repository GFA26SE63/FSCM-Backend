using FSCM.Application;
using FSCM.Application.Features.AllocationRuns;
using FSCM.Application.Features.Inventory;
using FSCM.Application.Features.InventoryLocks;
using FSCM.Application.Features.Orders;
using FSCM.Application.Features.Picking;
using FSCM.Application.Features.QrLabels;
using FSCM.Domain.Authorization;
using FSCM.Domain.Entities;
using FSCM.Infrastructure;
using FSCM.IntegrationTests.Fixtures;
using FSCM.Persistence;
using FSCM.Persistence.AllocationRuns;
using FSCM.Persistence.DbContexts;
using FSCM.Persistence.WarehouseWork;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using System.Net.Http.Json;

namespace FSCM.IntegrationTests.Persistence;

public sealed class ProductionRecallPostgresTests
{
    [PostgresWorkflowFact]
    public async Task Recall_follows_root_lineage_across_custody_and_requires_all_active_targets_to_be_resolved()
    {
        var connection = new NpgsqlConnectionStringBuilder(Environment.GetEnvironmentVariable("FSCM_TEST_POSTGRES"));
        Assert.True(connection.Host is "127.0.0.1" or "localhost");
        Assert.Matches("^fscm_e2e_[a-z0-9_]+$", connection.Database!);
        connection.Database += $"_recall_{Guid.NewGuid().ToString("N")[..8]}";
        var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["ConnectionStrings:DefaultConnection"] = connection.ConnectionString,
            ["TestFixtures:DefaultPassword"] = "Local-E2e-Only!2049",
            ["Jwt:Secret"] = new string('r', 64),
            ["Jwt:Issuer"] = "FSCM.API",
            ["Jwt:Audience"] = "FSCM.Clients"
        }).Build();
        var services = new ServiceCollection().AddLogging().AddSingleton<IConfiguration>(config);
        services.AddApplicationServices().AddPersistenceServices(config).AddInfrastructureServices(config);
        var factory = new RecallFactoryStub();
        using var factoryClient = new HttpClient(factory) { BaseAddress = new Uri("http://localhost/") };
        services.AddSingleton<IFactoryGateway>(new FactoryHttpGateway(factoryClient));
        services.AddScoped<WorkflowDatabaseFixture>();
        await using var provider = services.BuildServiceProvider();
        await using var scope = provider.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<WorkflowDatabaseFixture>().SeedAsync();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var service = scope.ServiceProvider.GetRequiredService<ProductionRecallService>();

        var operatorUser = await db.UserAccountRecords.SingleAsync(user => user.Email == "operator@fscm.local");
        var keeper = await db.UserAccountRecords.SingleAsync(user => user.Email == "warehouse.keeper@fscm.local");
        var retailer = await db.UserAccountRecords.SingleAsync(user => user.Email == "retailer@fscm.local");
        var orderLine = await db.SalesOrderLineRecords.FirstAsync();
        var order = await db.SalesOrderRecords.SingleAsync(row => row.Id == orderLine.SalesOrderId);
        var warehouses = await db.WarehouseRecords.OrderBy(row => row.Code).Take(2).ToArrayAsync();
        var product = await db.ProductRecords.SingleAsync(row => row.Id == orderLine.ProductId);
        var now = DateTimeOffset.UtcNow;
        var today = DateOnly.FromDateTime(now.UtcDateTime);

        var operation = "api:ProductionRecalls.Get";
        Assert.Contains("warehouse-trace", SystemRoleGrants.For(SystemRoles.Operator));
        Assert.Contains(operation, SystemRoleGrants.For(SystemRoles.Operator));
        Assert.True(await db.ScreenApiMappings.AnyAsync(row => row.BusinessRole == SystemRoles.Operator &&
            row.ScreenCode == "warehouse-trace" && row.ApiCode == operation));
        Assert.False(await db.ScreenApiMappings.AnyAsync(row => row.BusinessRole == SystemRoles.WarehouseKeeper &&
            row.ApiCode == operation));
        Assert.True(await db.RolePermissionRecords.AnyAsync(row => row.RoleId == operatorUser.RoleDefinitionId &&
            row.PermissionKey == operation));

        var lot = NewLot(1);
        var otherLot = NewLot(2);
        db.AddRange(lot, otherLot);
        var pallet = new FactoryPallet { Id = Guid.NewGuid(), ProductionBatchId = lot.Id, Code = "PID-RECALL-01" };
        var otherPallet = new FactoryPallet { Id = Guid.NewGuid(), ProductionBatchId = otherLot.Id, Code = "PID-RECALL-02" };
        db.AddRange(pallet, otherPallet);
        var stock = NewStock(lot, warehouses[0]);
        var transferredStock = NewStock(lot, warehouses[1]);
        var otherStock = NewStock(otherLot, warehouses[0]);
        db.AddRange(stock, transferredStock, otherStock);
        db.AddRange(NewBalance(stock), NewBalance(transferredStock), NewBalance(otherStock));
        var root = NewLabel(stock, "CID-RECALL-01", QrLabelStatuses.Split, 3);
        var unrelated = NewLabel(otherStock, "CID-RECALL-010", QrLabelStatuses.Available, 1);
        db.AddRange(root, unrelated);
        db.AddRange(
            new FactoryCarton { Id = Guid.NewGuid(), PalletId = pallet.Id, Code = root.QrCode, Sequence = 1 },
            new FactoryCarton { Id = Guid.NewGuid(), PalletId = otherPallet.Id, Code = unrelated.QrCode, Sequence = 1 });
        var atWarehouse = NewLabel(transferredStock, "QR-RECALL-WAREHOUSE", QrLabelStatuses.Available, 2, root);
        var atRetailer = NewLabel(stock, "QR-RECALL-RETAILER", QrLabelStatuses.Delivered, 1, root);
        db.AddRange(atWarehouse, atRetailer);
        var receipt = new ReceiptConfirmation
        {
            Id = Guid.NewGuid(), SalesOrderId = order.Id, ConfirmedByRetailerUserId = retailer.Id,
            OperationKey = "recall-retailer-receipt", Status = "Confirmed", ConfirmedAt = now, CreatedAt = now
        };
        db.Add(receipt);
        db.Add(new ReceiptConfirmationQrLabel
        {
            Id = Guid.NewGuid(), ReceiptConfirmationId = receipt.Id, BatchQrLabelId = atRetailer.Id, ScannedAt = now
        });
        await db.SaveChangesAsync();

        await Assert.ThrowsAsync<InventoryOperationException>(() =>
            service.CreateAsync(new(lot.Code[..^1], "Partial code"), operatorUser.Id, default));
        var opened = await service.CreateAsync(new(lot.Code, "Quality recall"), operatorUser.Id, default);
        Assert.Equal(2, opened.Case.PendingCount);
        Assert.Equal(2, opened.Targets.Length);
        Assert.All(opened.Targets, target => Assert.Equal(root.QrCode, target.RootQrCode));
        var warehouseTarget = Assert.Single(opened.Targets, target => target.QrCode == atWarehouse.QrCode);
        var retailerTarget = Assert.Single(opened.Targets, target => target.QrCode == atRetailer.QrCode);
        Assert.Equal(warehouses[1].Code, warehouseTarget.WarehouseCode);
        Assert.Equal(order.OrderCode, retailerTarget.OrderCode);
        Assert.Equal(order.RetailerNameSnapshot, retailerTarget.RetailerName);
        var orderStore = scope.ServiceProvider.GetRequiredService<IOrderStore>();
        var allocationStore = new AllocationRunStore(db);
        var realTimeStore = scope.ServiceProvider.GetRequiredService<IRealTimeAllocationStore>();
        var pickingStore = scope.ServiceProvider.GetRequiredService<IPickingStore>();
        var inventory = scope.ServiceProvider.GetRequiredService<IInventoryStore>();
        var candidates = await orderStore.ListCandidatesAsync(product.Id, default);
        Assert.True(candidates.Single(row => row.Batch.Id == stock.Id).ProductionRecallHeld);
        Assert.False(candidates.Single(row => row.Batch.Id == otherStock.Id).ProductionRecallHeld);
        var available = await allocationStore.ListAvailableStockAsync([product.Id], today, default);
        Assert.DoesNotContain(available, row => row.Batch.Id == stock.Id || row.Batch.Id == transferredStock.Id);
        Assert.Contains(available, row => row.Batch.Id == otherStock.Id);
        var realTime = (await realTimeStore.LoadForUpdateAsync(order.Id, default))!;
        Assert.Equal(0m, realTime.Candidates.Single(row => row.Batch.Id == stock.Id).IssuableQuantity);
        Assert.Equal(otherStock.Quantity, realTime.Candidates.Single(row => row.Batch.Id == otherStock.Id).IssuableQuantity);
        Assert.True((await pickingStore.FindBatchPickStateAsync(stock.Id, default))!.HasLockRequiringResolution);
        Assert.Equal(stock.Quantity, (await inventory.FindBatchInventoryAsync(stock.Id, default))!.ActiveLockedQuantity);
        await Assert.ThrowsAsync<InventoryOperationException>(() =>
            service.CreateAsync(new(lot.Code, "Duplicate"), operatorUser.Id, default));
        await Assert.ThrowsAsync<InventoryOperationException>(() =>
            service.CloseAsync(opened.Case.Id, opened.Case.Version, operatorUser.Id, default));

        var current = await service.AssignAsync(opened.Case.Id, warehouseTarget.Id,
            new(opened.Case.Version, keeper.Id), operatorUser.Id, default);
        await Assert.ThrowsAsync<InventoryOperationException>(() => service.ResolveAsync(current.Case.Id, warehouseTarget.Id,
            new(current.Case.Version, "Unavailable", "Invalid for warehouse", "Photo-01", null), operatorUser.Id, default));

        var hold = new InventoryLock
        {
            Id = Guid.NewGuid(), BatchId = transferredStock.Id, WarehouseId = transferredStock.WarehouseId,
            ProductId = product.Id, LockedQuantity = 2, Reason = InventoryLockReasons.Recall, Status = InventoryLockStatuses.Active,
            LockedByUserId = keeper.Id, Version = 1, CreatedAt = now, UpdatedAt = now
        };
        db.Add(hold);
        await db.SaveChangesAsync();
        current = await service.ResolveAsync(current.Case.Id, warehouseTarget.Id,
            new(current.Case.Version, "Locked", "Segregated", "Photo-01", hold.Id.ToString()), operatorUser.Id, default);
        current = await service.AssignAsync(current.Case.Id, retailerTarget.Id,
            new(current.Case.Version, operatorUser.Id), operatorUser.Id, default);
        current = await service.ResolveAsync(current.Case.Id, retailerTarget.Id,
            new(current.Case.Version, "Unavailable", "Already sold", "Retailer-confirmation-01", null), operatorUser.Id, default);
        Assert.Equal(0, current.Case.PendingCount);

        var lateRoot = NewLabel(stock, "CID-RECALL-LATE", QrLabelStatuses.Available, 1);
        db.AddRange(lateRoot, new FactoryCarton { Id = Guid.NewGuid(), PalletId = pallet.Id, Code = lateRoot.QrCode, Sequence = 2 });
        await db.SaveChangesAsync();
        await Assert.ThrowsAsync<InventoryOperationException>(() =>
            service.CloseAsync(current.Case.Id, current.Case.Version, operatorUser.Id, default));
        current = await service.RefreshAsync(current.Case.Id, current.Case.Version, operatorUser.Id, default);
        Assert.Equal(1, current.Case.PendingCount);
        var lateTarget = Assert.Single(current.Targets, target => target.QrCode == lateRoot.QrCode);
        current = await service.AssignAsync(current.Case.Id, lateTarget.Id,
            new(current.Case.Version, keeper.Id), operatorUser.Id, default);

        var disposal = new WriteOff
        {
            Id = Guid.NewGuid(), WriteOffCode = "WO-RECALL", WarehouseId = stock.WarehouseId,
            CreatedByUserId = keeper.Id, Status = "Disposed", CreatedAt = now, UpdatedAt = now
        };
        var currentLabel = await db.BatchQrLabelRecords.SingleAsync(label => label.Id == lateRoot.Id);
        currentLabel.Status = QrLabelStatuses.Invalidated;
        db.Add(disposal);
        db.Add(new QrLabelEvent
        {
            Id = Guid.NewGuid(), BatchQrLabelId = lateRoot.Id, WarehouseId = stock.WarehouseId,
            PerformedByUserId = keeper.Id, OperationKey = "recall-disposal-01", EventType = QrLabelEventTypes.Invalidated,
            FromStatus = QrLabelStatuses.Available, ToStatus = QrLabelStatuses.Invalidated, ReferenceCode = disposal.WriteOffCode,
            Quantity = 1, OccurredAt = now
        });
        await db.SaveChangesAsync();
        current = await service.ResolveAsync(current.Case.Id, lateTarget.Id,
            new(current.Case.Version, "Disposed", "Destroyed", "Photo-02", disposal.WriteOffCode), operatorUser.Id, default);
        var closed = await service.CloseAsync(current.Case.Id, current.Case.Version, operatorUser.Id, default);
        Assert.NotNull(closed.Case.ClosedAt);
        Assert.Equal(0, closed.Case.PendingCount);
        Assert.Equal(3, closed.Case.TargetCount);
        Assert.Equal(0, (await service.ListAsync(default)).Single(row => row.Id == closed.Case.Id).PendingCount);

        // The factory can report a valid production code before the first pallet has reached a warehouse.
        var incomingLot = NewLot(3);
        const string incomingQr = "CID-RECALL-INCOMING";
        factory.Trace = new(incomingLot, incomingLot.Sku, null, null, null, [], [incomingQr], [warehouses[0].Id]);
        var inbound = await service.CreateAsync(new(incomingLot.Code, "Hold before receiving"), operatorUser.Id, default);
        var incoming = Assert.Single(inbound.Targets);
        Assert.Equal(incomingQr, incoming.QrCode);
        Assert.Equal("FactoryPending", incoming.LabelStatus);
        await Assert.ThrowsAsync<InventoryOperationException>(() =>
            service.CloseAsync(inbound.Case.Id, inbound.Case.Version, operatorUser.Id, default));

        var incomingStock = NewStock(incomingLot, warehouses[0]);
        var incomingPallet = new FactoryPallet { Id = Guid.NewGuid(), ProductionBatchId = incomingLot.Id, Code = "PID-RECALL-INCOMING" };
        db.AddRange(incomingStock, NewBalance(incomingStock), incomingPallet, NewLabel(incomingStock, incomingQr, QrLabelStatuses.Available, 1),
            new FactoryCarton { Id = Guid.NewGuid(), PalletId = incomingPallet.Id, Code = incomingQr, Sequence = 1 });
        await db.SaveChangesAsync();
        Assert.True(await db.RecallHeldBatches.AnyAsync(row => row.Id == incomingStock.Id));
        Assert.DoesNotContain(await allocationStore.ListAvailableStockAsync([product.Id], today, default),
            row => row.Batch.Id == incomingStock.Id);
        Assert.True(await db.RecallHeldBatches.AnyAsync(row => row.Id == stock.Id));
        Assert.False(await db.RecallHeldBatches.AnyAsync(row => row.Id == otherStock.Id));
        inbound = await service.RefreshAsync(inbound.Case.Id, inbound.Case.Version, operatorUser.Id, default);
        var received = Assert.Single(inbound.Targets);
        Assert.Equal(incoming.Id, received.Id);
        Assert.Equal(incomingStock.Id, received.BatchId);

        FactoryProductionBatch NewLot(int sequence) => new()
        {
            Id = Guid.NewGuid(), Code = $"BID-RECALL-{sequence}", FactoryCode = "RECALL", ProductionLine = "A",
            DailySequence = sequence, ProductId = product.Id, Sku = product.Sku, ProductName = product.Name,
            ProductionDate = today.AddDays(-1), ExpirationDate = today.AddDays(30), UnitsPerCarton = 12,
            OperationKey = $"recall-lot-{sequence}", CreatedByUserId = operatorUser.Id, CreatedAt = now
        };
        Batch NewStock(FactoryProductionBatch source, Warehouse warehouse) => new()
        {
            Id = Guid.NewGuid(), FactoryProductionBatchId = source.Id, WarehouseReceiptDate = today,
            WarehouseId = warehouse.Id, ProductId = product.Id, BatchCode = $"{warehouse.Code}-{source.Code}",
            Quantity = 3, ProductionDate = source.ProductionDate, ExpirationDate = source.ExpirationDate,
            ExpiryStatus = "Normal", StockStatus = "Available", Version = 1, CreatedAt = now, UpdatedAt = now
        };
        InventoryBalance NewBalance(Batch batch) => new()
        {
            Id = Guid.NewGuid(), BatchId = batch.Id, PhysicalQuantity = batch.Quantity,
            AvailableQuantity = batch.Quantity, Version = 1, UpdatedAt = now
        };
        BatchQrLabel NewLabel(Batch batch, string qr, string status, decimal quantity, BatchQrLabel? parent = null) => new()
        {
            Id = Guid.NewGuid(), BatchId = batch.Id, CurrentWarehouseId = batch.WarehouseId, QrCode = qr,
            ParentLabelId = parent?.Id, RootLabelId = parent?.Id, Status = status, Quantity = quantity,
            Version = 1, GeneratedAt = now, UpdatedAt = now
        };
    }

    private sealed class RecallFactoryStub : HttpMessageHandler
    {
        public FactorySourceTrace? Trace { get; set; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(Trace is { } trace && request.RequestUri?.Query == $"?code={trace.Batch.Code}"
                ? new HttpResponseMessage(System.Net.HttpStatusCode.OK) { Content = JsonContent.Create(trace) }
                : new HttpResponseMessage(System.Net.HttpStatusCode.NotFound));
    }
}
