using System.Data.Common;
using FSCM.Application;
using FSCM.Application.Features.DeliveryWaves;
using FSCM.Application.Features.Orders;
using FSCM.Application.Features.Payments;
using FSCM.Application.Features.Refunds;
using FSCM.Domain.Entities;
using FSCM.Infrastructure;
using FSCM.IntegrationTests.Fixtures;
using FSCM.Persistence;
using FSCM.Persistence.DbContexts;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace FSCM.IntegrationTests.Persistence;

public sealed class RetailerReceivableQueryPostgresTests
{
    [PostgresWorkflowFact]
    public async Task Listing_receivables_does_not_add_queries_for_each_order()
    {
        var target = new Npgsql.NpgsqlConnectionStringBuilder(Environment.GetEnvironmentVariable("FSCM_TEST_POSTGRES"));
        Assert.True(target.Host is "localhost" or "127.0.0.1");
        Assert.StartsWith("fscm_e2e_", target.Database);
        target.Database += "_receivables";
        var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["ConnectionStrings:DefaultConnection"] = target.ConnectionString,
            ["TestFixtures:DefaultPassword"] = "Local-E2e-Only!2049",
            ["Jwt:Secret"] = new string('r', 64), ["Jwt:Issuer"] = "FSCM.API", ["Jwt:Audience"] = "FSCM.Clients"
        }).Build();
        var counter = new CommandCounter();
        var services = new ServiceCollection().AddLogging().AddSingleton<IConfiguration>(config);
        services.AddApplicationServices().AddPersistenceServices(config).AddInfrastructureServices(config);
        services.RemoveAll<IDeliveryPlanCapture>();
        services.AddScoped<WorkflowDatabaseFixture>();
        services.AddDbContext<AppDbContext>(options => options.AddInterceptors(counter));
        await using var provider = services.BuildServiceProvider();
        await using (var setup = provider.CreateAsyncScope())
        {
            var db = setup.ServiceProvider.GetRequiredService<AppDbContext>();
            Assert.False(await db.Database.CanConnectAsync(), "An existing database must not be modified.");
            await setup.ServiceProvider.GetRequiredService<WorkflowDatabaseFixture>().SeedAsync();
        }

        var (one, first) = await AddOrderAndListAsync("HT-TEST-1");
        await AddOrderAndListAsync("HT-TEST-2");
        var (three, last) = await AddOrderAndListAsync("HT-TEST-3");

        Assert.Equal(first.Count + 2, last.Count);
        Assert.Equal(one, three);
        // Every order keeps its own refund, never another order's.
        var added = last.Where(view => view.Payment.Payment.OperationKey?.StartsWith("HT-TEST-") == true).ToArray();
        Assert.Equal(3, added.Length);
        Assert.All(added, view => Assert.Equal(view.Payment.Payment.OperationKey, Assert.Single(view.Refunds).Code));
        Assert.All(added, view => Assert.Equal(1_000, view.Payment.PendingRefundAmount));

        async Task<(int Commands, IReadOnlyCollection<RetailerReceivableView> Views)> AddOrderAndListAsync(string code)
        {
            await using var scope = provider.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var retailer = await db.RetailerRecords.SingleAsync(row => row.Code == "10004127");
            var sales = await db.UserAccountRecords.SingleAsync(row => row.Email == "sales@fscm.local");
            var product = await db.ProductRecords.SingleAsync(row => row.Sku == "SKU001");
            var order = await scope.ServiceProvider.GetRequiredService<OrderService>().CreateAsync(
                new(Guid.NewGuid(), retailer.Id, "Credit", null, null, code, [new(product.Id, 1)]), sales.Id, default);
            var now = DateTimeOffset.UtcNow;
            var payment = new Payment
            {
                Id = Guid.NewGuid(), SalesOrderId = order.Id, Method = OrderPaymentMethods.Credit,
                Status = PaymentStatuses.Unpaid, Amount = 5_000, AdjustedAmount = 5_000, OperationKey = code,
                CreatedAt = now, UpdatedAt = now
            };
            db.AddRange(payment, new ManualRefund
            {
                Id = Guid.NewGuid(), Code = code, PaymentId = payment.Id, SalesOrderId = order.Id, Amount = 1_000,
                Recipient = "Retailer", Reason = "Test", Status = RefundStatuses.PendingRefund,
                CreateOperationKey = code, CreateRequestHash = code, CreatedByUserId = sales.Id,
                CreatedAt = now, UpdatedAt = now
            });
            await db.SaveChangesAsync();

            var store = scope.ServiceProvider.GetRequiredService<IRetailerReceivableStore>();
            counter.Count = 0;
            var views = await store.ListAsync(retailer.UserAccountId!.Value, default);
            return (counter.Count, views);
        }
    }

    private sealed class CommandCounter : DbCommandInterceptor
    {
        public int Count;

        public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(DbCommand command,
            CommandEventData eventData, InterceptionResult<DbDataReader> result, CancellationToken cancellationToken = default)
        {
            Count++;
            return base.ReaderExecutingAsync(command, eventData, result, cancellationToken);
        }
    }
}
