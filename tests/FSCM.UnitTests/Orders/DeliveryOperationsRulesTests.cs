using FSCM.Application.Features.DeliveryWaves;

namespace FSCM.UnitTests.Orders;

public sealed class DeliveryOperationsRulesTests
{
    private static readonly Guid Product = Guid.Parse("10000000-0000-0000-0000-000000000001");
    private static readonly Guid Warehouse = Guid.Parse("20000000-0000-0000-0000-000000000001");
    private static readonly DateOnly Day = new(2026, 12, 15);
    private static DeliveryCustomerWave Wave(decimal quantity = 10) => new(Warehouse, Day, [new(Product, quantity)], null, null);

    [Theory]
    [InlineData(false, true)]
    [InlineData(true, false)]
    public void Warehouse_only_change_preserves_customer_agreement_unless_customer_collects(bool pickup, bool same)
    {
        var original = DeliveryOperationsRules.CustomerSignature([Wave()], pickup);
        var changed = DeliveryOperationsRules.CustomerSignature([Wave() with { WarehouseId = Guid.NewGuid() }], pickup);
        Assert.Equal(same, original == changed);
    }

    [Fact]
    public void Per_delivery_quantity_date_split_and_booking_changes_require_new_agreement()
    {
        var original = DeliveryOperationsRules.CustomerSignature([Wave()], false);
        foreach (var changed in new DeliveryCustomerWave[][] {
            [Wave(9)], [Wave() with { DeliveryDate = Day.AddDays(1) }], [Wave(6), Wave(4)],
            [Wave() with { SlotStart = DateTimeOffset.Parse("2026-12-15T09:00:00+07:00"), SlotEnd = DateTimeOffset.Parse("2026-12-15T10:00:00+07:00") }] })
            Assert.NotEqual(original, DeliveryOperationsRules.CustomerSignature(changed, false));
    }

    [Fact]
    public void Presentation_order_does_not_change_a_customer_agreement()
    {
        var a = Wave(6); var b = Wave(4) with { DeliveryDate = Day.AddDays(1) };
        Assert.Equal(DeliveryOperationsRules.CustomerSignature([a, b], false), DeliveryOperationsRules.CustomerSignature([b, a], false));
    }

    [Fact]
    public void Deadline_is_inclusive_in_Vietnam_and_extension_request_does_not_extend_accepted_deadline()
    {
        Assert.False(DeliveryOperationsRules.DeadlinePassed(Day, DateTimeOffset.Parse("2026-12-15T23:59:59+07:00")));
        Assert.True(DeliveryOperationsRules.DeadlinePassed(Day, DateTimeOffset.Parse("2026-12-16T00:00:00+07:00")));
        Assert.False(DeliveryOperationsRules.DeadlinePassed(null, DateTimeOffset.Parse("2026-12-16T00:00:00+07:00")));
    }

    [Fact]
    public void Booking_requires_a_reference_and_a_positive_window_on_the_delivery_day()
    {
        var start = DateTimeOffset.Parse("2026-12-15T09:00:00+07:00");
        Assert.True(DeliveryOperationsRules.ValidBooking(Day, "DC-123", start, start.AddHours(1)));
        Assert.False(DeliveryOperationsRules.ValidBooking(Day, "", start, start.AddHours(1)));
        Assert.False(DeliveryOperationsRules.ValidBooking(Day, "DC-123", start, start));
        Assert.False(DeliveryOperationsRules.ValidBooking(Day.AddDays(1), "DC-123", start, start.AddHours(1)));
    }

    [Fact]
    public void Minimum_delivery_warning_is_distinct_from_hard_maximum_delivery_limit()
    {
        var issues = DeliveryOperationsRules.CheckQuantities([6m, 4m], minimumCartons: 5, maximumDeliveries: 1);
        Assert.Contains(issues, x => x.Code == "minimum_delivery" && !x.BlocksWithoutCorrection);
        Assert.Contains(issues, x => x.Code == "maximum_deliveries" && x.BlocksWithoutCorrection);
        Assert.Empty(DeliveryOperationsRules.CheckQuantities([10m], 5, 1));
    }
}
