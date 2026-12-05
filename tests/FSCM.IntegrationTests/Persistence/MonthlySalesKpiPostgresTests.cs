using FSCM.Application;
using FSCM.Application.Features.Orders;
using FSCM.Application.Features.Reports;
using FSCM.Domain.Authorization;
using FSCM.Domain.Entities;
using FSCM.Infrastructure;
using FSCM.IntegrationTests.Fixtures;
using FSCM.Persistence;
using FSCM.Persistence.DbContexts;
using FSCM.Persistence.Orders;
using FSCM.Persistence.Reports;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;

namespace FSCM.IntegrationTests.Persistence;

public sealed class MonthlySalesKpiPostgresTests
{
    [PostgresWorkflowFact]
    public async Task Retailer_handover_preserves_order_credit_and_approval_credit()
    {
        var target = new NpgsqlConnectionStringBuilder(Environment.GetEnvironmentVariable("FSCM_TEST_POSTGRES"));
        Assert.True(target.Host is "127.0.0.1" or "localhost");
        Assert.StartsWith("fscm_e2e_", target.Database);
        target.Database += "_monthlykpi";
        var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["ConnectionStrings:DefaultConnection"] = target.ConnectionString,
            ["TestFixtures:DefaultPassword"] = "Local-E2e-Only!2049",
            ["Jwt:Secret"] = new string('m', 64), ["Jwt:Issuer"] = "FSCM.API", ["Jwt:Audience"] = "FSCM.Clients"
        }).Build();
        var services = new ServiceCollection().AddLogging().AddSingleton<IConfiguration>(config);
        services.AddApplicationServices().AddPersistenceServices(config).AddInfrastructureServices(config);
        services.AddScoped<WorkflowDatabaseFixture>();
        await using var provider = services.BuildServiceProvider();
        await using var scope = provider.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        Assert.False(await db.Database.CanConnectAsync(), "Use a new disposable database name.");
        await scope.ServiceProvider.GetRequiredService<WorkflowDatabaseFixture>().SeedAsync();

        var ct = CancellationToken.None;
        var users = await db.UserAccountRecords.ToArrayAsync(ct);
        var a = users.Single(user => user.Email == "sales@fscm.local");
        var manager = users.Single(user => user.Email == "sales.manager@fscm.local");
        var retailer = await db.RetailerRecords.FirstAsync(x => x.UserAccountId != null && x.Status == "Active", ct);
        var assignment = await db.RetailerSalesAssignmentRecords.SingleAsync(x => x.RetailerId == retailer.Id && x.IsActive, ct);
        var month = new DateOnly(2030, 2, 1);
        var placedAt = new DateTimeOffset(2030, 1, 31, 16, 0, 0, TimeSpan.Zero);
        var completedAt = new DateTimeOffset(2030, 1, 31, 17, 15, 0, TimeSpan.Zero);
        var otherGroup = new SalesGroup
        {
            Id = Guid.NewGuid(), RegionId = retailer.RegionId, Code = "MONTHLY-OTHER",
            Name = "Other group", IsActive = true, CreatedAt = placedAt, UpdatedAt = placedAt
        };
        db.Add(otherGroup);
        var b = new UserAccount
        {
            Id = Guid.NewGuid(), Email = "b@monthly.test", FullName = "Sales B", Role = SystemRoles.Sales,
            IdentityProvider = "Local", IsActive = true, CreatedAt = placedAt, UpdatedAt = placedAt
        };
        db.Add(b);
        db.Add(new SalesGroupMember
        {
            Id = Guid.NewGuid(), SalesGroupId = assignment.SalesGroupId, UserAccountId = b.Id,
            IsActive = true, AssignedAt = placedAt
        });
        await db.SaveChangesAsync(ct);
        var monthly = new MonthlySalesKpiStore(db, TimeProvider.System);
        var orders = new OrderStore(db);

        await monthly.SetOwnerAsync(retailer.Id, new(a.Id, null), manager.Id, manager.Role, ct);
        await monthly.SetGoalAsync(month, new(a.Id, assignment.SalesGroupId, 2000m, 2), manager.Id, manager.Role, ct);
        var first = await orders.FindLinkedRetailerContextAsync(retailer.UserAccountId!.Value, retailer.Id, ct);
        Assert.Equal(a.Id, first!.ResponsibleSalesUserId);
        await monthly.SetOwnerAsync(retailer.Id, new(b.Id, a.Id), manager.Id, manager.Role, ct);
        Assert.Equal("Sales B", (await monthly.GetOwnerAsync(retailer.Id, manager.Id, manager.Role, ct)).SalesName);
        b.IsActive = false;
        await db.SaveChangesAsync(ct);
        var inactiveOwner = await monthly.GetOwnerAsync(retailer.Id, manager.Id, manager.Role, ct);
        Assert.Equal("Sales B", inactiveOwner.SalesName);
        Assert.DoesNotContain(inactiveOwner.Candidates, candidate => candidate.Id == b.Id);
        b.IsActive = true;
        await db.SaveChangesAsync(ct);
        var second = await orders.FindLinkedRetailerContextAsync(retailer.UserAccountId.Value, retailer.Id, ct);
        Assert.Equal(b.Id, second!.ResponsibleSalesUserId);

        void AddOrder(string code, Guid creator, Guid? snapshot, decimal amount, string status)
        {
            var order = new SalesOrder
            {
                Id = Guid.NewGuid(), OrderCode = code, RetailerId = retailer.Id,
                RetailerCodeSnapshot = retailer.Code, RetailerNameSnapshot = retailer.Name,
                SalesGroupId = code == "MONTHLY-AFTER" ? otherGroup.Id : assignment.SalesGroupId, CreatedByUserId = creator,
                ResponsibleSalesUserIdAtOrder = snapshot,
                ResponsibleSalesGroupIdAtOrder = snapshot.HasValue ? assignment.SalesGroupId : null,
                ClientOrderKey = Guid.NewGuid(),
                RequestHash = code, Source = "Online", Status = status, PaymentMethod = "Credit",
                DeliveryAddress = "Test", FinalAmount = amount, SubtotalAmount = amount,
                ServerReceivedAt = placedAt, CreatedAt = placedAt, UpdatedAt = completedAt, Version = 1
            };
            db.Add(order);
            db.Add(new OrderStatusHistory
            {
                Id = Guid.NewGuid(), SalesOrderId = order.Id, ToStatus = status, ChangedAt = completedAt
            });
        }
        AddOrder("MONTHLY-BEFORE", retailer.UserAccountId.Value, first.ResponsibleSalesUserId, 800, OrderStatuses.Completed);
        AddOrder("MONTHLY-AFTER", retailer.UserAccountId.Value, second.ResponsibleSalesUserId, 300, OrderStatuses.Completed);
        AddOrder("MONTHLY-ASSISTED", a.Id, null, 200, OrderStatuses.Completed);
        AddOrder("MONTHLY-PENDING", retailer.UserAccountId.Value, second.ResponsibleSalesUserId, 900, OrderStatuses.Delivered);
        AddOrder("MONTHLY-LEGACY", retailer.UserAccountId.Value, null, 500, OrderStatuses.Completed);
        db.AddRange(
            new AuditLog { Id = Guid.NewGuid(), EntityName = nameof(Retailer), EntityId = retailer.Id,
                Action = "RetailerDeclarationSaved", NewValues = """{"Status":"PendingApproval"}""", CreatedAt = completedAt },
            new AuditLog { Id = Guid.NewGuid(), EntityName = nameof(Retailer), EntityId = retailer.Id,
                Action = "RetailerDeclarationApproved", CreatedAt = completedAt },
            new AuditLog { Id = Guid.NewGuid(), EntityName = nameof(Retailer), EntityId = retailer.Id,
                Action = "RetailerDeclarationApproved", CreatedAt = completedAt.AddDays(1) });
        await db.SaveChangesAsync(ct);

        var results = await monthly.ListAsync(month, manager.Id, manager.Role, ct);
        var firstSales = Assert.Single(results, row => row.SalesUserId == a.Id && row.SalesGroupId == assignment.SalesGroupId);
        var secondSales = Assert.Single(results, row => row.SalesUserId == b.Id);
        Assert.Equal(1000m, firstSales.Revenue);
        Assert.Equal(0.5m, firstSales.RevenueAttainment);
        Assert.Equal(1, firstSales.ApprovedRetailers);
        Assert.Equal(1, firstSales.SubmittedRetailers);
        Assert.Equal(0.5m, firstSales.ReferralAttainment);
        var ranking = await new ReportStore(db).AggregateSalesRevenueAsync(month, month.AddMonths(1).AddDays(-1), [assignment.SalesGroupId], ct);
        Assert.Equal(firstSales.Revenue, Assert.Single(ranking, row => row.SalesUserId == a.Id).RecognizedRevenue);
        Assert.Equal(secondSales.Revenue, Assert.Single(ranking, row => row.SalesUserId == b.Id).RecognizedRevenue);
        var detail = await new ReportStore(db).ListRecognizedOrdersAsync(month, month.AddMonths(1).AddDays(-1), [assignment.SalesGroupId], b.Id, ct);
        var creditedOrder = Assert.Single(detail);
        Assert.Equal("MONTHLY-AFTER", creditedOrder.OrderCode);
        Assert.Equal(b.Id, creditedOrder.SalesUserId);
        Assert.Equal(assignment.SalesGroupId, creditedOrder.SalesGroupId);
        Assert.Equal(300m, creditedOrder.RecognizedRevenue);
        Assert.Equal(300m, secondSales.Revenue);
        Assert.Equal(0, secondSales.ApprovedRetailers);
        Assert.All(await monthly.ListAsync(month, b.Id, b.Role, ct), row => Assert.Equal(b.Id, row.SalesUserId));
        await Assert.ThrowsAsync<ReportOperationException>(() =>
            monthly.SetGoalAsync(month, new(b.Id, assignment.SalesGroupId, 1000, 1), b.Id, b.Role, ct));
    }
}
