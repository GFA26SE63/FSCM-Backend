using FSCM.Application.Features.Inventory;
using FSCM.Application.Features.QrLabels;
using FSCM.Application.Features.Stocktakes;
using FSCM.Domain.Authorization;
using FSCM.Domain.Entities;
using FSCM.Persistence.DbContexts;
using FSCM.Persistence.Stocktakes;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace FSCM.IntegrationTests.Persistence;

public sealed class StocktakeIssuedQrPostgresTests
{
    private sealed class Database : IAsyncDisposable
    {
        private readonly DbContextOptions<AppDbContext> options;
        public readonly Guid Admin = Guid.NewGuid(), Keeper = Guid.NewGuid(), Warehouse = Guid.NewGuid(),
            Batch = Guid.NewGuid(), PendingPicked = Guid.NewGuid();
        public readonly Guid[] IssuedPicked = [Guid.NewGuid(), Guid.NewGuid()];
        public AppDbContext Open() => new(options);

        public Database()
        {
            var connection = new NpgsqlConnectionStringBuilder(Environment.GetEnvironmentVariable("FSCM_STOCKTAKE_TEST_POSTGRES"));
            Assert.True(connection.Host is "127.0.0.1" or "localhost", "Stocktake tests require an isolated local cluster.");
            connection.Database = $"fscm_stocktake_issued_test_{Guid.NewGuid():N}";
            options = new DbContextOptionsBuilder<AppDbContext>().UseNpgsql(connection.ConnectionString).Options;
        }

        public async Task Initialize()
        {
            await using var db = Open();
            await db.Database.EnsureCreatedAsync();
            var now = DateTimeOffset.UtcNow;
            var region = new Region { Id = Guid.NewGuid(), Code = "TEST", Name = "Test", IsActive = true };
            var category = new ProductCategory { Id = Guid.NewGuid(), Code = "CAT", Name = "Test", IsActive = true };
            var product = new Product { Id = Guid.NewGuid(), ProductCategoryId = category.Id, Sku = "MILK", Name = "Milk",
                Unit = "Carton", Status = "Published", ShelfLifeHours = 1000, NearDateThresholdHours = 24 };
            var adminRole = new RoleDefinition { Id = Guid.NewGuid(), Code = "Admin", BaseRole = "Admin", Name = "Admin",
                IsSystem = true, CreatedAt = now, UpdatedAt = now };
            var keeperRole = new RoleDefinition { Id = Guid.NewGuid(), Code = "WarehouseKeeper", BaseRole = "WarehouseKeeper",
                Name = "Keeper", IsSystem = true, CreatedAt = now, UpdatedAt = now };
            var group = new SalesGroup { Id = Guid.NewGuid(), RegionId = region.Id, Code = "SG", Name = "Sales",
                IsActive = true, CreatedAt = now, UpdatedAt = now };
            var retailer = new Retailer { Id = Guid.NewGuid(), RegionId = region.Id, Code = "RT", Name = "Retailer",
                Status = "Active", RetailerType = "Grocery", StoreSizeCategory = "S", PurchaseFrequencyPerMonth = 1,
                DeclaredByUserId = Admin, CreatedAt = now, UpdatedAt = now };
            db.AddRange(region, category, product, adminRole, keeperRole, group, retailer,
                new UserAccount { Id = Admin, Email = "admin@test.local", FullName = "Admin", Role = "Admin",
                    RoleDefinition = adminRole, IdentityProvider = "Local", IsActive = true },
                new UserAccount { Id = Keeper, Email = "keeper@test.local", FullName = "Keeper", Role = "WarehouseKeeper",
                    RoleDefinition = keeperRole, IdentityProvider = "Local", IsActive = true },
                new Warehouse { Id = Warehouse, Code = "WH", Name = "Warehouse", RegionId = region.Id, IsActive = true },
                new UserWarehouseAssignment { Id = Guid.NewGuid(), UserAccountId = Keeper, WarehouseId = Warehouse, IsActive = true },
                new Batch { Id = Batch, WarehouseId = Warehouse, ProductId = product.Id, BatchCode = "LOT",
                    Quantity = 8, ProductionDate = new DateOnly(2026, 1, 1), ExpirationDate = new DateOnly(2027, 1, 1),
                    StockStatus = "InStock", ExpiryStatus = "Valid", Version = 2 },
                new InventoryBalance { Id = Guid.NewGuid(), BatchId = Batch, PhysicalQuantity = 8,
                    ReservedQuantity = 1, AvailableQuantity = 7, Version = 2, UpdatedAt = now });

            var issuedPicking = AddOrderFlow(db, retailer, group, "ISSUED", now, issued: true);
            var pendingPicking = AddOrderFlow(db, retailer, group, "PENDING", now, issued: false);
            for (var i = 0; i < 7; i++) AddLabel(db, Guid.NewGuid(), $"CID-FREE-{i}", QrLabelStatuses.Available, now);
            AddLabel(db, PendingPicked, "CID-PENDING", QrLabelStatuses.Picked, now);
            AddPickedEvent(db, PendingPicked, pendingPicking.PickingCode, now);
            for (var i = 0; i < IssuedPicked.Length; i++)
            {
                AddLabel(db, IssuedPicked[i], $"CID-ISSUED-{i}", QrLabelStatuses.Picked, now);
                AddPickedEvent(db, IssuedPicked[i], issuedPicking.PickingCode, now);
            }
            await db.SaveChangesAsync();
        }

        private PickingList AddOrderFlow(AppDbContext db, Retailer retailer, SalesGroup group, string suffix,
            DateTimeOffset now, bool issued)
        {
            var order = new SalesOrder { Id = Guid.NewGuid(), OrderCode = $"SO-{suffix}", RetailerId = retailer.Id,
                RetailerCodeSnapshot = retailer.Code, RetailerNameSnapshot = retailer.Name, SalesGroupId = group.Id,
                CreatedByUserId = Admin, ClientOrderKey = Guid.NewGuid(), RequestHash = "test", Source = "Portal",
                Status = issued ? "Issued" : "Picking", PaymentMethod = "Prepaid", DeliveryAddress = "Test address",
                ServerReceivedAt = now, AcceptedAt = now, CreatedAt = now, UpdatedAt = now };
            var purchaseOrder = new PurchaseOrder { Id = Guid.NewGuid(), PurchaseOrderCode = $"PO-{suffix}",
                SalesOrderId = order.Id, SalesOrderQuoteId = Guid.NewGuid(), Status = "Issued", PaymentMethod = "Prepaid",
                IssuedAt = now, IssuedByUserId = Admin, CreatedAt = now, UpdatedAt = now };
            var picking = new PickingList { Id = Guid.NewGuid(), PickingCode = $"PICK-{suffix}",
                PurchaseOrderId = purchaseOrder.Id, WarehouseId = Warehouse, AssignedToUserId = Keeper,
                Status = "Completed", StartedAt = now, ConfirmedAt = now, ConfirmedByUserId = Keeper,
                Version = 1, CreatedAt = now, UpdatedAt = now };
            db.AddRange(order, purchaseOrder, picking,
                new SalesOrderQuote { Id = purchaseOrder.SalesOrderQuoteId, SalesOrderId = order.Id,
                    AllocationRunId = Guid.NewGuid(), RevisionNumber = 1, Status = "Accepted", IssuedAt = now,
                    ExpiresAt = now.AddHours(1), AcceptedByUserId = Admin, AcceptedAt = now,
                    PurchaseOrderId = purchaseOrder.Id, CreatedAt = now, UpdatedAt = now },
                new Shipment { Id = Guid.NewGuid(), SalesOrderId = order.Id, WarehouseId = Warehouse,
                    PickingListId = picking.Id, ShipmentCode = $"SHIP-{suffix}", Status = issued ? "Issued" : "Ready",
                    TotalQuantity = issued ? 2 : 1, ReadyAt = now, IssuedAt = issued ? now : null,
                    Version = 1, CreatedAt = now, UpdatedAt = now });
            return picking;
        }

        private void AddLabel(AppDbContext db, Guid id, string code, string status, DateTimeOffset now) =>
            db.Add(new BatchQrLabel { Id = id, BatchId = Batch, CurrentWarehouseId = Warehouse, QrCode = code,
                Quantity = 1, Status = status, Version = 1, GeneratedAt = now, UpdatedAt = now });

        private void AddPickedEvent(AppDbContext db, Guid labelId, string pickingCode, DateTimeOffset now) =>
            db.Add(new QrLabelEvent { Id = Guid.NewGuid(), BatchQrLabelId = labelId, WarehouseId = Warehouse,
                PerformedByUserId = Keeper, OperationKey = $"pick:{labelId:N}", EventType = QrLabelEventTypes.Picked,
                FromStatus = QrLabelStatuses.Available, ToStatus = QrLabelStatuses.Picked,
                Quantity = 1, ReferenceCode = pickingCode, OccurredAt = now });

        public async Task<StocktakeResult> Call(Func<StocktakeService, Task<StocktakeResult>> action)
        {
            await using var db = Open();
            return await action(new StocktakeService(db, TimeProvider.System));
        }

        public async ValueTask DisposeAsync()
        {
            await using var db = Open();
            await db.Database.EnsureDeletedAsync();
        }
    }

    [StocktakePostgresFact]
    public async Task Issued_but_not_dispatched_cartons_are_excluded_while_unissued_picked_cartons_remain_counted()
    {
        await using var f = new Database();
        await f.Initialize();
        // Ten labels still exist, but ConfirmIssue has already removed two issued cartons from physical stock.
        var document = await f.Call(s => s.CreateAsync(new(Guid.NewGuid(), f.Warehouse, [f.Batch], null),
            f.Keeper, SystemRoles.WarehouseKeeper, default));
        var line = Assert.Single(document.Lines);
        Assert.Equal(8, line.SystemQuantity);
        Assert.Equal(8, line.Labels.Length);
        Assert.Contains(line.Labels, l => l.Id == f.PendingPicked);
        Assert.DoesNotContain(line.Labels, l => f.IssuedPicked.Contains(l.Id));

        document = await f.Call(s => s.ActAsync(document.Id, "refresh", new(document.Version, null),
            f.Keeper, SystemRoles.WarehouseKeeper, default));
        line = Assert.Single(document.Lines);
        Assert.Equal(8, line.Labels.Length);
        Assert.DoesNotContain(line.Labels, l => f.IssuedPicked.Contains(l.Id));
        var missing = line.Labels.First(l => l.Status == QrLabelStatuses.Available).Id;
        var counted = line.Labels.Where(l => l.Id != missing).Select(l => l.Id).ToArray();
        document = await f.Call(s => s.SaveCountsAsync(document.Id,
            new(document.Version, [new(line.Id, 7, "Thiếu một thùng còn tại kho", counted)]),
            f.Keeper, SystemRoles.WarehouseKeeper, default));
        document = await f.Call(s => s.ActAsync(document.Id, "submit", new(document.Version, null),
            f.Keeper, SystemRoles.WarehouseKeeper, default));
        document = await f.Call(s => s.ActAsync(document.Id, "approve", new(document.Version, null),
            f.Admin, SystemRoles.Admin, default));
        Assert.Equal(StocktakeStatuses.Approved, document.Status);

        await using var verify = f.Open();
        var balance = await verify.InventoryBalanceRecords.SingleAsync(b => b.BatchId == f.Batch);
        Assert.Equal(7, balance.PhysicalQuantity);
        Assert.Equal(1, balance.ReservedQuantity);
        Assert.Equal(6, balance.AvailableQuantity);
        Assert.Equal(7, (await verify.BatchRecords.SingleAsync(b => b.Id == f.Batch)).Quantity);
        var labels = await verify.BatchQrLabelRecords.Where(l => l.BatchId == f.Batch).ToArrayAsync();
        Assert.Equal(10, labels.Length);
        Assert.All(labels.Where(l => f.IssuedPicked.Contains(l.Id) || l.Id == f.PendingPicked),
            label => Assert.Equal(QrLabelStatuses.Picked, label.Status));
        Assert.Equal(QrLabelStatuses.Missing, labels.Single(l => l.Id == missing).Status);
        var adjustment = Assert.Single(await verify.InventoryTransactionRecords.Where(t => t.SourceId == document.Id).ToArrayAsync());
        Assert.Equal(InventoryTransactionTypes.AdjustmentDecrease, adjustment.TransactionType);
        Assert.Equal(-1, adjustment.PhysicalQuantityDelta);
        var labelEvent = Assert.Single(await verify.QrLabelEventRecords.Where(e => e.EventType == "StocktakeMissing").ToArrayAsync());
        Assert.Equal(missing, labelEvent.BatchQrLabelId);
    }
}
