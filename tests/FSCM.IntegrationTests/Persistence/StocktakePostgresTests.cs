using FSCM.Application.Features.Inventory;
using FSCM.Application.Features.InventoryLocks;
using FSCM.Application.Features.QrLabels;
using FSCM.Application.Features.Stocktakes;
using FSCM.Domain.Authorization;
using FSCM.Domain.Entities;
using FSCM.Persistence.DbContexts;
using FSCM.Persistence.Stocktakes;
using FSCM.Application.Features.Reports;
using FSCM.Persistence.Reports;
using FSCM.Persistence.Migrations;
using FSCM.Persistence.InventoryLocks;
using FSCM.Persistence.QrLabels;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql;

namespace FSCM.IntegrationTests.Persistence;

public sealed class StocktakePostgresFactAttribute : FactAttribute
{
    public StocktakePostgresFactAttribute()
    {
        if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("FSCM_STOCKTAKE_TEST_POSTGRES")))
            Skip = "Set FSCM_STOCKTAKE_TEST_POSTGRES to a disposable local PostgreSQL cluster.";
    }
}

public sealed class StocktakePostgresTests
{
    private sealed class Database : IAsyncDisposable
    {
        public readonly Guid Admin = Guid.NewGuid(), Keeper = Guid.NewGuid(), Warehouse = Guid.NewGuid(), Other = Guid.NewGuid(), Product = Guid.NewGuid();
        private readonly DbContextOptions<AppDbContext> options;
        private int batchNumber;
        public AppDbContext Open() => new(options);
        public Database()
        {
            var connection = new NpgsqlConnectionStringBuilder(Environment.GetEnvironmentVariable("FSCM_STOCKTAKE_TEST_POSTGRES"));
            Assert.True(connection.Host is "127.0.0.1" or "localhost", "Stocktake tests require an isolated local cluster.");
            connection.Database = $"fscm_stocktake_test_{Guid.NewGuid():N}";
            options = new DbContextOptionsBuilder<AppDbContext>().UseNpgsql(connection.ConnectionString).Options;
        }
        public async Task Initialize()
        {
            await using var db = Open();
            await db.Database.EnsureCreatedAsync();
            var now = DateTimeOffset.UtcNow;
            var region = new Region { Id = Guid.NewGuid(), Code = "TEST", Name = "Test", IsActive = true };
            var category = new ProductCategory { Id = Guid.NewGuid(), Code = "CAT", Name = "Test", IsActive = true };
            var adminRole = new RoleDefinition { Id = Guid.NewGuid(), Code = "Admin", BaseRole = "Admin", Name = "Admin", IsSystem = true, CreatedAt = now, UpdatedAt = now };
            var keeperRole = new RoleDefinition { Id = Guid.NewGuid(), Code = "WarehouseKeeper", BaseRole = "WarehouseKeeper", Name = "Keeper", IsSystem = true, CreatedAt = now, UpdatedAt = now };
            db.AddRange(region, category, adminRole, keeperRole,
                new UserAccount { Id = Admin, Email = "admin@test.local", FullName = "Admin", Role = "Admin", RoleDefinition = adminRole, IdentityProvider = "Local", IsActive = true },
                new UserAccount { Id = Keeper, Email = "keeper@test.local", FullName = "Keeper", Role = "WarehouseKeeper", RoleDefinition = keeperRole, IdentityProvider = "Local", IsActive = true },
                new Warehouse { Id = Warehouse, Code = "WH-A", Name = "Warehouse A", RegionId = region.Id, IsActive = true },
                new Warehouse { Id = Other, Code = "WH-B", Name = "Warehouse B", RegionId = region.Id, IsActive = true },
                new Product { Id = Product, ProductCategoryId = category.Id, Sku = "SKU001", Name = "Test milk", Unit = "Carton", Status = "Published", ShelfLifeHours = 1000, NearDateThresholdHours = 24 },
                new UserWarehouseAssignment { Id = Guid.NewGuid(), UserAccountId = Keeper, WarehouseId = Warehouse, IsActive = true });
            await db.SaveChangesAsync();
        }
        public async Task<Guid> Batch(decimal quantity = 10, decimal reserved = 0, bool qr = false, Guid? warehouse = null)
        {
            await using var db = Open();
            var number = ++batchNumber;
            var id = Guid.NewGuid();
            db.Add(new Batch { Id = id, WarehouseId = warehouse ?? Warehouse, ProductId = Product,
                BatchCode = $"LOT-{number}", Quantity = quantity, ProductionDate = new DateOnly(2026, 1, 1).AddDays(number),
                ExpirationDate = new DateOnly(2027, 1, 1), StockStatus = "InStock", ExpiryStatus = "Valid", Version = 1 });
            db.Add(new InventoryBalance { Id = Guid.NewGuid(), BatchId = id, PhysicalQuantity = quantity,
                ReservedQuantity = reserved, AvailableQuantity = quantity - reserved, Version = 1 });
            if (qr) for (var i = 0; i < quantity; i++)
                db.Add(new BatchQrLabel { Id = Guid.NewGuid(), BatchId = id, CurrentWarehouseId = warehouse ?? Warehouse,
                    QrCode = $"CID-{number}-{i}", Quantity = 1, Status = QrLabelStatuses.Available, Version = 1,
                    GeneratedAt = DateTimeOffset.UtcNow, UpdatedAt = DateTimeOffset.UtcNow });
            await db.SaveChangesAsync();
            return id;
        }
        public async Task<T> Call<T>(Func<StocktakeService, Task<T>> action)
        {
            await using var db = Open();
            return await action(new StocktakeService(db, TimeProvider.System));
        }
        public Task<StocktakeResult> Create(params Guid[] batches) =>
            Call(s => s.CreateAsync(new(Guid.NewGuid(), Warehouse, batches, "Kiểm kê"), Keeper, "WarehouseKeeper", default));
        public Task<StocktakeResult> Count(StocktakeResult d, params StocktakeCountData[] lines) =>
            Call(s => s.SaveCountsAsync(d.Id, new(d.Version, lines), Keeper, "WarehouseKeeper", default));
        public Task<StocktakeResult> Act(StocktakeResult d, string action, string? note = null) =>
            Call(s => s.ActAsync(d.Id, action, new(d.Version, note), action is "approve" or "reject" ? Admin : Keeper,
                action is "approve" or "reject" ? "Admin" : "WarehouseKeeper", default));
        public async ValueTask DisposeAsync() { await using var db = Open(); await db.Database.EnsureDeletedAsync(); }
    }

    [StocktakePostgresFact]
    public async Task Approved_equal_qr_count_repairs_the_batch_quantity_without_moving_stock()
    {
        await using var f = new Database();
        await f.Initialize();
        var batchId = await f.Batch(quantity: 13, qr: true);
        await using (var db = f.Open())
        {
            var batch = await db.BatchRecords.SingleAsync(row => row.Id == batchId);
            batch.Quantity = 25;
            await db.SaveChangesAsync();
        }

        var count = await f.Create(batchId);
        var line = Assert.Single(count.Lines);
        Assert.Equal(13, line.SystemQuantity);
        count = await f.Count(count, new StocktakeCountData(line.Id, 13, null, line.Labels.Select(label => label.Id).ToArray()));
        count = await f.Act(count, "submit");

        await using (var db = f.Open())
            Assert.Equal(25, (await db.BatchRecords.SingleAsync(row => row.Id == batchId)).Quantity);

        count = await f.Act(count, "approve");

        await using var verify = f.Open();
        var repaired = await verify.BatchRecords.SingleAsync(row => row.Id == batchId);
        Assert.Equal(13, repaired.Quantity);
        Assert.Equal(2, repaired.Version);
        var balance = await verify.InventoryBalanceRecords.SingleAsync(row => row.BatchId == batchId);
        Assert.Equal(13, balance.PhysicalQuantity);
        Assert.Equal(1, balance.Version);
        Assert.False(await verify.InventoryTransactionRecords.AnyAsync(row => row.BatchId == batchId));
        Assert.True(await verify.AuditLogRecords.AnyAsync(row => row.EntityId == count.Id && row.Action == "approve"));
    }

    [StocktakePostgresFact]
    public async Task Legacy_counts_are_scoped_reviewed_atomic_and_replayable()
    {
        await using var f = new Database(); await f.Initialize();
        var batch = await f.Batch();
        var foreign = await f.Batch(warehouse: f.Other);
        var warehouses = await f.Call(s => s.WarehousesAsync(f.Keeper, "WarehouseKeeper", default));
        Assert.Single(warehouses); Assert.Equal(f.Warehouse, warehouses[0].Id);
        await Assert.ThrowsAsync<InventoryOperationException>(() => f.Call(s => s.CandidatesAsync(f.Other, f.Keeper, "WarehouseKeeper", default)));
        await Assert.ThrowsAsync<InventoryOperationException>(() => f.Create(foreign));
        var input = new CreateStocktakeData(Guid.NewGuid(), f.Warehouse, [batch], "Đếm kho");
        var d = await f.Call(s => s.CreateAsync(input, f.Keeper, "WarehouseKeeper", default));
        var replay = await f.Call(s => s.CreateAsync(input, f.Keeper, "WarehouseKeeper", default));
        Assert.Equal(d.Id, replay.Id);
        Assert.Matches(@"^KK-\d{8}-0001$", d.Code);
        Assert.Equal(d.Code, replay.Code);
        await Assert.ThrowsAsync<InventoryOperationException>(() => f.Call(s => s.CreateAsync(input with { Note = "Changed" }, f.Keeper, "WarehouseKeeper", default)));
        await Assert.ThrowsAsync<InventoryOperationException>(() => f.Act(d, "submit"));
        await Assert.ThrowsAsync<InventoryOperationException>(() => f.Count(d, new StocktakeCountData[] { null! }));
        d = await f.Count(d, new StocktakeCountData(d.Lines[0].Id, 8, null, []));
        await Assert.ThrowsAsync<InventoryOperationException>(() => f.Act(d, "submit"));
        d = await f.Count(d, new StocktakeCountData(d.Lines[0].Id, 8, "Thiếu khi kiểm đếm", []));
        d = await f.Act(d, "submit");
        await using (var verify = f.Open()) Assert.Equal(10, (await verify.InventoryBalanceRecords.SingleAsync(x => x.BatchId == batch)).PhysicalQuantity);
        var submitted = d;
        d = await f.Act(d, "approve");
        Assert.Equal("Approved", d.Status);
        var duplicate = await f.Act(submitted, "approve");
        Assert.Equal(d.Version, duplicate.Version);
        await using (var verify = f.Open())
        {
            var stock = await verify.InventoryBalanceRecords.SingleAsync(x => x.BatchId == batch);
            Assert.Equal(8, stock.PhysicalQuantity); Assert.Equal(8, stock.AvailableQuantity);
            Assert.Equal(8, (await verify.BatchRecords.SingleAsync(x => x.Id == batch)).Quantity);
            var ledger = Assert.Single(await verify.InventoryTransactionRecords.Where(x => x.SourceId == d.Id).ToArrayAsync());
            Assert.Equal(-2, ledger.PhysicalQuantityDelta); Assert.Equal("AdjustmentDecrease", ledger.TransactionType);
            Assert.Single(await verify.AuditLogRecords.Where(x => x.EntityId == d.Id && x.Action == "approve").ToArrayAsync());
            var today = DateOnly.FromDateTime(DateTimeOffset.UtcNow.ToOffset(TimeSpan.FromHours(7)).DateTime);
            var report = await new WarehouseLogisticsReportStore(verify).ReadAsync(new(today, today), today, default);
            var stockRow = Assert.Single(report.Warehouses.Single(w => w.Id == f.Warehouse).Products);
            Assert.Equal(0, stockRow.TransferIssue);
            Assert.Equal(8, stockRow.OnHand);
        }
        await Assert.ThrowsAsync<InventoryOperationException>(() => f.Act(d, "refresh"));
        var otherView = await f.Call(s => s.ListAsync(f.Keeper, "WarehouseKeeper", null, null, 1, 20, default));
        Assert.Single(otherView.Items);
    }

    [StocktakePostgresFact]
    public async Task QR_shortage_and_recovery_preserve_identity_and_reject_foreign_or_duplicate_labels()
    {
        await using var f = new Database(); await f.Initialize();
        var batch = await f.Batch(3, qr: true);
        var d = await f.Create(batch);
        var line = Assert.Single(d.Lines); Assert.True(line.QrTracked);
        var present = line.Labels.Take(2).Select(l => l.Id).ToArray();
        await Assert.ThrowsAsync<InventoryOperationException>(() => f.Count(d, new StocktakeCountData(line.Id, 2, "Thiếu thùng", [Guid.NewGuid()])));
        await Assert.ThrowsAsync<InventoryOperationException>(() => f.Count(d, new StocktakeCountData(line.Id, 2, "Thiếu thùng", [present[0], present[0]])));
        var fullReason = "Thiếu thùng: " + new string('a', 600);
        d = await f.Count(d, new StocktakeCountData(line.Id, 2, fullReason, present));
        d = await f.Act(await f.Act(d, "submit"), "approve");
        await using (var verify = f.Open())
        {
            Assert.Equal(2, await verify.BatchQrLabelRecords.CountAsync(l => l.BatchId == batch && l.Status == "Available"));
            var missingEvent = Assert.Single(await verify.QrLabelEventRecords.Where(e => e.EventType == "StocktakeMissing").ToArrayAsync());
            Assert.True(missingEvent.Note!.Length <= 500);
            Assert.Equal(fullReason, (await verify.Set<StocktakeLine>().SingleAsync(l => l.StocktakeId == d.Id)).Reason);
        }
        // Inspecting a missing QR records an event without changing custody; it must remain recoverable.
        await using (var inspect = f.Open())
        {
            var missing = await inspect.BatchQrLabelRecords.SingleAsync(l => l.BatchId == batch && l.Status == "Missing");
            missing.Version++; missing.UpdatedAt = DateTimeOffset.UtcNow;
            inspect.QrLabelEventRecords.Add(new QrLabelEvent {
                Id = Guid.NewGuid(), BatchQrLabelId = missing.Id, WarehouseId = f.Warehouse,
                PerformedByUserId = f.Keeper, OperationKey = $"inspect:{Guid.NewGuid():N}", EventType = "Inspected",
                FromStatus = "Missing", ToStatus = "Missing", Quantity = 1, OccurredAt = DateTimeOffset.UtcNow
            });
            await inspect.SaveChangesAsync();
        }
        var recovery = await f.Create(batch);
        var recoveryLine = recovery.Lines[0];
        Assert.Single(recoveryLine.Labels, l => l.Recoverable);
        recovery = await f.Count(recovery, new StocktakeCountData(recoveryLine.Id, 3, "Tìm lại thùng tại kho", recoveryLine.Labels.Select(l => l.Id).ToArray()));
        await f.Act(await f.Act(recovery, "submit"), "approve");
        await using var result = f.Open();
        Assert.Equal(3, await result.BatchQrLabelRecords.CountAsync(l => l.BatchId == batch && l.Status == "Available"));
        Assert.Equal(3, (await result.InventoryBalanceRecords.SingleAsync(l => l.BatchId == batch)).PhysicalQuantity);
        Assert.Equal(3, await result.BatchQrLabelRecords.CountAsync(l => l.BatchId == batch));
        Assert.Single(await result.QrLabelEventRecords.Where(e => e.EventType == "StocktakeFound").ToArrayAsync());
    }

    [StocktakePostgresFact]
    public async Task Drift_blocks_approval_and_refresh_or_rejection_requires_a_fresh_count()
    {
        await using var f = new Database(); await f.Initialize();
        var batch = await f.Batch();
        var d = await f.Create(batch);
        d = await f.Count(d, new StocktakeCountData(d.Lines[0].Id, 9, "Thiếu", []));
        d = await f.Act(d, "submit");
        await using (var change = f.Open())
        {
            var balance = await change.InventoryBalanceRecords.SingleAsync(x => x.BatchId == batch);
            balance.ReservedQuantity = 1; balance.AvailableQuantity = 9; balance.Version++;
            await change.SaveChangesAsync();
        }
        await Assert.ThrowsAsync<InventoryOperationException>(() => f.Act(d, "approve"));
        var stale = await f.Call(s => s.GetAsync(d.Id, f.Keeper, "WarehouseKeeper", default));
        Assert.True(stale.Lines[0].Stale);
        d = await f.Act(stale, "refresh");
        Assert.Equal("Draft", d.Status); Assert.Null(d.Lines[0].ActualQuantity); Assert.False(d.Lines[0].Stale);
        d = await f.Count(d, new StocktakeCountData(d.Lines[0].Id, 9, "Đếm lại vẫn thiếu", []));
        d = await f.Act(d, "submit");
        await Assert.ThrowsAsync<InventoryOperationException>(() => f.Act(d, "reject"));
        d = await f.Act(d, "reject", "Cần đếm lại");
        Assert.Equal("Rejected", d.Status);
        d = await f.Act(d, "refresh");
        Assert.Null(d.Lines[0].ActualQuantity);
        d = await f.Count(d, new StocktakeCountData(d.Lines[0].Id, 10, null, []));
        await f.Act(await f.Act(d, "submit"), "approve");
    }

    [StocktakePostgresFact]
    public async Task Protected_quantities_and_picked_QR_cannot_be_removed_and_partial_approval_rolls_back()
    {
        await using var f = new Database(); await f.Initialize();
        var a = await f.Batch(10);
        var b = await f.Batch(10, 5, qr: true);
        await using (var setup = f.Open())
        {
            setup.Add(new InventoryLock { Id = Guid.NewGuid(), BatchId = b, WarehouseId = f.Warehouse,
                ProductId = f.Product, Status = "Active", LockedQuantity = 3, Reason = "Damaged", Version = 1 });
            await setup.SaveChangesAsync();
        }
        var d = await f.Create(a, b);
        var first = d.Lines.Single(l => l.BatchId == a); var second = d.Lines.Single(l => l.BatchId == b);
        d = await f.Count(d, new StocktakeCountData(first.Id, 8, "Thiếu", []), new StocktakeCountData(second.Id, 7, "Thiếu", second.Labels.Take(7).Select(l => l.Id).ToArray()));
        d = await f.Act(d, "submit");
        await Assert.ThrowsAsync<InventoryOperationException>(() => f.Act(d, "approve"));
        await using (var verify = f.Open())
        {
            Assert.All(await verify.InventoryBalanceRecords.ToArrayAsync(), balance => Assert.Equal(10, balance.PhysicalQuantity));
            Assert.Empty(await verify.InventoryTransactionRecords.ToArrayAsync());
            Assert.Empty(await verify.QrLabelEventRecords.ToArrayAsync());
        }
        var pickedBatch = await f.Batch(2, qr: true);
        await using (var setup = f.Open())
        {
            var picked = await setup.BatchQrLabelRecords.FirstAsync(l => l.BatchId == pickedBatch);
            picked.Status = "Picked"; picked.Version++;
            await setup.SaveChangesAsync();
        }
        var p = await f.Create(pickedBatch);
        p = await f.Count(p, new StocktakeCountData(p.Lines[0].Id, 1, "Thiếu", p.Lines[0].Labels.Where(l => l.Status != "Picked").Select(l => l.Id).ToArray()));
        p = await f.Act(p, "submit");
        await Assert.ThrowsAsync<InventoryOperationException>(() => f.Act(p, "approve"));
    }

    [StocktakePostgresFact]
    public async Task Zero_counts_surpluses_and_QR_only_drift_are_handled_without_synthetic_stock()
    {
        await using var f = new Database(); await f.Initialize();
        var legacy = await f.Batch(); var qr = await f.Batch(2, qr: true);
        var zero = await f.Create(legacy);
        zero = await f.Count(zero, new StocktakeCountData(zero.Lines[0].Id, 0, "Không còn hàng", []));
        await f.Act(await f.Act(zero, "submit"), "approve");
        var increase = await f.Create(legacy);
        increase = await f.Count(increase, new StocktakeCountData(increase.Lines[0].Id, 4, "Tìm thấy hàng đếm sót", []));
        await f.Act(await f.Act(increase, "submit"), "approve");
        var d = await f.Create(qr);
        await Assert.ThrowsAsync<InventoryOperationException>(() => f.Count(d, new StocktakeCountData(d.Lines[0].Id, 3, "Dư", d.Lines[0].Labels.Select(l => l.Id).ToArray())));
        d = await f.Count(d, new StocktakeCountData(d.Lines[0].Id, 2, null, d.Lines[0].Labels.Select(l => l.Id).ToArray()));
        d = await f.Act(d, "submit");
        await using (var update = f.Open())
        {
            var label = await update.BatchQrLabelRecords.FirstAsync(l => l.BatchId == qr);
            label.Status = "Picked"; label.Version++; await update.SaveChangesAsync();
        }
        await Assert.ThrowsAsync<InventoryOperationException>(() => f.Act(d, "approve"));
        d = await f.Act(d, "refresh");
        Assert.False(d.Lines[0].Stale);
        Assert.Null(d.Lines[0].ActualQuantity);
        await using var verify = f.Open();
        Assert.Equal(4, (await verify.BatchRecords.SingleAsync(b => b.Id == legacy)).Quantity);
        Assert.Equal(2, await verify.BatchQrLabelRecords.CountAsync(l => l.BatchId == qr));
    }

    [StocktakePostgresFact]
    public async Task Concurrent_approval_posts_one_adjustment_and_schema_migration_matches_the_model()
    {
        await using var f = new Database(); await f.Initialize();
        var batch = await f.Batch();
        var d = await f.Create(batch);
        d = await f.Count(d, new StocktakeCountData(d.Lines[0].Id, 8, "Thiếu", []));
        d = await f.Act(d, "submit");
        async Task<StocktakeResult?> Approve()
        {
            try { return await f.Act(d, "approve"); }
            catch (InventoryOperationException error) when (error.Code == "conflict") { return null; }
        }
        var results = await Task.WhenAll(Approve(), Approve());
        Assert.Contains(results, result => result?.Status == "Approved");
        await using var verify = f.Open();
        Assert.Single(await verify.InventoryTransactionRecords.Where(t => t.SourceId == d.Id).ToArrayAsync());
        Assert.Equal(8, (await verify.InventoryBalanceRecords.SingleAsync(b => b.BatchId == batch)).PhysicalQuantity);
        Assert.False(verify.Database.HasPendingModelChanges());
        // Exercise the actual schema migration against the same disposable database.
        var migration = new AddWarehouseStocktakes();
        var sql = verify.GetService<IMigrationsSqlGenerator>();
        foreach (var command in sql.Generate(migration.DownOperations, verify.Model))
            await verify.Database.ExecuteSqlRawAsync(command.CommandText);
        foreach (var command in sql.Generate(migration.UpOperations, verify.Model))
            await verify.Database.ExecuteSqlRawAsync(command.CommandText);
        Assert.Empty(await verify.Set<Stocktake>().AsNoTracking().ToArrayAsync());
    }

    [StocktakePostgresFact]
    public async Task A_lock_created_from_a_stale_stock_snapshot_cannot_overcommit_the_approved_count()
    {
        await using var f = new Database(); await f.Initialize();
        var batch = await f.Batch();
        var d = await f.Create(batch);
        d = await f.Count(d, new StocktakeCountData(d.Lines[0].Id, 5, "Thiếu", []));
        d = await f.Act(d, "submit");
        await using var oldRequest = f.Open();
        var store = new InventoryLockStore(oldRequest);
        var before = await store.FindBatchContextAsync(batch, default);
        Assert.Equal(10, before!.PhysicalQuantity);
        await f.Act(d, "approve");
        store.Add(new InventoryLock { Id = Guid.NewGuid(), BatchId = batch, WarehouseId = f.Warehouse,
            ProductId = f.Product, LockedQuantity = 8, Status = "Active", Reason = "Damaged", Version = 1 });
        await Assert.ThrowsAsync<InventoryLockOperationException>(() => store.SaveChangesAsync(default));
        await using var verify = f.Open();
        Assert.Empty(await verify.InventoryLockRecords.ToArrayAsync());
        Assert.Equal(5, (await verify.InventoryBalanceRecords.SingleAsync(b => b.BatchId == batch)).PhysicalQuantity);
    }

    [StocktakePostgresFact]
    public async Task QR_generation_cannot_use_stale_capacity_and_a_labelled_batch_cannot_revert_to_numeric_counts()
    {
        await using var f = new Database(); await f.Initialize();
        var batch = await f.Batch();
        var d = await f.Create(batch);
        d = await f.Count(d, new StocktakeCountData(d.Lines[0].Id, 5, "Thiếu", []));
        d = await f.Act(d, "submit");
        await using var oldRequest = f.Open();
        var store = new QrLabelStore(oldRequest);
        Assert.Equal(10, (await store.FindBalanceAsync(batch, default))!.PhysicalQuantity);
        await f.Act(d, "approve");
        store.AddLabel(new BatchQrLabel { Id = Guid.NewGuid(), BatchId = batch, CurrentWarehouseId = f.Warehouse,
            QrCode = "TEM-STALE", Quantity = 10, Status = "Available", Version = 1 });
        await Assert.ThrowsAsync<QrLabelOperationException>(() => store.SaveChangesAsync(default));
        var emptyBatch = await f.Batch(0);
        await using (var history = f.Open())
        {
            history.Add(new BatchQrLabel { Id = Guid.NewGuid(), BatchId = emptyBatch, CurrentWarehouseId = f.Warehouse,
                QrCode = "CID-MISSING-EXTERNAL", Quantity = 1, Status = "Missing", Version = 1 });
            await history.SaveChangesAsync();
        }
        var counted = await f.Create(emptyBatch);
        Assert.True(counted.Lines[0].QrTracked);
        Assert.Empty(counted.Lines[0].Labels);
        await Assert.ThrowsAsync<InventoryOperationException>(() => f.Count(counted,
            new StocktakeCountData(counted.Lines[0].Id, 1, "Không được tạo hàng không có mã", [])));
    }
}
