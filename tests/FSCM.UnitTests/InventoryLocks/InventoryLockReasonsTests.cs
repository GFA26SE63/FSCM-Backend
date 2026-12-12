using FSCM.Application.Features.InventoryLocks;
using Xunit;

namespace FSCM.UnitTests.InventoryLocks;

public sealed class InventoryLockReasonsTests
{
    [Theory]
    [InlineData("Custom-a1b2c3d4", true)]
    [InlineData("Custom-", false)]
    [InlineData("Custom-a b", false)]
    [InlineData("custom-a1b2c3d4", false)]
    [InlineData("PickingQuarantine", false)]
    [InlineData("Custom-0123456789012345678901234", false)]
    public void IsCustom_accepts_only_generated_codes_that_fit_the_column(string code, bool expected) =>
        Assert.Equal(expected, InventoryLockReasons.IsCustom(code));
}
