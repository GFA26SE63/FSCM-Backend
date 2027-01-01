using FSCM.Application.Features.DeliveryWaves;
using FSCM.Domain.Allocation;

namespace FSCM.UnitTests.Orders;

public sealed class DeliveryQueuePlannerTests
{
    private static readonly Guid Product = Guid.NewGuid(), Warehouse = Guid.NewGuid();
    private static readonly DateOnly Today = new(2026, 12, 12);
    private static readonly DateTimeOffset Received = new(2026, 12, 12, 8, 0, 0, TimeSpan.FromHours(7));
    private static DeliverySupply Stock(decimal quantity) => new("stock", Product, Warehouse, quantity, Today, "Inventory");

    [Theory]
    [InlineData(25, 5, 3, 2, 15)]
    [InlineData(25, 20, 4, 2, 0)]
    public void Remaining_demand_deducts_DO_claims_and_both_cancellation_states(int ordered, int consumed,
        int cancelled, int proposed, int expected) =>
        Assert.Equal(expected, new DeliveryDemandBalance(ordered, consumed, cancelled, proposed).Remaining);

    private static DeliveryQueueOrder Order(int sequence, decimal quantity, DeliverySupply[] supply) =>
        new(Guid.Parse($"00000000-0000-0000-0000-{sequence:000000000000}"), Received.AddSeconds(sequence), $"SO-{sequence:000}",
            [new(Product, quantity)], supply);
}
