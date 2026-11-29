using FSCM.Application.Features.Inventory;
using FSCM.Application.Features.Stocktakes;

namespace FSCM.UnitTests.Inventory;

public sealed class StocktakeRulesTests
{
    [Theory]
    [InlineData(null)]
    [InlineData(-1d)]
    [InlineData(1.5)]
    public void Unentered_negative_and_fractional_counts_cannot_be_submitted(double? quantity)
    {
        Assert.Throws<InventoryOperationException>(() => StocktakeRules.ValidateSubmission(
            quantity is null ? null : (decimal)quantity, 10, "Đếm lại"));
    }

    [Fact]
    public void Zero_is_a_valid_count_but_a_difference_requires_a_reason()
    {
        StocktakeRules.ValidateSubmission(0, 10, "Thiếu hàng");
        StocktakeRules.ValidateSubmission(10, 10, null);
        Assert.Throws<InventoryOperationException>(() => StocktakeRules.ValidateSubmission(9, 10, " "));
    }

    [Theory]
    [InlineData(3, 4, 0)]
    [InlineData(4, 2, 3)]
    public void Approval_cannot_consume_reserved_or_locked_stock(int actual, int reserved, int locked)
    {
        Assert.Throws<InventoryOperationException>(() => StocktakeRules.ValidateProtectedStock(actual, reserved, locked));
    }

    [Fact]
    public void Stock_matching_reserved_and_locked_totals_is_allowed()
    {
        StocktakeRules.ValidateProtectedStock(5, 2, 3);
    }

    [Theory]
    [InlineData(1, 2, 1, 1)]
    [InlineData(1, 1, 2, 3)]
    public void A_changed_balance_or_batch_blocks_the_snapshot(int balanceBefore, int balanceNow, int batchBefore, int batchNow)
    {
        Assert.Throws<InventoryOperationException>(() => StocktakeRules.ValidateSnapshot(
            balanceBefore, balanceNow, batchBefore, batchNow, 10, 10));
    }

    [Fact]
    public void Quantity_change_is_detected_even_if_a_writer_forgot_to_increment_version()
    {
        Assert.Throws<InventoryOperationException>(() => StocktakeRules.ValidateSnapshot(1, 1, 1, 1, 10, 9));
    }
}
