using FSCM.Application.Features.InventoryLocks;

namespace FSCM.UnitTests.InventoryLocks;

[Trait("ProductionMethod", "InventoryLockReasons.IsCustom(string? code)")]
public sealed class InventoryLockReasonsTests
{
    [Fact, Trait("CaseId", "LOCK-CODE-01"), Trait("Classification", "N")]
    public void Generated_alphanumeric_codes_are_accepted() => Assert.True(InventoryLockReasons.IsCustom("Custom-a1b2c3d4"));

    [Theory, Trait("Classification", "A")]
    [InlineData("LOCK-CODE-02", null)]
    [InlineData("LOCK-CODE-03", "Custom-a b")]
    [InlineData("LOCK-CODE-04", "custom-a1b2c3d4")]
    [InlineData("LOCK-CODE-05", "PickingQuarantine")]
    [InlineData("LOCK-CODE-06", "Custom-hỏng")]
    public void Missing_codes_whitespace_wrong_prefix_and_non_ASCII_letters_are_rejected(string id, string? code)
    {
        Assert.StartsWith("LOCK-CODE-", id);
        Assert.False(InventoryLockReasons.IsCustom(code));
    }

    [Theory, Trait("Classification", "B")]
    [InlineData("LOCK-CODE-07", "Custom-", false)]
    [InlineData("LOCK-CODE-08", "Custom-a", true)]
    [InlineData("LOCK-CODE-09", "Custom-12345678901234567890123", true)]
    [InlineData("LOCK-CODE-10", "Custom-123456789012345678901234", false)]
    public void At_least_one_suffix_character_and_at_most_thirty_total_characters_are_required(string id, string code, bool expected)
    {
        Assert.StartsWith("LOCK-CODE-", id);
        Assert.Equal(expected, InventoryLockReasons.IsCustom(code));
    }
}
