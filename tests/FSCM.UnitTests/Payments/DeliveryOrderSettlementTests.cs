using FSCM.Application.Features.Payments;
using FSCM.Domain.Entities;

namespace FSCM.UnitTests.Payments;

public sealed class DeliveryOrderSettlementTests
{
    [Theory]
    [InlineData(1_000_000)]
    [InlineData(4_000_001)]
    public void A_DO_rejects_every_amount_other_than_its_full_payable_balance(decimal amount)
    {
        var order = new SalesOrder { ParentSalesOrderId = Guid.NewGuid() };
        var payment = new Payment { AdjustedAmount = 4_000_000 };
        Assert.Throws<PaymentOperationException>(() => DeliveryOrderSettlement.RequireFull(order, payment, amount, 0));
    }

    [Fact]
    public void A_DO_accepts_full_adjusted_value_and_never_collects_while_disputed()
    {
        var order = new SalesOrder { ParentSalesOrderId = Guid.NewGuid() };
        var payment = new Payment { Amount = 4_000_000, AdjustedAmount = 3_500_000 };
        DeliveryOrderSettlement.RequireFull(order, payment, 3_500_000, 0);
        Assert.Throws<PaymentOperationException>(() => DeliveryOrderSettlement.RequireFull(order, payment, 3_000_000, 500_000));
    }

    [Fact]
    public void Existing_legacy_partial_receipts_remain_compatible() =>
        DeliveryOrderSettlement.RequireFull(new(), new() { AdjustedAmount = 4_000_000 }, 1_000_000, 0);
}
