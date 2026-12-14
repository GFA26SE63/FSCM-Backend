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
            Allocate(Line(start.AddDays(1), OrderStatuses.ConvertedToPo, 2), a, 2, AllocationInventoryStatuses.Reserved);
            Allocate(Line(start.AddSeconds(-1), OrderStatuses.Completed, 5), a, 5);
            Allocate(Line(start.AddMonths(2), OrderStatuses.Completed, 5), a, 5);
            Allocate(Line(start, OrderStatuses.Quoted, 5), a, 5);
            Allocate(Line(start, OrderStatuses.DeliveryRejected, 5), b, 5);
            var stopped = Allocate(Line(start, OrderStatuses.Delivered, 5), a, 5, AllocationInventoryStatuses.Reserved);
            db.Add(new Reservation { Id = Guid.NewGuid(), AllocationId = stopped.Id, BatchId = a.Id, Quantity = 5,
                Status = ReservationStatuses.Released });
            AddWave(db, Line(start.AddMonths(1), OrderStatuses.Delivered, 7), a, 7);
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

            // A single customer demand order ships across two warehouses via three DOs.
            // Quote rejections, withdrawn roots and orders outside January must not count.
            var root = Line(start, OrderStatuses.Allocating, 15, demand: true);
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

            // Exercise the registered reader through generation and the factory projection.
            var admin = await db.UserAccountRecords.FirstAsync(x => x.Role == SystemRoles.Admin);
            var planner = scope.ServiceProvider.GetRequiredService<ProductionPlanService>();
            var targetMonth = ProductionForecast.Next("month", ProductionForecast.Today(TimeProvider.System));
            var result = await planner.GenerateAsync(new("month", targetMonth, jan),
                new ProductionPlanner(admin.Id, admin.FullName, admin.Role), default);
            Assert.Equal(21, result.Run.PlannedCartons);
            Assert.Equal(2, result.Lines.Length);
            var production = await planner.ScheduleAsync(targetMonth, result.Run.EndDate, default);
            Assert.Equal(13, production.Where(x => x.WarehouseId == a.WarehouseId).Sum(x => x.CartonCount));
            Assert.Equal(8, production.Where(x => x.WarehouseId == b.WarehouseId).Sum(x => x.CartonCount));

            (await db.WarehouseRecords.SingleAsync(x => x.Id == a.WarehouseId)).IsActive = false;
            await db.SaveChangesAsync();
            Assert.Equal(b.WarehouseId, Assert.Single(await reader.ReadAsync(jan, feb, default)).WarehouseId);
            (await db.ProductRecords.SingleAsync(x => x.Id == product.Id)).Status = ProductStatuses.Inactive;
            await db.SaveChangesAsync();
            Assert.Empty(await reader.ReadAsync(jan, feb, default));
            Assert.Equal(21, (await planner.GetAsync(result.Run.Id, default)).Run.PlannedCartons);
        }
        finally
        {
            await db.Database.EnsureDeletedAsync();
        }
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
