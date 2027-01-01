using FSCM.Application.Features.DeliveryWaves;
namespace FSCM.UnitTests.Orders;

[Trait("ProductionMethod", "DeliveryOperationsRules.ValidBooking(DateOnly? day, string? reference, DateTimeOffset? start, DateTimeOffset? end)")]
public sealed class DeliveryBookingTests
{
    private static readonly DateOnly Day = new(2027, 1, 11);
    private static readonly DateTimeOffset Start = new(2027, 1, 11, 2, 0, 0, TimeSpan.Zero);
    [Fact, Trait("CaseId", "DELIVERY-BOOKING-01"), Trait("Classification", "N")]
    public void Positive_window_on_the_Vietnam_delivery_day_is_valid() => Assert.True(DeliveryOperationsRules.ValidBooking(Day, "BOOK01", Start, Start.AddHours(1)));
    [Fact, Trait("CaseId", "DELIVERY-BOOKING-02"), Trait("Classification", "N")]
    public void Reference_length_is_measured_after_trimming() => Assert.True(DeliveryOperationsRules.ValidBooking(Day, "  BOOK01  ", Start, Start.AddHours(1)));
    [Fact, Trait("CaseId", "DELIVERY-BOOKING-03"), Trait("Classification", "A")]
    public void Blank_reference_is_invalid() => Assert.False(DeliveryOperationsRules.ValidBooking(Day, " ", Start, Start.AddHours(1)));
    [Fact, Trait("CaseId", "DELIVERY-BOOKING-04"), Trait("Classification", "A")]
    public void Start_on_a_different_local_date_is_invalid() => Assert.False(DeliveryOperationsRules.ValidBooking(Day.AddDays(1), "BOOK01", Start, Start.AddHours(1)));
    [Fact, Trait("CaseId", "DELIVERY-BOOKING-05"), Trait("Classification", "A")]
    public void End_before_start_is_invalid() => Assert.False(DeliveryOperationsRules.ValidBooking(Day, "BOOK01", Start, Start.AddMinutes(-1)));
    [Fact, Trait("CaseId", "DELIVERY-BOOKING-06"), Trait("Classification", "B")]
    public void Missing_delivery_day_is_invalid() => Assert.False(DeliveryOperationsRules.ValidBooking(null, "BOOK01", Start, Start.AddHours(1)));
    [Fact, Trait("CaseId", "DELIVERY-BOOKING-07"), Trait("Classification", "B")]
    public void Reference_at_100_characters_is_valid() => Assert.True(DeliveryOperationsRules.ValidBooking(Day, new string('a', 100), Start, Start.AddHours(1)));
    [Fact, Trait("CaseId", "DELIVERY-BOOKING-08"), Trait("Classification", "B")]
    public void Reference_at_101_characters_is_invalid() => Assert.False(DeliveryOperationsRules.ValidBooking(Day, new string('a', 101), Start, Start.AddHours(1)));
    [Fact, Trait("CaseId", "DELIVERY-BOOKING-09"), Trait("Classification", "B")]
    public void Exactly_24_hours_is_valid_even_when_end_is_on_the_next_day() => Assert.True(DeliveryOperationsRules.ValidBooking(Day, "BOOK01", Start, Start.AddHours(24)));
    [Fact, Trait("CaseId", "DELIVERY-BOOKING-10"), Trait("Classification", "B")]
    public void One_tick_over_24_hours_is_invalid() => Assert.False(DeliveryOperationsRules.ValidBooking(Day, "BOOK01", Start, Start.AddHours(24).AddTicks(1)));
}
