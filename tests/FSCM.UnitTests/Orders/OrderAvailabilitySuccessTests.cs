using FSCM.Application.Features.Orders;
using FSCM.Domain.Allocation;
using FSCM.Domain.Authorization;
using FSCM.UnitTests.AllocationRuns;
using static FSCM.UnitTests.Orders.OrderCaptureFixture;
namespace FSCM.UnitTests.Orders;
[Trait("ProductionMethod", "OrderAvailabilityService.CheckAsync(Guid retailerId, IReadOnlyCollection<Guid> productIds, Guid actorId, string role, CancellationToken cancellationToken)")]
public sealed class OrderAvailabilitySuccessTests
{
    private sealed class Clock : TimeProvider { public override DateTimeOffset GetUtcNow() => Now; }
    private static GuardPolicy Policy(OrderCaptureFixture f)
    {
        var policy = new GuardPolicy(f.Store);
        policy.Pool.Add(new BatchCandidate(RuleId, "B01", GroupId, "WH01",
            new DateTimeOffset(2027, 3, 1, 0, 0, 0, TimeSpan.FromHours(7)).AddDays(1),
            100, 1000, Now.AddHours(1), new DateOnly(2027, 1, 11)));
        return policy;
    }
    private static Task<OrderAvailabilityResult> Check(OrderCaptureFixture f, GuardPolicy policy, string role, IReadOnlyCollection<Guid>? products = null) =>
        new OrderAvailabilityService(f.Store, f.Service, policy, new Clock())
            .CheckAsync(RetailerId, products ?? [ProductId], Actor, role, f.Token);
    private static OrderAvailabilityItem Item(OrderAvailabilityResult result, decimal quantity)
    {
        Assert.Equal(Now, result.CheckedAt); var item = Assert.Single(result.Items);
        Assert.Equal(ProductId, item.ProductId); Assert.Equal("SKU01", item.Sku); Assert.Equal(quantity, item.EligibleQuantity); return item;
    }
    [Fact, Trait("CaseId", "ORDER-AVAILABILITY-06"), Trait("Classification", "N")]
    public async Task Sales_sees_the_eligible_stock_and_warehouse_breakdown_after_scope_check()
    {
        using var f = new OrderCaptureFixture(); var policy = Policy(f);
        var item = Item(await Check(f, policy, SystemRoles.Sales), 100); Assert.Null(item.MlorShortfall);
        var warehouse = Assert.Single(item.Warehouses); Assert.Equal(GroupId, warehouse.WarehouseId);
        Assert.Equal("WH01", warehouse.WarehouseCode); Assert.Equal("Warehouse", warehouse.WarehouseName);
        Assert.Equal(100m, warehouse.EligibleQuantity); Assert.Equal(1000m, warehouse.DistanceMeters); Assert.Null(warehouse.UnavailableReason);
        Assert.Equal("FindRetailerContextAsync", f.Store.Calls[0].Method); Assert.Single(policy.CandidateCalls); f.NoPersistence();
    }
    [Fact, Trait("CaseId", "ORDER-AVAILABILITY-07"), Trait("Classification", "N")]
    public async Task Admin_receives_the_quantity_without_sales_only_warehouse_details()
    {
        using var f = new OrderCaptureFixture(); var policy = Policy(f);
        var item = Item(await Check(f, policy, SystemRoles.Admin), 100); Assert.Empty(item.Warehouses); Assert.Null(item.MlorShortfall);
        Assert.DoesNotContain(f.Store.Calls, c => c.Method.Contains("RetailerContext")); f.NoPersistence();
    }
    [Fact, Trait("CaseId", "ORDER-AVAILABILITY-08"), Trait("Classification", "N")]
    public async Task Linked_retailer_gets_concrete_MLOR_shortfall_without_warehouse_details()
    {
        using var f = new OrderCaptureFixture(); f.Store.Product.ShelfLifeHours = 6000; var policy = Policy(f);
        var item = Item(await Check(f, policy, SystemRoles.Retailer), 0);
        Assert.Empty(item.Warehouses); Assert.Equal(new OrderAvailabilityMlorShortfall(1500, 1199), item.MlorShortfall);
        Assert.Equal("FindLinkedRetailerContextAsync", f.Store.Calls[0].Method); f.NoPersistence();
    }
    [Fact, Trait("CaseId", "ORDER-AVAILABILITY-09"), Trait("Classification", "A")]
    public async Task Unpublished_product_is_rejected_before_candidate_or_MLOR_reads()
    {
        using var f = new OrderCaptureFixture(); f.Store.Product.Status = "Inactive"; var policy = Policy(f);
        var error = await Assert.ThrowsAsync<OrderOperationException>(() => Check(f, policy, SystemRoles.Admin));
        Assert.Equal("not_found", error.Code); Assert.Equal("Published product was not found.", error.Message);
        Assert.Equal("FindPublishedProductAsync", Assert.Single(f.Store.Calls).Method); Assert.Empty(policy.CandidateCalls); f.NoPersistence();
    }
    [Fact, Trait("CaseId", "ORDER-AVAILABILITY-10"), Trait("Classification", "B")]
    public async Task Duplicate_product_ids_are_read_and_counted_once()
    {
        using var f = new OrderCaptureFixture(); var policy = Policy(f);
        Item(await Check(f, policy, SystemRoles.Admin, [ProductId, ProductId]), 100);
        Assert.Single(f.Store.Calls.Where(c => c.Method == "FindPublishedProductAsync"));
        Assert.Single(f.Store.Calls.Where(c => c.Method == "ListCandidatesAsync"));
        Assert.Single(f.Store.Calls.Where(c => c.Method == "ResolveMlorAsync")); Assert.Single(policy.CandidateCalls); f.NoPersistence();
    }
}
