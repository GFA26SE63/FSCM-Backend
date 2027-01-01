using FSCM.Application.Features.WarehouseConfiguration;
using FSCM.Application.Features.ProductionPlanning;
using System.Text.Json;
using static FSCM.UnitTests.WarehouseConfiguration.WarehouseFixture;
namespace FSCM.UnitTests.WarehouseConfiguration;

[Trait("ProductionMethod", "BackgroundJobSettings.ReadAsync<T>(string key, CancellationToken ct)")]
public sealed class BackgroundJobReadTests
{
    private static void Row(WarehouseFixture f, string key, string json)
        => f.Store.Configurations.Add(new() { Id = Guid.Parse("b9000000-0000-0000-0000-000000000090"), ConfigKey = key, ConfigValue = json, Description = "Job settings", ValueType = "object", Version = 1, IsActive = true, EffectiveFrom = DateTimeOffset.UnixEpoch });
    private static Task<T> Read<T>(WarehouseFixture f, string key) => new BackgroundJobSettings(f.Store).ReadAsync<T>(key, f.Token);
    private static void NoWrites(WarehouseFixture f, string key)
    { f.NoWrites(); Assert.Empty(f.Store.AddedConfigurations); var call = Assert.Single(f.Store.Calls); Assert.Equal("FindCurrentConfigurationAsync", call.Method); Assert.Equal(key, call.Argument); }
    [Fact, Trait("CaseId", "BACKGROUND-JOB-READ-01"), Trait("Classification", "N")]
    public async Task Allocation_recovery_reader_returns_the_live_enabled_flag()
    {
        using var f = new WarehouseFixture(); const string key = BackgroundJobSettings.AllocationRecoveryKey; Row(f, key, "{\"enabled\":true}"); Assert.Equal(new AllocationRecoverySettings(true), await Read<AllocationRecoverySettings>(f, key)); NoWrites(f, key);
    }

    [Fact, Trait("CaseId", "BACKGROUND-JOB-READ-02"), Trait("Classification", "N")]
    public async Task Production_planning_reader_preserves_the_configured_fiscal_calendar()
    {
        using var f = new WarehouseFixture(); const string key = BackgroundJobSettings.ProductionPlanningKey; Row(f, key, "{\"enabled\":true,\"fiscalYears\":[{\"code\":\"FY2027\",\"startDate\":\"2027-01-01\",\"endDate\":\"2027-12-31\",\"closingAt\":\"2028-01-01T00:00:00+07:00\"}]}");
        var result = await Read<ProductionPlanningSettings>(f, key); Assert.True(result.Enabled); Assert.Null(result.Period); Assert.Equal(1, result.FiscalYearStartMonth); Assert.Equal(new FiscalYearSetting("FY2027", new(2027, 1, 1), new(2027, 12, 31), new(2028, 1, 1, 0, 0, 0, TimeSpan.FromHours(7))), Assert.Single(result.FiscalYears!)); NoWrites(f, key);
    }

    [Fact, Trait("CaseId", "BACKGROUND-JOB-READ-03"), Trait("Classification", "N")]
    public async Task Date_tracker_reader_returns_the_live_zone_time_and_disabled_flag()
    {
        using var f = new WarehouseFixture(); const string key = BackgroundJobSettings.DateTrackerKey; Row(f, key, "{\"enabled\":false,\"timeZone\":\"UTC\",\"runAtLocalTime\":\"09:15\"}"); Assert.Equal(new DateTrackerSettings(false, "UTC", "09:15"), await Read<DateTrackerSettings>(f, key)); NoWrites(f, key);
    }

    [Fact, Trait("CaseId", "BACKGROUND-JOB-READ-04"), Trait("Classification", "N")]
    public async Task Inventory_outbox_reader_returns_poll_interval_and_batch_size()
    {
        using var f = new WarehouseFixture(); const string key = BackgroundJobSettings.InventoryOutboxKey; Row(f, key, "{\"enabled\":true,\"pollIntervalSeconds\":30,\"batchSize\":100}"); Assert.Equal(new InventoryOutboxSettings(true, 30, 100), await Read<InventoryOutboxSettings>(f, key)); NoWrites(f, key);
    }

    [Fact, Trait("CaseId", "BACKGROUND-JOB-READ-05"), Trait("Classification", "N")]
    public async Task Order_deadline_reader_returns_both_timing_values()
    {
        using var f = new WarehouseFixture(); const string key = BackgroundJobSettings.OrderDeadlineKey; Row(f, key, "{\"enabled\":false,\"pollIntervalMinutes\":5,\"prepaidPaymentWindowDays\":3}"); Assert.Equal(new OrderDeadlineSettings(false, 5, 3), await Read<OrderDeadlineSettings>(f, key)); NoWrites(f, key);
    }

    [Fact, Trait("CaseId", "BACKGROUND-JOB-READ-06"), Trait("Classification", "A")]
    public async Task Missing_required_setting_is_reported_instead_of_using_defaults()
    {
        using var f = new WarehouseFixture(); const string key = BackgroundJobSettings.AllocationRecoveryKey; var error = await Assert.ThrowsAsync<InvalidOperationException>(() => Read<AllocationRecoverySettings>(f, key)); Assert.Equal("Required database setting 'jobs.allocation_recovery' is missing.", error.Message); NoWrites(f, key);
    }

    [Fact, Trait("CaseId", "BACKGROUND-JOB-READ-07"), Trait("Classification", "A")]
    public async Task Saved_array_cannot_be_deserialized_as_outbox_settings()
    {
        using var f = new WarehouseFixture(); const string key = BackgroundJobSettings.InventoryOutboxKey; Row(f, key, "[]"); await Assert.ThrowsAnyAsync<JsonException>(() => Read<InventoryOutboxSettings>(f, key)); NoWrites(f, key);
    }

    [Fact, Trait("CaseId", "BACKGROUND-JOB-READ-08"), Trait("Classification", "A")]
    public async Task Wrong_enabled_JSON_type_is_not_silently_coerced()
    {
        using var f = new WarehouseFixture(); const string key = BackgroundJobSettings.AllocationRecoveryKey; Row(f, key, "{\"enabled\":\"yes\"}"); await Assert.ThrowsAnyAsync<JsonException>(() => Read<AllocationRecoverySettings>(f, key)); NoWrites(f, key);
    }

    [Fact, Trait("CaseId", "BACKGROUND-JOB-READ-09"), Trait("Classification", "B")]
    public async Task JSON_null_is_reported_as_an_invalid_database_setting()
    {
        using var f = new WarehouseFixture(); const string key = BackgroundJobSettings.InventoryOutboxKey; Row(f, key, "null"); var error = await Assert.ThrowsAsync<InvalidOperationException>(() => Read<InventoryOutboxSettings>(f, key)); Assert.Equal("Database setting 'jobs.inventory_outbox' is invalid.", error.Message); NoWrites(f, key);
    }

    [Fact, Trait("CaseId", "BACKGROUND-JOB-READ-10"), Trait("Classification", "B")]
    public async Task Read_deserializes_zero_interval_without_running_the_separate_validator()
    {
        using var f = new WarehouseFixture(); const string key = BackgroundJobSettings.InventoryOutboxKey; Row(f, key, "{\"enabled\":true,\"pollIntervalSeconds\":0,\"batchSize\":100}"); Assert.Equal(new InventoryOutboxSettings(true, 0, 100), await Read<InventoryOutboxSettings>(f, key)); NoWrites(f, key);
    }

}

// Partial: this void validator has no successful return value or external effect to assert beyond no-throw.
// Keep observable rejection cases instead of inventing Normal assertions just to meet the quota.
[Trait("ProductionMethod", "BackgroundJobSettings.Validate(string key, JsonElement value)")]
public sealed class BackgroundJobValidationTests
{
    private const string ErrorMessage = "Invalid background job settings. Check all required fields, time zone, time and numeric ranges.";
    private static void Reject(string key, string json, string message = ErrorMessage)
    {
        using var document = JsonDocument.Parse(json); var error = Assert.Throws<WarehouseConfigurationOperationException>(() => BackgroundJobSettings.Validate(key, document.RootElement));
        Assert.Equal("validation_error", error.Code); Assert.Equal(message, error.Message);
    }
    [Fact, Trait("CaseId", "BACKGROUND-JOB-VALIDATE-01"), Trait("Classification", "A")]
    public void Recovery_enabled_must_be_a_JSON_boolean()
    {
        Reject(BackgroundJobSettings.AllocationRecoveryKey, "{\"enabled\":\"yes\"}");
    }

    [Fact, Trait("CaseId", "BACKGROUND-JOB-VALIDATE-02"), Trait("Classification", "A")]
    public void Invalid_fiscal_year_code_preserves_the_specific_validation_message()
    {
        Reject(BackgroundJobSettings.ProductionPlanningKey, "{\"enabled\":true,\"fiscalYears\":[{\"code\":\"\",\"startDate\":\"2027-01-01\",\"endDate\":\"2027-12-31\",\"closingAt\":\"2028-01-01T00:00:00+07:00\"}]}", "Mã năm tài chính phải có từ 1 đến 20 ký tự.");
    }

    [Fact, Trait("CaseId", "BACKGROUND-JOB-VALIDATE-03"), Trait("Classification", "A")]
    public void Date_tracker_requires_an_installed_time_zone()
    {
        Reject(BackgroundJobSettings.DateTrackerKey, "{\"enabled\":true,\"timeZone\":\"FSCM/Nonexistent\",\"runAtLocalTime\":\"09:00\"}");
    }

    [Fact, Trait("CaseId", "BACKGROUND-JOB-VALIDATE-04"), Trait("Classification", "B")]
    public void Zero_outbox_poll_interval_is_rejected()
    {
        Reject(BackgroundJobSettings.InventoryOutboxKey, "{\"enabled\":true,\"pollIntervalSeconds\":0,\"batchSize\":100}");
    }

    [Fact, Trait("CaseId", "BACKGROUND-JOB-VALIDATE-05"), Trait("Classification", "B")]
    public void Deadline_poll_interval_one_above_sixty_is_rejected()
    {
        Reject(BackgroundJobSettings.OrderDeadlineKey, "{\"enabled\":true,\"pollIntervalMinutes\":61,\"prepaidPaymentWindowDays\":7}");
    }

}
