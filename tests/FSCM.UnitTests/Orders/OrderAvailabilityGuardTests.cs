using FSCM.Application.Features.Orders;
using FSCM.UnitTests.AllocationRuns;
namespace FSCM.UnitTests.Orders;

// Input guards complement the successful checks using a real OrderService with controlled stores.
[Trait("ProductionMethod", "OrderAvailabilityService.CheckAsync(Guid retailerId, IReadOnlyCollection<Guid> productIds, Guid actorId, string role, CancellationToken cancellationToken)")]
public sealed class OrderAvailabilityGuardTests
{
    private static readonly Guid Retailer = Guid.Parse("df100000-0000-0000-0000-000000000001");
    private static readonly Guid Product = Guid.Parse("df100000-0000-0000-0000-000000000002");
    private static async Task Invalid(Guid retailer, IReadOnlyCollection<Guid>? ids)
    {
        using var token = new CancellationTokenSource(); var store = new DeliveryGuardStore(); var policy = new GuardPolicy(store); var clock = new Clock();
        var service = new OrderAvailabilityService(store, null!, policy, clock);
        var error = await Assert.ThrowsAsync<OrderOperationException>(() => service.CheckAsync(retailer, ids!, Guid.Parse("df100000-0000-0000-0000-000000000003"), "Retailer", token.Token));
        Assert.Equal("validation_error", error.Code); Assert.Equal("Availability requires a store and 1 to 100 product IDs.", error.Message);
        Assert.Empty(store.OrderReads); Assert.Empty(store.ProductReads); Assert.Empty(store.PositionReads); Assert.Empty(policy.WeightCalls); Assert.Empty(policy.CandidateCalls); Assert.Empty(policy.DispatchCalls); Assert.Equal(0, clock.Calls);
    }
    [Fact, Trait("CaseId", "ORDER-AVAILABILITY-GUARD-01"), Trait("Classification", "A")]
    public Task Null_product_collection_is_rejected_before_pricing_scope_or_inventory() => Invalid(Retailer, null);
    [Fact, Trait("CaseId", "ORDER-AVAILABILITY-GUARD-02"), Trait("Classification", "A")]
    public Task Empty_product_identity_inside_a_collection_is_rejected() => Invalid(Retailer, [Guid.Empty]);
    [Fact, Trait("CaseId", "ORDER-AVAILABILITY-GUARD-03"), Trait("Classification", "B")]
    public Task Empty_store_identity_is_rejected() => Invalid(Guid.Empty, [Product]);
    [Fact, Trait("CaseId", "ORDER-AVAILABILITY-GUARD-04"), Trait("Classification", "B")]
    public Task Zero_products_is_below_the_supported_request_size() => Invalid(Retailer, []);
    [Fact, Trait("CaseId", "ORDER-AVAILABILITY-GUARD-05"), Trait("Classification", "B")]
    public Task A_101st_product_is_rejected_before_any_dependency_call()
        => Invalid(Retailer, Enumerable.Range(1, 101).Select(i => new Guid(i, 0, 0, new byte[8])).ToArray());
    private sealed class Clock : TimeProvider
    { internal int Calls; public override DateTimeOffset GetUtcNow() { Calls++; return new(2027, 1, 11, 3, 0, 0, TimeSpan.Zero); } }
}
