using FSCM.Application.Features.Complaints;

namespace FSCM.UnitTests.Complaints;

[Trait("ProductionMethod", "RequestSettlement.Calculate(decimal amount, decimal obligation, decimal confirmed, decimal refunded)")]
public sealed class RequestSettlementTests
{
    [Theory, Trait("Classification", "N")]
    [InlineData("SETTLEMENT-01", 500000, 1000000, 600000, 0, 400000, 100000)]
    [InlineData("SETTLEMENT-02", 100000, 1000000, 0, 0, 100000, 0)]
    [InlineData("SETTLEMENT-03", 100000, 1000000, 1000000, 0, 0, 100000)]
    [InlineData("SETTLEMENT-04", 100000, 900000, 1000000, 100000, 0, 100000)]
    [InlineData("SETTLEMENT-05", 100000, 900000, 1000000, 0, 0, 100000)]
    public void Adjustments_offset_debt_and_refund_only_the_new_paid_surplus(string caseId,
        decimal amount, decimal obligation, decimal confirmed, decimal refunded, decimal debtOffset, decimal refund) =>
        AssertSplit(caseId, amount, obligation, confirmed, refunded, debtOffset, refund);

    [Theory, Trait("Classification", "A")]
    [InlineData("SETTLEMENT-06", -1)]
    [InlineData("SETTLEMENT-07", 1000001)]
    public void An_adjustment_outside_the_remaining_obligation_is_rejected(string caseId, decimal amount)
    {
        Assert.StartsWith("SETTLEMENT-", caseId);
        var error = Assert.Throws<ComplaintOperationException>(() => RequestSettlement.Calculate(amount, 1000000, 600000, 0));
        Assert.Equal("validation_error", error.Code);
    }

    [Theory, Trait("Classification", "B")]
    [InlineData("SETTLEMENT-08", 0, 1000000, 1200000, 0, 0, 0)]
    [InlineData("SETTLEMENT-09", 1000000, 1000000, 600000, 0, 400000, 600000)]
    [InlineData("SETTLEMENT-10", 400000, 1000000, 600000, 0, 400000, 0)]
    public void Zero_full_obligation_and_exactly_exhausted_debt_keep_money_conserved(string caseId,
        decimal amount, decimal obligation, decimal confirmed, decimal refunded, decimal debtOffset, decimal refund) =>
        AssertSplit(caseId, amount, obligation, confirmed, refunded, debtOffset, refund);

    private static void AssertSplit(string caseId, decimal amount, decimal obligation, decimal confirmed,
        decimal refunded, decimal debtOffset, decimal refund)
    {
        Assert.StartsWith("SETTLEMENT-", caseId);
        var result = RequestSettlement.Calculate(amount, obligation, confirmed, refunded);
        Assert.Equal(debtOffset, result.DebtOffset);
        Assert.Equal(refund, result.Refund);
        Assert.Equal(amount, result.DebtOffset + result.Refund);
    }
}
