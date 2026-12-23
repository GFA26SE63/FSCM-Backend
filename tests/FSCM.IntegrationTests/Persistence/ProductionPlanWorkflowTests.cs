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

    [PostgresWorkflowFact]
    public async Task Adjustments_preserve_editors_and_the_effective_publication_before_review()
    {
        await using var db = new AppDbContext(TestDatabase());
        Assert.False(await db.Database.CanConnectAsync());
        try
        {
            await db.Database.MigrateAsync();
            var clock = new TestClock();
            var service = new ProductionPlanService(db, new SampleHistory(), clock,
                settings: Microsoft.Extensions.Options.Options.Create(new ProductionPlanningOptions { Enabled = false }));
            var admin = new ProductionPlanner(Guid.NewGuid(), "Quản trị", SystemRoles.Admin);
            var first = new ProductionPlanner(Guid.NewGuid(), "An", SystemRoles.Operator);
            var second = new ProductionPlanner(Guid.NewGuid(), "Bình", SystemRoles.Operator);
            var jan = new DateOnly(2028, 1, 1);
            var feb = jan.AddMonths(1);
            var year = await service.GenerateAsync(new("year", jan), admin, default);
            Assert.Equal(year.Run.CreatedAt, year.Run.PublishedAt);
            Assert.Null(year.Run.ReviewedBy);
            Assert.All(year.Lines, line => Assert.Null(line.PublishedCartons));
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

            // A new monthly proposal compares with the effective annual publication,
            // while the approved annual revision still shows its original baseline.
            var monthly = await service.GenerateAsync(new("month", feb), second, default);
            var line = Assert.Single(monthly.Lines);
            Assert.Equal(41, line.PublishedCartons);
            Assert.Null(line.ModifiedBy);
            Assert.Null(line.ModifiedAt);
            await service.ReviewAsync(monthly.Run.Id, admin, null, default);
            var saved = await service.GetAsync(approved.Run.Id, default);
            Assert.Equal(29, saved.Lines.Single(l => l.Month == feb).PublishedCartons);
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
            var clock = new TestClock();
            var source = new SampleHistory();
            // Exercise legacy plans during a staged V2 rollout, including later revisions.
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
                    services.AddScoped(sp => new ProductionPlanService(sp.GetRequiredService<AppDbContext>(), source, clock, settings: legacy));
                });
            });
            using var admin = api.CreateClient();
            using var planner = api.CreateClient();
            using var factory = api.CreateClient();
            admin.DefaultRequestHeaders.Authorization = new("Bearer", identity.CreateToken(identity.Admin));
            planner.DefaultRequestHeaders.Authorization = new("Bearer", identity.CreateToken(op));
            var automatic = new { key = "jobs.production_planning", value = new { enabled = true, period = "year" } };
            Assert.Equal(HttpStatusCode.Forbidden, (await planner.PutAsJsonAsync("/api/v1/configurations/jobs.production_planning", automatic)).StatusCode);
            Assert.Equal(HttpStatusCode.Forbidden, (await planner.PutAsJsonAsync("/api/v1/configurations/batch", new { entries = new[] { automatic } })).StatusCode);
            Assert.Equal(HttpStatusCode.Unauthorized, (await factory.GetAsync(Path)).StatusCode);
            Assert.Equal(HttpStatusCode.Unauthorized, (await admin.GetAsync(Schedule)).StatusCode);
            factory.DefaultRequestHeaders.Add("X-Traceability-Key", secret);
            Assert.Equal(HttpStatusCode.Unauthorized, (await factory.GetAsync(Path)).StatusCode);

            async Task<Guid?> Scheduled(string period = "month")
            {
                await using var context = new AppDbContext(options);
                return await new ProductionPlanService(context, source, clock, settings: legacy).GenerateNextAsync(period, default);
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
            var month = new DateOnly(2028, 1, 1);
            var generated = await Task.WhenAll(Scheduled(), Scheduled());
            var first = Assert.Single(generated.OfType<Guid>());
            var initial = await planner.GetFromJsonAsync<ProductionPlanDetail>($"{Path}/{first}");
            Assert.Equal("Hệ thống", initial!.Run.CreatedBy);
            Assert.Equal(initial.Run.CreatedAt, initial.Run.PublishedAt);
            Assert.Null(initial.Run.ReviewedBy);
            Assert.Equal(31, await VisibleCartons());
            var baseline = (await factory.GetFromJsonAsync<FactoryScheduleFeed>(feed))!;
            Assert.Equal([month], baseline.Months);
            var firstSync = await Pull(cold);
            Assert.Equal(baseline.Lines, firstSync.Changed[month]);
            var known = new ScheduleCursor(firstSync.Publication, firstSync.Months);
            Assert.Equal(HttpStatusCode.NoContent, (await factory.PostAsJsonAsync(changes, known)).StatusCode);
            Assert.Equal(31, baseline.Lines.Select(x => x.ScheduleId).Distinct().Count());
            Assert.All(baseline.Lines, x => {
                Assert.NotEqual(x.ScheduleId, x.DistributionId);
                Assert.Equal(x.Date, x.PlannedDispatchDate);
                Assert.Equal(x.Date.AddDays(1), x.ReadyAtWarehouseDate);
            });
            var line = Assert.Single(initial.Lines);
            Assert.Equal(3, line.OrderCount);
            Assert.Equal(HttpStatusCode.NotFound,
                (await planner.GetAsync($"{Path}/{first}/analysis?productId={line.ProductId}")).StatusCode);
            string Orders(Guid planId, DateOnly? productionMonth = null, Guid? warehouseId = null) =>
                $"{Path}/{planId}/orders?productId={line.ProductId}&warehouseId={warehouseId ?? line.WarehouseId}" +
                (productionMonth.HasValue ? $"&month={productionMonth:yyyy-MM-dd}" : "");
            var original = (await planner.GetFromJsonAsync<ProductionOrderDetail>(Orders(first, month)))!;
            Assert.False(original.Reconstructed);
            Assert.Equal(line.OrderCount, original.Orders.Length);
            Assert.Equal(line.OrderedCartons, original.Orders.Sum(x => x.Cartons));
            Assert.Equal(original.Orders, (await admin.GetFromJsonAsync<ProductionOrderDetail>(Orders(first)))!.Orders);
            Assert.Equal(HttpStatusCode.Unauthorized, (await factory.GetAsync(Orders(first, month))).StatusCode);
            Assert.Equal(HttpStatusCode.NotFound, (await admin.GetAsync(Orders(first, month, Guid.NewGuid()))).StatusCode);
            Assert.DoesNotContain("Retailer at order time", await factory.GetStringAsync(feed));

            // A proposal inherits the original evidence even if the source orders have since changed.
            source.Cartons = 22;
            object Change(int qty) => new AdjustProductionPlan([new(month, line.ProductId, line.WarehouseId, qty)], "  Nhu cầu tăng  ");
            var proposal = await Run(planner, $"{Path}/{first}/adjust", Change(62));
            Assert.Equal(HttpStatusCode.NoContent, (await factory.PostAsJsonAsync(changes, known)).StatusCode);
            Assert.Equal(ProductionPlan.Pending, proposal.Run.Status);
            var proposedOrders = (await planner.GetFromJsonAsync<ProductionOrderDetail>(Orders(proposal.Run.Id, month)))!;
            Assert.False(proposedOrders.Reconstructed);
            Assert.Equal(original.Orders, proposedOrders.Orders);
            Assert.Equal("Nhu cầu tăng", proposal.Run.Reason);
            Assert.Equal(HttpStatusCode.Forbidden, (await planner.PostAsJsonAsync($"{Path}/{proposal.Run.Id}/approve", new { })).StatusCode);
            Assert.Null(await Scheduled());
            Assert.Equal(31, await VisibleCartons());
            Assert.Equal(HttpStatusCode.Conflict, (await admin.PostAsJsonAsync($"{Path}/{first}/adjust", Change(80))).StatusCode);
            var edited = await Run(planner, $"{Path}/{proposal.Run.Id}/adjust", Change(93));
            Assert.Equal(31, Assert.Single(edited.Lines).PreviousCartons);
            Assert.Equal(31, Assert.Single(edited.Lines).PublishedCartons);
            Assert.Equal(HttpStatusCode.Conflict, (await admin.PostAsJsonAsync($"{Path}/{proposal.Run.Id}/approve", new { })).StatusCode);
            var approved = await Run(admin, $"{Path}/{edited.Run.Id}/approve", new { });
            Assert.Equal(ProductionPlan.Published, approved.Run.Status);
            Assert.NotNull(approved.Run.ReviewedAt);
            Assert.Equal(93, await VisibleCartons());
            Assert.Equal(original.Orders, (await admin.GetFromJsonAsync<ProductionOrderDetail>(Orders(approved.Run.Id)))!.Orders);
            var updated = (await factory.GetFromJsonAsync<FactoryScheduleFeed>(feed))!;
            Assert.Equal(baseline.Lines.Select(x => (x.ScheduleId, x.DistributionId)),
                updated.Lines.Select(x => (x.ScheduleId, x.DistributionId)));
            Assert.Equal(31, (await planner.GetFromJsonAsync<ProductionPlanDetail>($"{Path}/{first}"))!.Run.PlannedCartons);
            var declined = await Run(planner, $"{Path}/{edited.Run.Id}/adjust", Change(124));
            var rejected = await Run(admin, $"{Path}/{declined.Run.Id}/reject", new { reason = "Không đủ công suất" });
            Assert.Equal(ProductionPlan.Rejected, rejected.Run.Status);
            Assert.Null(rejected.Run.PublishedAt);
            Assert.Equal(93, Assert.Single(rejected.Lines).PublishedCartons);
            Assert.Equal(93, await VisibleCartons());

            // Re-running an operator suggestion discards the manual change rather than publishing it.
            var waiting = await Run(planner, $"{Path}/{edited.Run.Id}/adjust", Change(124));
            source.Cartons = 20;
            var rerun = await Run(admin, Path, new GenerateProductionPlan("month", month));
            Assert.Equal(93, Assert.Single(rerun.Lines).PublishedCartons);
            Assert.Null(Assert.Single(rerun.Lines).ModifiedBy);
            Assert.Equal(20, await VisibleCartons());
            var newOrders = (await admin.GetFromJsonAsync<ProductionOrderDetail>(Orders(rerun.Run.Id)))!;
            Assert.Equal(20m, newOrders.Orders.Sum(x => x.Cartons));
            Assert.Equal(original.Orders, (await planner.GetFromJsonAsync<ProductionOrderDetail>(Orders(first)))!.Orders);
            Assert.Equal(ProductionPlan.Superseded,
                (await admin.GetFromJsonAsync<ProductionPlanDetail>($"{Path}/{waiting.Run.Id}"))!.Run.Status);
            var annual = await Run(admin, Path, new GenerateProductionPlan("year", month));
            var annualSync = await Pull(cold);
            Assert.Equal(12, annualSync.Months.Count);
            Assert.Equal(20, annualSync.Changed[month].Sum(x => x.CartonCount));
            // A remote cache may still contain a month no longer present in the source.
            var obsolete = month.AddMonths(-1);
            var retire = await Pull(new(null, new(annualSync.Months) { [obsolete] = new string('A', 64) }));
            Assert.Equal([obsolete], retire.Removed);
            Assert.Empty(retire.Changed);
            Assert.Equal(12, annual.Lines.Length);
            Assert.Equal(11, annual.Run.ActiveMonths.Length);
            Assert.DoesNotContain(month, annual.Run.ActiveMonths);
            Assert.Equal(20 + 29, await VisibleCartons());
            var fullYear = (await planner.GetFromJsonAsync<ProductionOrderDetail>(Orders(annual.Run.Id)))!;
            Assert.False(fullYear.Reconstructed);
            Assert.Equal(6, fullYear.Orders.Select(x => x.OrderId).Distinct().Count());
            Assert.Equal(39m, fullYear.Orders.Sum(x => x.Cartons));
            var february = (await admin.GetFromJsonAsync<ProductionOrderDetail>(Orders(annual.Run.Id, month.AddMonths(1))))!;
            Assert.Equal(3, february.Orders.Length);
            Assert.Equal(29m, february.Orders.Sum(x => x.Cartons));
            Assert.All(february.Orders, x => Assert.Equal(annual.Run.HistoryStart.AddMonths(1),
                DateOnly.FromDateTime(x.AcceptedAt.UtcDateTime)));
            var noOrders = (await admin.GetFromJsonAsync<ProductionOrderDetail>(Orders(annual.Run.Id, month.AddMonths(2))))!;
            Assert.Empty(noOrders.Orders);
            var zero = await Run(admin, $"{Path}/{rerun.Run.Id}/adjust", Change(0));
            Assert.Equal(0, zero.Run.PlannedCartons);
            var zeroDelta = await Pull(new(annualSync.Publication, annualSync.Months));
            Assert.Equal(month, Assert.Single(zeroDelta.Changed).Key);
            Assert.Empty(zeroDelta.Changed[month]);
            Assert.Empty(zeroDelta.Removed);
            Assert.Equal(12, zeroDelta.Months.Count);
            var emptyMonth = (await factory.GetFromJsonAsync<FactoryScheduleFeed>(feed))!;
            Assert.Equal(12, emptyMonth.Months.Length);
            Assert.Contains(month, emptyMonth.Months);
            Assert.DoesNotContain(emptyMonth.Lines, x => x.Date.Month == 1);
            Assert.Equal(29, await VisibleCartons());

            // A revision for a year in progress must never change a past or overridden month.
            clock.Now = new DateTimeOffset(2028, 1, 10, 0, 0, 0, TimeSpan.Zero);
            Assert.Null(await Scheduled());
            Assert.Equal(HttpStatusCode.Conflict, (await planner.PostAsJsonAsync($"{Path}/{annual.Run.Id}/adjust", Change(55))).StatusCode);
            var changeFeb = new AdjustProductionPlan([new(month.AddMonths(1), line.ProductId, line.WarehouseId, 58)], "Kỳ nghỉ");
            var pending = await Run(planner, $"{Path}/{annual.Run.Id}/adjust", changeFeb);
            Assert.Equal(29, await VisibleCartons());
            clock.Now = clock.Now.AddMonths(1);
            Assert.Equal(HttpStatusCode.Conflict, (await admin.PostAsJsonAsync($"{Path}/{pending.Run.Id}/approve", new { })).StatusCode);
            Assert.Equal(29, await VisibleCartons());
            var list = await planner.GetFromJsonAsync<ProductionPlanSummary[]>(Path);
            Assert.NotNull(list);
            Assert.Equal(2, list.Count(x => x.Status == ProductionPlan.Published));

            source.Cartons = 0;
            Assert.Null(await Scheduled("year"));
            Assert.Equal(HttpStatusCode.BadRequest,
                (await admin.PostAsJsonAsync(Path, new GenerateProductionPlan("year", month.AddYears(1)))).StatusCode);
            Assert.Equal(list.Length, await db.Set<ProductionPlan>().CountAsync());

            // Exercise the hosted job with the real migration's live, enabled monthly setting.
            source.Cartons = 55;
            clock.Now = clock.Now.AddYears(1);
            var due = new DateOnly(2029, 3, 1);
            identity.Admin.RoleDefinitionId = adminRoleId;
            db.Add(identity.Admin);
            await db.SaveChangesAsync();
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
                Assert.Equal(55, published.PlannedCartons);
                var daily = await db.Set<ProductionPlanLine>().Where(line => line.PlanId == published.Id)
                    .Select(line => line.DailyCartons).SingleAsync();
                Assert.Equal(0, daily[0]);
                Assert.Equal(55, daily.Sum());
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
            var clock = new TestClock();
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
            var calendar = new { entries = new[] { holiday } };
            Assert.Equal(HttpStatusCode.Forbidden, (await planner.PutAsJsonAsync("/api/v1/configurations/batch", calendar)).StatusCode);
            (await admin.PutAsJsonAsync("/api/v1/configurations/batch", calendar)).EnsureSuccessStatusCode();
            var month = await Run(planner, Path, new GenerateProductionPlan("month", jan));
            Assert.Equal(2, month.Run.AlgorithmVersion);
            Assert.Equal(new DateOnly(2027, 11, 30), month.Run.ForecastAsOf);
            Assert.Equal(ProductionPlan.Pending, month.Run.Status);
            Assert.Empty((await factory.GetFromJsonAsync<FactoryScheduleItem[]>(Schedule))!);
            Assert.Equal(HttpStatusCode.Unauthorized, (await factory.GetAsync(Analysis(month.Run.Id))).StatusCode);
            var analysis = (await planner.GetFromJsonAsync<ProductionSkuAnalysis>(Analysis(month.Run.Id)))!;
            Assert.Equal(24, analysis.History.Length);
            Assert.Equal(72, analysis.History.Sum(x => x.Orders!.Length));
            var item = Assert.Single(analysis.Lines);
            Assert.False(item.CoveredByMonthlyPlan);
            Assert.Equal(new DateOnly(2027, 12, 12), item.StockAsOf);
            Assert.Equal(31m, item.Forecast.Forecast);
            Assert.Equal(3, item.Supply.SafetyCartons);
            Assert.Equal(34, item.SuggestedCartons);
            Assert.Equal(34, Assert.Single(item.Schedule.Lines).DailyCartons.Sum());
            Assert.Equal(0, Assert.Single(item.Schedule.Lines).DailyCartons[0]);
            (await admin.PutAsJsonAsync("/api/v1/configurations/production.holidays",
                new { value = new[] { jan, jan.AddDays(1) } })).EnsureSuccessStatusCode();
            Assert.False(month.Run.Blocked);

            object Change(DateOnly date, int qty) =>
                new AdjustProductionPlan([new(date, source.ProductId, item.WarehouseId, qty)], "Theo kế hoạch bán hàng");
            source.Cartons = 45;
            var excess = await Run(planner, $"{Path}/{month.Run.Id}/adjust", Change(jan, 150));
            Assert.True(excess.Run.Blocked);
            Assert.Equal(HttpStatusCode.Conflict, (await admin.PostAsJsonAsync($"{Path}/{excess.Run.Id}/approve", new { })).StatusCode);
            var revised = await Run(planner, $"{Path}/{excess.Run.Id}/adjust", Change(jan, 40));
            var frozen = (await admin.GetFromJsonAsync<ProductionSkuAnalysis>(Analysis(revised.Run.Id)))!;
            Assert.Equal(analysis.History.SelectMany(x => x.Orders!), frozen.History.SelectMany(x => x.Orders!));
            Assert.Equal(34, Assert.Single(frozen.Lines).SuggestedCartons);
            Assert.Equal(9m, Assert.Single(frozen.Lines).Supply.ClosingStock);
            Assert.False(revised.Run.Blocked);
            await Run(admin, $"{Path}/{revised.Run.Id}/approve", new { });
            var schedule = (await factory.GetFromJsonAsync<FactoryScheduleItem[]>(Schedule))!;
            Assert.Equal(40, schedule.Sum(x => x.CartonCount));
            Assert.DoesNotContain(schedule, entry => entry.Date == jan);
            Assert.DoesNotContain(schedule, entry => entry.Date == jan.AddDays(1));
            Assert.All(schedule, x => Assert.Equal(x.Date.AddDays(2), x.ReadyAtWarehouseDate));
            Assert.DoesNotContain("Retailer at order time", await factory.GetStringAsync(Schedule));

            source.Cartons = 31;
            var year = await Run(planner, Path, new GenerateProductionPlan("year", jan));
            Assert.Equal(40, year.Lines.Single(x => x.Month == jan).PlannedCartons);
            var annual = (await planner.GetFromJsonAsync<ProductionSkuAnalysis>(Analysis(year.Run.Id)))!;
            Assert.Equal(24, annual.History.Length);
            Assert.Equal(12, annual.Lines.Length);
            Assert.True(annual.Lines.Single(x => x.Month == jan).CoveredByMonthlyPlan);
            Assert.Equal(feb, annual.Lines.Single(x => x.Month == feb).StockAsOf);
            Assert.Equal(9m, annual.Lines.Single(x => x.Month == feb).Supply.OpeningStock);
            Assert.Equal(26, annual.Lines.Single(x => x.Month == feb).SuggestedCartons);
            var edit = await Run(planner, $"{Path}/{year.Run.Id}/adjust", Change(feb, 36));
            var manual = edit.Lines.Single(x => x.Month == feb);
            Assert.False(manual.Recalculated);
            Assert.Equal(26, manual.PreviousCartons);
            Assert.Null(manual.PublishedCartons);
            Assert.Equal(edit.Run.CreatedBy, manual.ModifiedBy);
            Assert.Equal(edit.Run.CreatedAt, manual.ModifiedAt);
            var calculated = edit.Lines.Single(x => x.Month == feb.AddMonths(1));
            Assert.Equal(20, calculated.PlannedCartons);
            Assert.True(calculated.Recalculated);
            Assert.Equal(edit.Run.CreatedBy, calculated.ModifiedBy);
            Assert.Equal(edit.Run.CreatedAt, calculated.ModifiedAt);
            Assert.Equal(40, edit.Lines.Single(x => x.Month == jan).PublishedCartons);
            Assert.Null(edit.Lines.Single(x => x.Month == jan).ModifiedAt);
            clock.Now = clock.Now.AddMinutes(5);
            var secondEdit = await Run(planner, $"{Path}/{edit.Run.Id}/adjust", Change(feb, 37));
            Assert.Equal(clock.Now, secondEdit.Lines.Single(x => x.Month == feb).ModifiedAt);
            Assert.Equal(26, secondEdit.Lines.Single(x => x.Month == feb).PreviousCartons);
            Assert.Equal(clock.Now, secondEdit.Lines.Single(x => x.Month == feb.AddMonths(1)).ModifiedAt);
            Assert.Equal(19, secondEdit.Lines.Single(x => x.Month == feb.AddMonths(1)).PlannedCartons);
            var approved = await Run(admin, $"{Path}/{secondEdit.Run.Id}/approve", new { });
            Assert.Equal(11, approved.Run.ActiveMonths.Length);
            var feed = (await factory.GetFromJsonAsync<FactoryScheduleItem[]>(Schedule))!;
            Assert.Equal(40, feed.Where(x => x.Date.Month == 1).Sum(x => x.CartonCount));
            Assert.Equal(approved.Run.PlannedCartons, feed.Sum(x => x.CartonCount));

            var waiting = await Run(planner, Path, new GenerateProductionPlan("year", jan));
            var newer = await Run(planner, $"{Path}/{revised.Run.Id}/adjust", Change(jan, 39));
            await Run(admin, $"{Path}/{newer.Run.Id}/approve", new { });
            Assert.Equal(HttpStatusCode.Conflict, (await admin.PostAsJsonAsync($"{Path}/{waiting.Run.Id}/approve", new { })).StatusCode);

            var day = new DateOnly(2027, 12, 20);
            Assert.Equal(HttpStatusCode.BadRequest, (await planner.PostAsJsonAsync(Path,
                new { period = "range", startDate = day })).StatusCode);
            Assert.Equal(HttpStatusCode.BadRequest, (await planner.PostAsJsonAsync(Path,
                new { period = "range", startDate = day, endDate = day.AddDays(-1) })).StatusCode);
            var single = await Run(planner, Path,
                new { period = "range", startDate = day, endDate = day, historyStart = "2027-10-01" });
            Assert.Equal(day, single.Run.EndDate);
            Assert.Equal(new DateOnly(2027, 10, 1), single.Run.HistoryStart);
            var oneDay = Assert.Single(single.Lines);
            Assert.Equal(4, oneDay.PlannedCartons);
            Assert.Equal(oneDay.PlannedCartons, oneDay.DailyCartons[day.Day - 1]);
        }
        finally { await db.Database.EnsureDeletedAsync(); }
    }

    [PostgresWorkflowFact]
    public async Task V2_range_starting_tomorrow_prorates_each_month_and_recalculates_across_the_year_boundary()
    {
        await using var db = new AppDbContext(TestDatabase());
        Assert.False(await db.Database.CanConnectAsync());
        try
        {
            await db.Database.MigrateAsync();
            var clock = new TestClock();
            var source = new SampleHistory();
            using var http = new HttpClient(new StandardsHandler(source)) { BaseAddress = new Uri("http://factory.test/") };
            var service = new ProductionPlanService(db, source, clock, new FactoryHttpGateway(http),
                Microsoft.Extensions.Options.Options.Create(new ProductionPlanningOptions { DailyLineCapacity = new() { ["A"] = 5 } }));
            var planner = new ProductionPlanner(Guid.NewGuid(), "An", SystemRoles.Operator);
            var admin = new ProductionPlanner(Guid.NewGuid(), "Quản trị", SystemRoles.Admin);
            var dec = new DateOnly(2027, 12, 1);
            var jan = dec.AddMonths(1);
            var start = dec.AddDays(12);
            var end = jan.AddDays(5);
            var request = new GenerateProductionPlan("range", start, EndDate: end);
            var draft = await service.GenerateAsync(request, planner, default);
            Assert.Equal(start, draft.Run.StartDate);
            Assert.Equal(end, draft.Run.EndDate);
            Assert.Equal(dec.AddMonths(-2), draft.Run.HistoryStart);
            Assert.Equal(dec.AddDays(-1), draft.Run.HistoryEnd);
            Assert.Equal(new[] { dec, jan }, draft.Lines.Select(x => x.Month));
            Assert.Equal(new[] { 19, 6 }, draft.Lines.Select(x => x.SuggestedCartons));
            Assert.All(draft.Lines, line => Assert.Equal(31m, line.OrderedCartons));
            Assert.All(draft.Lines[0].DailyCartons.Take(12), n => Assert.Equal(0, n));
            Assert.All(draft.Lines[1].DailyCartons.Skip(6), n => Assert.Equal(0, n));
            Assert.Empty((await service.ActiveScheduleAsync(default)).Lines);

            var pair = draft.Lines[0];
            var edit = await service.AdjustAsync(draft.Run.Id,
                new([new(dec, pair.ProductId, pair.WarehouseId, 21)], "Bổ sung hai thùng"), planner, default);
            Assert.Equal(new[] { 21, 4 }, edit.Lines.Select(x => x.PlannedCartons));
            var analysis = await service.AnalysisAsync(edit.Run.Id, pair.ProductId, default);
            Assert.Equal(2m, analysis.Lines[1].Supply.OpeningStock);
            Assert.Equal(24, analysis.History.Length);
            var approved = await service.ReviewAsync(edit.Run.Id, admin, null, default);
            Assert.Equal(new[] { dec, jan }, approved.Run.ActiveMonths);
            var feed = await service.ActiveScheduleAsync(default);
            Assert.Equal(approved.Run.ActiveMonths, feed.Months);
            Assert.NotNull(feed.PartialMonths);
            Assert.Equal(Enumerable.Range(0, 19).Select(start.AddDays), feed.PartialMonths[dec]);
            Assert.Equal(Enumerable.Range(0, 6).Select(jan.AddDays), feed.PartialMonths[jan]);
            var delta = await service.ScheduleChangesAsync(new(null, []), default);
            Assert.NotNull(delta?.PartialMonths);
            Assert.Equal(feed.PartialMonths[jan], delta.PartialMonths[jan]);
            Assert.Equal(approved.Run.PlannedCartons, feed.Lines.Sum(x => x.CartonCount));
            Assert.All(feed.Lines, row => Assert.InRange(row.Date, start, end));
            Assert.Equal(feed.Lines, await service.ScheduleAsync(start, end, default));

            clock.Now = clock.Now.AddMinutes(5);
            var rerun = await service.GenerateAsync(request, planner, default);
            Assert.Equal(approved.Run.Revision + 1, rerun.Run.Revision);
            Assert.Equal(new[] { 19, 6 }, rerun.Lines.Select(x => x.PlannedCartons));
            Assert.Equal(new int?[] { 21, 4 }, rerun.Lines.Select(x => x.PublishedCartons));
            Assert.Equal(feed.Lines, (await service.ActiveScheduleAsync(default)).Lines);
            clock.Now = clock.Now.AddDays(1);
            var stale = await Assert.ThrowsAsync<InventoryOperationException>(() =>
                service.ReviewAsync(rerun.Run.Id, admin, null, default));
            Assert.Equal("conflict", stale.Code);
        }
        finally { await db.Database.EnsureDeletedAsync(); }
    }

    [PostgresWorkflowFact]
    public async Task Ranges_override_only_selected_days_and_the_effective_total_feeds_the_next_month()
    {
        await using var db = new AppDbContext(TestDatabase());
        Assert.False(await db.Database.CanConnectAsync());
        try
        {
            await db.Database.MigrateAsync();
            var clock = new TestClock();
            var source = new SampleHistory();
            var legacy = new ProductionPlanService(db, source, clock,
                settings: Microsoft.Extensions.Options.Options.Create(new ProductionPlanningOptions { Enabled = false }));
            var planner = new ProductionPlanner(Guid.NewGuid(), "An", SystemRoles.Operator);
            var admin = new ProductionPlanner(Guid.NewGuid(), "Quản trị", SystemRoles.Admin);
            var jan = new DateOnly(2028, 1, 1);
            var start = jan.AddDays(9);
            var end = start.AddDays(9);
            var month = await legacy.GenerateAsync(new("month", jan), admin, default);
            var baseline = await legacy.ActiveScheduleAsync(default);
            Assert.Equal(31, baseline.Lines.Length);

            clock.Now = clock.Now.AddMinutes(1);
            source.Cartons = 62;
            var range = await legacy.GenerateAsync(new("range", start, EndDate: end), admin, default);
            var line = Assert.Single(range.Lines);
            Assert.Equal(10, line.PublishedCartons);
            Assert.Equal(20, line.PlannedCartons);
            var merged = await legacy.ActiveScheduleAsync(default);
            Assert.Equal(31, merged.Lines.Length);
            Assert.Equal(41, merged.Lines.Sum(x => x.CartonCount));
            var savedMonth = await legacy.GetAsync(month.Run.Id, default);
            Assert.Equal(31, savedMonth.Run.PlannedCartons);
            Assert.Equal(41L, savedMonth.Run.EffectiveCartons);
            Assert.Equal(baseline.Lines.Select(x => x.ScheduleId), merged.Lines.Select(x => x.ScheduleId));
            Assert.All(merged.Lines, row =>
                Assert.Equal(row.Date >= start && row.Date <= end ? 2 : 1, row.CartonCount));

            // The February forecast must see 41 effective cartons in January, including the override once.
            source.Cartons = 31;
            var v2 = new ProductionPlanService(db, source, clock);
            var feb = await v2.GenerateAsync(new("month", jan.AddMonths(1)), planner, default);
            Assert.Equal(21, Assert.Single(feb.Lines).SuggestedCartons);
            var year = await v2.GenerateAsync(new("year", jan), planner, default);
            Assert.Equal(21, year.Lines.Single(x => x.Month == jan.AddMonths(1)).SuggestedCartons);

            // A different end date creates a new period. Publishing zero withdraws only that day.
            clock.Now = clock.Now.AddMinutes(1);
            var single = await legacy.GenerateAsync(new("range", start, EndDate: start), planner, default);
            Assert.Equal(1, single.Run.Revision);
            Assert.Equal(2, Assert.Single(single.Lines).PublishedCartons);
            var zero = await legacy.AdjustAsync(single.Run.Id,
                new([new(jan, line.ProductId, line.WarehouseId, 0)], "Nghỉ sản xuất"), planner, default);
            var snapshot = await legacy.ScheduleChangesAsync(new(null, []), default);
            Assert.NotNull(snapshot);
            await legacy.ReviewAsync(zero.Run.Id, admin, null, default);
            var delta = await legacy.ScheduleChangesAsync(new(snapshot.Publication, snapshot.Months), default);
            Assert.NotNull(delta);
            Assert.Equal(merged.Lines.Where(x => x.Date != start), delta.Changed[jan]);
            Assert.False(delta.PartialMonths?.ContainsKey(jan) == true);
            Assert.Equal(start, Assert.Single((await legacy.GetAsync(range.Run.Id, default)).Run.OverriddenDates!));
            Assert.Empty(await legacy.ScheduleAsync(start, start, default));
            var stale = await Assert.ThrowsAsync<InventoryOperationException>(() =>
                v2.ReviewAsync(feb.Run.Id, admin, null, default));
            Assert.Equal("conflict", stale.Code);
            var staleYear = await Assert.ThrowsAsync<InventoryOperationException>(() =>
                v2.ReviewAsync(year.Run.Id, admin, null, default));
            Assert.Equal("conflict", staleYear.Code);

            // With no monthly publication the annual calendar supplies only the uncovered dates.
            clock.Now = clock.Now.AddYears(1);
            var nextJan = jan.AddYears(1);
            source.Cartons = 62;
            await legacy.GenerateAsync(new("range", start.AddYears(1), EndDate: end.AddYears(1)), admin, default);
            source.Cartons = 31;
            var nextYear = await v2.GenerateAsync(new("year", nextJan), planner, default);
            var daily = nextYear.Lines.Single(x => x.Month == nextJan).DailyCartons;
            var effective = daily.Take(9).Sum() + 20 + daily.Skip(19).Sum();
            Assert.Equal(62 - effective, nextYear.Lines.Single(x => x.Month == nextJan.AddMonths(1)).SuggestedCartons);
            await v2.ReviewAsync(nextYear.Run.Id, admin, null, default);
            var january = await v2.ScheduleAsync(nextJan, nextJan.AddDays(30), default);
            Assert.Equal(effective, january.Sum(x => x.CartonCount));
        }
        finally { await db.Database.EnsureDeletedAsync(); }
    }

    [PostgresWorkflowFact]
    public async Task A_prior_dispatch_in_the_same_month_keeps_its_ready_date_and_invalidates_stale_proposals()
    {
        await using var db = new AppDbContext(TestDatabase());
        Assert.False(await db.Database.CanConnectAsync());
        try
        {
            await db.Database.MigrateAsync();
            var clock = new TestClock();
            var source = new SampleHistory();
            var admin = new ProductionPlanner(Guid.NewGuid(), "Quản trị", SystemRoles.Admin);
            var planner = new ProductionPlanner(Guid.NewGuid(), "An", SystemRoles.Operator);
            var legacy = new ProductionPlanService(db, source, clock,
                settings: Microsoft.Extensions.Options.Options.Create(new ProductionPlanningOptions { Enabled = false }));
            var day = new DateOnly(2027, 12, 13);
            var first = await legacy.GenerateAsync(new("range", day, EndDate: day), admin, default);
            var pair = Assert.Single(first.Lines);
            AdjustProductionPlan Change(int n) => new([new(pair.Month, pair.ProductId, pair.WarehouseId, n)], "Đổi số thùng");
            var supply = await legacy.AdjustAsync(first.Run.Id, Change(4), admin, default);

            // The four cartons arrive on the 14th even if new shipments take two days.
            var v2 = new ProductionPlanService(db, source, clock,
                settings: Microsoft.Extensions.Options.Options.Create(new ProductionPlanningOptions { TransitDays = 2 }));
            var request = new GenerateProductionPlan("range", day.AddDays(1), EndDate: day.AddDays(3));
            var next = await v2.GenerateAsync(request, planner, default);
            Assert.Equal(0, Assert.Single(next.Lines).SuggestedCartons);
            var analysis = await v2.AnalysisAsync(next.Run.Id, pair.ProductId, default);
            var ledger = Assert.Single(analysis.Lines).Supply;
            Assert.Equal(3m, ledger.Forecast);
            Assert.Equal(4m, ledger.InboundCartons);
            Assert.Equal(1m, ledger.ClosingStock);

            await legacy.AdjustAsync(supply.Run.Id, Change(1), admin, default);
            var stale = await Assert.ThrowsAsync<InventoryOperationException>(() =>
                v2.ReviewAsync(next.Run.Id, admin, null, default));
            Assert.Equal("conflict", stale.Code);
            var rerun = await v2.GenerateAsync(request, planner, default);
            Assert.Equal(2, Assert.Single(rerun.Lines).SuggestedCartons);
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

        public Task<ProductionDemand[]> ReadAsync(DateOnly start, DateOnly endExclusive, CancellationToken ct,
            Guid? productId = null, Guid? warehouseId = null)
        {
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
