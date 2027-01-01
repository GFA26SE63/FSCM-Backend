using FSCM.Application.Features.WarehouseConfiguration;
using FSCM.Application.Features.Identity;
using FSCM.Application.Features.AllocationRuns;
using FSCM.Application.Features.DeliveryWaves;
using FSCM.Application.Features.ProductionPlanning;
using FSCM.Domain.Entities;
using Microsoft.Extensions.Options;
using static FSCM.UnitTests.WarehouseConfiguration.WarehouseFixture;
namespace FSCM.UnitTests.WarehouseConfiguration;

[Trait("ProductionMethod", "WarehouseConfigurationService.ListCurrentConfigurationsAsync(CancellationToken cancellationToken)")]
public sealed class WarehouseCurrentConfigurationsTests
{
    private static SystemConfiguration Row(WarehouseFixture f, string key, string json, string type = "integer")
    {
        var row = new SystemConfiguration { Id = Guid.Parse("b9000000-0000-0000-0000-000000000040"), ConfigKey = key, ConfigValue = json, Description = "Saved description", ValueType = type, Version = 2, IsActive = true, UpdatedByUserId = Actor, EffectiveFrom = DateTimeOffset.UnixEpoch, CreatedAt = DateTimeOffset.UnixEpoch, UpdatedAt = DateTimeOffset.UnixEpoch }; f.Store.Configurations.Add(row); return row;
    }
    private static Task<IReadOnlyCollection<ConfigurationResult>> Read(WarehouseFixture f) => f.Service.ListCurrentConfigurationsAsync(f.Token);
    private static WarehouseConfigurationService WithHolidays(WarehouseFixture f) => new(f.Store, TimeProvider.System, Options.Create(new ProductionPlanningOptions { Holidays = [new(2027, 5, 1), new(2027, 1, 1), new(2027, 5, 1)] }));
    private static void NoWrites(WarehouseFixture f)
    { f.NoWrites(); Assert.Empty(f.Store.AddedConfigurations); Assert.Single(f.Store.Calls); Assert.Equal("ListCurrentConfigurationsAsync", f.Store.Calls[0].Method); }
    [Fact, Trait("CaseId", "WAREHOUSE-CURRENT-CONFIG-01"), Trait("Classification", "N")]
    public async Task Stored_configuration_keeps_its_identity_value_and_metadata()
    {
        using var f = new WarehouseFixture(); var row = Row(f, "allocation.service_radius_meters", "2000"); var result = (await Read(f)).Single(c => c.Key == row.ConfigKey); Assert.Equal(row.Id, result.Id); Assert.Equal(2000, result.Value.GetInt32()); Assert.Equal("Saved description", result.Description); Assert.Equal("integer", result.ValueType); Assert.Equal(2, result.Version); Assert.True(result.IsActive); Assert.Equal(Actor, result.UpdatedByUserId); Assert.Equal(DateTimeOffset.UnixEpoch, result.EffectiveFrom); NoWrites(f);
    }

    [Fact, Trait("CaseId", "WAREHOUSE-CURRENT-CONFIG-02"), Trait("Classification", "N")]
    public async Task Stored_email_template_replaces_its_builtin_default()
    {
        using var f = new WarehouseFixture(); var row = Row(f, EmailTemplates.OtpKey, "{\"subject\":\"Custom {{recipientName}}\",\"body\":\"Code {{otp}}\"}", "object"); var result = (await Read(f)).Single(c => c.Key == EmailTemplates.OtpKey); Assert.Equal(row.Id, result.Id); Assert.Equal("Custom {{recipientName}}", result.Value.GetProperty("subject").GetString()); Assert.Equal("Code {{otp}}", result.Value.GetProperty("body").GetString()); Assert.Equal(2, result.Version); NoWrites(f);
    }

    [Fact, Trait("CaseId", "WAREHOUSE-CURRENT-CONFIG-03"), Trait("Classification", "N")]
    public async Task Planning_holidays_are_deduplicated_and_sorted_for_the_builtin_projection()
    {
        using var f = new WarehouseFixture(); var result = (await WithHolidays(f).ListCurrentConfigurationsAsync(f.Token)).Single(c => c.Key == "production.holidays"); Assert.Equal(new[] { "2027-01-01", "2027-05-01" }, result.Value.EnumerateArray().Select(v => v.GetString())); Assert.Equal(Guid.Empty, result.Id); Assert.Equal(0, result.Version); NoWrites(f);
    }

    [Fact, Trait("CaseId", "WAREHOUSE-CURRENT-CONFIG-04"), Trait("Classification", "N")]
    public async Task Stored_holidays_override_the_host_options_projection()
    {
        using var f = new WarehouseFixture(); var row = Row(f, "production.holidays", "[\"2027-09-02\"]", "array"); var result = (await WithHolidays(f).ListCurrentConfigurationsAsync(f.Token)).Single(c => c.Key == row.ConfigKey); Assert.Equal(row.Id, result.Id); Assert.Equal(new[] { "2027-09-02" }, result.Value.EnumerateArray().Select(v => v.GetString())); NoWrites(f);
    }

    [Fact, Trait("CaseId", "WAREHOUSE-CURRENT-CONFIG-05"), Trait("Classification", "A")]
    public async Task Store_failure_is_propagated_without_writing_defaults()
    {
        using var f = new WarehouseFixture(); var error = new IOException("current settings unavailable"); f.Store.FailingMethod = "ListCurrentConfigurationsAsync"; f.Store.Failure = error; Assert.Same(error, await Assert.ThrowsAsync<IOException>(() => Read(f))); NoWrites(f);
    }

    [Fact, Trait("CaseId", "WAREHOUSE-CURRENT-CONFIG-06"), Trait("Classification", "B")]
    public async Task Saved_JSON_null_is_not_replaced_by_the_builtin_evidence_limit()
    {
        using var f = new WarehouseFixture(); var row = Row(f, "complaint.max_evidence_images", "null");
        var result = Assert.Single((await Read(f)).Where(item => item.Key == row.ConfigKey));
        Assert.Equal(row.Id, result.Id); Assert.Equal(2, result.Version);
        Assert.Equal(System.Text.Json.JsonValueKind.Null, result.Value.ValueKind); NoWrites(f);
    }

    [Fact, Trait("CaseId", "WAREHOUSE-CURRENT-CONFIG-07"), Trait("Classification", "A")]
    public async Task Persisted_email_without_its_required_placeholder_is_rejected()
    {
        using var f = new WarehouseFixture(); Row(f, EmailTemplates.OtpKey, "{\"subject\":\"Custom\",\"body\":\"Missing code\"}", "object"); await f.Error(() => Read(f), "validation_error", "Nội dung email phải giữ biến {{otp}}."); NoWrites(f);
    }

    [Fact, Trait("CaseId", "WAREHOUSE-CURRENT-CONFIG-08"), Trait("Classification", "B")]
    public async Task No_persisted_rows_projects_thirteen_defaults_without_seeding()
    {
        using var f = new WarehouseFixture(); var results = await Read(f); Assert.Equal(13, results.Count); Assert.All(results, c => { Assert.Equal(Guid.Empty, c.Id); Assert.Equal(0, c.Version); Assert.True(c.IsActive); Assert.Null(c.UpdatedByUserId); Assert.Equal(DateTimeOffset.UnixEpoch, c.EffectiveFrom); });
        var keys = new[] { EmailTemplates.AccountCreatedKey, EmailTemplates.OtpKey, EmailTemplates.PasswordResetKey, EmailTemplates.FailedPasswordKey, EmailTemplates.AccountLockedKey, RetailerOtpPolicy.Key, PasswordResetPolicy.Key, PasswordSecurityPolicy.Key, "complaint.max_evidence_images", "quote.response_window_minutes", PurchaseOrderCutoffs.ConfigurationKey, "production.holidays", DeliveryPreparationSettings.Key };
        Assert.Equal(keys.Order(StringComparer.Ordinal), results.Select(c => c.Key).Order(StringComparer.Ordinal)); Assert.Equal(5, results.Single(c => c.Key == "complaint.max_evidence_images").Value.GetInt32()); Assert.Equal(1440, results.Single(c => c.Key == "quote.response_window_minutes").Value.GetInt32()); Assert.Empty(results.Single(c => c.Key == "production.holidays").Value.EnumerateArray()); Assert.DoesNotContain(results, c => c.Key == "payment.payos_link_lifetime_minutes"); NoWrites(f);
    }

    [Fact, Trait("CaseId", "WAREHOUSE-CURRENT-CONFIG-09"), Trait("Classification", "B")]
    public async Task Stored_evidence_limit_one_is_not_duplicated_by_the_builtin_default()
    {
        using var f = new WarehouseFixture(); var row = Row(f, "complaint.max_evidence_images", "1"); var result = Assert.Single((await Read(f)).Where(c => c.Key == row.ConfigKey)); Assert.Equal(row.Id, result.Id); Assert.Equal(1, result.Value.GetInt32()); Assert.Equal(2, result.Version); NoWrites(f);
    }

    [Fact, Trait("CaseId", "WAREHOUSE-CURRENT-CONFIG-10"), Trait("Classification", "B")]
    public async Task Two_hundred_character_email_subject_is_preserved()
    {
        using var f = new WarehouseFixture(); var subject = new string('s', 200); Row(f, EmailTemplates.OtpKey, System.Text.Json.JsonSerializer.Serialize(new { subject, body = "Code {{otp}}" }), "object"); var result = (await Read(f)).Single(c => c.Key == EmailTemplates.OtpKey); Assert.Equal(subject, result.Value.GetProperty("subject").GetString()); Assert.Equal("Code {{otp}}", result.Value.GetProperty("body").GetString()); NoWrites(f);
    }

}
