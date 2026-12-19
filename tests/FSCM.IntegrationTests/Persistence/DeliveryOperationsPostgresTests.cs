using FSCM.Application.Features.Picking;
using FSCM.Application.Features.DeliveryEta;
using FSCM.Application.Features.TransitTables;
using FSCM.Application;
using FSCM.Application.Features.DeliveryWaves;
using FSCM.Application.Features.Orders;
using FSCM.Application.Features.Payments;
using FSCM.Application.Features.Quotes;
using FSCM.Domain.Authorization;
using FSCM.Domain.Entities;
using FSCM.Infrastructure;
using FSCM.IntegrationTests.Fixtures;
using FSCM.Persistence;
using FSCM.Persistence.DbContexts;
using FSCM.Persistence.DeliveryWaves;
using FSCM.Persistence.WarehouseWork;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace FSCM.IntegrationTests.Persistence;

public sealed class DeliveryOperationsPostgresTests
{
    [PostgresWorkflowFact]
    public async Task Draft_edit_preserves_wave_identity_and_checks_customer_impact()
    {
        var target = new Npgsql.NpgsqlConnectionStringBuilder(Environment.GetEnvironmentVariable("FSCM_TEST_POSTGRES")!);
        Assert.True(target.Host is "127.0.0.1" or "localhost");
        Assert.StartsWith("fscm_e2e_", target.Database);
        target.Database += $"_waves_{Guid.NewGuid():N}";
        var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["ConnectionStrings:DefaultConnection"] = target.ConnectionString,
            ["TestFixtures:DefaultPassword"] = "Local-Waves-Only!2049",
            ["Jwt:Secret"] = new string('w', 64), ["Jwt:Issuer"] = "FSCM.API", ["Jwt:Audience"] = "FSCM.Clients",
        }).Build();
        var forecast = new ForecastFactory();
        var today = DateOnly.FromDateTime(DateTimeOffset.UtcNow.ToOffset(TimeSpan.FromHours(7)).DateTime);
        var clock = new MutableClock(new DateTimeOffset(today.ToDateTime(new TimeOnly(8, 0)), TimeSpan.FromHours(7)).ToUniversalTime());
        var services = new ServiceCollection().AddLogging().AddSingleton<IConfiguration>(config);
        services.AddApplicationServices().AddPersistenceServices(config).AddInfrastructureServices(config);
        services.RemoveAll<TimeProvider>(); services.AddSingleton<TimeProvider>(clock);
        services.RemoveAll<IFactoryGateway>(); services.AddSingleton<IFactoryGateway>(forecast);
        services.AddScoped<WorkflowDatabaseFixture>();
        await using var provider = services.BuildServiceProvider();
        async Task<R> Call<T, R>(Func<T, Task<R>> action) where T : notnull
        { await using var scope = provider.CreateAsyncScope(); return await action(scope.ServiceProvider.GetRequiredService<T>()); }
        async Task Db(Func<AppDbContext, Task> action)
        { await using var scope = provider.CreateAsyncScope(); await action(scope.ServiceProvider.GetRequiredService<AppDbContext>()); }
        await using (var scope = provider.CreateAsyncScope())
        {
            Assert.False(await scope.ServiceProvider.GetRequiredService<AppDbContext>().Database.CanConnectAsync());
            await scope.ServiceProvider.GetRequiredService<WorkflowDatabaseFixture>().SeedAsync();
        }

        Guid retailer = default, retailerUser = default, op = default, product = default, warehouse = default;
        await Db(async db =>
        {
            foreach (var old in await db.SalesOrderRecords.ToArrayAsync()) old.Status = OrderStatuses.Withdrawn;
            op = (await db.UserAccountRecords.SingleAsync(x => x.Email == "operator@fscm.local")).Id;
            retailerUser = (await db.UserAccountRecords.SingleAsync(x => x.Email == "retailer@fscm.local")).Id;
            retailer = (await db.RetailerRecords.SingleAsync(x => x.Code == "10004127")).Id;
            product = (await db.ProductRecords.SingleAsync(x => x.Sku == "SKU001")).Id;
            var batches = await db.BatchRecords.Where(x => x.ProductId == product).OrderByDescending(x => x.ExpirationDate).ToArrayAsync();
            var selected = batches[0]; warehouse = selected.WarehouseId;
            selected.ProductionDate = today; selected.ExpirationDate = today.AddDays(14);
            foreach (var balance in await db.InventoryBalanceRecords.Where(x => batches.Select(b => b.Id).Contains(x.BatchId)).ToArrayAsync())
            { balance.PhysicalQuantity = balance.AvailableQuantity = balance.BatchId == selected.Id ? 30 : 0; balance.ReservedQuantity = 0; }
            (await db.SystemConfigurationRecords.SingleAsync(x => x.ConfigKey == "order.order_step_cartons" && x.IsActive)).ConfigValue = "5";
            await db.SaveChangesAsync();
        });
        var day1 = Guid.NewGuid(); var day2 = Guid.NewGuid(); var day3 = Guid.NewGuid();
        // Keep future booking/expiry scenarios inside an explicitly configured preparation window.
        await Call<FSCM.Application.Features.WarehouseConfiguration.WarehouseConfigurationService,
            FSCM.Application.Features.WarehouseConfiguration.ConfigurationResult>(s => s.UpdateConfigurationAsync(
                DeliveryPreparationSettings.Key, "{\"enabled\":true,\"leadHours\":168,\"retryMinutes\":15}", op, default));
        forecast.Supply = [new(day1, product, warehouse, 40, today.AddDays(1)) { Version = 1, ProductionDate = today.AddDays(0) },
            new(day2, product, warehouse, 30, today.AddDays(2)) { Version = 1, ProductionDate = today.AddDays(1) }];
        async Task<OrderDetailResult> Create(int quantity)
        {
            clock.Now = clock.Now.AddSeconds(1);
            return await Call<OrderService, OrderDetailResult>(s => s.CreateAsync(new(Guid.NewGuid(), retailer, null, null, null,
                "Production coordination", [new(product, quantity)]), retailerUser, default, SystemRoles.Retailer));
        }
        Task<DeliveryPlanResult> Plan(Guid id) => Call<DeliveryPlanningStore, DeliveryPlanResult>(s => s.GetAsync(id, op, SystemRoles.Operator, default));
        Task<int> Run() => Call<DeliveryPlanningStore, int>(s => s.ReconcileAsync(default));
        var root = await Create(20);
        await Db(async db => { (await db.DeliveryPlans.SingleAsync(p => p.SalesOrderId == root.Id)).CutoffAt = clock.Now.AddMinutes(-1); await db.SaveChangesAsync(); });
        await Run();
        var initial = await Plan(root.Id);
        var original = Assert.Single(initial.Waves);
        DeliveryWaveEdit Edit(DeliveryWaveResult w, decimal quantity) => new(w.Id, w.WarehouseId, w.DeliveryDate,
            w.Lines.Select(l => l with { Quantity = quantity }).ToArray());
        var saved = await Call<DeliveryPlanningStore, DeliveryPlanResult>(p => p.UpdateAsync(root.Id,
            new(initial.Version, "Split while preserving identity", [Edit(original, 12), Edit(original, 8) with { Id = null }]), op, SystemRoles.Operator, default));
        Assert.Contains(saved.Waves, w => w.Id == original.Id && w.Lines.Sum(l => l.Quantity) == 12);
        Assert.Equal(2, saved.Waves.Count(w => w.Status != "Cancelled"));
        Assert.Equal(20, saved.Waves.Where(w => w.Status != "Cancelled").SelectMany(w => w.Lines).Sum(l => l.Quantity));
        saved = await Call<DeliveryPlanningStore, DeliveryPlanResult>(p => p.ApproveAsync(root.Id, saved.Version, op, SystemRoles.Operator, default));
        saved = await Call<DeliveryPlanningStore, DeliveryPlanResult>(p => p.ConfirmAsync(root.Id, saved.Version, retailerUser, SystemRoles.Retailer, default));
        var active = saved.Waves.Where(w => w.Status != "Cancelled").OrderBy(w => w.Sequence).ToArray();
        saved = await Call<DeliveryPlanningStore, DeliveryPlanResult>(p => p.UpdateAsync(root.Id,
            new(saved.Version, "Customer proposal: cancel five, keep remaining deliveries", [Edit(active[0], 12), Edit(active[1], 3)]) {
                ResolveSources = true, Terms = new() { LatestArrivalDate = today.AddDays(4) },
                ProposedCancellations = [new(product, 5)], ShortageDisposition = "CancelRemainder", ShortageReason = "Customer requested remainder closure" },
            op, SystemRoles.Operator, default));
        Assert.True(saved.RequiresReconfirmation);
        Assert.Equal(5, saved.ProposedCancelledQuantity); Assert.Equal(0, saved.CancelledQuantity);
        var hiddenDraft = await Call<DeliveryPlanningStore, DeliveryPlanResult>(p => p.GetAsync(root.Id, retailerUser, SystemRoles.Retailer, default));
        Assert.Equal(0, hiddenDraft.ProposedCancelledQuantity); Assert.Empty(hiddenDraft.Waves);
        Assert.Null(hiddenDraft.Terms.LatestArrivalDate);
        saved = await Call<DeliveryPlanningStore, DeliveryPlanResult>(p => p.ApproveAsync(root.Id, saved.Version, op, SystemRoles.Operator, default));
        await Assert.ThrowsAsync<OrderOperationException>(() => Call<DeliveryPlanningStore, DeliveryPlanResult>(p =>
            p.ConfirmAsync(root.Id, saved.Version, retailerUser, SystemRoles.Retailer, default)));
        saved = await Call<DeliveryPlanningStore, DeliveryPlanResult>(p => p.ConfirmAsync(root.Id, saved.Version, retailerUser, SystemRoles.Retailer, default, saved.TermsAcknowledgement));
        Assert.Equal(5, saved.CancelledQuantity); Assert.Equal(15, saved.RemainingQuantity);
        Guid alternate = default;
        await Db(async db => {
            var batch = await db.BatchRecords.FirstAsync(b => b.ProductId == product && b.WarehouseId != warehouse);
            alternate = batch.WarehouseId; batch.ProductionDate = today; batch.ExpirationDate = today.AddDays(14);
            var balance = await db.InventoryBalanceRecords.SingleAsync(b => b.BatchId == batch.Id);
            balance.PhysicalQuantity = balance.AvailableQuantity = 30; balance.ReservedQuantity = 0;
            var distance = await db.MapDistanceCacheRecords.SingleAsync(m => m.RetailerId == retailer && m.WarehouseId == alternate && m.IsActive);
            distance.DistanceMeters = 1000;
            await db.SaveChangesAsync();
        });
        active = saved.Waves.Where(w => w.ExecutionOrderId is null && w.Status != "Cancelled").ToArray();
        var priorConfirmation = await Call<DeliveryPlanningStore, DeliveryPlanResult>(p => p.GetAsync(root.Id, retailerUser, SystemRoles.Retailer, default));
        saved = await Call<DeliveryPlanningStore, DeliveryPlanResult>(p => p.UpdateAsync(root.Id,
            new(saved.Version, "Warehouse-only reassignment", active.Select(w => Edit(w, w.Lines.Sum(l => l.Quantity)) with {
                WarehouseId = alternate, DeliveryDate = active[0].DeliveryDate }).ToArray()) { ResolveSources = true }, op, SystemRoles.Operator, default));
        Assert.False(saved.RequiresReconfirmation);
        saved = await Call<DeliveryPlanningStore, DeliveryPlanResult>(p => p.ApproveAsync(root.Id, saved.Version, op, SystemRoles.Operator, default));
        Assert.Equal("Confirmed", saved.Status);

        // Delivery count is a hard gate; MOQ has a documented staff exception.
        active = saved.Waves.Where(w => w.ExecutionOrderId is null && w.Status != "Cancelled").ToArray();
        var draft = new UpdateDeliveryPlan(saved.Version, "Operational limits", active.Select(w => Edit(w, w.Lines.Sum(l => l.Quantity))).ToArray()) {
            ResolveSources = true, Terms = saved.Terms with { MaximumDeliveries = 1, MinimumDeliveryCartons = 20, BookingRequired = true } };
        saved = await Call<DeliveryPlanningStore, DeliveryPlanResult>(p => p.UpdateAsync(root.Id, draft, op, SystemRoles.Operator, default));
        Assert.Contains(saved.Issues, i => i.Code == "maximum_deliveries" && i.BlocksWithoutCorrection);
        await Assert.ThrowsAsync<OrderOperationException>(() => Call<DeliveryPlanningStore, DeliveryPlanResult>(p => p.ApproveAsync(root.Id, saved.Version, op, SystemRoles.Operator, default)));
        saved = await Call<DeliveryPlanningStore, DeliveryPlanResult>(p => p.UpdateAsync(root.Id, draft with {
            ExpectedVersion = saved.Version, Terms = saved.Terms with { MaximumDeliveries = 5 } }, op, SystemRoles.Operator, default));
        await Assert.ThrowsAsync<OrderOperationException>(() => Call<DeliveryPlanningStore, DeliveryPlanResult>(p => p.ApproveAsync(root.Id, saved.Version, op, SystemRoles.Operator, default)));
        saved = await Call<DeliveryPlanningStore, DeliveryPlanResult>(p => p.ApproveAsync(root.Id, saved.Version, op, SystemRoles.Operator, default, "Approved small delivery for customer appointment"));
        saved = await Call<DeliveryPlanningStore, DeliveryPlanResult>(p => p.ConfirmAsync(root.Id, saved.Version, retailerUser, SystemRoles.Retailer, default, saved.TermsAcknowledgement));
        var pendingBooking = saved.Waves.First(w => w.Status != "Cancelled");
        await Assert.ThrowsAsync<OrderOperationException>(() => Call<DeliveryPlanningStore, Guid>(p => p.PrepareAsync(root.Id, pendingBooking.Id,
            pendingBooking.Version, op, SystemRoles.Operator, (_, _, _, _) => throw new InvalidOperationException("Missing booking must not create DO"), default)));
        var slot = new DateTimeOffset(pendingBooking.DeliveryDate!.Value.ToDateTime(new TimeOnly(9, 0)), TimeSpan.FromHours(7));
        var booked = saved.Waves.Where(w => w.Status != "Cancelled").Select(w => Edit(w, w.Lines.Sum(l => l.Quantity)) with {
            Booking = new("Confirmed", "DUPLICATE-SLOT", slot, slot.AddHours(1)) }).ToArray();
        await Assert.ThrowsAsync<OrderOperationException>(() => Call<DeliveryPlanningStore, DeliveryPlanResult>(p => p.UpdateAsync(root.Id,
            new(saved.Version, "Reject duplicate booking", booked) { ResolveSources = true }, op, SystemRoles.Operator, default)));
        Assert.Equal(saved.Version, (await Plan(root.Id)).Version); // Entire draft rolls back.
        saved = await Call<DeliveryPlanningStore, DeliveryPlanResult>(p => p.UpdateAsync(root.Id,
            new(saved.Version, "Distinct appointments", booked.Select((w, i) => w with { Booking = w.Booking! with { Reference = $"APPOINTMENT-{i}" } }).ToArray()) {
                ResolveSources = true }, op, SystemRoles.Operator, default));
        Assert.True(saved.RequiresReconfirmation); // A slot change is customer-facing.
        Assert.All(saved.Waves.Where(w => w.Status != "Cancelled"), w => Assert.Equal("Confirmed", w.Booking.Status));
        saved = await Call<DeliveryPlanningStore, DeliveryPlanResult>(p => p.ReleaseHoldAsync(root.Id, saved.Version, "Release owned test capacity", op, SystemRoles.Operator, default));
        Assert.Equal("Released", saved.HoldStatus);

        // A response hold expires independently of the factory feed, and cannot be renewed over another SO.
        var expiring = await Create(20);
        var expiringPlan = await Plan(expiring.Id);
        await Call<DeliveryPlanningStore, DeliveryPlanResult>(p => p.UpdateAsync(expiring.Id, new(expiringPlan.Version, "One hour response", []) {
            Terms = new() { HoldHours = 1 } }, op, SystemRoles.Operator, default));
        await Db(async db => { (await db.DeliveryPlans.SingleAsync(p => p.SalesOrderId == expiring.Id)).CutoffAt = clock.Now.AddMinutes(-1); await db.SaveChangesAsync(); });
        await Run();
        expiringPlan = await Plan(expiring.Id); Assert.Equal("Active", expiringPlan.HoldStatus);
        var anchoredExpiry = expiringPlan.HoldExpiresAt;
        await Run(); Assert.Equal(anchoredExpiry, (await Plan(expiring.Id)).HoldExpiresAt);
        clock.Now = clock.Now.AddHours(2); forecast.Unavailable = true;
        await Run();
        expiringPlan = await Plan(expiring.Id); Assert.Equal("Expired", expiringPlan.HoldStatus);
        forecast.Unavailable = false;
        var later = await Create(30);
        await Db(async db => { (await db.DeliveryPlans.SingleAsync(p => p.SalesOrderId == later.Id)).CutoffAt = clock.Now.AddMinutes(-1); await db.SaveChangesAsync(); });
        await Run();
        Assert.Equal(30, (await Plan(later.Id)).Waves.Where(w => w.Status != "Cancelled").SelectMany(w => w.Lines).Where(l => l.SourceKind == "Inventory").Sum(l => l.Quantity));
        await Assert.ThrowsAsync<OrderOperationException>(() => Call<DeliveryPlanningStore, DeliveryPlanResult>(p => p.RenewHoldAsync(expiring.Id, expiringPlan.Version, op, SystemRoles.Operator, default)));
        Assert.Equal("Expired", (await Plan(expiring.Id)).HoldStatus);

        // Pre-agreed expiry closes only the unexecuted remainder, exactly once.
        Guid admin = default;
        await Db(async db => { admin = (await db.UserAccountRecords.SingleAsync(u => u.Role == SystemRoles.Admin)).Id; });
        var policy = await Call<DeliveryPlanningStore, DeliveryRetailerPolicyResult>(p => p.GetRetailerPolicyAsync(retailer, SystemRoles.Admin, default));
        var heldWave = (await Plan(later.Id)).Waves.First(w => w.Status != "Cancelled" && w.Lines.Any(l => l.SourceKind == "Inventory"));
        var heldBatch = Guid.Parse(heldWave.Lines.First(l => l.SourceKind == "Inventory").SourceKey![10..]);
        var heldWarehouse = heldWave.WarehouseId!.Value;
        int heldPhysical = 0;
        await Db(async db => { heldPhysical = (int)(await db.InventoryBalanceRecords.SingleAsync(b => b.BatchId == heldBatch)).AvailableQuantity; });
        await Assert.ThrowsAsync<PickingOperationException>(() => Call<WarehouseWorkService, Guid>(p => p.CreateRequestAsync(
            new(heldWarehouse, heldWarehouse == warehouse ? alternate : warehouse, "Transfer", [], [new(heldBatch, heldPhysical)], "Cannot steal soft-held stock"), "delivery-operations-transfer-hold", admin, SystemRoles.Admin, default)));
        await Call<DeliveryPlanningStore, DeliveryRetailerPolicyResult>(p => p.UpdateRetailerPolicyAsync(retailer,
            new(policy.Version, new() { ExpiryAction = "AutoCancel" }, 5, "Owned integration expiry agreement"), admin, SystemRoles.Admin, default));
        var expiryRoot = await Create(20);
        var expiryPlan = await Plan(expiryRoot.Id);
        Assert.Equal(today.AddDays(5), expiryPlan.Terms.LatestArrivalDate);
        await Db(async db => { (await db.DeliveryPlans.SingleAsync(p => p.SalesOrderId == expiryRoot.Id)).CutoffAt = clock.Now.AddMinutes(-1); await db.SaveChangesAsync(); });
        await Run(); expiryPlan = await Plan(expiryRoot.Id);
        var stock = expiryPlan.Waves.First(w => w.Status != "Cancelled" && w.Lines.All(l => l.SourceKind == "Inventory"));
        expiryPlan = await Call<DeliveryPlanningStore, DeliveryPlanResult>(p => p.UpdateAsync(expiryRoot.Id,
            new(expiryPlan.Version, "Keep five cartons in DO", [Edit(stock, 5)]) { ResolveSources = true }, op, SystemRoles.Operator, default));
        expiryPlan = await Call<DeliveryPlanningStore, DeliveryPlanResult>(p => p.ApproveAsync(expiryRoot.Id, expiryPlan.Version, op, SystemRoles.Operator, default));
        expiryPlan = await Call<DeliveryPlanningStore, DeliveryPlanResult>(p => p.ConfirmAsync(expiryRoot.Id, expiryPlan.Version, retailerUser, SystemRoles.Retailer, default, expiryPlan.TermsAcknowledgement));
        stock = expiryPlan.Waves.Single(w => w.Status != "Cancelled" && w.WarehouseId.HasValue);
        Guid captured;
        await using (var scope = provider.CreateAsyncScope()) {
            var service = scope.ServiceProvider.GetRequiredService<OrderService>();
            captured = await scope.ServiceProvider.GetRequiredService<DeliveryPlanningStore>().PrepareAsync(expiryRoot.Id, stock.Id, stock.Version, op, SystemRoles.Operator,
                async (parent, wave, _, token) => (await service.CreateAsync(new(wave.Id, retailer, null, wave.DeliveryDate, parent.DeliveryAddress, null, [new(product, 5)]) {
                    Execution = new(parent.Id, wave.Id, wave.WarehouseId!.Value, $"DO-{parent.OrderCode}-{wave.Sequence:00}", null, DeferAllocation: true) }, retailerUser, token, SystemRoles.Admin)).Id, default);
        }
        clock.Now = clock.Now.AddDays(6); forecast.Unavailable = true;
        await Run(); expiryPlan = await Plan(expiryRoot.Id);
        Assert.Equal(15, expiryPlan.CancelledQuantity); Assert.Equal(5, expiryPlan.RemainingQuantity);
        Assert.NotEqual("Completed", expiryPlan.Status);
        await Db(async db => { Assert.Equal(OrderStatuses.Allocating, (await db.SalesOrderRecords.SingleAsync(o => o.Id == captured)).Status); });
        await Run(); Assert.Equal(15, (await Plan(expiryRoot.Id)).CancelledQuantity);

    }

    private sealed class MutableClock(DateTimeOffset now) : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = now;
        public override DateTimeOffset GetUtcNow() => Now;
    }
    private sealed class ForecastFactory : IFactoryGateway
    {
        public bool Unavailable { get; set; }
        public ProductionDeliverySupply[] Supply { get; set; } = [];
        public Task<ProductionDeliverySupply[]> ProductionSupplyAsync(DateOnly from, CancellationToken ct) => Unavailable ? throw PickingOperationException.ServiceUnavailable("Test outage") : Task.FromResult(Supply);
        public Task<FactoryInboundPallet[]> DispatchedAsync(Guid[] ids, CancellationToken ct) => throw new NotSupportedException();
        public Task<PalletManifest> ManifestAsync(string code, CancellationToken ct) => throw new NotSupportedException();
        public Task<FactoryReplacementDispatch[]> ReplacementDispatchesAsync(Guid id, CancellationToken ct) => throw new NotSupportedException();
        public Task<FactorySourceTrace> TraceAsync(string code, CancellationToken ct) => throw new NotSupportedException();
        public Task<Guid> AcknowledgeReceiptAsync(FactoryReceiptSync receipt, CancellationToken ct) => throw new NotSupportedException();
        public Task AcknowledgeSupplementAsync(FactoryReceiptSupplementSync receipt, CancellationToken ct) => throw new NotSupportedException();
        public Task<FactoryPalletDispatchInfo[]> PalletDispatchInfoAsync(Guid[] ids, CancellationToken ct) => throw new NotSupportedException();
    }
}
