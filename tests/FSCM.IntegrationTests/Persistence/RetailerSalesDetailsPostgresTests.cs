using FSCM.Application;
using System.Text.Json;
using FSCM.Application.Features.Identity;
using FSCM.Application.Features.Retailers;
using FSCM.Domain.Entities;
using FSCM.Infrastructure;
using FSCM.IntegrationTests.Fixtures;
using FSCM.Persistence;
using FSCM.Persistence.DbContexts;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;

namespace FSCM.IntegrationTests.Persistence;

public sealed class RetailerSalesDetailsPostgresTests
{
    [PostgresWorkflowFact]
    public async Task Approval_persists_declaring_sales_and_names_in_detail_list_and_history()
    {
        var target = new NpgsqlConnectionStringBuilder(Environment.GetEnvironmentVariable("FSCM_TEST_POSTGRES"));
        Assert.True(target.Host is "127.0.0.1" or "localhost");
        Assert.StartsWith("fscm_e2e_", target.Database);
        target.Database += "_approval_" + Guid.NewGuid().ToString("N")[..8];
        var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["ConnectionStrings:DefaultConnection"] = target.ConnectionString,
            ["TestFixtures:DefaultPassword"] = "Local-E2e-Only!2049",
            ["Jwt:Secret"] = new string('r', 64), ["Jwt:Issuer"] = "FSCM.API", ["Jwt:Audience"] = "FSCM.Clients"
        }).Build();
        var services = new ServiceCollection().AddLogging().AddSingleton<IConfiguration>(config);
        services.AddApplicationServices().AddPersistenceServices(config).AddInfrastructureServices(config);
        services.AddScoped<WorkflowDatabaseFixture>();
        services.AddSingleton<ITransactionalEmailSender, TestEmailSender>();
        await using var provider = services.BuildServiceProvider();
        await using var scope = provider.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        Assert.False(await db.Database.CanConnectAsync());
        await scope.ServiceProvider.GetRequiredService<WorkflowDatabaseFixture>().SeedAsync();
        Assert.False(db.Database.HasPendingModelChanges());
        var sales = await db.UserAccountRecords.SingleAsync(u => u.Email == "sales@fscm.local");
        sales.FullName = "Nguyễn Hải Nam";
        await db.SaveChangesAsync();
        var admin = await db.UserAccountRecords.SingleAsync(u => u.Email == "admin@fscm.local");
        var member = await db.SalesGroupMemberRecords.FirstAsync(m => m.UserAccountId == sales.Id && m.IsActive);
        var group = await db.SalesGroupRecords.SingleAsync(g => g.Id == member.SalesGroupId);
        var manager = await db.UserAccountRecords.SingleAsync(u => u.Email == "sales.manager@fscm.local");
        manager.FullName = "Nguyễn Minh Quân";
        group.Name = "Nhóm sales Thủ Đức";
        var region = await db.RegionRecords.SingleAsync(r => r.Id == group.RegionId);
        region.Name = "Thành phố Hồ Chí Minh";
        await db.SaveChangesAsync();
        var category = await db.ProductCategoryRecords.FirstAsync(c => c.IsActive);
        var service = scope.ServiceProvider.GetRequiredService<RetailerService>();
        var declaration = await service.DeclareAsync(sales.Id, group.RegionId, group.Id,
            "Cửa hàng kiểm tra sales", "Chủ cửa hàng", "0999999901", "retailer-sales@example.test",
            "Thành phố Hồ Chí Minh", "ConvenienceStore", 30_000_000, 20, 60, 4, 7, null,
            null, null, null, [new RetailerMlorData(category.Id, null, 0.35m, null)], true, default);
        var approved = await service.ReviewAsync(declaration.Id, admin.Id, true, 14, "Hợp lệ", default);
        Assert.Equal("Nguyễn Hải Nam", Assert.Single(approved.SalesHistory!).SalesName);
        db.ChangeTracker.Clear();

        var detail = await service.GetAsync(declaration.Id, admin.Id, admin.Role, default);
        Assert.Equal("Nguyễn Hải Nam", detail.DeclaredByName);
        Assert.Equal("Nguyễn Hải Nam", detail.ResponsibleSalesName);
        var owner = Assert.Single(detail.SalesHistory!);
        Assert.Equal(sales.Id, owner.SalesUserId);
        Assert.Equal("Nguyễn Hải Nam", owner.SalesName);
        Assert.True(owner.IsActive);
        Assert.Equal("HCM-A", owner.SalesGroupCode);
        Assert.Equal("Nhóm sales Thủ Đức", owner.SalesGroupName);
        Assert.Equal("Nguyễn Minh Quân", owner.SalesManagerName);
        Assert.Equal("HCM", owner.RegionCode);
        Assert.Equal("Thành phố Hồ Chí Minh", owner.RegionName);
        var page = await service.SearchAsync(admin.Id, admin.Role, "Active", null, null, 1, 20, default);
        Assert.Equal("Nguyễn Hải Nam", Assert.Single(page.Items, r => r.Id == declaration.Id).ResponsibleSalesName);

        var otherGroup = await db.SalesGroupRecords.FirstAsync(g => g.RegionId != group.RegionId && g.IsActive);
        otherGroup.Name = "Nhóm sales Bình Dương";
        var formerSales = new UserAccount
        {
            Id = Guid.NewGuid(), Email = "former-sales@example.test", FullName = "Phạm Anh Tuấn",
            Role = "Sales", IdentityProvider = "Local", IsActive = true
        };
        var regionalManager = new UserAccount
        {
            Id = Guid.NewGuid(), Email = "regional-manager@example.test", FullName = "Trần Minh Anh",
            Role = "SalesManager", IdentityProvider = "Local", IsActive = true
        };
        var formerMembership = new SalesGroupMember
        {
            Id = Guid.NewGuid(), UserAccountId = formerSales.Id, SalesGroupId = otherGroup.Id,
            IsActive = true, AssignedAt = DateTimeOffset.UtcNow
        };
        db.AddRange(formerSales, regionalManager, formerMembership,
            new UserRegionAssignment
            {
                Id = Guid.NewGuid(), UserAccountId = regionalManager.Id, RegionId = otherGroup.RegionId,
                IsActive = true, AssignedAt = DateTimeOffset.UtcNow
            },
            new AuditLog
            {
                Id = Guid.NewGuid(), EntityName = nameof(Retailer), EntityId = declaration.Id,
                UserAccountId = admin.Id, Action = "RetailerSalesOwnerChanged", CreatedAt = DateTimeOffset.UtcNow,
                OldValues = JsonSerializer.Serialize(new { salesUserId = formerSales.Id }),
                NewValues = JsonSerializer.Serialize(new { salesUserId = sales.Id })
            });
        await db.SaveChangesAsync();
        var store = scope.ServiceProvider.GetRequiredService<IRetailerStore>();
        var former = Assert.Single(await store.ListSalesHistoryAsync(declaration.Id, default), s => s.SalesUserId == formerSales.Id);
        Assert.False(former.IsActive);
        Assert.Equal("Nhóm sales Bình Dương", former.SalesGroupName);
        Assert.Equal("BD", former.RegionCode);
        Assert.Equal("Trần Minh Anh", former.SalesManagerName);

        regionalManager.IsActive = false;
        await db.SaveChangesAsync();
        former = Assert.Single(await store.ListSalesHistoryAsync(declaration.Id, default), s => s.SalesUserId == formerSales.Id);
        Assert.Null(former.SalesManagerName);
        formerMembership.IsActive = false;
        await db.SaveChangesAsync();
        former = Assert.Single(await store.ListSalesHistoryAsync(declaration.Id, default), s => s.SalesUserId == formerSales.Id);
        Assert.Null(former.SalesGroupCode);
        Assert.Null(former.RegionCode);
        Assert.Null(former.SalesManagerName);
    }

    private sealed class TestEmailSender : ITransactionalEmailSender
    {
        public Task SendPasswordResetAsync(string email, string name, string url, int expiresInMinutes, CancellationToken ct) => Task.CompletedTask;
        public Task SendRetailerActivationOtpAsync(string email, string name, string otp, CancellationToken ct) => Task.CompletedTask;
        public Task SendRetailerAccountCreatedAsync(RetailerAccountCreatedEmail email, CancellationToken ct) => Task.CompletedTask;
    }

}
