using System.Net;
using System.Net.Http.Json;
using FSCM.Application.Features.Inventory;
using FSCM.Application.Features.ProductionPlanning;
using FSCM.Domain.Authorization;
using FSCM.Domain.Entities;
using FSCM.Persistence.DbContexts;
using FSCM.Persistence.ProductionPlanning;
using FSCM.Persistence.WarehouseWork;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Npgsql;

namespace FSCM.IntegrationTests.Persistence;

public sealed class ProductionRollingForecastTests
{
    private static readonly DateOnly January = new(2027, 1, 1);
    private static readonly DateOnly Latest = new(2026, 12, 1);
    private static readonly ProductionPlanner Planner = new(Guid.NewGuid(), "Planner", SystemRoles.Operator);
    private static readonly ProductionPlanner Admin = new(Guid.NewGuid(), "Reviewer", SystemRoles.Admin);
    private static readonly Guid[] Products = [Guid.NewGuid(), Guid.NewGuid()];
    private static readonly Guid[] Warehouses = [Guid.NewGuid(), Guid.NewGuid()];

    [PostgresWorkflowFact]
    public Task Annual_fiscal_plan_retains_monthly_order_references_and_checks_single_plan_per_year() =>
        WithService(async (service, _) =>
        {
            // Monthly/range planning is disabled; only configured closed fiscal years can be planned.
            Assert.Equal("validation_error", (await Assert.ThrowsAsync<InventoryOperationException>(() =>
                service.GenerateAsync(new(Period: "month"), Planner, default))).Code);
            Assert.Equal("validation_error", (await Assert.ThrowsAsync<InventoryOperationException>(() =>
                service.GenerateAsync(new(Period: "range"), Planner, default))).Code);
            Assert.Equal("validation_error", (await Assert.ThrowsAsync<InventoryOperationException>(() =>
                service.GenerateAsync(new("FY2028"), Planner, default))).Code);

            var annual = await Draft(service, "FY2027");
            Assert.Equal(48, annual.Lines.Length);
            Assert.Equal((new DateOnly(2027, 1, 1), new DateOnly(2027, 12, 31)), (annual.Run.StartDate, annual.Run.EndDate));
            Assert.Equal((new DateOnly(2026, 1, 1), new DateOnly(2026, 12, 31)), (annual.Run.HistoryStart, annual.Run.HistoryEnd));
            Assert.Empty(await service.ScheduleAsync(January, January.AddYears(1).AddDays(-1), default));

            // Second generation is blocked while a Pending plan exists for the fiscal year.
            Assert.Equal("conflict", (await Assert.ThrowsAsync<InventoryOperationException>(() =>
                service.GenerateAsync(new("FY2027"), Planner, default))).Code);

            foreach (var product in Products)
            {
                var year = await service.AnalysisAsync(annual.Run.Id, product, default);
                Assert.Equal(24 * Warehouses.Length, year.History.Length);
                foreach (var date in Enumerable.Range(0, 12).Select(January.AddMonths))
                {
                    foreach (var warehouse in Warehouses)
                    {
                        var line = For(year, date, warehouse);
                        Assert.False(line.CoveredByMonthlyPlan);
                        Assert.True(line.Supply.SafetyCartons > 0);
                        if (date != January)
                            Assert.Equal(For(year, date.AddMonths(-1), warehouse).Supply.ClosingStock, line.Supply.OpeningStock);
                        await CheckOrders(service, annual, product, warehouse, date, date.AddYears(-1));
                    }
                }
            }

            // Approving blocks further generation; rejecting allows generating again with next revision.
            await service.ReviewAsync(annual.Run.Id, Admin, new("Cần rà soát thêm"), default);
            var second = await Draft(service, "FY2027");
            Assert.Equal(2, second.Run.Revision);
            await service.ReviewAsync(second.Run.Id, Admin, null, default);
            Assert.Equal("conflict", (await Assert.ThrowsAsync<InventoryOperationException>(() =>
                service.GenerateAsync(new("FY2027"), Planner, default))).Code);
        });

    [PostgresWorkflowFact]
    public Task Revisions_and_legacy_published_months_propagate_stock_and_comparison_accurately() =>
        WithService(async (service, db) =>
        {
            var feb = January.AddMonths(1);
            var product = Products[0];
            var warehouse = Warehouses[0];

            // Pre-existing legacy monthly publication before upgrading remains respected in FY2027.
            var legacyId = Guid.NewGuid();
            var legacyPlan = new ProductionPlan
            {
                Id = legacyId, Period = "month", StartDate = January, EndDate = January.AddMonths(1).AddDays(-1),
                HistoryStart = new(2025, 1, 1), HistoryEnd = new(2025, 1, 31),
                Revision = 1, Status = ProductionPlan.Published, AlgorithmVersion = 1,
                CreatedAt = new(2026, 12, 1, 0, 0, 0, TimeSpan.Zero), CreatedBy = "Legacy",
                SkuCount = 1, WarehouseCount = 1, PlannedCartons = 210
            };
            var daily = new int[31];
            Array.Fill(daily, 6);
            daily[0] = 30;
            db.Set<ProductionPlan>().Add(legacyPlan);
            db.Set<ProductionPlanLine>().Add(new ProductionPlanLine
            {
                PlanId = legacyId, Month = January, HistoryMonth = new(2025, 1, 1),
                ProductId = product, Sku = "SKU1", ProductName = "Sữa",
                WarehouseId = warehouse, WarehouseCode = "WH1", WarehouseName = "WH1",
                SuggestedCartons = 210, PlannedCartons = 210, DailyCartons = daily, TransitDays = 1
            });
            await db.SaveChangesAsync();

            var annual = await Draft(service, "FY2027");
            var analysis = await service.AnalysisAsync(annual.Run.Id, product, default);
            Assert.True(For(analysis, January, warehouse).CoveredByMonthlyPlan);
            Assert.Equal(210, For(analysis, January, warehouse).PlannedCartons);
            var febLine = For(analysis, feb, warehouse);
            Assert.Equal(For(analysis, January, warehouse).Supply.ClosingStock, febLine.Supply.OpeningStock);

            var edited = await service.AdjustAsync(annual.Run.Id,
                new([new(feb, product, warehouse, febLine.PlannedCartons + 40)], "Tăng tồn tháng 2"), Planner, default);
            var updated = await service.AnalysisAsync(edited.Run.Id, product, default);
            var marLine = For(updated, feb.AddMonths(1), warehouse);
            Assert.Equal(For(updated, feb, warehouse).Supply.ClosingStock, marLine.Supply.OpeningStock);
            var comparison = Assert.IsType<ProductionPlanComparison>(marLine.Comparison);
            Assert.Equal("year", comparison.Period);
            Assert.Equal(annual.Run.Revision, comparison.Revision);
            Assert.NotEmpty(comparison.Reasons);
        });

    private static ProductionLineAnalysis For(ProductionSkuAnalysis sku, DateOnly month, Guid warehouse) =>
        Assert.Single(sku.Lines, x => x.Month == month && x.WarehouseId == warehouse);

    private static async Task<ProductionPlanDetail> Draft(ProductionPlanService service, string code)
    {
        var result = await service.GenerateAsync(new(code), Planner, default);
        Assert.Equal(ProductionPlan.Pending, result.Run.Status);
        Assert.False(result.Run.Blocked);
        Assert.Equal(2, result.Run.AlgorithmVersion);
        Assert.Equal(new DateOnly(2026, 12, 31), result.Run.ForecastAsOf);
        return result;
    }

    private static async Task<ProductionPlanItem> CheckOrders(ProductionPlanService service, ProductionPlanDetail plan,
        Guid product, Guid warehouse, DateOnly target, DateOnly reference)
    {
        var line = Assert.Single(plan.Lines, x => x.Month == target && x.ProductId == product && x.WarehouseId == warehouse);
        Assert.Equal(reference, line.HistoryMonth);
        var detail = await service.OrdersAsync(plan.Run.Id, product, warehouse, target, default);
        Assert.False(detail.Reconstructed);
        Assert.Equal(1, line.OrderCount);
        var order = Assert.Single(detail.Orders);
        Assert.Equal($"SO-{reference:yyyyMM}-{line.Sku}-{line.WarehouseCode}", order.OrderCode);
        Assert.Equal(order.Cartons, line.OrderedCartons);
        return line;
    }

    private static async Task WithService(Func<ProductionPlanService, AppDbContext, Task> test)
    {
        var target = new NpgsqlConnectionStringBuilder(Environment.GetEnvironmentVariable("FSCM_TEST_POSTGRES"));
        Assert.True(target.Host is "localhost" or "127.0.0.1");
        Assert.StartsWith("fscm_e2e_", target.Database);
        target.Database = $"fscm_e2e_rolling_{Guid.NewGuid():N}";
        var dbOptions = new DbContextOptionsBuilder<AppDbContext>().UseNpgsql(target.ConnectionString).Options;
        await using var db = new AppDbContext(dbOptions);
        Assert.False(await db.Database.CanConnectAsync());
        try
        {
            await db.Database.MigrateAsync();
            await db.SystemConfigurationRecords.Where(x => x.ConfigKey == "jobs.production_planning" && x.IsActive)
                .ExecuteUpdateAsync(s => s.SetProperty(x => x.ConfigValue, """
                    {"enabled":true,"fiscalYears":[
                      {"code":"FY2026","startDate":"2026-01-01","endDate":"2026-12-31","closingAt":"2026-12-31T17:00:00+07:00"},
                      {"code":"FY2027","startDate":"2027-01-01","endDate":"2027-12-31","closingAt":"2028-01-05T17:00:00+07:00"},
                      {"code":"FY2028","startDate":"2028-01-01","endDate":"2028-12-31","closingAt":"2029-01-05T17:00:00+07:00"}
                    ]}
                    """));
            using var factory = new HttpClient(new Standards()) { BaseAddress = new Uri("https://factory.invalid/") };
            var policy = Options.Create(new ProductionPlanningOptions
            {
                SafetyDays = 4, TransitDays = 1, WarehouseTransitDays = { ["WH2"] = 3 },
                DailyLineCapacity = { ["A"] = 30, ["B"] = 30 },
                DaysOff = [DayOfWeek.Sunday], Holidays = [January, new(2027, 2, 6)]
            });
            await test(new ProductionPlanService(db, new QuarterlyHistory(), new Clock(), new FactoryHttpGateway(factory), policy), db);
        }
        finally { await db.Database.EnsureDeletedAsync(); }
    }

    private sealed class Clock : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => new(2026, 12, 31, 11, 0, 0, TimeSpan.Zero); // 18:00+07 on 31/12/2026
    }

    private sealed class Standards : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Assert.Equal("/api/integration/planning-standards", request.RequestUri!.AbsolutePath);
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = JsonContent.Create(new FactoryStandards(Products, [new("A", [Products[0]]), new("B", [Products[1]])]))
            });
        }
    }

    private sealed class QuarterlyHistory : IProductionDemandReader
    {
        private readonly ProductionDemand[] history = (from i in Enumerable.Range(0, 24)
                                                      from p in Enumerable.Range(0, Products.Length)
                                                      from w in Enumerable.Range(0, Warehouses.Length)
                                                      select Demand(i, p, w)).ToArray();

        private static ProductionDemand Demand(int i, int p, int w)
        {
            var date = Latest.AddMonths(i - 23);
            var sku = $"SKU{p + 1}";
            var warehouse = $"WH{w + 1}";
            var cartons = 35 + i + 5 * p + 7 * w + (date.Month % 3 == 0 ? 50 : 0);
            var when = new DateTimeOffset(date.Year, date.Month, 10, 2, 0, 0, TimeSpan.Zero);
            var order = new ProductionSourceOrder(Guid.NewGuid(), $"SO-{date:yyyyMM}-{sku}-{warehouse}",
                when, "RTL", "Retailer", "HCM", cartons);
            return new(date, Products[p], sku, "Sữa", Warehouses[w], warehouse, warehouse, 1, cartons, [order]);
        }

        public Task<ProductionDemand[]> ReadAsync(DateOnly start, DateOnly endExclusive, CancellationToken ct,
            Guid? productId = null, Guid? warehouseId = null, DateTimeOffset? lockedAt = null) =>
            Task.FromResult(history.Where(x => x.Month >= start && x.Month < endExclusive &&
                (!productId.HasValue || x.ProductId == productId) && (!warehouseId.HasValue || x.WarehouseId == warehouseId)).ToArray());
    }
}
