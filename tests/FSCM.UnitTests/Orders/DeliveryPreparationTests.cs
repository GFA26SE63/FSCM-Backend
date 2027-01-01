using System.Text.Json;
using FSCM.Application.Features.DeliveryWaves;
using FSCM.Application.Features.WarehouseConfiguration;

namespace FSCM.UnitTests.Orders;

[Trait("ProductionMethod", "DeliveryPreparationSettings.Parse(JsonElement value)")]
public sealed class DeliveryPreparationSettingsParseTests
{
    [Theory, Trait("Classification", "N")]
    [InlineData("PREP-PARSE-01", "{\"enabled\":true,\"leadHours\":24,\"retryMinutes\":15}", true, 24, 15)]
    [InlineData("PREP-PARSE-02", "{\"enabled\":false,\"leadHours\":0,\"retryMinutes\":60}", false, 0, 60)]
    public void Enabled_and_disabled_automation_preserve_the_configured_windows(string caseId, string json, bool enabled, int hours, int retry)
    {
        AssertSettings(caseId, json, enabled, hours, retry);
    }

    [Theory, Trait("Classification", "A")]
    [InlineData("PREP-PARSE-03", "{}")]
    [InlineData("PREP-PARSE-04", "{\"enabled\":true,\"leadHours\":\"24\",\"retryMinutes\":15}")]
    [InlineData("PREP-PARSE-05", "{\"enabled\":true,\"leadHours\":24.5,\"retryMinutes\":15}")]
    public void Missing_fields_string_hours_and_fractional_hours_are_rejected(string caseId, string json) => Reject(caseId, json);

    [Theory, Trait("Classification", "B")]
    [InlineData("PREP-PARSE-06", "{\"enabled\":true,\"leadHours\":169,\"retryMinutes\":15}")]
    [InlineData("PREP-PARSE-07", "{\"enabled\":true,\"leadHours\":-1,\"retryMinutes\":15}")]
    [InlineData("PREP-PARSE-08", "{\"enabled\":true,\"leadHours\":24,\"retryMinutes\":0}")]
    [InlineData("PREP-PARSE-10", "{\"enabled\":true,\"leadHours\":24,\"retryMinutes\":1441}")]
    public void Values_just_outside_the_preparation_and_retry_limits_are_rejected(string caseId, string json) => Reject(caseId, json);

    [Fact, Trait("CaseId", "PREP-PARSE-09"), Trait("Classification", "B")]
    public void The_maximum_preparation_and_retry_windows_are_accepted() =>
        AssertSettings("PREP-PARSE-09", "{\"enabled\":true,\"leadHours\":168,\"retryMinutes\":1440}", true, 168, 1440);

    private static void AssertSettings(string caseId, string json, bool enabled, int hours, int retry)
    {
        Assert.StartsWith("PREP-PARSE-", caseId);
        using var document = JsonDocument.Parse(json);
        var actual = DeliveryPreparationSettings.Parse(document.RootElement);
        Assert.Equal(new DeliveryPreparationSettings(enabled, hours, retry), actual);
        Assert.Equal(json, document.RootElement.GetRawText());
    }

    private static void Reject(string caseId, string json)
    {
        Assert.StartsWith("PREP-PARSE-", caseId);
        using var document = JsonDocument.Parse(json);
        var error = Assert.Throws<WarehouseConfigurationOperationException>(() => DeliveryPreparationSettings.Parse(document.RootElement));
        Assert.Equal("validation_error", error.Code);
        Assert.Equal(json, document.RootElement.GetRawText());
    }
}

[Trait("ProductionMethod", "DeliveryPreparationSettings.OpensAt(DateOnly? date, DateTimeOffset? slotStart = null)")]
public sealed class DeliveryPreparationWindowTests
{
    // Ten input combinations cover optional scheduling, disabled automation and calendar rollover.
    // The DateOnly minimum is a representation boundary, not an independent abnormal business rule;
    // this group therefore has no meaningful A case and remains incomplete under the N/A/B requirement.
    [Fact, Trait("CaseId", "PREP-WINDOW-01"), Trait("Classification", "N")]
    public void An_unbooked_date_opens_one_day_before_Vietnam_midnight() =>
        Assert.Equal(DateTimeOffset.Parse("2026-12-13T17:00:00Z"), new DeliveryPreparationSettings().OpensAt(new(2026, 12, 15)));

    [Fact, Trait("CaseId", "PREP-WINDOW-02"), Trait("Classification", "N")]
    public void A_booked_slot_overrides_the_start_of_the_delivery_day() =>
        Assert.Equal(DateTimeOffset.Parse("2026-12-14T07:00:00Z"), new DeliveryPreparationSettings().OpensAt(
            new(2026, 12, 15), DateTimeOffset.Parse("2026-12-15T14:00:00+07:00")));

    [Fact, Trait("CaseId", "PREP-WINDOW-03"), Trait("Classification", "B")]
    public void An_unscheduled_delivery_has_no_preparation_opening() =>
        Assert.Null(new DeliveryPreparationSettings().OpensAt(null));

    [Fact, Trait("CaseId", "PREP-WINDOW-04"), Trait("Classification", "B")]
    public void Zero_lead_hours_opens_exactly_at_the_booked_slot()
    {
        var slot = DateTimeOffset.Parse("2026-12-15T14:00:00+07:00");
        Assert.Equal(slot, new DeliveryPreparationSettings(LeadHours: 0).OpensAt(new(2026, 12, 15), slot));
    }

    [Fact, Trait("CaseId", "PREP-WINDOW-05"), Trait("Classification", "N")]
    public void Disabling_automation_does_not_change_the_manual_preparation_window() =>
        Assert.Equal(DateTimeOffset.Parse("2026-12-13T17:00:00Z"),
            new DeliveryPreparationSettings(Enabled: false).OpensAt(new(2026, 12, 15)));

    [Fact, Trait("CaseId", "PREP-WINDOW-06"), Trait("Classification", "B")]
    public void A_date_that_cannot_represent_Vietnam_midnight_in_DateTimeOffset_propagates_the_range_error() =>
        Assert.Throws<ArgumentOutOfRangeException>(() => new DeliveryPreparationSettings().OpensAt(DateOnly.MinValue));

    [Fact, Trait("CaseId", "PREP-WINDOW-07"), Trait("Classification", "B")]
    public void The_maximum_configured_lead_opens_seven_days_before_the_delivery_date() =>
        Assert.Equal(DateTimeOffset.Parse("2026-12-07T17:00:00Z"),
            new DeliveryPreparationSettings(LeadHours: 168).OpensAt(new(2026, 12, 15)));

    [Fact, Trait("CaseId", "PREP-WINDOW-08"), Trait("Classification", "B")]
    public void Preparation_for_New_Years_Day_opens_in_the_previous_year() =>
        Assert.Equal(DateTimeOffset.Parse("2026-12-30T17:00:00Z"), new DeliveryPreparationSettings().OpensAt(new(2027, 1, 1)));

    [Fact, Trait("CaseId", "PREP-WINDOW-09"), Trait("Classification", "B")]
    public void Preparation_for_March_first_uses_February_twenty_ninth_in_a_leap_year() =>
        Assert.Equal(DateTimeOffset.Parse("2028-02-28T17:00:00Z"), new DeliveryPreparationSettings().OpensAt(new(2028, 3, 1)));

    [Fact, Trait("CaseId", "PREP-WINDOW-10"), Trait("Classification", "B")]
    public void A_slot_without_a_delivery_date_does_not_schedule_preparation() =>
        Assert.Null(new DeliveryPreparationSettings().OpensAt(null, DateTimeOffset.Parse("2026-12-15T07:00:00Z")));
}

[Trait("ProductionMethod", "DeliveryPreparationSettings.Retryable(string? status)")]
public sealed class DeliveryPreparationRetryTests
{
    [Theory, Trait("Classification", "N")]
    [InlineData("PREP-RETRY-01", "Allocating")]
    [InlineData("PREP-RETRY-02", "OutOfStock")]
    [InlineData("PREP-RETRY-03", "AllocationFailed")]
    [InlineData("PREP-RETRY-04", "AllocationConflict")]
    public void Allocation_states_with_pending_or_failed_preparation_allow_retry(string caseId, string status)
    {
        Assert.StartsWith("PREP-RETRY-", caseId);
        Assert.True(DeliveryPreparationSettings.Retryable(status));
    }

    [Theory, Trait("Classification", "A")]
    [InlineData("PREP-RETRY-05", "Quoted")]
    [InlineData("PREP-RETRY-06", "PaymentPending")]
    [InlineData("PREP-RETRY-07", "Completed")]
    [InlineData("PREP-RETRY-08", "outofstock")]
    public void Later_workflow_states_and_noncanonical_statuses_cannot_retry_preparation(string caseId, string status)
    {
        Assert.StartsWith("PREP-RETRY-", caseId);
        Assert.False(DeliveryPreparationSettings.Retryable(status));
    }

    [Theory, Trait("Classification", "B")]
    [InlineData("PREP-RETRY-09", null)]
    [InlineData("PREP-RETRY-10", "")]
    public void An_absent_status_cannot_retry_preparation(string caseId, string? status)
    {
        Assert.StartsWith("PREP-RETRY-", caseId);
        Assert.False(DeliveryPreparationSettings.Retryable(status));
    }
}
