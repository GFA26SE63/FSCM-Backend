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
    private static readonly DateOnly Latest = new(2026, 11, 1);
    private static readonly ProductionPlanner Planner = new(Guid.NewGuid(), "Planner", SystemRoles.Operator);
    private static readonly ProductionPlanner Admin = new(Guid.NewGuid(), "Reviewer", SystemRoles.Admin);
    private static readonly Guid[] Products = [Guid.NewGuid(), Guid.NewGuid()];
    private static readonly Guid[] Warehouses = [Guid.NewGuid(), Guid.NewGuid()];

    [PostgresWorkflowFact]
    public Task Twelve_independent_months_match_the_year_while_retaining_their_own_order_references() =>
        WithService(async service =>
        {
            var months = new List<ProductionPlanDetail>();
            for (var i = 0; i < 12; i++)
                months.Add(await Draft(service, "month", January.AddMonths(i), Latest));
            var annual = await Draft(service, "year", January, new(2025, 1, 1));

            Assert.Equal(48, annual.Lines.Length);
            var runs = await service.ListAsync(default);
            Assert.Equal(13, runs.Length);
            Assert.All(runs, p => Assert.Equal(ProductionPlan.Pending, p.Status));
            Assert.Empty(await service.ScheduleAsync(January, January.AddYears(1).AddDays(-1), default));

            foreach (var product in Products)
            {
                var year = await service.AnalysisAsync(annual.Run.Id, product, default);
                Assert.Equal(24 * Warehouses.Length, year.History.Length);
                foreach (var month in months)
                {
                    var date = month.Run.StartDate;
                    var analysis = await service.AnalysisAsync(month.Run.Id, product, default);
                    Assert.Equal(Warehouses.Length, analysis.Lines.Length);
                    foreach (var warehouse in Warehouses)
                    {
                        var line = For(analysis, date, warehouse);
                        var expected = For(year, date, warehouse);
                        Assert.False(line.CoveredByMonthlyPlan);
                        Assert.Equal(expected.Forecast.Forecast, line.Forecast.Forecast);
                        Assert.Equal(expected.Forecast.Method, line.Forecast.Method);
                        Assert.Equal(expected.StockAsOf, line.StockAsOf);
                        Assert.Equal(expected.Supply.OpeningStock, line.Supply.OpeningStock);
                        Assert.Equal(expected.Supply.ClosingStock, line.Supply.ClosingStock);
                        Assert.Equal(expected.Supply.NetRequirement, line.Supply.NetRequirement);
                        Assert.Equal(expected.Supply.SafetyCartons, line.Supply.SafetyCartons);
                        Assert.True(line.Supply.SafetyCartons > 0);
                        Assert.Equal(expected.SuggestedCartons, line.SuggestedCartons);
                        Assert.Equal(expected.PlannedCartons, line.PlannedCartons);
                        Assert.Equal(expected.Schedule.WorkingDays, line.Schedule.WorkingDays);
                        Assert.Equal(expected.Schedule.TransitDays, line.Schedule.TransitDays);
                        Assert.Equal(expected.Schedule.Lines.Select(x => x.Code), line.Schedule.Lines.Select(x => x.Code));
                        foreach (var load in expected.Schedule.Lines)
                            Assert.Equal(load.DailyCartons, line.Schedule.Lines.Single(x => x.Code == load.Code).DailyCartons);
                        if (date != January)
                            Assert.Equal(For(year, date.AddMonths(-1), warehouse).Supply.ClosingStock, line.Supply.OpeningStock);

                        var standalone = await CheckOrders(service, month, product, warehouse, date, Latest);
                        var yearly = await CheckOrders(service, annual, product, warehouse, date, date.AddYears(-2));
                        Assert.Equal(yearly.DailyCartons, standalone.DailyCartons);
                        Assert.Equal(line.PlannedCartons, standalone.DailyCartons.Sum());
                    }
                }
            }
            Assert.Equal(annual.Run.PlannedCartons, months.Sum(x => x.Run.PlannedCartons));
        });

    [PostgresWorkflowFact]
    public Task Published_January_carries_into_February_and_March_and_replacing_it_invalidates_pending_plans() =>
        WithService(async service =>
        {
            var feb = January.AddMonths(1);
            var mar = January.AddMonths(2);
            var product = Products[0];
            var warehouse = Warehouses[0];
            var january = await Draft(service, "month", January, Latest);
            var initial = For(await service.AnalysisAsync(january.Run.Id, product, default), January, warehouse);
            // Enough to cover February and carry stock into March. The second month must carry
            // the actual remainder, not add fresh safety cartons or reuse January stock.
            var quantity = initial.SuggestedCartons + 180;
            async Task<ProductionPlanDetail> Publish(ProductionPlanDetail current, int cartons)
            {
                var adjustment = new AdjustProductionPlan([new(January, product, warehouse, cartons)], "Dự trữ trước Tết");
                var revised = await service.AdjustAsync(current.Run.Id, adjustment, Planner, default);
                var published = await service.ReviewAsync(revised.Run.Id, Admin, null, default);
                Assert.Equal(ProductionPlan.Published, published.Run.Status);
                return published;
            }

            var published = await Publish(january, quantity);
            var edited = For(await service.AnalysisAsync(published.Run.Id, product, default), January, warehouse);
            Assert.Equal(initial.Supply.ClosingStock + 180, edited.Supply.ClosingStock);

            // A gap between the only published month and next year consumes eligible
            // stock from February onward, not just from the following January.
            var nextYear = January.AddYears(1);
            var nextJan = await Draft(service, "month", nextYear, Latest);
            var future = For(await service.AnalysisAsync(nextJan.Run.Id, product, default), nextYear, warehouse);
            Assert.Equal(feb, future.StockAsOf);
            Assert.Equal(edited.Supply.ClosingStock, future.Supply.OpeningStock);
            Assert.True(future.Supply.PriorConsumption > 0);
            var february = await Draft(service, "month", feb, Latest);
            var march = await Draft(service, "month", mar, Latest);
            var annual = await Draft(service, "year", January, new(2025, 1, 1));
            var year = await service.AnalysisAsync(annual.Run.Id, product, default);
            Assert.True(For(year, January, warehouse).CoveredByMonthlyPlan);
            Assert.Equal(quantity, For(year, January, warehouse).PlannedCartons);
            var febLine = For(await service.AnalysisAsync(february.Run.Id, product, default), feb, warehouse);
            var marLine = For(await service.AnalysisAsync(march.Run.Id, product, default), mar, warehouse);
            Assert.Equal(edited.Supply.ClosingStock, febLine.Supply.OpeningStock);
            Assert.Equal(0, febLine.PlannedCartons);
            Assert.Equal(febLine.Supply.OpeningStock - febLine.Forecast.Forecast, marLine.Supply.OpeningStock);
            foreach (var line in new[] { febLine, marLine })
            {
                var expected = For(year, line.Month, warehouse);
                Assert.Equal(expected.Supply.OpeningStock, line.Supply.OpeningStock);
                Assert.Equal(expected.SuggestedCartons, line.SuggestedCartons);
            }

            await Publish(published, initial.SuggestedCartons + 4);
            foreach (var stale in new[] { february, march, annual })
            {
                var conflict = await Assert.ThrowsAsync<InventoryOperationException>(() =>
                    service.ReviewAsync(stale.Run.Id, Admin, null, default));
                Assert.Equal("conflict", conflict.Code);
            }
            var refreshed = await Draft(service, "month", feb, Latest);
            var fresh = For(await service.AnalysisAsync(refreshed.Run.Id, product, default), feb, warehouse);
            Assert.Equal(initial.Supply.ClosingStock + 4, fresh.Supply.OpeningStock);
            Assert.True(fresh.SuggestedCartons > febLine.SuggestedCartons);
            var comparison = Assert.IsType<ProductionPlanComparison>(fresh.Comparison);
            Assert.Equal("month", comparison.Period);
            Assert.Equal(february.Run.Revision, comparison.Revision);
            Assert.Equal(febLine.SuggestedCartons, comparison.PreviousSuggestedCartons);
            Assert.Equal(febLine.PlannedCartons, comparison.PreviousPlannedCartons);
            Assert.NotEmpty(comparison.Reasons);
            Assert.Equal(febLine.Supply.OpeningStock,
                For(await service.AnalysisAsync(february.Run.Id, product, default), feb, warehouse).Supply.OpeningStock);
            Assert.Empty(await service.ScheduleAsync(feb, mar.AddMonths(1).AddDays(-1), default));
        });

    private static ProductionLineAnalysis For(ProductionSkuAnalysis sku, DateOnly month, Guid warehouse) =>
        Assert.Single(sku.Lines, x => x.Month == month && x.WarehouseId == warehouse);

    private static async Task<ProductionPlanDetail> Draft(ProductionPlanService service, string period,
        DateOnly month, DateOnly reference)
    {
        var result = await service.GenerateAsync(new(period, month, reference), Planner, default);
        Assert.Equal(ProductionPlan.Pending, result.Run.Status);
        Assert.False(result.Run.Blocked);
        Assert.Equal(2, result.Run.AlgorithmVersion);
        Assert.Equal(new DateOnly(2026, 11, 30), result.Run.ForecastAsOf);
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

    private static async Task WithService(Func<ProductionPlanService, Task> test)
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
            using var factory = new HttpClient(new Standards()) { BaseAddress = new Uri("https://factory.invalid/") };
            var policy = Options.Create(new ProductionPlanningOptions
            {
                SafetyDays = 4, TransitDays = 1, WarehouseTransitDays = { ["WH2"] = 3 },
                DailyLineCapacity = { ["A"] = 30, ["B"] = 30 },
                DaysOff = [DayOfWeek.Sunday], Holidays = [January, new(2027, 2, 6)]
            });
            await test(new ProductionPlanService(db, new QuarterlyHistory(), new Clock(), new FactoryHttpGateway(factory), policy));
        }
        finally { await db.Database.EnsureDeletedAsync(); }
    }

    private sealed class Clock : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => new(2026, 12, 15, 2, 0, 0, TimeSpan.Zero);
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
            Guid? productId = null, Guid? warehouseId = null) =>
            Task.FromResult(history.Where(x => x.Month >= start && x.Month < endExclusive &&
                (!productId.HasValue || x.ProductId == productId) && (!warehouseId.HasValue || x.WarehouseId == warehouseId)).ToArray());
    }
}
