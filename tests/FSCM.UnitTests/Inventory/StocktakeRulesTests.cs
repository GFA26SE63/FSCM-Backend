using FSCM.Application.Features.Inventory;
using FSCM.Application.Features.Stocktakes;

namespace FSCM.UnitTests.Inventory;

[Trait("ProductionMethod", "StocktakeRules.ValidateSubmission(decimal? actual, decimal system, string? reason)")]
public sealed class StocktakeSubmissionTests
{
    [Fact, Trait("CaseId", "ST-SUBMIT-01"), Trait("Classification", "N")]
    public void Matching_count_does_not_require_a_discrepancy_reason() =>
        StocktakeRules.ValidateSubmission(10m, 10m, null);

    [Fact, Trait("CaseId", "ST-SUBMIT-02"), Trait("Classification", "N")]
    public void A_surplus_with_a_reason_is_accepted() =>
        StocktakeRules.ValidateSubmission(12m, 10m, "Two cartons found");

    [Fact, Trait("CaseId", "ST-SUBMIT-03"), Trait("Classification", "N")]
    public void A_shortage_with_a_reason_is_accepted() =>
        StocktakeRules.ValidateSubmission(9m, 10m, "One carton missing");

    [Fact, Trait("CaseId", "ST-SUBMIT-04"), Trait("Classification", "A")]
    public void An_unentered_count_is_rejected_even_when_a_reason_is_present() => Reject(null, 10m, "Recounted");

    [Fact, Trait("CaseId", "ST-SUBMIT-05"), Trait("Classification", "A")]
    public void A_negative_count_is_rejected_even_when_a_reason_is_present() => Reject(-1m, 10m, "Recounted");

    [Fact, Trait("CaseId", "ST-SUBMIT-06"), Trait("Classification", "A")]
    public void A_fractional_carton_count_is_rejected_even_when_a_reason_is_present() => Reject(1.5m, 10m, "Recounted");

    [Fact, Trait("CaseId", "ST-SUBMIT-07"), Trait("Classification", "A")]
    public void A_discrepancy_cannot_use_a_whitespace_reason() => Reject(9m, 10m, " \t ");

    [Fact, Trait("CaseId", "ST-SUBMIT-08"), Trait("Classification", "B")]
    public void An_explicit_zero_count_can_submit_a_complete_shortage() =>
        StocktakeRules.ValidateSubmission(0m, 10m, "No cartons remain");

    [Fact, Trait("CaseId", "ST-SUBMIT-09"), Trait("Classification", "B")]
    public void Exactly_the_maximum_whole_carton_count_is_accepted() =>
        StocktakeRules.ValidateSubmission(999_999_999m, 999_999_999m, null);

    [Fact, Trait("CaseId", "ST-SUBMIT-10"), Trait("Classification", "B")]
    public void One_carton_above_the_maximum_is_rejected() => Reject(1_000_000_000m, 10m, "Recounted");

    private static void Reject(decimal? actual, decimal system, string? reason)
    {
        var error = Assert.Throws<InventoryOperationException>(() => StocktakeRules.ValidateSubmission(actual, system, reason));
        Assert.Equal("validation_error", error.Code);
    }
}

// Each row is one independent input combination, including numeric range and whole-carton checks.
[Trait("ProductionMethod", "StocktakeRules.ValidateCount(decimal? quantity)")]
public sealed class StocktakeCountTests
{
    [Fact, Trait("CaseId", "ST-COUNT-01"), Trait("Classification", "N")]
    public void An_unentered_count_can_be_saved_before_submission() => StocktakeRules.ValidateCount(null);

    [Fact, Trait("CaseId", "ST-COUNT-02"), Trait("Classification", "N")]
    public void A_whole_carton_count_within_the_range_can_be_saved() => StocktakeRules.ValidateCount(123m);

    [Fact, Trait("CaseId", "ST-COUNT-03"), Trait("Classification", "A")]
    public void A_fractional_carton_cannot_be_saved() => Reject(1.5m);

    [Fact, Trait("CaseId", "ST-COUNT-04"), Trait("Classification", "B")]
    public void Zero_cartons_can_be_saved() => StocktakeRules.ValidateCount(0m);

    [Fact, Trait("CaseId", "ST-COUNT-05"), Trait("Classification", "B")]
    public void The_maximum_carton_count_can_be_saved() => StocktakeRules.ValidateCount(999_999_999m);

    [Theory, Trait("Classification", "B")]
    [InlineData("ST-COUNT-06", -1d)]
    [InlineData("ST-COUNT-07", 1_000_000_000d)]
    public void Whole_cartons_outside_the_allowed_range_cannot_be_saved(string caseId, double quantity)
    {
        Assert.StartsWith("ST-COUNT-", caseId);
        Reject((decimal)quantity);
    }

    [Fact, Trait("CaseId", "ST-COUNT-08"), Trait("Classification", "A")]
    public void The_decimal_maximum_cannot_be_treated_as_a_supported_carton_count() => Reject(decimal.MaxValue);

    [Fact, Trait("CaseId", "ST-COUNT-09"), Trait("Classification", "A")]
    public void The_decimal_minimum_cannot_be_treated_as_a_supported_carton_count() => Reject(decimal.MinValue);

    [Fact, Trait("CaseId", "ST-COUNT-10"), Trait("Classification", "A")]
    public void A_fraction_just_below_the_upper_limit_cannot_round_into_a_whole_carton() => Reject(999_999_998.9999m);

    private static void Reject(decimal? quantity)
    {
        var error = Assert.Throws<InventoryOperationException>(() => StocktakeRules.ValidateCount(quantity));
        Assert.Equal("validation_error", error.Code);
    }
}

[Trait("ProductionMethod", "StocktakeRules.ValidateProtectedStock(decimal actual, decimal reserved, decimal locked)")]
public sealed class StocktakeProtectedStockTests
{
    [Fact, Trait("CaseId", "ST-PROTECTED-01"), Trait("Classification", "N")]
    public void Stock_above_the_combined_protected_total_is_allowed() => StocktakeRules.ValidateProtectedStock(6m, 2m, 3m);

    [Theory, Trait("Classification", "N")]
    [InlineData("ST-PROTECTED-05", 6, 2, 0)]
    [InlineData("ST-PROTECTED-06", 6, 0, 3)]
    [InlineData("ST-PROTECTED-07", 6, 0, 0)]
    public void Surplus_stock_is_allowed_for_reserved_only_locked_only_and_unprotected_balances(string caseId, int actual, int reserved, int locked)
    {
        Assert.StartsWith("ST-PROTECTED-", caseId);
        StocktakeRules.ValidateProtectedStock(actual, reserved, locked);
    }

    [Theory, Trait("Classification", "A")]
    [InlineData("ST-PROTECTED-02", 3, 4, 0)]
    [InlineData("ST-PROTECTED-03", 4, 2, 3)]
    [InlineData("ST-PROTECTED-08", 3, 0, 4)]
    [InlineData("ST-PROTECTED-09", 1, 2, 3)]
    public void Neither_reserved_stock_nor_combined_reserved_and_locked_stock_can_be_consumed(string caseId, int actual, int reserved, int locked)
    {
        Assert.StartsWith("ST-PROTECTED-", caseId);
        var error = Assert.Throws<InventoryOperationException>(() => StocktakeRules.ValidateProtectedStock(actual, reserved, locked));
        Assert.Equal("conflict", error.Code);
    }

    [Fact, Trait("CaseId", "ST-PROTECTED-04"), Trait("Classification", "B")]
    public void Exactly_the_combined_protected_total_is_allowed() => StocktakeRules.ValidateProtectedStock(5m, 2m, 3m);

    [Fact, Trait("CaseId", "ST-PROTECTED-10"), Trait("Classification", "B")]
    public void An_empty_unprotected_balance_is_allowed() => StocktakeRules.ValidateProtectedStock(0m, 0m, 0m);
}

[Trait("ProductionMethod", "StocktakeRules.ValidateSnapshot(int balanceBefore, int balanceNow, int batchBefore, int batchNow, decimal physicalBefore, decimal physicalNow)")]
public sealed class StocktakeSnapshotTests
{
    [Fact, Trait("CaseId", "ST-SNAPSHOT-01"), Trait("Classification", "N")]
    public void An_unchanged_balance_batch_and_quantity_are_accepted() =>
        StocktakeRules.ValidateSnapshot(1, 1, 2, 2, 10m, 10m);

    [Fact, Trait("CaseId", "ST-SNAPSHOT-05"), Trait("Classification", "N")]
    public void Matching_initial_versions_with_physical_stock_are_accepted() =>
        StocktakeRules.ValidateSnapshot(0, 0, 0, 0, 20m, 20m);

    [Fact, Trait("CaseId", "ST-SNAPSHOT-06"), Trait("Classification", "B")]
    public void A_matching_empty_stock_snapshot_is_accepted() =>
        StocktakeRules.ValidateSnapshot(1, 1, 2, 2, 0m, 0m);

    [Theory, Trait("Classification", "A")]
    [InlineData("ST-SNAPSHOT-02", 1, 2, 1, 1, 10, 10)]
    [InlineData("ST-SNAPSHOT-03", 1, 1, 2, 3, 10, 10)]
    [InlineData("ST-SNAPSHOT-04", 1, 1, 1, 1, 10, 9)]
    [InlineData("ST-SNAPSHOT-07", 1, 2, 1, 2, 10, 10)]
    [InlineData("ST-SNAPSHOT-08", 1, 2, 1, 1, 10, 9)]
    [InlineData("ST-SNAPSHOT-09", 1, 1, 1, 2, 10, 9)]
    [InlineData("ST-SNAPSHOT-10", 1, 2, 1, 2, 10, 9)]
    public void Changing_any_snapshot_component_requires_a_new_count(string caseId, int balanceBefore, int balanceNow,
        int batchBefore, int batchNow, int physicalBefore, int physicalNow)
    {
        Assert.StartsWith("ST-SNAPSHOT-", caseId);
        var error = Assert.Throws<InventoryOperationException>(() => StocktakeRules.ValidateSnapshot(
            balanceBefore, balanceNow, batchBefore, batchNow, physicalBefore, physicalNow));
        Assert.Equal("conflict", error.Code);
    }
}
