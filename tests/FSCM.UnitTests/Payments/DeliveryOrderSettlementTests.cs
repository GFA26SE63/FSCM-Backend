using System.Globalization;
using FSCM.Application.Features.Payments;
using FSCM.Domain.Entities;

namespace FSCM.UnitTests.Payments;

// Replaces the two-row legacy theory and two multi-Act/acceptance-only facts.
// Collection supports two decimal places (PaymentService.ValidateAmount); PayOS's
// separate whole-VND constraint is not the contract of this pure settlement guard.
[Trait("ProductionMethod", "DeliveryOrderSettlement.RequireFull(SalesOrder order, Payment payment, decimal amount, decimal disputed)")]
public sealed class DeliveryOrderSettlementTests
{
    [Theory, Trait("Classification", "N")]
    [InlineData("DO-FULL-01", false, "1000", "0", "300", "0")]
    [InlineData("DO-FULL-02", true, "1000", "300", "700", "0")]
    [InlineData("DO-FULL-03", true, "800", "0", "800", "0")]
    public void Legacy_partial_collection_and_full_adjusted_DO_balances_are_accepted(
        string id, bool deliveryOrder, string adjusted, string confirmed, string amount, string disputed) =>
        Check(id, deliveryOrder, adjusted, confirmed, amount, disputed, rejected: false);

    [Theory, Trait("Classification", "A")]
    [InlineData("DO-FULL-04", true, "1000", "300", "699.99", "0")]
    [InlineData("DO-FULL-05", true, "1000", "300", "700.01", "0")]
    [InlineData("DO-FULL-06", true, "1000", "300", "700", "0.01")]
    public void Underpayment_overpayment_and_an_open_dispute_are_rejected(
        string id, bool deliveryOrder, string adjusted, string confirmed, string amount, string disputed) =>
        Check(id, deliveryOrder, adjusted, confirmed, amount, disputed, rejected: true);

    [Theory, Trait("Classification", "B")]
    [InlineData("DO-FULL-07", true, "1000", "1000", "0", "0", true)]
    [InlineData("DO-FULL-08", true, "1000", "1000.01", "0", "0", true)]
    [InlineData("DO-FULL-09", true, "1000", "300", "0", "0", true)]
    [InlineData("DO-FULL-10", true, "1000", "999.99", "0.01", "0", false)]
    public void Zero_negative_or_smallest_supported_outstanding_amounts_follow_the_full_balance_rule(
        string id, bool deliveryOrder, string adjusted, string confirmed, string amount, string disputed, bool rejected) =>
        Check(id, deliveryOrder, adjusted, confirmed, amount, disputed, rejected);

    private static void Check(string id, bool deliveryOrder, string adjusted, string confirmed,
        string amount, string disputed, bool rejected)
    {
        Assert.StartsWith("DO-FULL-", id);
        var parent = Guid.Parse("94000000-0000-0000-0000-000000000001");
        var order = new SalesOrder { ParentSalesOrderId = deliveryOrder ? parent : null };
        var payment = new Payment { Amount = 1000m, AdjustedAmount = Money(adjusted), ConfirmedAmount = Money(confirmed) };
        var before = (order.ParentSalesOrderId, payment.Amount, payment.AdjustedAmount, payment.ConfirmedAmount);

        var error = Record.Exception(() => DeliveryOrderSettlement.RequireFull(order, payment, Money(amount), Money(disputed)));

        if (rejected)
        {
            var conflict = Assert.IsType<PaymentOperationException>(error);
            Assert.Equal("conflict", conflict.Code);
            Assert.Equal("Mỗi DO phải được thanh toán trọn khoản phải thu; xử lý xong khiếu nại trước khi thanh toán.", conflict.Message);
        }
        else Assert.Null(error);
        Assert.Equal(before, (order.ParentSalesOrderId, payment.Amount, payment.AdjustedAmount, payment.ConfirmedAmount));
    }
    private static decimal Money(string value) => decimal.Parse(value, CultureInfo.InvariantCulture);
}
