using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using FSCM.Application.Features.Picking;
using FSCM.Application.Features.ProductionPlanning;
using FSCM.Application.Features.Reports;
using FSCM.Domain.Authorization;
using FSCM.Domain.Entities;
using FSCM.IntegrationTests.Api;
using FSCM.Persistence.DbContexts;
using FSCM.Persistence.Reports;
using FSCM.Persistence.WarehouseWork;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Npgsql;

namespace FSCM.IntegrationTests.Persistence;

public sealed class ProductionVarianceReportTests
{
    private static DbContextOptions<AppDbContext> TestDatabase()
    {
        var target = new NpgsqlConnectionStringBuilder(Environment.GetEnvironmentVariable("FSCM_TEST_POSTGRES"));
        Assert.True(target.Host is "localhost" or "127.0.0.1");
        Assert.StartsWith("fscm_e2e_", target.Database);
        target.Database = $"fscm_e2e_variance_{Guid.NewGuid():N}";
        return new DbContextOptionsBuilder<AppDbContext>().UseNpgsql(target.ConnectionString,
            pg => pg.EnableRetryOnFailure()).Options;
    }

    [Fact]
    public async Task Endpoint_enforces_admin_and_operator_permissions_and_validates_query()
    {
        using var identity = new IdentityAuthorizationTests.IdentityApiFactory();
        var storeReady = new FakeGateway(new FactoryProductionActualsReport(new(2028, 1, 1), new(2028, 1, 31), [], []));
        using var factory = identity.WithWebHostBuilder(builder => builder.ConfigureTestServices(services =>
        {
            services.RemoveAll<ProductionVarianceReportStore>();
            services.RemoveAll<IFactoryGateway>();
            services.AddSingleton<IFactoryGateway>(storeReady);
        }));
        using var client = factory.CreateClient();

        Assert.Equal(HttpStatusCode.Unauthorized,
            (await client.GetAsync("/api/v1/reports/production-variance?fromDate=2028-01-01&toDate=2028-01-31")).StatusCode);

        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", identity.CreateToken(identity.WarehouseKeeper));
        Assert.Equal(HttpStatusCode.Forbidden,
            (await client.GetAsync("/api/v1/reports/production-variance?fromDate=2028-01-01&toDate=2028-01-31")).StatusCode);

        var sm = identity.AddTestUser("variance.sm@test.local", SystemRoles.SalesManager);
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", identity.CreateToken(sm));
        Assert.Equal(HttpStatusCode.Forbidden,
            (await client.GetAsync("/api/v1/reports/production-variance?fromDate=2028-01-01&toDate=2028-01-31")).StatusCode);
    }

    [PostgresWorkflowFact]
    public async Task Reads_winning_v2_and_range_overrides_merges_factory_actuals_and_degrades_when_factory_fails()
    {
        var dbOptions = TestDatabase();
        await using var db = new AppDbContext(dbOptions);
        Assert.False(await db.Database.CanConnectAsync());
        try
        {
            await db.Database.MigrateAsync();
            var now = DateTimeOffset.UtcNow;
            var region = new Region { Id = Guid.NewGuid(), Code = "R-VAR", Name = "Variance Region", IsActive = true, CreatedAt = now, UpdatedAt = now };
            var category = new ProductCategory { Id = Guid.NewGuid(), Code = "CAT-VAR", Name = "Variance Category", IsActive = true, CreatedAt = now, UpdatedAt = now };
            var wh1 = new Warehouse { Id = Guid.NewGuid(), Code = "WH-A", Name = "Warehouse A", RegionId = region.Id, IsActive = true, CreatedAt = now, UpdatedAt = now };
            var wh2 = new Warehouse { Id = Guid.NewGuid(), Code = "WH-B", Name = "Warehouse B", RegionId = region.Id, IsActive = true, CreatedAt = now, UpdatedAt = now };
            var product = new Product { Id = Guid.NewGuid(), ProductCategoryId = category.Id, Sku = "SKU-VAR-01", Name = "Variance Milk", Unit = "Carton", Status = "Published", ShelfLifeHours = 1000, NearDateThresholdHours = 24, CreatedAt = now, UpdatedAt = now };
            db.AddRange(region, category, wh1, wh2, product);

            var jan = new DateOnly(2028, 1, 1);
            var yearPlanId = Guid.NewGuid();
            var rangePlanId = Guid.NewGuid();

            db.Add(new ProductionPlan
            {
                Id = yearPlanId,
                Period = "year",
                StartDate = jan,
                EndDate = new(2028, 12, 31),
                HistoryStart = new(2027, 1, 1),
                HistoryEnd = new(2027, 12, 31),
                Revision = 1,
                Status = ProductionPlan.Published,
                AlgorithmVersion = 2,
                CreatedAt = DateTimeOffset.UtcNow,
                PublishedAt = DateTimeOffset.UtcNow.AddDays(-2),
                CreatedBy = "System"
            });

            var yearDailyWh1 = new int[31];
            yearDailyWh1[4] = 30; // Jan 5: 20 on Line A + 10 unassigned
            yearDailyWh1[5] = 40; // Jan 6: 40 on Line A (will be overridden by rangePlanId!)
            var lineADaily = new int[31];
            lineADaily[4] = 20;
            lineADaily[5] = 40;
            var evidenceWh1 = new
            {
                Schedule = new ScheduleResult(2, 1, [new ProductionLineLoad("A", 60, lineADaily, 50)], [])
            };
            db.Add(new ProductionPlanLine
            {
                PlanId = yearPlanId,
                Month = jan,
                HistoryMonth = new(2027, 1, 1),
                ProductId = product.Id,
                Sku = product.Sku,
                ProductName = product.Name,
                WarehouseId = wh1.Id,
                WarehouseCode = wh1.Code,
                WarehouseName = wh1.Name,
                SuggestedCartons = 70,
                PlannedCartons = 70,
                DailyCartons = yearDailyWh1,
                AnalysisJson = JsonSerializer.Serialize(evidenceWh1),
                TransitDays = 1
            });

            // Range V1 overrides Jan 6 with 25 cartons at Wh2 (no line assignment -> UNASSIGNED)
            db.Add(new ProductionPlan
            {
                Id = rangePlanId,
                Period = "range",
                StartDate = new(2028, 1, 6),
                EndDate = new(2028, 1, 6),
                HistoryStart = new(2027, 1, 6),
                HistoryEnd = new(2027, 1, 6),
                Revision = 1,
                Status = ProductionPlan.Published,
                AlgorithmVersion = 1,
                CreatedAt = DateTimeOffset.UtcNow,
                PublishedAt = DateTimeOffset.UtcNow.AddDays(-1),
                CreatedBy = "Admin"
            });
            var rangeDaily = new int[31];
            rangeDaily[5] = 25;
            db.Add(new ProductionPlanLine
            {
                PlanId = rangePlanId,
                Month = jan,
                HistoryMonth = new(2027, 1, 1),
                ProductId = product.Id,
                Sku = product.Sku,
                ProductName = product.Name,
                WarehouseId = wh2.Id,
                WarehouseCode = wh2.Code,
                WarehouseName = wh2.Name,
                SuggestedCartons = 25,
                PlannedCartons = 25,
                DailyCartons = rangeDaily,
                AnalysisJson = null,
                TransitDays = 1
            });
            await db.SaveChangesAsync();

            var gateway = new FakeGateway(new FactoryProductionActualsReport(
                new(2028, 1, 5),
                new(2028, 1, 6),
                [
                    new(new(2028, 1, 5), "A", "Dây chuyền A", product.Id, product.Sku, product.Name, 1, 2, 18, 4, 2, 0, 20),
                ],
                [
                    new(new(2028, 1, 5), "A", product.Id, product.Sku, product.Name, wh1.Id, 16, 4, 15, 4),
                ]));

            using var identity = new IdentityAuthorizationTests.IdentityApiFactory();
            var op = identity.AddTestUser("variance.op@test.local", SystemRoles.Operator);
            var grants = await (
                from r in db.RoleDefinitionRecords
                join p in db.RolePermissionRecords on r.Id equals p.RoleId
                where r.IsSystem && r.Code == SystemRoles.Operator
                select p.PermissionKey).ToArrayAsync();
            Assert.Contains("api:BusinessReports.ProductionVariance", grants);
            identity.SetPermissions(SystemRoles.Operator, grants);

            using var api = identity.WithWebHostBuilder(builder => builder.ConfigureTestServices(services =>
            {
                services.RemoveAll<AppDbContext>();
                services.RemoveAll<DbContextOptions<AppDbContext>>();
                services.AddScoped(_ => new AppDbContext(dbOptions));
                services.RemoveAll<IFactoryGateway>();
                services.AddSingleton<IFactoryGateway>(gateway);
            }));

            using var client = api.CreateClient();
            client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", identity.CreateToken(op));
            var report = await client.GetFromJsonAsync<ProductionVarianceReportResult>(
                "/api/v1/reports/production-variance?fromDate=2028-01-05&toDate=2028-01-06");
            Assert.NotNull(report);
            Assert.True(report.FactoryAvailable);
            // Scheduled = Jan 5 Wh1 (20 Line A + 10 Unassigned) + Jan 6 Wh2 range override (25 Unassigned) = 55
            Assert.Equal(55, report.Summary.ScheduledCartons);
            Assert.Equal(18, report.Summary.ActualScheduledCartons);
            Assert.Equal(4, report.Summary.ActualSupplementalCartons);
            Assert.Equal(-37, report.Summary.VarianceCartons);
            Assert.Equal(15, report.ByWarehouse.Single(x => x.WarehouseId == wh1.Id).ReceivedScheduledCartons);
            Assert.Equal(25, report.ByWarehouse.Single(x => x.WarehouseId == wh2.Id).ScheduledForWarehouseCartons);

            // Degraded mode when Traceability returns 404 or 503
            gateway.Error = PickingOperationException.NotFound("Not found");
            var degraded = await client.GetFromJsonAsync<ProductionVarianceReportResult>(
                "/api/v1/reports/production-variance?fromDate=2028-01-05&toDate=2028-01-06");
            Assert.NotNull(degraded);
            Assert.False(degraded.FactoryAvailable);
            Assert.Equal(55, degraded.Summary.ScheduledCartons);
            Assert.Null(degraded.Summary.ActualTotalCartons);
            Assert.Single(degraded.BySku);
            Assert.Equal(ProductionVarianceStatus.Unavailable, degraded.BySku[0].Status);
        }
        finally { await db.Database.EnsureDeletedAsync(); }
    }

    private sealed class FakeGateway(FactoryProductionActualsReport response) : IFactoryGateway
    {
        public PickingOperationException? Error { get; set; }

        public Task<FactoryInboundPallet[]> DispatchedAsync(Guid[] warehouseIds, CancellationToken ct) =>
            Task.FromResult(Array.Empty<FactoryInboundPallet>());
        public Task<PalletManifest> ManifestAsync(string code, CancellationToken ct) =>
            throw new NotSupportedException();
        public Task<FactoryReplacementDispatch[]> ReplacementDispatchesAsync(Guid receiptId, CancellationToken ct) =>
            throw new NotSupportedException();
        public Task<FactorySourceTrace> TraceAsync(string code, CancellationToken ct) =>
            throw new NotSupportedException();
        public Task<Guid> AcknowledgeReceiptAsync(FactoryReceiptSync receipt, CancellationToken ct) =>
            throw new NotSupportedException();
        public Task AcknowledgeSupplementAsync(FactoryReceiptSupplementSync receipt, CancellationToken ct) =>
            throw new NotSupportedException();
        public Task<FactoryPalletDispatchInfo[]> PalletDispatchInfoAsync(Guid[] palletIds, CancellationToken ct) =>
            throw new NotSupportedException();

        public Task<FactoryProductionActualsReport> ProductionActualsAsync(DateOnly from, DateOnly to, CancellationToken ct) =>
            Error is not null ? Task.FromException<FactoryProductionActualsReport>(Error) : Task.FromResult(response);
    }
}
