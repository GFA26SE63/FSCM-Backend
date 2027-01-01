using FSCM.Application.Features.Inventory;

namespace FSCM.UnitTests.Inventory;

public sealed class ReplenishmentStockRulesTests
{
    [Theory]
    [InlineData(10, 0, 0, 0, 0)]
    [InlineData(10, 10, 3, 2, 5)]
    [InlineData(10, 10, 10, 0, 0)]
    [InlineData(10, 3, 5, 1, 0)]
    [InlineData(4, 10, 0, 0, 4)]
    [InlineData(0, 10, 0, 0, 0)]
    public void Ready_labels_do_not_override_reserved_locked_or_promised_stock(
        int ready, int available, int locked, int promised, int expected) =>
        Assert.Equal(expected, ReplenishmentStockRules.IssuableCartons(ready, available, locked, promised));
}
