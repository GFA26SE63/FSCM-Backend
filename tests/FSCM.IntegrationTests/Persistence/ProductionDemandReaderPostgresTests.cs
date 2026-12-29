using FSCM.Application;
using FSCM.Application.Features.AllocationRuns;
using FSCM.Application.Features.Inventory;
using FSCM.Application.Features.Orders;
using FSCM.Application.Features.ProductionPlanning;
using FSCM.Domain.Authorization;
using FSCM.Domain.Entities;
using FSCM.Infrastructure;
using FSCM.IntegrationTests.Fixtures;
using FSCM.Persistence;
using FSCM.Persistence.DbContexts;
using FSCM.Persistence.ProductionPlanning;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace FSCM.IntegrationTests.Persistence;

public sealed class ProductionDemandReaderPostgresTests
{
    [PostgresWorkflowFact]
    public async Task Counts_distinct_confirmed_orders_and_attributed_cartons_by_Vietnam_month_and_warehouse()
    {
        var target = new Npgsql.NpgsqlConnectionStringBuilder(Environment.GetEnvironmentVariable("FSCM_TEST_POSTGRES"));
        Assert.True(target.Host is "localhost" or "127.0.0.1");
        Assert.StartsWith("fscm_e2e_", target.Database);
        target.Database = $"fscm_e2e_demand_{Guid.NewGuid():N}";
        var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["ConnectionStrings:DefaultConnection"] = target.ConnectionString,
            // Retain the original single-reference regression through the registered V1 fallback.
            ["ProductionPlanning:Enabled"] = "false",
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
            var sampleLine = await db.SalesOrderLineRecords.FirstAsync();
            var sampleOrder = await db.SalesOrderRecords.SingleAsync(x => x.Id == sampleLine.SalesOrderId);
            var product = await db.ProductRecords.SingleAsync(x => x.Id == sampleLine.ProductId);
            var batches = await db.BatchRecords.Where(x => x.ProductId == product.Id).ToArrayAsync();
            var a = batches.First();
            var b = batches.First(x => x.WarehouseId != a.WarehouseId);
            var start = new DateTimeOffset(2024, 12, 31, 17, 0, 0, TimeSpan.Zero);
            var sequence = 0;

            SalesOrderLine Line(DateTimeOffset accepted, string status, decimal cartons,
                bool demand = false, SalesOrderLine? parent = null, Batch? source = null)
            {
                var order = (SalesOrder)db.Entry(sampleOrder).CurrentValues.ToObject();
                order.Id = Guid.NewGuid();
                order.ClientOrderKey = Guid.NewGuid();
                order.OrderCode = order.Id.ToString("N");
                order.IsDemandOrder = demand;
                order.ParentSalesOrderId = parent?.SalesOrderId;
                order.FulfillmentWarehouseId = source?.WarehouseId;
                order.DeliveryWaveId = parent is null ? null : Guid.NewGuid();
                order.ReviewedAt = parent is null ? null : accepted;
                order.Status = status;
                order.AcceptedAt = accepted;
                var line = (SalesOrderLine)db.Entry(sampleLine).CurrentValues.ToObject();
                line.Id = Guid.NewGuid();
                line.SalesOrderId = order.Id;
                line.OrderedQuantity = cartons;
                db.AddRange(order, line);
                return line;
            }

            Allocation Allocate(SalesOrderLine line, Batch batch, decimal qty, string status = AllocationInventoryStatuses.Issued)
            {
                var row = new Allocation { Id = Guid.NewGuid(), SalesOrderLineId = line.Id, BatchId = batch.Id,
                    WarehouseId = batch.WarehouseId, AllocationSequence = ++sequence, AllocatedQuantity = qty, Status = status };
                db.Add(row);
                return row;
            }

            var first = Line(start, OrderStatuses.Completed, 10);
            Allocate(first, a, 3);
            Allocate(first, a, 3);
            Allocate(first, b, 4);
            Allocate(first, a, 10, AllocationInventoryStatuses.Released);
            Allocate(first, b, 10, AllocationInventoryStatuses.Tentative);
            AddWave(db, first, a, 10); // The current ledger wins.
            var reserved = Line(start.AddDays(1), OrderStatuses.ConvertedToPo, 2);
            Allocate(reserved, a, 2, AllocationInventoryStatuses.Reserved);
            Allocate(Line(start.AddSeconds(-1), OrderStatuses.Completed, 5), a, 5);
            Allocate(Line(start.AddMonths(2), OrderStatuses.Completed, 5), a, 5);
            Allocate(Line(start, OrderStatuses.Quoted, 5), a, 5);
            Allocate(Line(start, OrderStatuses.DeliveryRejected, 5), b, 5);
            var stopped = Allocate(Line(start, OrderStatuses.Delivered, 5), a, 5, AllocationInventoryStatuses.Reserved);
            db.Add(new Reservation { Id = Guid.NewGuid(), AllocationId = stopped.Id, BatchId = a.Id, Quantity = 5,
                Status = ReservationStatuses.Released });
            var legacy = Line(start.AddMonths(1), OrderStatuses.Delivered, 7);
            AddWave(db, legacy, a, 7);
            await db.SaveChangesAsync();

            var reader = new ProductionDemandReader(db);
            var jan = new DateOnly(2025, 1, 1);
            var feb = jan.AddMonths(1);
            var rows = await reader.ReadAsync(jan, jan.AddMonths(2), default);
            Assert.Equal(3, rows.Length);
            Assert.All(rows, row => Assert.Equal(product.Sku, row.Sku));
            Assert.Contains(rows, r => r.Month == jan && r.WarehouseId == a.WarehouseId && r.OrderCount == 2 && r.OrderedCartons == 8);
            Assert.Contains(rows, r => r.Month == jan && r.WarehouseId == b.WarehouseId && r.OrderCount == 1 && r.OrderedCartons == 4);
            Assert.Contains(rows, r => r.Month == feb && r.WarehouseId == a.WarehouseId && r.OrderCount == 1 && r.OrderedCartons == 7);

            var wave = Assert.Single(rows, r => r.Month == feb);
            var waveOrder = Assert.Single(wave.Orders!);
            Assert.Equal(legacy.SalesOrderId, waveOrder.OrderId);
            Assert.Equal(7m, waveOrder.Cartons);
            Assert.Equal(start.AddMonths(1), waveOrder.AcceptedAt);

            // A single customer demand order ships across two warehouses via three DOs.
            // Quote rejections, withdrawn roots and orders outside January must not count.
            var root = Line(start, OrderStatuses.Allocating, 15, demand: true);
            var rootOrder = db.SalesOrderRecords.Local.Single(x => x.Id == root.SalesOrderId);
            rootOrder.RetailerCodeSnapshot = "RT-AT-ORDER";
            rootOrder.RetailerNameSnapshot = "Original retailer name";
            var regionName = await (from retailer in db.RetailerRecords
                                    join region in db.RegionRecords on retailer.RegionId equals region.Id
                                    where retailer.Id == rootOrder.RetailerId
                                    select region.Name).SingleAsync();
            var later = start.AddMonths(1);
            Allocate(Line(start, OrderStatuses.Completed, 2, parent: root, source: a), a, 2);
            Allocate(Line(later, OrderStatuses.Delivering, 3, parent: root, source: a), a, 3);
            Allocate(Line(later, OrderStatuses.Picking, 4, parent: root, source: b), b, 4, AllocationInventoryStatuses.Reserved);
            Allocate(Line(later, OrderStatuses.QuoteRejected, 6, parent: root, source: a), a, 6);
            var withdrawn = Line(start, OrderStatuses.Withdrawn, 7, demand: true);
            Allocate(Line(start, OrderStatuses.Completed, 7, parent: withdrawn, source: b), b, 7);
            var earlier = Line(start.AddSeconds(-1), OrderStatuses.Completed, 8, demand: true);
            Allocate(Line(start, OrderStatuses.Issued, 8, parent: earlier, source: a), a, 8);
            await db.SaveChangesAsync();

            var january = await reader.ReadAsync(jan, feb, default);
            Assert.Equal(2, january.Length);
            Assert.Contains(january, r => r.WarehouseId == a.WarehouseId && r.OrderCount == 3 && r.OrderedCartons == 13);
            Assert.Contains(january, r => r.WarehouseId == b.WarehouseId && r.OrderCount == 2 && r.OrderedCartons == 8);
            Assert.Equal(7, Assert.Single(await reader.ReadAsync(feb, feb.AddMonths(1), default)).OrderedCartons);

            var filtered = Assert.Single(await reader.ReadAsync(jan, feb, default, product.Id, a.WarehouseId));
            var byOrder = filtered.Orders!.ToDictionary(x => x.OrderId);
            Assert.Equal(3, byOrder.Count);
            Assert.Equal(6m, byOrder[first.SalesOrderId].Cartons);
            Assert.Equal(2m, byOrder[reserved.SalesOrderId].Cartons);
            var original = byOrder[root.SalesOrderId];
            Assert.Equal(5m, original.Cartons);
            Assert.Equal(start, original.AcceptedAt);
            Assert.Equal(rootOrder.OrderCode, original.OrderCode);
            Assert.Equal(rootOrder.RetailerCodeSnapshot, original.RetailerCode);
            Assert.Equal(rootOrder.RetailerNameSnapshot, original.RetailerName);
            Assert.Equal(regionName, original.Region);
            var other = Assert.Single(january, r => r.WarehouseId == b.WarehouseId);
            Assert.Equal(4m, Assert.Single(other.Orders!, x => x.OrderId == root.SalesOrderId).Cartons);
            Assert.DoesNotContain(other.Orders!, x => x.OrderId == withdrawn.SalesOrderId);

            // Exercise the registered reader through generation and the factory projection, plus closing-time lock.
            var lateOrder = Line(start.AddMonths(1), OrderStatuses.Completed, 9);
            var lateAlloc = Allocate(lateOrder, b, 9);
            lateAlloc.CreatedAt = new DateTimeOffset(2026, 1, 5, 10, 0, 0, TimeSpan.Zero); // 17:00+07 on 05/01/2026
            var graceOrder = Line(new DateTimeOffset(2025, 12, 31, 15, 0, 0, TimeSpan.Zero), OrderStatuses.Completed, 6);
            var graceAlloc = Allocate(graceOrder, b, 6);
            graceAlloc.CreatedAt = new DateTimeOffset(2026, 1, 3, 10, 0, 0, TimeSpan.Zero);
            var lateWave = Line(new DateTimeOffset(2025, 12, 31, 14, 0, 0, TimeSpan.Zero), OrderStatuses.Delivered, 4);
            AddWave(db, lateWave, b, 4);
            await db.SaveChangesAsync();
            var lateWaveAlloc = await db.AllocationRunAllocationRecords.SingleAsync(x => x.AllocationRunLineId ==
                db.AllocationRunLineRecords.Single(l => l.SalesOrderLineId == lateWave.Id).Id);
            lateWaveAlloc.CreatedAt = new DateTimeOffset(2026, 1, 5, 10, 0, 0, TimeSpan.Zero);
            await db.SaveChangesAsync();

            var closing2025 = new DateTimeOffset(2026, 1, 5, 17, 0, 0, TimeSpan.FromHours(7));
            var unlockedDec = await reader.ReadAsync(new(2025, 12, 1), new(2026, 1, 1), default);
            Assert.Equal(10m, unlockedDec.Single(x => x.WarehouseId == b.WarehouseId).OrderedCartons);
            var lockedDec = await reader.ReadAsync(new(2025, 12, 1), new(2026, 1, 1), default, lockedAt: closing2025);
            Assert.Equal(6m, lockedDec.Single(x => x.WarehouseId == b.WarehouseId).OrderedCartons);
            var lockedFeb = await reader.ReadAsync(feb, feb.AddMonths(1), default, lockedAt: closing2025);
            Assert.Equal(7m, Assert.Single(lockedFeb).OrderedCartons);

            // Configure fiscal years via system configuration and verify V1 + V2 annual planning.
            await db.SystemConfigurationRecords.Where(x => x.ConfigKey == "jobs.production_planning" && x.IsActive)
                .ExecuteUpdateAsync(s => s.SetProperty(x => x.ConfigValue, """
                    {"enabled":true,"fiscalYears":[
                      {"code":"FY2025","startDate":"2025-01-01","endDate":"2025-12-31","closingAt":"2025-12-31T17:00:00+07:00"},
                      {"code":"FY2026","startDate":"2026-01-01","endDate":"2026-12-31","closingAt":"2026-12-31T18:00:00+07:00"},
                      {"code":"FY2027","startDate":"2027-01-01","endDate":"2027-12-31","closingAt":"2028-01-05T17:00:00+07:00"}
                    ]}
                    """));
            var admin = await db.UserAccountRecords.FirstAsync(x => x.Role == SystemRoles.Admin);
            var legacyPlanner = new ProductionPlanService(db, reader, new Fy2026Clock(),
                settings: Microsoft.Extensions.Options.Options.Create(new ProductionPlanningOptions { Enabled = false }));
            var result = await legacyPlanner.GenerateAsync(new("FY2026"),
                new ProductionPlanner(admin.Id, admin.FullName, admin.Role), default);
            Assert.Equal(21, result.Lines.Where(x => x.Month == new DateOnly(2026, 1, 1)).Sum(x => x.PlannedCartons));
            Assert.Equal(2, result.Lines.Count(x => x.Month == new DateOnly(2026, 1, 1)));
            Assert.Equal(7m, result.Lines.Single(x => x.Month == new DateOnly(2026, 2, 1) && x.WarehouseId == a.WarehouseId).OrderedCartons);
            Assert.Equal(0m, result.Lines.Single(x => x.Month == new DateOnly(2026, 2, 1) && x.WarehouseId == b.WarehouseId).OrderedCartons);
            Assert.DoesNotContain(result.Lines, x => x.Month == new DateOnly(2026, 12, 1) && x.OrderedCartons > 0);
            var production = await legacyPlanner.ScheduleAsync(new DateOnly(2026, 1, 1), new DateOnly(2026, 1, 31), default);
            Assert.Equal(13, production.Where(x => x.WarehouseId == a.WarehouseId).Sum(x => x.CartonCount));
            Assert.Equal(8, production.Where(x => x.WarehouseId == b.WarehouseId).Sum(x => x.CartonCount));

            var targetJan = new DateOnly(2026, 1, 1);
            var frozen = await legacyPlanner.OrdersAsync(result.Run.Id, product.Id, a.WarehouseId, targetJan, default);
            Assert.False(frozen.Reconstructed);
            Assert.Equal(byOrder.Values.OrderBy(x => x.OrderId), frozen.Orders.OrderBy(x => x.OrderId));

            // Reuse locked 24-month data through V2 for FY2027 after FY2026 closes.
            var v2 = new ProductionPlanService(db, reader, new DecemberClock());
            var forecast = await v2.GenerateAsync(new("FY2027"),
                new ProductionPlanner(admin.Id, admin.FullName, admin.Role), default);
            Assert.Equal(2, forecast.Run.AlgorithmVersion);
            Assert.Equal(ProductionPlan.Pending, forecast.Run.Status);
            Assert.Equal(new DateOnly(2026, 12, 31), forecast.Run.ForecastAsOf);
            var history = await v2.AnalysisAsync(forecast.Run.Id, product.Id, default);
            Assert.Equal(21m, history.History.Where(x => x.Month == jan).Sum(x => x.OrderedCartons));
            Assert.Equal(7m, history.History.Single(x => x.Month == feb && x.WarehouseId == a.WarehouseId).OrderedCartons);
            Assert.Equal(9m, history.History.Single(x => x.Month == feb && x.WarehouseId == b.WarehouseId).OrderedCartons);
            Assert.Equal(10m, history.History.Single(x => x.Month == new DateOnly(2025, 12, 1) && x.WarehouseId == b.WarehouseId).OrderedCartons);
            Assert.All(history.Lines, x => Assert.Equal("low", x.Forecast.Confidence));

            // Reconstruct legacy orders for rows without saved order snapshots.
            var cleared = await db.Set<ProductionPlanLine>()
                .Where(x => x.PlanId == result.Run.Id && x.WarehouseId == b.WarehouseId)
                .ExecuteUpdateAsync(set => set.SetProperty(x => x.SourceOrdersJson, (string?)null));
            Assert.Equal(12, cleared);
            db.ChangeTracker.Clear();
            var rebuilt = await legacyPlanner.OrdersAsync(result.Run.Id, product.Id, b.WarehouseId, targetJan, default);
            Assert.True(rebuilt.Reconstructed);
            Assert.Equal(other.Orders!.OrderBy(x => x.OrderId), rebuilt.Orders.OrderBy(x => x.OrderId));
            Assert.Equal(8m, rebuilt.Orders.Sum(x => x.Cartons));

            (await db.WarehouseRecords.SingleAsync(x => x.Id == a.WarehouseId)).IsActive = false;
            await db.SaveChangesAsync();
            Assert.Equal(b.WarehouseId, Assert.Single(await reader.ReadAsync(jan, feb, default)).WarehouseId);
            (await db.ProductRecords.SingleAsync(x => x.Id == product.Id)).Status = ProductStatuses.Inactive;
            await db.SaveChangesAsync();
            Assert.Empty(await reader.ReadAsync(jan, feb, default));
            Assert.Equal(33, (await legacyPlanner.GetAsync(result.Run.Id, default)).Run.PlannedCartons);
            var archived = await legacyPlanner.OrdersAsync(result.Run.Id, product.Id, a.WarehouseId, targetJan, default);
            Assert.False(archived.Reconstructed);
            Assert.Equal(frozen.Orders, archived.Orders);
            var legacyAfterArchive = await legacyPlanner.OrdersAsync(result.Run.Id, product.Id, b.WarehouseId, targetJan, default);
            Assert.True(legacyAfterArchive.Reconstructed);
            Assert.Equal(rebuilt.Orders, legacyAfterArchive.Orders);
        }
        finally
        {
            await db.Database.EnsureDeletedAsync();
        }
    }

    private sealed class Fy2026Clock : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => new(2025, 12, 31, 11, 0, 0, TimeSpan.Zero); // 18:00+07 on 31/12/2025
    }

    private sealed class DecemberClock : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => new(2026, 12, 31, 12, 0, 0, TimeSpan.Zero); // 19:00+07 on 31/12/2026
    }

    private static void AddWave(AppDbContext db, SalesOrderLine line, Batch batch, decimal cartons)
    {
        var run = new AllocationRun { Id = Guid.NewGuid(), SalesOrderId = line.SalesOrderId,
            RunCode = Guid.NewGuid().ToString("N"), Status = AllocationRunStatuses.Succeeded, AttemptNumber = 1 };
        var order = new AllocationRunOrder { Id = Guid.NewGuid(), AllocationRunId = run.Id, SalesOrderId = line.SalesOrderId };
        var frozen = new AllocationRunLine { Id = Guid.NewGuid(), AllocationRunOrderId = order.Id,
            SalesOrderLineId = line.Id, ProductId = line.ProductId };
        var part = new AllocationRunAllocation { Id = Guid.NewGuid(), AllocationRunId = run.Id,
            AllocationRunLineId = frozen.Id, BatchId = batch.Id, WarehouseId = batch.WarehouseId, Quantity = cartons };
        var hold = new Reservation { Id = Guid.NewGuid(), AllocationRunAllocationId = part.Id,
            BatchId = batch.Id, Quantity = cartons, Status = ReservationStatuses.Consumed };
        db.AddRange(run, order, frozen, part, hold);
    }
}
