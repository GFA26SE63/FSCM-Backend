using FSCM.Application.Features.DeliveryWaves;
using FSCM.Application.Features.Orders;
namespace FSCM.UnitTests.Orders;

[Trait("ProductionMethod", "DeliveryOperationsRules.CheckQuantities(IReadOnlyCollection<decimal> quantities, decimal minimumCartons, int maximumDeliveries)")]
public sealed class DeliveryQuantityRuleTests
{
    [Fact, Trait("CaseId", "DELIVERY-QUANTITY-01"), Trait("Classification", "N")]
    public void Quantities_above_minimum_with_room_below_maximum_have_no_issues() => Assert.Empty(DeliveryOperationsRules.CheckQuantities([10, 12], 5, 3));
    [Fact, Trait("CaseId", "DELIVERY-QUANTITY-02"), Trait("Classification", "N")]
    public void Zero_minimum_disables_the_minimum_delivery_warning() => Assert.Empty(DeliveryOperationsRules.CheckQuantities([1, 2], 0, 3));
    [Fact, Trait("CaseId", "DELIVERY-QUANTITY-03"), Trait("Classification", "A")]
    public void Excess_delivery_count_is_a_hard_block() => Assert.Equal(new DeliveryOperationIssue("maximum_deliveries", "Có 2 đợt giao, vượt mức tối đa 1.", true), Assert.Single(DeliveryOperationsRules.CheckQuantities([10, 12], 5, 1)));
    [Fact, Trait("CaseId", "DELIVERY-QUANTITY-04"), Trait("Classification", "A")]
    public void Quantity_below_minimum_is_an_approval_warning() => Assert.Equal(new DeliveryOperationIssue("minimum_delivery", "Có đợt nhỏ hơn mức giao tối thiểu 5 thùng; cần lý do duyệt ngoại lệ.", false), Assert.Single(DeliveryOperationsRules.CheckQuantities([4], 5, 3)));
    [Fact, Trait("CaseId", "DELIVERY-QUANTITY-05"), Trait("Classification", "A")]
    public void Simultaneous_violations_produce_both_ordered_issues()
        => Assert.Equal(new[] { new DeliveryOperationIssue("maximum_deliveries", "Có 2 đợt giao, vượt mức tối đa 1.", true), new DeliveryOperationIssue("minimum_delivery", "Có đợt nhỏ hơn mức giao tối thiểu 5 thùng; cần lý do duyệt ngoại lệ.", false) }, DeliveryOperationsRules.CheckQuantities([6, 4], 5, 1));
    [Fact, Trait("CaseId", "DELIVERY-QUANTITY-06"), Trait("Classification", "B")]
    public void Empty_delivery_list_has_no_quantity_issues() => Assert.Empty(DeliveryOperationsRules.CheckQuantities([], 5, 3));
    [Fact, Trait("CaseId", "DELIVERY-QUANTITY-07"), Trait("Classification", "B")]
    public void Count_exactly_at_the_maximum_is_allowed() => Assert.Empty(DeliveryOperationsRules.CheckQuantities([10, 12], 5, 2));
    [Fact, Trait("CaseId", "DELIVERY-QUANTITY-08"), Trait("Classification", "B")]
    public void Quantity_exactly_at_the_minimum_is_allowed() => Assert.Empty(DeliveryOperationsRules.CheckQuantities([5], 5, 3));
    [Fact, Trait("CaseId", "DELIVERY-QUANTITY-09"), Trait("Classification", "B")]
    public void Reaching_the_delivery_limit_does_not_turn_a_minimum_warning_into_a_count_block()
        => Assert.Equal(new DeliveryOperationIssue("minimum_delivery", "Có đợt nhỏ hơn mức giao tối thiểu 5 thùng; cần lý do duyệt ngoại lệ.", false),
            Assert.Single(DeliveryOperationsRules.CheckQuantities([4, 10], 5, 2)));
    [Fact, Trait("CaseId", "DELIVERY-QUANTITY-10"), Trait("Classification", "B")]
    public void Excess_delivery_count_does_not_create_a_minimum_warning_for_quantities_at_the_minimum()
        => Assert.Equal(new DeliveryOperationIssue("maximum_deliveries", "Có 2 đợt giao, vượt mức tối đa 1.", true),
            Assert.Single(DeliveryOperationsRules.CheckQuantities([5, 5], 5, 1)));
}

// No abnormal date contract exists for this nullable calendar comparison; four real cases only.
[Trait("ProductionMethod", "DeliveryOperationsRules.DeadlinePassed(DateOnly? deadline, DateTimeOffset now)")]
public sealed class DeliveryCalendarDeadlineTests
{
    [Fact, Trait("CaseId", "DELIVERY-CALENDAR-01"), Trait("Classification", "N")]
    public void No_deadline_never_passes() => Assert.False(DeliveryOperationsRules.DeadlinePassed(null, new(2027, 1, 12, 3, 0, 0, TimeSpan.Zero)));
    [Fact, Trait("CaseId", "DELIVERY-CALENDAR-02"), Trait("Classification", "N")]
    public void Future_calendar_deadline_has_not_passed() => Assert.False(DeliveryOperationsRules.DeadlinePassed(new(2027, 1, 20), new(2027, 1, 11, 3, 0, 0, TimeSpan.Zero)));
    [Fact, Trait("CaseId", "DELIVERY-CALENDAR-03"), Trait("Classification", "B")]
    public void Last_tick_of_the_Vietnam_deadline_day_is_still_inclusive() => Assert.False(DeliveryOperationsRules.DeadlinePassed(new(2027, 1, 11), new DateTimeOffset(2027, 1, 12, 0, 0, 0, TimeSpan.FromHours(7)).AddTicks(-1)));
    [Fact, Trait("CaseId", "DELIVERY-CALENDAR-04"), Trait("Classification", "B")]
    public void First_instant_of_the_following_Vietnam_day_has_passed() => Assert.True(DeliveryOperationsRules.DeadlinePassed(new(2027, 1, 11), new(2027, 1, 12, 0, 0, 0, TimeSpan.FromHours(7))));
}

// Successful void validation has no observable result or side effect to assert; do not invent Normal cases.
[Trait("ProductionMethod", "DeliveryOperationsRules.ValidateTerms(DeliveryPlanTerms terms)")]
public sealed class DeliveryTermsValidationTests
{
    private static void Invalid(DeliveryPlanTerms terms, string message = "Điều kiện giao không hợp lệ: giữ nguồn 1–720 giờ, tối đa 1–100 đợt và số thùng nguyên không âm.")
    { var error = Assert.Throws<OrderOperationException>(() => DeliveryOperationsRules.ValidateTerms(terms)); Assert.Equal("validation_error", error.Code); Assert.Equal(message, error.Message); }
    [Theory, InlineData("DELIVERY-TERMS-01", 0), InlineData("DELIVERY-TERMS-02", 721), Trait("Classification", "B")]
    public void Hold_hours_just_outside_inclusive_range_are_rejected(string caseId, int hours) => Invalid(new() { HoldHours = hours });
    [Theory, InlineData("DELIVERY-TERMS-03", 0), InlineData("DELIVERY-TERMS-04", 101), Trait("Classification", "B")]
    public void Maximum_deliveries_just_outside_inclusive_range_are_rejected(string caseId, int count) => Invalid(new() { MaximumDeliveries = count });
    [Fact, Trait("CaseId", "DELIVERY-TERMS-05"), Trait("Classification", "B")]
    public void Negative_minimum_delivery_is_rejected() => Invalid(new() { MinimumDeliveryCartons = -1 });
    [Fact, Trait("CaseId", "DELIVERY-TERMS-06"), Trait("Classification", "A")]
    public void Fractional_minimum_delivery_is_rejected() => Invalid(new() { MinimumDeliveryCartons = .5m });
    [Fact, Trait("CaseId", "DELIVERY-TERMS-07"), Trait("Classification", "A")]
    public void Unsupported_expiry_action_is_rejected() => Invalid(new() { ExpiryAction = "Ignore" });
    [Fact, Trait("CaseId", "DELIVERY-TERMS-08"), Trait("Classification", "A")]
    public void Automatic_cancellation_requires_a_latest_arrival_date() => Invalid(new() { ExpiryAction = "AutoCancel" }, "Tự hủy phần thiếu cần có hạn nhận hàng cuối cùng.");
}
