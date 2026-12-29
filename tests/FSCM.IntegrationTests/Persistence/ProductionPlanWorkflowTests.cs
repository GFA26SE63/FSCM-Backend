using System.Net;
using System.Net.Http.Json;
using FSCM.API.Workers;
using FSCM.Application.Features.Inventory;
using FSCM.Application.Features.ProductionPlanning;
using FSCM.Application.Features.WarehouseConfiguration;
using FSCM.Domain.Authorization;
using FSCM.Domain.Entities;
using FSCM.IntegrationTests.Api;
using FSCM.Persistence.DbContexts;
using FSCM.Persistence.ProductionPlanning;
using FSCM.Persistence.WarehouseConfiguration;
using FSCM.Persistence.WarehouseWork;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Npgsql;

namespace FSCM.IntegrationTests.Persistence;

public sealed class ProductionPlanWorkflowTests
{
    private const string Path = "/api/v1/production-plans";
    private const string Schedule = "/api/v1/factory-traceability/production-schedules?from=2028-01-01&to=2028-12-31";

    private static DbContextOptions<AppDbContext> TestDatabase()
    {
        var target = new NpgsqlConnectionStringBuilder(Environment.GetEnvironmentVariable("FSCM_TEST_POSTGRES"));
        Assert.True(target.Host is "localhost" or "127.0.0.1");
        Assert.StartsWith("fscm_e2e_", target.Database);
        target.Database = $"fscm_e2e_plan_{Guid.NewGuid():N}";
        return new DbContextOptionsBuilder<AppDbContext>().UseNpgsql(target.ConnectionString,
            pg => pg.EnableRetryOnFailure()).Options;
    }

    [PostgresWorkflowFact]
    public async Task Existing_proposals_recover_published_quantities_and_the_last_editor_per_warehouse()
    {
        await using var db = new AppDbContext(TestDatabase());
        Assert.False(await db.Database.CanConnectAsync());
        try
        {
            await db.GetService<IMigrator>().MigrateAsync("20261219090000_GrantReplenishmentBatchApis");
            // Recreate a reviewed publication and two pending edits before the audit columns existed.
            var sku = Guid.NewGuid();
            var a = Guid.NewGuid();
            var b = Guid.NewGuid();
            await db.Database.ExecuteSqlAsync($"""
                INSERT INTO "PRODUCTION_PLAN"
                    ("Id","Period","StartDate","EndDate","HistoryStart","HistoryEnd","Revision","Status",
                     "CreatedAt","CreatedByUserId","CreatedBy","ReviewedAt","ReviewedBy","Reason","SkuCount","WarehouseCount","PlannedCartons")
                SELECT gen_random_uuid(), 'month', '2028-01-01', '2028-01-31', '2027-11-01', '2027-11-30', rev, status,
                    TIMESTAMPTZ '2027-12-01 00:00Z' + rev * INTERVAL '1 day', gen_random_uuid(), name,
                    CASE WHEN rev = 1 THEN TIMESTAMPTZ '2027-12-02 01:00Z' END, CASE WHEN rev = 1 THEN 'Admin' END,
                    CASE WHEN rev > 1 THEN 'Tăng sản lượng' END, 1, 2, qty
                FROM (VALUES (1, 'Published', 'Lan', 10), (2, 'Superseded', 'An', 14), (3, 'Pending', 'Bình', 16))
                    AS run(rev, status, name, qty);
                INSERT INTO "PRODUCTION_PLAN_LINE"
                    ("PlanId","Month","ProductId","WarehouseId","HistoryMonth","Sku","ProductName","WarehouseCode","WarehouseName",
                     "OrderCount","OrderedCartons","SuggestedCartons","PlannedCartons","PreviousCartons","DailyCartons")
                SELECT "Id","StartDate",{sku},warehouse,"HistoryStart",'SKU','Bánh',code,code,0,0,qty,qty,prior,ARRAY[qty]
                FROM "PRODUCTION_PLAN"
                JOIN (VALUES (1,{a},'A',10,NULL), (1,{b},'B',0,NULL),
                             (2,{a},'A',14,10),   (2,{b},'B',0,NULL),
                             (3,{a},'A',14,10),   (3,{b},'B',2,0))
                    AS item(rev, warehouse, code, qty, prior) ON "Revision" = rev;
                """);
            await db.Database.MigrateAsync();
            var runs = await db.Set<ProductionPlan>().ToDictionaryAsync(x => x.Revision);
            Assert.Equal(runs[1].ReviewedAt, runs[1].PublishedAt);
            Assert.Null(runs[2].PublishedAt);
            Assert.Null(runs[3].PublishedAt);
            var rows = await db.Set<ProductionPlanLine>().Where(l => l.PlanId == runs[3].Id)
                .ToDictionaryAsync(l => l.WarehouseId);
            Assert.Equal(10, rows[a].PublishedCartons);
            Assert.Equal("An", rows[a].ModifiedBy);
            Assert.Equal(runs[2].CreatedAt, rows[a].ModifiedAt);
            Assert.Equal(0, rows[b].PublishedCartons);
            Assert.Equal("Bình", rows[b].ModifiedBy);
            Assert.Equal(runs[3].CreatedAt, rows[b].ModifiedAt);
        }
        finally { await db.Database.EnsureDeletedAsync(); }
    }

    private static Task SetFiscalConfigAsync(AppDbContext db, string json) =>
        db.SystemConfigurationRecords.Where(x => x.ConfigKey == BackgroundJobSettings.ProductionPlanningKey && x.IsActive)
            .ExecuteUpdateAsync(s => s.SetProperty(x => x.ConfigValue, json));

    [PostgresWorkflowFact]
    public async Task Adjustments_preserve_editors_and_the_effective_publication_before_review()
    {
        await using var db = new AppDbContext(TestDatabase());
        Assert.False(await db.Database.CanConnectAsync());
        try
        {
            await db.Database.MigrateAsync();
            var clock = new TestClock { Now = new(2027, 12, 31, 11, 0, 0, TimeSpan.Zero) };
            await SetFiscalConfigAsync(db, """
                {"enabled":true,"fiscalYears":[
                  {"code":"FY2027","startDate":"2027-01-01","endDate":"2027-12-31","closingAt":"2027-12-31T17:00:00+07:00"},
                  {"code":"FY2028","startDate":"2028-01-01","endDate":"2028-12-31","closingAt":"2029-01-05T17:00:00+07:00"}
                ]}
                """);
            var source = new SampleHistory();
            var service = new ProductionPlanService(db, source, clock,
                settings: Microsoft.Extensions.Options.Options.Create(new ProductionPlanningOptions { Enabled = false }));
            var admin = new ProductionPlanner(Guid.NewGuid(), "Quản trị", SystemRoles.Admin);
            var first = new ProductionPlanner(Guid.NewGuid(), "An", SystemRoles.Operator);
            var second = new ProductionPlanner(Guid.NewGuid(), "Bình", SystemRoles.Operator);
            var jan = new DateOnly(2028, 1, 1);
            var feb = jan.AddMonths(1);
            var year = await service.GenerateAsync(new("FY2028"), admin, default);
            Assert.Equal(new DateTimeOffset(2027, 12, 31, 17, 0, 0, TimeSpan.FromHours(7)), source.LastLockedAt);
            Assert.Equal(year.Run.CreatedAt, year.Run.PublishedAt);
            Assert.Null(year.Run.ReviewedBy);
            Assert.All(year.Lines, line => Assert.Null(line.PublishedCartons));
            Assert.Equal("conflict", (await Assert.ThrowsAsync<InventoryOperationException>(() =>
                service.GenerateAsync(new("FY2028"), first, default))).Code);
            var pair = year.Lines.First();
            ProductionChange Change(DateOnly month, int qty) => new(month, pair.ProductId, pair.WarehouseId, qty);

            clock.Now = clock.Now.AddHours(1);
            var edited = await service.AdjustAsync(year.Run.Id, new([Change(jan, 14)], "Tăng tháng 1"), first, default);
            clock.Now = clock.Now.AddHours(1);
            var pending = await service.AdjustAsync(edited.Run.Id,
                new([Change(jan, 14), Change(feb, 41)], "Tăng tháng 2"), second, default);
            Assert.Null(pending.Run.PublishedAt);
            Assert.Null(pending.Run.ReviewedBy);
            // Resubmitting January unchanged must not attribute it to the second editor.
            var january = pending.Lines.Single(l => l.Month == jan);
            Assert.Equal(10, january.PublishedCartons);
            Assert.Equal(first.Name, january.ModifiedBy);
            Assert.Equal(edited.Run.CreatedAt, january.ModifiedAt);
            var february = pending.Lines.Single(l => l.Month == feb);
            Assert.Equal(29, february.PublishedCartons);
            Assert.Equal(second.Name, february.ModifiedBy);
            Assert.Equal(pending.Run.CreatedAt, february.ModifiedAt);
            Assert.All(pending.Lines.Where(l => l.Month > feb), line =>
            {
                Assert.Equal(0, line.PublishedCartons);
                Assert.Null(line.ModifiedAt);
                Assert.Null(line.ModifiedBy);
            });

            clock.Now = clock.Now.AddHours(1);
            var approved = await service.ReviewAsync(pending.Run.Id, admin, null, default);
            Assert.Equal(admin.Name, approved.Run.ReviewedBy);
            Assert.Equal(clock.Now, approved.Run.PublishedAt);
            Assert.Equal(approved.Run.ReviewedAt, approved.Run.PublishedAt);
            Assert.Equal(first.Name, approved.Lines.Single(l => l.Month == jan).ModifiedBy);
            var history = await service.ListAsync(default);
            Assert.Equal(year.Run.PublishedAt, history.Single(x => x.Id == year.Run.Id).PublishedAt);
            Assert.Null(history.Single(x => x.Id == edited.Run.Id).PublishedAt);
            Assert.Equal(approved.Run.PublishedAt, history.Single(x => x.Id == approved.Run.Id).PublishedAt);
            Assert.Equal(41, (await service.GetAsync(approved.Run.Id, default)).Lines.Single(l => l.Month == feb).PlannedCartons);
        }
        finally { await db.Database.EnsureDeletedAsync(); }
    }

    [PostgresWorkflowFact]
    public async Task Automatic_runs_are_idempotent_and_only_reviewed_changes_reach_the_factory()
    {
        var options = TestDatabase();
        await using var db = new AppDbContext(options);
        Assert.False(await db.Database.CanConnectAsync());
        try
        {
            await db.Database.MigrateAsync();
            var operatorRole = await db.RoleDefinitionRecords.SingleAsync(x => x.IsSystem && x.Code == SystemRoles.Operator);
            var grants = await db.RolePermissionRecords.Where(x => x.RoleId == operatorRole.Id)
                .Select(x => x.PermissionKey).ToArrayAsync();
            Assert.Contains(SystemScreenKeys.ProductionPlans, grants);
            Assert.Contains("api:ProductionPlans.Adjust", grants);
            Assert.Contains("api:ProductionPlans.Orders", grants);
            Assert.Contains("api:ProductionPlans.Analysis", grants);
            var adminRoleId = await db.RoleDefinitionRecords
                .Where(x => x.IsSystem && x.Code == SystemRoles.Admin).Select(x => x.Id).SingleAsync();
            Assert.True(await db.RolePermissionRecords.AnyAsync(x => x.RoleId == adminRoleId &&
                x.PermissionKey == "api:ProductionPlans.Orders"));
            Assert.DoesNotContain("api:ProductionPlans.Approve", grants);
            Assert.DoesNotContain("api:ProductionPlans.Reject", grants);
            var clock = new TestClock { Now = new(2027, 12, 31, 9, 0, 0, TimeSpan.Zero) };
            var source = new SampleHistory();
            // Exercise legacy V1 plans across fiscal-year closing boundaries and later revisions.
            var legacy = Microsoft.Extensions.Options.Options.Create(new ProductionPlanningOptions { Enabled = false });
            var secret = Guid.NewGuid().ToString("N");
            using var identity = new IdentityAuthorizationTests.IdentityApiFactory();
            var op = identity.AddTestUser("planner@test.local", SystemRoles.Operator);
            identity.SetPermissions(SystemRoles.Operator, [.. grants,
                "config", "api:BusinessConfigurations.Update", "api:BusinessConfigurations.UpdateBatch"]);
            using var api = identity.WithWebHostBuilder(builder =>
            {
                builder.ConfigureAppConfiguration((_, config) => config.AddInMemoryCollection(
                    new Dictionary<string, string?> { ["Traceability:ApiKey"] = secret }));
                builder.ConfigureTestServices(services =>
                {
                    services.AddScoped(_ => new AppDbContext(options));
                    services.AddScoped<IWarehouseConfigurationStore, WarehouseConfigurationStore>();
                    services.AddScoped(sp => new WarehouseConfigurationService(
                        sp.GetRequiredService<IWarehouseConfigurationStore>(), clock));
                    services.AddScoped(sp => new ProductionPlanService(sp.GetRequiredService<AppDbContext>(), source, clock, settings: legacy));
                });
            });
            using var admin = api.CreateClient();
            using var planner = api.CreateClient();
            using var factory = api.CreateClient();
            admin.DefaultRequestHeaders.Authorization = new("Bearer", identity.CreateToken(identity.Admin));
            planner.DefaultRequestHeaders.Authorization = new("Bearer", identity.CreateToken(op));
            var fiscalYears = new[]
            {
                new FiscalYearSetting("FY2027", new(2027, 1, 1), new(2027, 12, 31), new(2027, 12, 31, 17, 0, 0, TimeSpan.FromHours(7))),
                new FiscalYearSetting("FY2028", new(2028, 1, 1), new(2028, 12, 31), new(2028, 12, 31, 17, 0, 0, TimeSpan.FromHours(7))),
                new FiscalYearSetting("FY2029", new(2029, 1, 1), new(2029, 12, 31), new(2030, 1, 5, 17, 0, 0, TimeSpan.FromHours(7))),
            };
            var automatic = new { key = "jobs.production_planning", value = new { enabled = true, fiscalYears } };
            Assert.Equal(HttpStatusCode.Forbidden, (await planner.PutAsJsonAsync("/api/v1/configurations/jobs.production_planning", automatic)).StatusCode);
            Assert.Equal(HttpStatusCode.Forbidden, (await planner.PutAsJsonAsync("/api/v1/configurations/batch", new { entries = new[] { automatic } })).StatusCode);
            identity.Admin.RoleDefinitionId = adminRoleId;
            db.Add(identity.Admin);
            await db.SaveChangesAsync();
            (await admin.PutAsJsonAsync("/api/v1/configurations/jobs.production_planning", new { value = automatic.value }))
                .EnsureSuccessStatusCode();
            Assert.Equal(HttpStatusCode.Unauthorized, (await factory.GetAsync(Path)).StatusCode);
            Assert.Equal(HttpStatusCode.Unauthorized, (await admin.GetAsync(Schedule)).StatusCode);
            factory.DefaultRequestHeaders.Add("X-Traceability-Key", secret);
            Assert.Equal(HttpStatusCode.Unauthorized, (await factory.GetAsync(Path)).StatusCode);

            async Task<Guid?> Scheduled()
            {
                await using var context = new AppDbContext(options);
                return await new ProductionPlanService(context, source, clock, settings: legacy).GenerateNextAsync(default);
            }
            async Task<int> VisibleCartons() =>
                (await factory.GetFromJsonAsync<FactoryScheduleItem[]>(Schedule))!.Sum(x => x.CartonCount);
            async Task<ProductionPlanDetail> Run(HttpClient client, string route, object body)
            {
                var response = await client.PostAsJsonAsync(route, body);
                response.EnsureSuccessStatusCode();
                return (await response.Content.ReadFromJsonAsync<ProductionPlanDetail>())!;
            }
            const string feed = "/api/v1/factory-traceability/production-schedules/active";
            const string changes = "/api/v1/factory-traceability/production-schedules/changes";
            var cold = new ScheduleCursor(null, []);
            Assert.Equal(HttpStatusCode.Unauthorized, (await admin.PostAsJsonAsync(changes, cold)).StatusCode);
            async Task<ScheduleDelta> Pull(ScheduleCursor cursor)
            {
                using var response = await factory.PostAsJsonAsync(changes, cursor);
                Assert.Equal(HttpStatusCode.OK, response.StatusCode);
                return (await response.Content.ReadFromJsonAsync<ScheduleDelta>())!;
            }
            Assert.Equal(HttpStatusCode.Unauthorized, (await admin.GetAsync(feed)).StatusCode);

            // Before FY2027 closes at 17:00+07, FY2028 cannot be planned automatically or manually.
            Assert.Null(await Scheduled());
            Assert.Equal(HttpStatusCode.BadRequest, (await planner.PostAsJsonAsync(Path, new GenerateProductionPlan("FY2028"))).StatusCode);
            var settingsBefore = await planner.GetFromJsonAsync<ProductionPlanSettings>($"{Path}/settings");
            Assert.False(settingsBefore!.FiscalYears.Single(x => x.Code == "FY2028").CanPlan);

            // Advance clock to FY2027 closing time: settings unlock FY2028 and modifying a closed year returns Conflict.
            clock.Now = new(2027, 12, 31, 10, 0, 0, TimeSpan.Zero); // 17:00+07
            Assert.Equal(HttpStatusCode.Conflict, (await admin.PutAsJsonAsync("/api/v1/configurations/jobs.production_planning",
                new { value = new { enabled = true, fiscalYears = fiscalYears.Skip(1).ToArray() } })).StatusCode);

            var jan = new DateOnly(2028, 1, 1);
            var generated = await Task.WhenAll(Scheduled(), Scheduled());
            var first = Assert.Single(generated.OfType<Guid>());
            var initial = await planner.GetFromJsonAsync<ProductionPlanDetail>($"{Path}/{first}");
            Assert.Equal("Hệ thống", initial!.Run.CreatedBy);
            Assert.Equal(initial.Run.CreatedAt, initial.Run.PublishedAt);
            Assert.Null(initial.Run.ReviewedBy);
            Assert.Equal(12, initial.Lines.Length);
            Assert.Equal(39, await VisibleCartons());
            var baseline = (await factory.GetFromJsonAsync<FactoryScheduleFeed>(feed))!;
            Assert.Equal(12, baseline.Months.Length);
            var firstSync = await Pull(cold);
            Assert.Equal(baseline.Lines.Where(x => x.Date.Month == 1), firstSync.Changed[jan]);
            var known = new ScheduleCursor(firstSync.Publication, firstSync.Months);
            Assert.Equal(HttpStatusCode.NoContent, (await factory.PostAsJsonAsync(changes, known)).StatusCode);
            Assert.Equal(39, baseline.Lines.Select(x => x.ScheduleId).Distinct().Count());
            Assert.All(baseline.Lines, x => {
                Assert.NotEqual(x.ScheduleId, x.DistributionId);
                Assert.Equal(x.Date, x.PlannedDispatchDate);
                Assert.Equal(x.Date.AddDays(1), x.ReadyAtWarehouseDate);
            });
            var line = initial.Lines.Single(x => x.Month == jan);
            Assert.Equal(3, line.OrderCount);
            Assert.Equal(HttpStatusCode.NotFound,
                (await planner.GetAsync($"{Path}/{first}/analysis?productId={line.ProductId}")).StatusCode);
            string Orders(Guid planId, DateOnly? productionMonth = null, Guid? warehouseId = null) =>
                $"{Path}/{planId}/orders?productId={line.ProductId}&warehouseId={warehouseId ?? line.WarehouseId}" +
                (productionMonth.HasValue ? $"&month={productionMonth:yyyy-MM-dd}" : "");
            var original = (await planner.GetFromJsonAsync<ProductionOrderDetail>(Orders(first, jan)))!;
            Assert.False(original.Reconstructed);
            Assert.Equal(line.OrderCount, original.Orders.Length);
            Assert.Equal(line.OrderedCartons, original.Orders.Sum(x => x.Cartons));
            Assert.Equal(HttpStatusCode.Unauthorized, (await factory.GetAsync(Orders(first, jan))).StatusCode);
            Assert.Equal(HttpStatusCode.NotFound, (await admin.GetAsync(Orders(first, jan, Guid.NewGuid()))).StatusCode);
            Assert.DoesNotContain("Retailer at order time", await factory.GetStringAsync(feed));

            // Second generation is blocked while FY2028 is published; monthly/range payloads are rejected.
            Assert.Equal(HttpStatusCode.Conflict, (await planner.PostAsJsonAsync(Path, new GenerateProductionPlan("FY2028"))).StatusCode);
            Assert.Equal(HttpStatusCode.BadRequest, (await planner.PostAsJsonAsync(Path, new { period = "month", startDate = jan })).StatusCode);

            source.Cartons = 22;
            object Change(int qty) => new AdjustProductionPlan([new(jan, line.ProductId, line.WarehouseId, qty)], "  Nhu cầu tăng  ");
            var proposal = await Run(planner, $"{Path}/{first}/adjust", Change(62));
            Assert.Equal(HttpStatusCode.NoContent, (await factory.PostAsJsonAsync(changes, known)).StatusCode);
            Assert.Equal(ProductionPlan.Pending, proposal.Run.Status);
            var proposedOrders = (await planner.GetFromJsonAsync<ProductionOrderDetail>(Orders(proposal.Run.Id, jan)))!;
            Assert.False(proposedOrders.Reconstructed);
            Assert.Equal(original.Orders, proposedOrders.Orders);
            Assert.Equal("Nhu cầu tăng", proposal.Run.Reason);
            Assert.Equal(HttpStatusCode.Forbidden, (await planner.PostAsJsonAsync($"{Path}/{proposal.Run.Id}/approve", new { })).StatusCode);
            Assert.Null(await Scheduled());
            Assert.Equal(39, await VisibleCartons());
            Assert.Equal(HttpStatusCode.Conflict, (await admin.PostAsJsonAsync($"{Path}/{first}/adjust", Change(80))).StatusCode);
            var edited = await Run(planner, $"{Path}/{proposal.Run.Id}/adjust", Change(93));
            Assert.Equal(10, edited.Lines.Single(x => x.Month == jan).PreviousCartons);
            Assert.Equal(10, edited.Lines.Single(x => x.Month == jan).PublishedCartons);
            Assert.Equal(HttpStatusCode.Conflict, (await admin.PostAsJsonAsync($"{Path}/{proposal.Run.Id}/approve", new { })).StatusCode);
            var approved = await Run(admin, $"{Path}/{edited.Run.Id}/approve", new { });
            Assert.Equal(ProductionPlan.Published, approved.Run.Status);
            Assert.NotNull(approved.Run.ReviewedAt);
            Assert.Equal(122, await VisibleCartons());
            var updated = (await factory.GetFromJsonAsync<FactoryScheduleFeed>(feed))!;
            Assert.Equal(baseline.Lines.Where(x => x.Date.Month > 1).Select(x => (x.ScheduleId, x.DistributionId)),
                updated.Lines.Where(x => x.Date.Month > 1).Select(x => (x.ScheduleId, x.DistributionId)));
            var declined = await Run(planner, $"{Path}/{edited.Run.Id}/adjust", Change(124));
            var rejected = await Run(admin, $"{Path}/{declined.Run.Id}/reject", new { reason = "Không đủ công suất" });
            Assert.Equal(ProductionPlan.Rejected, rejected.Run.Status);
            Assert.Null(rejected.Run.PublishedAt);
            Assert.Equal(93, rejected.Lines.Single(x => x.Month == jan).PublishedCartons);
            Assert.Equal(122, await VisibleCartons());

            var obsolete = jan.AddMonths(-1);
            var retire = await Pull(new(null, new(firstSync.Months) { [obsolete] = new string('A', 64) }));
            Assert.Equal([obsolete], retire.Removed);

            // In a running year a revision cannot change an already-started month, and stale proposals cannot be approved.
            clock.Now = new DateTimeOffset(2028, 1, 10, 0, 0, 0, TimeSpan.Zero);
            Assert.Null(await Scheduled());
            Assert.Equal(HttpStatusCode.Conflict, (await planner.PostAsJsonAsync($"{Path}/{approved.Run.Id}/adjust", Change(55))).StatusCode);
            var changeFeb = new AdjustProductionPlan([new(jan.AddMonths(1), line.ProductId, line.WarehouseId, 58)], "Kỳ nghỉ");
            var pending = await Run(planner, $"{Path}/{approved.Run.Id}/adjust", changeFeb);
            clock.Now = clock.Now.AddMonths(1);
            Assert.Equal(HttpStatusCode.Conflict, (await admin.PostAsJsonAsync($"{Path}/{pending.Run.Id}/approve", new { })).StatusCode);

            // Worker automatically publishes FY2029 as soon as FY2028 hits ClosingAt.
            source.Cartons = 55;
            clock.Now = new(2028, 12, 31, 10, 0, 0, TimeSpan.Zero);
            var due = new DateOnly(2029, 1, 1);
            (await admin.PutAsJsonAsync("/api/v1/configurations/production.holidays", new { value = new[] { due } }))
                .EnsureSuccessStatusCode();
            using var worker = new ProductionPlanWorker(api.Services.GetRequiredService<IServiceScopeFactory>(),
                clock, NullLogger<ProductionPlanWorker>.Instance);
            await worker.StartAsync(default);
            try
            {
                using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(10));
                while (!await db.Set<ProductionPlan>().AnyAsync(x => x.StartDate == due, deadline.Token))
                    await Task.Delay(100, deadline.Token);
                var published = await db.Set<ProductionPlan>().SingleAsync(x => x.StartDate == due);
                Assert.Equal(ProductionPlan.Published, published.Status);
                Assert.Equal(39, published.PlannedCartons);
                var daily = await db.Set<ProductionPlanLine>().Where(row => row.PlanId == published.Id && row.Month == due)
                    .Select(row => row.DailyCartons).SingleAsync();
                Assert.Equal(0, daily[0]);
                Assert.Equal(10, daily.Sum());
            }
            finally { await worker.StopAsync(default); }
        }
        finally { await db.Database.EnsureDeletedAsync(); }
    }

    [PostgresWorkflowFact]
    public async Task V2_freezes_evidence_checks_constraints_and_nets_revisions_across_months()
    {
        var options = TestDatabase();
        await using var db = new AppDbContext(options);
        Assert.False(await db.Database.CanConnectAsync());
        try
        {
            await db.Database.MigrateAsync();
            var operatorRole = await db.RoleDefinitionRecords.SingleAsync(x => x.IsSystem && x.Code == SystemRoles.Operator);
            var grants = await db.RolePermissionRecords.Where(x => x.RoleId == operatorRole.Id)
                .Select(x => x.PermissionKey).ToArrayAsync();
            Assert.Contains(SystemScreenKeys.ProductionPlans, grants);
            Assert.Contains("api:ProductionPlans.Adjust", grants);
            Assert.Contains("api:ProductionPlans.Orders", grants);
            Assert.Contains("api:ProductionPlans.Analysis", grants);
            var adminRoleId = await db.RoleDefinitionRecords
                .Where(x => x.IsSystem && x.Code == SystemRoles.Admin).Select(x => x.Id).SingleAsync();
            Assert.True(await db.RolePermissionRecords.AnyAsync(x => x.RoleId == adminRoleId &&
                x.PermissionKey == "api:ProductionPlans.Orders"));
            Assert.DoesNotContain("api:ProductionPlans.Approve", grants);
            Assert.DoesNotContain("api:ProductionPlans.Reject", grants);
            var clock = new TestClock { Now = new(2027, 12, 31, 11, 0, 0, TimeSpan.Zero) };
            var source = new SampleHistory();
            using var http = new HttpClient(new StandardsHandler(source)) { BaseAddress = new Uri("http://factory.test/") };
            var gateway = new FactoryHttpGateway(http);
            var planning = Microsoft.Extensions.Options.Options.Create(new ProductionPlanningOptions
            {
                SafetyDays = 3, TransitDays = 2, DailyLineCapacity = new() { ["A"] = 5 }
            });
            var secret = Guid.NewGuid().ToString("N");
            using var identity = new IdentityAuthorizationTests.IdentityApiFactory();
            var op = identity.AddTestUser("planner@test.local", SystemRoles.Operator);
            identity.SetPermissions(SystemRoles.Operator, [.. grants,
                "config", "api:BusinessConfigurations.Update", "api:BusinessConfigurations.UpdateBatch"]);
            using var api = identity.WithWebHostBuilder(builder =>
            {
                builder.ConfigureAppConfiguration((_, config) => config.AddInMemoryCollection(
                    new Dictionary<string, string?> { ["Traceability:ApiKey"] = secret }));
                builder.ConfigureTestServices(services =>
                {
                    services.AddScoped(_ => new AppDbContext(options));
                    services.AddScoped<IWarehouseConfigurationStore, WarehouseConfigurationStore>();
                    services.AddScoped(sp => new ProductionPlanService(sp.GetRequiredService<AppDbContext>(), source, clock, gateway, planning));
                });
            });
            using var admin = api.CreateClient();
            using var planner = api.CreateClient();
            using var factory = api.CreateClient();
            admin.DefaultRequestHeaders.Authorization = new("Bearer", identity.CreateToken(identity.Admin));
            planner.DefaultRequestHeaders.Authorization = new("Bearer", identity.CreateToken(op));
            async Task<ProductionPlanDetail> Run(HttpClient client, string route, object body)
            {
                var response = await client.PostAsJsonAsync(route, body);
                response.EnsureSuccessStatusCode();
                return (await response.Content.ReadFromJsonAsync<ProductionPlanDetail>())!;
            }
            factory.DefaultRequestHeaders.Add("X-Traceability-Key", secret);
            var jan = new DateOnly(2028, 1, 1);
            var feb = jan.AddMonths(1);
            string Analysis(Guid id) => $"{Path}/{id}/analysis?productId={source.ProductId}";
            identity.Admin.RoleDefinitionId = adminRoleId;
            db.Add(identity.Admin);
            await db.SaveChangesAsync();
            var holiday = new { key = BusinessConfigurationKeys.ProductionHolidays, value = new[] { jan } };
            var fiscal = new
            {
                key = BackgroundJobSettings.ProductionPlanningKey,
                value = new
                {
                    enabled = true,
                    fiscalYears = new[]
                    {
                        new FiscalYearSetting("FY2027", new(2027, 1, 1), new(2027, 12, 31), new(2027, 12, 31, 17, 0, 0, TimeSpan.FromHours(7))),
                        new FiscalYearSetting("FY2028", new(2028, 1, 1), new(2028, 12, 31), new(2029, 1, 5, 17, 0, 0, TimeSpan.FromHours(7))),
                    }
                }
            };
            Assert.Equal(HttpStatusCode.Forbidden, (await planner.PutAsJsonAsync("/api/v1/configurations/batch", new { entries = new[] { holiday } })).StatusCode);
            (await admin.PutAsJsonAsync("/api/v1/configurations/batch", new { entries = new object[] { holiday, fiscal } })).EnsureSuccessStatusCode();
            var year = await Run(planner, Path, new GenerateProductionPlan("FY2028"));
            Assert.Equal(new DateTimeOffset(2027, 12, 31, 17, 0, 0, TimeSpan.FromHours(7)), source.LastLockedAt);
            Assert.Equal(2, year.Run.AlgorithmVersion);
            Assert.Equal(new DateOnly(2027, 12, 31), year.Run.ForecastAsOf);
            Assert.Equal(ProductionPlan.Pending, year.Run.Status);
            Assert.Empty((await factory.GetFromJsonAsync<FactoryScheduleItem[]>(Schedule))!);
            Assert.Equal(HttpStatusCode.Unauthorized, (await factory.GetAsync(Analysis(year.Run.Id))).StatusCode);
            var analysis = (await planner.GetFromJsonAsync<ProductionSkuAnalysis>(Analysis(year.Run.Id)))!;
            Assert.Equal(24, analysis.History.Length);
            Assert.Equal(72, analysis.History.Sum(x => x.Orders!.Length));
            var item = analysis.Lines.Single(x => x.Month == jan);
            Assert.False(item.CoveredByMonthlyPlan);
            Assert.Equal(new DateOnly(2027, 12, 31), item.StockAsOf);
            Assert.Equal(31m, item.Forecast.Forecast);
            Assert.Equal(3, item.Supply.SafetyCartons);
            Assert.Equal(34, item.SuggestedCartons);
            Assert.Equal(34, Assert.Single(item.Schedule.Lines).DailyCartons.Sum());
            Assert.Equal(0, Assert.Single(item.Schedule.Lines).DailyCartons[0]);
            (await admin.PutAsJsonAsync("/api/v1/configurations/production.holidays",
                new { value = new[] { jan, jan.AddDays(1) } })).EnsureSuccessStatusCode();

            object Change(DateOnly date, int qty) =>
                new AdjustProductionPlan([new(date, source.ProductId, item.WarehouseId, qty)], "Theo kế hoạch bán hàng");
            source.Cartons = 45;
            var excess = await Run(planner, $"{Path}/{year.Run.Id}/adjust", Change(jan, 150));
            Assert.True(excess.Run.Blocked);
            Assert.Equal(HttpStatusCode.Conflict, (await admin.PostAsJsonAsync($"{Path}/{excess.Run.Id}/approve", new { })).StatusCode);

            // Rejecting allows re-generating a new draft for FY2028; the automatic worker does not overwrite rejected years.
            var rejected = await Run(admin, $"{Path}/{excess.Run.Id}/reject", new { reason = "Chờ điều chỉnh lại" });
            Assert.Equal(ProductionPlan.Rejected, rejected.Run.Status);
            await using (var workerScope = new AppDbContext(options))
            {
                var svc = new ProductionPlanService(workerScope, source, clock, gateway, planning);
                Assert.Null(await svc.GenerateNextAsync(default));
            }
            source.Cartons = 31;
            var second = await Run(planner, Path, new GenerateProductionPlan("FY2028"));
            Assert.Equal(rejected.Run.Revision + 1, second.Run.Revision);
            Assert.Equal(34, second.Lines.Single(x => x.Month == jan).SuggestedCartons);

            var secondAnalysis = (await planner.GetFromJsonAsync<ProductionSkuAnalysis>(Analysis(second.Run.Id)))!;
            var revised = await Run(planner, $"{Path}/{second.Run.Id}/adjust", Change(jan, 40));
            var frozen = (await admin.GetFromJsonAsync<ProductionSkuAnalysis>(Analysis(revised.Run.Id)))!;
            Assert.Equal(secondAnalysis.History.SelectMany(x => x.Orders!), frozen.History.SelectMany(x => x.Orders!));
            Assert.Equal(
                analysis.History.SelectMany(x => x.Orders!.Select(o => (o.OrderCode, o.AcceptedAt, o.Cartons))),
                frozen.History.SelectMany(x => x.Orders!.Select(o => (o.OrderCode, o.AcceptedAt, o.Cartons))));
            Assert.Equal(9m, frozen.Lines.Single(x => x.Month == jan).Supply.ClosingStock);
            Assert.Equal(feb, frozen.Lines.Single(x => x.Month == feb).StockAsOf);
            Assert.Equal(9m, frozen.Lines.Single(x => x.Month == feb).Supply.OpeningStock);
            Assert.Equal(26, frozen.Lines.Single(x => x.Month == feb).SuggestedCartons);
            Assert.True(revised.Lines.Single(x => x.Month == feb).Recalculated);
            Assert.Equal(32, revised.Lines.Single(x => x.Month == feb).PreviousCartons);

            var manualEdit = await Run(planner, $"{Path}/{revised.Run.Id}/adjust", Change(feb, 36));
            Assert.False(manualEdit.Lines.Single(x => x.Month == feb).Recalculated);
            Assert.Equal(26, manualEdit.Lines.Single(x => x.Month == feb).SuggestedCartons);
            Assert.Equal(32, manualEdit.Lines.Single(x => x.Month == feb).PreviousCartons);
            Assert.True(manualEdit.Lines.Single(x => x.Month == feb.AddMonths(1)).Recalculated);
            Assert.Equal(20, manualEdit.Lines.Single(x => x.Month == feb.AddMonths(1)).PlannedCartons);
            Assert.False(manualEdit.Run.Blocked);

            var approved = await Run(admin, $"{Path}/{manualEdit.Run.Id}/approve", new { });
            Assert.Equal(12, approved.Run.ActiveMonths.Length);
            var schedule = (await factory.GetFromJsonAsync<FactoryScheduleItem[]>(Schedule))!;
            Assert.Equal(approved.Run.PlannedCartons, schedule.Sum(x => x.CartonCount));
            Assert.DoesNotContain(schedule, entry => entry.Date == jan);
            Assert.DoesNotContain(schedule, entry => entry.Date == jan.AddDays(1));
            Assert.All(schedule, x => Assert.Equal(x.Date.AddDays(2), x.ReadyAtWarehouseDate));
            Assert.DoesNotContain("Retailer at order time", await factory.GetStringAsync(Schedule));
            // Cannot create a second plan while FY2028 is published; must adjust instead.
            Assert.Equal(HttpStatusCode.Conflict, (await planner.PostAsJsonAsync(Path, new GenerateProductionPlan("FY2028"))).StatusCode);

            var waiting = await Run(planner, $"{Path}/{approved.Run.Id}/adjust", Change(feb, 38));
            Assert.Equal(HttpStatusCode.Conflict, (await planner.PostAsJsonAsync($"{Path}/{approved.Run.Id}/adjust", Change(jan, 39))).StatusCode);
            var newer = await Run(planner, $"{Path}/{waiting.Run.Id}/adjust", Change(jan, 39));
            await Run(admin, $"{Path}/{newer.Run.Id}/approve", new { });
            Assert.Equal(HttpStatusCode.Conflict, (await admin.PostAsJsonAsync($"{Path}/{waiting.Run.Id}/approve", new { })).StatusCode);
        }
        finally { await db.Database.EnsureDeletedAsync(); }
    }

    [PostgresWorkflowFact]
    public async Task Late_closing_schedules_remaining_days_and_honours_existing_legacy_overrides()
    {
        await using var db = new AppDbContext(TestDatabase());
        Assert.False(await db.Database.CanConnectAsync());
        try
        {
            await db.Database.MigrateAsync();
            var clock = new TestClock { Now = new(2028, 1, 5, 11, 0, 0, TimeSpan.Zero) }; // 18:00+07 on 05/01/2028
            await SetFiscalConfigAsync(db, """
                {"enabled":true,"fiscalYears":[
                  {"code":"FY2027","startDate":"2027-01-01","endDate":"2027-12-31","closingAt":"2028-01-05T17:00:00+07:00"},
                  {"code":"FY2028","startDate":"2028-01-01","endDate":"2028-12-31","closingAt":"2029-01-05T17:00:00+07:00"}
                ]}
                """);
            var source = new SampleHistory();
            using var http = new HttpClient(new StandardsHandler(source)) { BaseAddress = new Uri("http://factory.test/") };
            var service = new ProductionPlanService(db, source, clock, new FactoryHttpGateway(http),
                Microsoft.Extensions.Options.Options.Create(new ProductionPlanningOptions { DailyLineCapacity = new() { ["A"] = 5 } }));
            var planner = new ProductionPlanner(Guid.NewGuid(), "An", SystemRoles.Operator);
            var admin = new ProductionPlanner(Guid.NewGuid(), "Quản trị", SystemRoles.Admin);
            var jan = new DateOnly(2028, 1, 1);
            var start = new DateOnly(2028, 1, 6);

            // Seed a pre-existing published legacy range override for 2028-01-10..2028-01-11 to verify compatibility.
            var legacyId = Guid.NewGuid();
            var legacyDaily = new int[31];
            legacyDaily[9] = 2;
            legacyDaily[10] = 2;
            var probe = await service.GenerateAsync(new("FY2028"), planner, default);
            var pair = probe.Lines[0];
            await service.ReviewAsync(probe.Run.Id, admin, new("Kiểm tra chèn lịch cũ"), default);
            db.Set<ProductionPlan>().Add(new ProductionPlan
            {
                Id = legacyId, Period = "range", StartDate = new(2028, 1, 10), EndDate = new(2028, 1, 11),
                HistoryStart = new(2027, 1, 1), HistoryEnd = new(2027, 1, 31),
                Revision = 1, Status = ProductionPlan.Published, AlgorithmVersion = 1,
                CreatedAt = clock.Now, PublishedAt = clock.Now, CreatedBy = "Legacy",
                SkuCount = 1, WarehouseCount = 1, PlannedCartons = 4
            });
            db.Set<ProductionPlanLine>().Add(new ProductionPlanLine
            {
                PlanId = legacyId, Month = jan, HistoryMonth = new(2027, 1, 1),
                ProductId = pair.ProductId, Sku = pair.Sku, ProductName = pair.ProductName,
                WarehouseId = pair.WarehouseId, WarehouseCode = pair.WarehouseCode, WarehouseName = pair.WarehouseName,
                SuggestedCartons = 4, PlannedCartons = 4, DailyCartons = legacyDaily, TransitDays = 1
            });
            await db.SaveChangesAsync();

            // Because FY2027 closed on 2028-01-05 17:00, FY2028 starts on 2028-01-06 (26/31 days in January)
            // and passes Previous.ClosingAt as the transaction cutoff.
            var draft = await service.GenerateAsync(new("FY2028"), planner, default);
            Assert.Equal(2, draft.Run.Revision);
            Assert.Equal(new DateTimeOffset(2028, 1, 5, 17, 0, 0, TimeSpan.FromHours(7)), source.LastLockedAt);
            Assert.Equal(start, draft.Run.StartDate);
            Assert.Equal(new DateOnly(2028, 12, 31), draft.Run.EndDate);
            Assert.All(draft.Lines[0].DailyCartons.Take(5), n => Assert.Equal(0, n));
            Assert.All((await service.ActiveScheduleAsync(default)).Lines, x =>
                Assert.InRange(x.Date, new DateOnly(2028, 1, 10), new DateOnly(2028, 1, 11)));

            var approved = await service.ReviewAsync(draft.Run.Id, admin, null, default);
            var feed = await service.ActiveScheduleAsync(default);
            Assert.NotNull(feed.PartialMonths);
            Assert.Equal(Enumerable.Range(0, 26).Select(start.AddDays), feed.PartialMonths[jan]);
            Assert.All(feed.Lines, row => Assert.InRange(row.Date, start, approved.Run.EndDate));
            Assert.Equal(4, feed.Lines.Where(x => x.Date is { Year: 2028, Month: 1, Day: 10 or 11 }).Sum(x => x.CartonCount));
        }
        finally { await db.Database.EnsureDeletedAsync(); }
    }

    private sealed class StandardsHandler(SampleHistory source) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            var path = request.RequestUri!.AbsolutePath;
            Assert.Equal(HttpMethod.Get, request.Method);
            Assert.Contains(path, new[] { "/api/integration/planning-standards", "/api/integration/dispatches" });
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = path.EndsWith("dispatches", StringComparison.Ordinal)
                    ? JsonContent.Create(Array.Empty<FactoryInboundPallet>())
                    : JsonContent.Create(new FactoryStandards([source.ProductId], [new("A", [source.ProductId])]))
            });
        }
    }

    private sealed class TestClock : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = new(2027, 12, 12, 0, 0, 0, TimeSpan.Zero);
        public override DateTimeOffset GetUtcNow() => Now;
    }

    private sealed class SampleHistory : IProductionDemandReader
    {
        private readonly Guid product = Guid.NewGuid(), warehouse = Guid.NewGuid();
        public int Cartons { get; set; } = 31;
        public Guid ProductId => product;
        public DateTimeOffset? LastLockedAt { get; private set; }

        public Task<ProductionDemand[]> ReadAsync(DateOnly start, DateOnly endExclusive, CancellationToken ct,
            Guid? productId = null, Guid? warehouseId = null, DateTimeOffset? lockedAt = null)
        {
            LastLockedAt = lockedAt;
            if (productId.HasValue && productId != product || warehouseId.HasValue && warehouseId != warehouse)
                return Task.FromResult<ProductionDemand[]>([]);

            ProductionDemand Row(DateOnly date, int qty)
            {
                var accepted = new DateTimeOffset(date.Year, date.Month, date.Day, 4, 0, 0, TimeSpan.Zero);
                var orders = Enumerable.Range(1, 3).Select(i => new ProductionSourceOrder(Guid.NewGuid(),
                    $"SO-{date:yyyyMM}-{i}", accepted.AddMinutes(i), "RTL", "Retailer at order time",
                    "Region A", i == 3 ? qty - 2 : 1)).ToArray();
                return new(date, product, "ABC", "Bánh", warehouse, "A", "Kho A", orders.Length, qty, orders);
            }
            if (start.AddMonths(24) == endExclusive && Cartons > 0)
                return Task.FromResult(Enumerable.Range(0, 24).Select(i => Row(start.AddMonths(i), Cartons)).ToArray());
            return Task.FromResult<ProductionDemand[]>(Cartons == 0 ? [] : start.AddMonths(1) == endExclusive
                ? [Row(start, Cartons)] : [Row(start, 10), Row(start.AddMonths(1), 29)]);
        }
    }
}
