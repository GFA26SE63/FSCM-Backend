using System.Globalization;
using FSCM.Application.Features.Loyalty;
using FSCM.Domain.Entities;

namespace FSCM.UnitTests.Loyalty;

[Trait("ProductionMethod", "LoyaltyProgramSelection.PointsFor(decimal amount, decimal spendPerPoint)")]
public sealed class LoyaltyPointsCalculationTests
{
    [Theory, Trait("Classification", "N")]
    [InlineData("LP-POINTS-01", "1000", "100", "10")]
    [InlineData("LP-POINTS-02", "1001", "100", "10")]
    [InlineData("LP-POINTS-03", "50", "2.5", "20")]
    public void Whole_points_are_calculated_from_amount_and_conversion_rate(string caseId, string amount, string rate, string expected) =>
        AssertPoints(caseId, amount, rate, expected);

    [Theory, Trait("Classification", "A")]
    [InlineData("LP-POINTS-04", "-1", "100", "0")]
    [InlineData("LP-POINTS-05", "100", "-1", "0")]
    public void Negative_amounts_or_conversion_rates_produce_no_points(string caseId, string amount, string rate, string expected) =>
        AssertPoints(caseId, amount, rate, expected);

    [Fact, Trait("CaseId", "LP-POINTS-06"), Trait("Classification", "A")]
    public void A_quotient_outside_decimal_range_propagates_overflow() =>
        Assert.Throws<OverflowException>(() => LoyaltyProgramSelection.PointsFor(decimal.MaxValue, 0.1m));

    [Theory, Trait("Classification", "B")]
    [InlineData("LP-POINTS-07", "0", "100", "0")]
    [InlineData("LP-POINTS-08", "100", "0", "0")]
    [InlineData("LP-POINTS-09", "99.99", "100", "0")]
    [InlineData("LP-POINTS-10", "100", "100", "1")]
    public void Zero_inputs_and_the_first_whole_point_threshold_are_handled_exactly(string caseId, string amount, string rate, string expected) =>
        AssertPoints(caseId, amount, rate, expected);

    private static void AssertPoints(string caseId, string amount, string rate, string expected)
    {
        Assert.StartsWith("LP-POINTS-", caseId);
        Assert.Equal(decimal.Parse(expected, CultureInfo.InvariantCulture), LoyaltyProgramSelection.PointsFor(
            decimal.Parse(amount, CultureInfo.InvariantCulture), decimal.Parse(rate, CultureInfo.InvariantCulture)));
    }
}

[Trait("ProductionMethod", "LoyaltyProgramSelection.BestForAmount(IEnumerable<LoyaltyProgram> eligiblePrograms, decimal amount)")]
public sealed class LoyaltyProgramChoiceTests
{
    private static readonly Guid First = Guid.Parse("11111111-1111-1111-1111-111111111111");
    private static readonly Guid Second = Guid.Parse("22222222-2222-2222-2222-222222222222");

    [Fact, Trait("CaseId", "LP-SELECT-01"), Trait("Classification", "N")]
    public void The_program_awarding_more_whole_points_wins_over_lexical_code_order()
    {
        var morePoints = Program(First, "LP-002", 100m);
        var fewerPoints = Program(Second, "LP-001", 200m);
        AssertChoice([fewerPoints, morePoints], 1000m, morePoints);
    }

    [Fact, Trait("CaseId", "LP-SELECT-02"), Trait("Classification", "N")]
    public void Equal_rounded_points_use_ordinal_code_order_even_when_rates_differ()
    {
        var firstCode = Program(First, "LP-001", 70m);
        var betterRate = Program(Second, "LP-002", 60m);
        AssertChoice([betterRate, firstCode], 100m, firstCode);
    }

    [Fact, Trait("CaseId", "LP-SELECT-03"), Trait("Classification", "N")]
    public void Equal_points_and_codes_use_the_program_identifier_as_the_final_tie_breaker()
    {
        var firstId = Program(First, "LP-001", 100m);
        var secondId = Program(Second, "LP-001", 100m);
        AssertChoice([secondId, firstId], 1000m, firstId);
    }

    [Fact, Trait("CaseId", "LP-SELECT-04"), Trait("Classification", "A")]
    public void A_null_program_sequence_violates_the_nonnullable_collection_contract() =>
        Assert.Throws<ArgumentNullException>(() => LoyaltyProgramSelection.BestForAmount(null!, 100m));

    [Fact, Trait("CaseId", "LP-SELECT-05"), Trait("Classification", "A")]
    public void Programs_with_only_zero_or_negative_conversion_rates_are_not_selected() =>
        AssertChoice([Program(First, "LP-001", 0m), Program(Second, "LP-002", -100m)], 1000m, null);

    // LP-SELECT-06 retired: an incidental null-member dereference is not a policy rejection.
    [Fact, Trait("CaseId", "LP-SELECT-11"), Trait("Classification", "A")]
    public void An_eligibility_source_failure_does_not_return_a_partial_choice()
    {
        var failure = new InvalidOperationException("eligible programs unavailable");
        IEnumerable<LoyaltyProgram> Source()
        {
            yield return Program(First, "LP-001", 100m);
            throw failure;
        }
        var error = Assert.Throws<InvalidOperationException>(() => LoyaltyProgramSelection.BestForAmount(Source(), 1000m));
        Assert.Same(failure, error);
    }

    [Fact, Trait("CaseId", "LP-SELECT-07"), Trait("Classification", "B")]
    public void An_empty_program_sequence_returns_no_choice() => AssertChoice([], 100m, null);

    [Fact, Trait("CaseId", "LP-SELECT-08"), Trait("Classification", "B")]
    public void A_single_program_with_a_positive_fractional_rate_is_selected()
    {
        var program = Program(First, "LP-001", 0.01m);
        AssertChoice([program], 0.01m, program);
    }

    [Fact, Trait("CaseId", "LP-SELECT-09"), Trait("Classification", "B")]
    public void Zero_amount_uses_the_code_tie_breaker_without_awarding_points()
    {
        var a = Program(First, "LP-001", 200m);
        AssertChoice([Program(Second, "LP-002", 100m), a], 0m, a);
    }

    [Fact, Trait("CaseId", "LP-SELECT-10"), Trait("Classification", "B")]
    public void An_amount_just_below_every_first_point_threshold_uses_the_code_tie_breaker()
    {
        var a = Program(First, "LP-001", 200m);
        AssertChoice([Program(Second, "LP-002", 100m), a], 99.99m, a);
    }

    private static LoyaltyProgram Program(Guid id, string code, decimal rate) => new()
    { Id = id, Code = code, SpendAmountPerPoint = rate };

    private static void AssertChoice(LoyaltyProgram[] programs, decimal amount, LoyaltyProgram? expected)
    {
        var before = programs.Select(p => (p.Id, p.Code, p.SpendAmountPerPoint)).ToArray();
        Assert.Same(expected, LoyaltyProgramSelection.BestForAmount(programs, amount));
        Assert.Equal(before, programs.Select(p => (p.Id, p.Code, p.SpendAmountPerPoint)).ToArray());
    }
}
