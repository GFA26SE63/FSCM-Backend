using FSCM.Application.Features.Orders;
using Xunit;

namespace FSCM.UnitTests.Orders;

public sealed class DeliveryRejectedStatusTests
{
    [Theory]
    [InlineData(0, OrderStatuses.DeliveryRejected)]
    [InlineData(1, OrderStatuses.Delivered)]
    public void Closed_order_status_depends_on_total_received(int received, string expected) =>
        Assert.Equal(expected, OrderStatuses.AfterAllPartsClosed(received));
}
