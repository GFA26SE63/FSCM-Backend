using FSCM.Application.Features.DeliveryWaves;
using FSCM.Application.Features.Orders;
using FSCM.Domain.Entities;

namespace FSCM.UnitTests.Orders;

public sealed class DeliveryWaveRulesTests
{
    [Theory]
    [InlineData("Admin")]
    [InlineData("Operator")]
    public void Staff_can_approve_an_unchanged_pending_plan(string role) =>
        DeliveryWaveRules.RequireApproval(new DeliveryPlan { Version = 4 }, 4, role);

    [Fact]
    public void Retailer_cannot_approve_and_stale_staff_versions_are_rejected()
    {
        Assert.Throws<OrderOperationException>(() => DeliveryWaveRules.RequireApproval(new(), 1, "Retailer"));
        Assert.Throws<OrderOperationException>(() => DeliveryWaveRules.RequireApproval(new() { Version = 4 }, 3, "Admin"));
    }

    [Fact]
    public void Cannot_prepare_before_retailer_confirms_or_without_a_dated_warehouse()
    {
        Assert.Throws<OrderOperationException>(() => DeliveryWaveRules.RequirePreparation(new() { Status = "Approved" },
            new() { WarehouseId = Guid.NewGuid(), DeliveryDate = new(2026, 12, 12) }));
        Assert.Throws<OrderOperationException>(() => DeliveryWaveRules.RequirePreparation(new() { Status = "Confirmed" }, new()));
    }

    [Fact]
    public void A_DO_requires_staff_review_before_retailer_sees_the_quote()
    {
        var order = new SalesOrder { ParentSalesOrderId = Guid.NewGuid() };
        Assert.False(DeliveryWaveRules.IsQuoteVisible(order));
        order.ReviewedAt = DateTimeOffset.UtcNow;
        Assert.True(DeliveryWaveRules.IsQuoteVisible(order));
        Assert.True(DeliveryWaveRules.IsQuoteVisible(new SalesOrder()));
    }
}
