using FSCM.Application.Features.AllocationRuns;
using FSCM.Domain.Entities;

namespace FSCM.UnitTests.AllocationRuns;

public sealed class DeliveryWaveInventoryCandidateTests
{
    [Theory]
    [InlineData(80, 10, 40, null, 30)]
    [InlineData(80, 10, 20, 15, 15)]
    [InlineData(80, 10, 20, 0, 0)]
    [InlineData(80, 10, 90, 40, 0)]
    [InlineData(80, 10, 0, null, 70)]
    public void Planning_holds_and_own_wave_limits_restrict_the_pool_without_changing_stock(
        int available, int locked, int held, int? limit, int expected)
    {
        var balance = new InventoryBalance { PhysicalQuantity = 100, AvailableQuantity = available, ReservedQuantity = 100 - available };
        var candidate = new RealTimeInventoryCandidate(new Batch { ExpirationDate = new(2027, 1, 1) },
            balance, new Warehouse(), new Product(), null, null, locked, held, limit);

        Assert.Equal(expected, candidate.IssuableQuantity);
        Assert.Equal(available, balance.AvailableQuantity);
        Assert.Equal(100 - available, balance.ReservedQuantity);
        Assert.Equal(0, candidate.IssuableQuantityAt(new(2027, 1, 2, 0, 0, 0, TimeSpan.Zero)));
    }
}
