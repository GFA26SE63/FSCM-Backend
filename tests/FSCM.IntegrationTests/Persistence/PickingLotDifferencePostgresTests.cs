using FSCM.Application.Features.DeliveryWaves;
using Microsoft.Extensions.DependencyInjection.Extensions;
using FSCM.Application;
using FSCM.Application.Features.Orders;
using FSCM.Application.Features.Payments;
using FSCM.Application.Features.Picking;
using FSCM.Application.Features.Quotes;
using FSCM.Domain.Authorization;
using FSCM.Domain.Entities;
using FSCM.Infrastructure;
using FSCM.IntegrationTests.Fixtures;
using FSCM.Persistence;
using FSCM.Persistence.DbContexts;
using FSCM.Persistence.WarehouseWork;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;

namespace FSCM.IntegrationTests.Persistence;

public sealed class PickingLotDifferencePostgresTests
{
    [PostgresWorkflowFact]
    public async Task Higher_priced_prepaid_replacement_requires_approval_and_reports_the_difference_once()
    {
        var connection = new NpgsqlConnectionStringBuilder(Environment.GetEnvironmentVariable("FSCM_TEST_POSTGRES"));
        Assert.Contains(connection.Host, new[] { "127.0.0.1", "localhost" });
        Assert.Matches("^fscm_e2e_[a-z0-9_]+$", connection.Database!);
        connection.Database += $"_swap_{Guid.NewGuid():N}"[..14];
        var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["ConnectionStrings:DefaultConnection"] = connection.ConnectionString,
            ["TestFixtures:DefaultPassword"] = "Local-E2e-Only!2049",
            ["Jwt:Secret"] = new string('r', 64), ["Jwt:Issuer"] = "FSCM.API", ["Jwt:Audience"] = "FSCM.Clients"
        }).Build();
        var services = new ServiceCollection().AddLogging().AddSingleton<IConfiguration>(config);
        services.AddApplicationServices().AddPersistenceServices(config).AddInfrastructureServices(config);
        // This fixture verifies persisted legacy single-delivery execution; demand orchestration has its own PostgreSQL suite.
        services.RemoveAll<IDeliveryPlanCapture>();
        services.AddScoped<WorkflowDatabaseFixture>();
        await using var provider = services.BuildServiceProvider();
        await using var scope = provider.CreateAsyncScope();
        var sp = scope.ServiceProvider;
        await sp.GetRequiredService<WorkflowDatabaseFixture>().SeedAsync();
        var db = sp.GetRequiredService<AppDbContext>();
        var users = await db.UserAccountRecords.ToDictionaryAsync(row => row.Email, row => row.Id);
        var sales = users["sales@fscm.local"];
        var admin = users["admin@fscm.local"];
        var dispatcher = users["operator@fscm.local"];
        var retailer = await db.RetailerRecords.SingleAsync(row => row.Code == "10004127");
        var retailerActor = users["retailer@fscm.local"];
        var product = await db.ProductRecords.SingleAsync(row => row.Sku == "SKU001");
        var today = DateOnly.FromDateTime(DateTimeOffset.UtcNow.ToOffset(TimeSpan.FromHours(7)).DateTime);
        foreach (var batch in await db.BatchRecords.Where(row => row.ProductId == product.Id).ToArrayAsync())
        {
            batch.ProductionDate = today;
            batch.ExpirationDate = today.AddDays(7);
        }
        await db.SaveChangesAsync();
        var order = await sp.GetRequiredService<OrderService>().CreateAsync(
            new(Guid.NewGuid(), retailer.Id, OrderPaymentMethods.Prepaid, null, null, "Test đổi lô", [new(product.Id, 1)]),
            sales, default);
        var quotes = sp.GetRequiredService<QuoteService>();
        var quote = Assert.Single(await quotes.ListForOrderAsync(order.Id, retailerActor, SystemRoles.Retailer, default));
        await quotes.AcceptAsync(quote.Id, quote.Version, OrderPaymentMethods.Prepaid, retailerActor, SystemRoles.Retailer, default);
        db.ChangeTracker.Clear();
        var payment = await db.PaymentRecords.SingleAsync(row => row.SalesOrderId == order.Id);
        payment.Status = PaymentStatuses.Paid;
        payment.ConfirmedAmount = payment.AdjustedAmount;
        var confirmedAmount = payment.ConfirmedAmount;
        var orderLine = await db.SalesOrderLineRecords.SingleAsync(row => row.SalesOrderId == order.Id);
        var allocation = await db.AllocationRecords.SingleAsync(row => row.SalesOrderLineId == orderLine.Id);
        allocation.PostPromotionUnitPrice = 90_000;
        allocation.UnitPrice = 90_000;
        allocation.GrossAmount = 90_000;
        allocation.DiscountAmount = 10_000;
        allocation.NetAmount = 80_000;
        var original = await db.BatchRecords.SingleAsync(row => row.Id == allocation.BatchId);
        var replacement = (Batch)db.Entry(original).CurrentValues.ToObject();
        replacement.Id = Guid.NewGuid();
        replacement.RootBatchId = replacement.Id;
        replacement.BatchCode = "B-LOT-DIFFERENCE";
        replacement.ExpirationDate = today.AddDays(60);
        replacement.Quantity = 8;
        db.Add(replacement);
        db.Add(new InventoryBalance { Id = Guid.NewGuid(), BatchId = replacement.Id, PhysicalQuantity = 8,
            AvailableQuantity = 8, UpdatedAt = DateTimeOffset.UtcNow });
        await db.SaveChangesAsync();
        await sp.GetRequiredService<PurchaseOrderGateService>().TryCreateAsync(order.Id, default);
        var warehouse = sp.GetRequiredService<WarehouseWorkService>();
        var request = await warehouse.CreateRequestAsync(new(original.WarehouseId, null, "Order", [order.Id], [], null),
            Guid.NewGuid().ToString("N"), admin, SystemRoles.Admin, default);
        var documentId = await warehouse.CreateChildAsync(request, Guid.NewGuid().ToString("N"), admin, SystemRoles.Admin, default);
        var picking = await warehouse.GetAsync(documentId, admin, SystemRoles.Admin, default);
        await warehouse.ReportPickingShortageAsync(documentId, new(Assert.Single(picking.Lines).Id, 1, "Lô cũ không thể xuất", picking.Document.Version),
            admin, SystemRoles.Admin, default);
        var shortage = Assert.Single(await warehouse.ListOpenPickingShortagesAsync(SystemRoles.Operator, default),
            row => row.DocumentId == documentId);
        var proposal = new ProposePickingLotRequest(replacement.BatchCode, shortage.DocumentVersion);
        var price = await warehouse.PreviewPickingLotPriceAsync(documentId, shortage.Shortage.Id, proposal,
            dispatcher, SystemRoles.Operator, default);
        Assert.NotNull(price);
        Assert.Equal(90_000, price.ReplacementAmount);
        Assert.Equal(10_000, price.CompanyDifference);
        await Assert.ThrowsAsync<PickingOperationException>(() => warehouse.ProposePickingLotAsync(documentId,
            shortage.Shortage.Id, proposal with { ApprovedCompanyDifference = 10_000 }, dispatcher, SystemRoles.Operator, default));
        await Assert.ThrowsAsync<PickingOperationException>(() => warehouse.ProposePickingLotAsync(documentId,
            shortage.Shortage.Id, proposal with { ApprovedCompanyDifference = 9_000 }, admin, SystemRoles.Admin, default));
        var offer = await warehouse.ProposePickingLotAsync(documentId, shortage.Shortage.Id,
            proposal with { ApprovedCompanyDifference = 10_000 }, admin, SystemRoles.Admin, default);
        Assert.Empty((await warehouse.ListPickingLotDifferencesAsync(today, today, 1, order.OrderCode, SystemRoles.Operator, default)).Items);
        var visible = Assert.Single(await warehouse.ListPickingLotOffersAsync(order.Id, retailerActor, SystemRoles.Retailer, default));
        Assert.Null(visible.InternalPrice);
        Assert.Equal(80_000, visible.LockedAmount);
        for (var attempt = 0; attempt < 2; attempt++)
            Assert.True(await warehouse.DecidePickingLotAsync(order.Id, offer.Id, new(true), retailerActor, SystemRoles.Retailer, default));
        var report = await warehouse.ListPickingLotDifferencesAsync(today, today, 1, order.OrderCode, SystemRoles.Operator, default);
        Assert.Equal(10_000, report.TotalDifference);
        Assert.Equal(admin, Assert.Single(report.Items).ApprovedBy);
        Assert.Equal(confirmedAmount, (await db.PaymentRecords.AsNoTracking().SingleAsync(row => row.Id == payment.Id)).ConfirmedAmount);
        Assert.Equal(replacement.Id, (await db.ReservationRecords.AsNoTracking().SingleAsync(row => row.AllocationId == allocation.Id)).BatchId);
    }
}
