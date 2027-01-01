using FSCM.Application.Features.WarehouseConfiguration;
using FSCM.Domain.Entities;
using static FSCM.UnitTests.WarehouseConfiguration.WarehouseFixture;
namespace FSCM.UnitTests.WarehouseConfiguration;

// Partial: seven supported-key, JSON projection, normalization and failure cases.
[Trait("ProductionMethod", "WarehouseConfigurationService.ListConfigurationHistoryAsync(string key, CancellationToken cancellationToken)")]
public sealed class WarehouseConfigurationHistoryTests
{
    private const string Key = "allocation.service_radius_meters";
    private static Task<IReadOnlyCollection<ConfigurationResult>> Read(WarehouseFixture f, string key = Key) => f.Service.ListConfigurationHistoryAsync(key, f.Token);
    private static void Seed(WarehouseFixture f)
    {
        f.Store.Configurations.Add(new() { Id = Guid.Parse("b9000000-0000-0000-0000-000000000070"), ConfigKey = Key, ConfigValue = "1000", Description = "Old radius", ValueType = "integer", Version = 1, IsActive = false, UpdatedByUserId = Actor, EffectiveFrom = Now.AddDays(-2), CreatedAt = Now.AddDays(-2), UpdatedAt = Now.AddDays(-1) });
        f.Store.Configurations.Add(new() { Id = Guid.Parse("b9000000-0000-0000-0000-000000000071"), ConfigKey = Key, ConfigValue = "2000", Description = "Current radius", ValueType = "integer", Version = 2, IsActive = true, UpdatedByUserId = Actor, EffectiveFrom = Now.AddDays(-1), CreatedAt = Now.AddDays(-1), UpdatedAt = Now.AddDays(-1) });
    }
    [Fact, Trait("CaseId", "WAREHOUSE-CONFIG-HISTORY-01"), Trait("Classification", "N")]
    public async Task History_retains_current_and_closed_versions_with_values_and_metadata()
    {
        using var f = new WarehouseFixture(); Seed(f); var result = (await Read(f)).ToArray(); Assert.Equal(2, result.Length); Assert.Equal(new[] { 2, 1 }, result.Select(c => c.Version)); Assert.Equal(new[] { 2000, 1000 }, result.Select(c => c.Value.GetInt32())); Assert.Equal("Current radius", result[0].Description); Assert.Equal("Old radius", result[1].Description); Assert.True(result[0].IsActive); Assert.False(result[1].IsActive); Assert.Equal(Actor, result[0].UpdatedByUserId); Assert.Equal(Now.AddDays(-1), result[0].EffectiveFrom); Assert.Equal(Now.AddDays(-2), result[1].EffectiveFrom); Assert.All(result, c => { Assert.Equal(Key, c.Key); Assert.Equal("integer", c.ValueType); }); f.NoWrites();
    }

    [Fact, Trait("CaseId", "WAREHOUSE-CONFIG-HISTORY-02"), Trait("Classification", "N")]
    public async Task Historical_object_JSON_remains_readable_after_projection()
    {
        using var f = new WarehouseFixture(); f.Store.Configurations.Add(new() { Id = Guid.Parse("b9000000-0000-0000-0000-000000000072"), ConfigKey = EmailTemplates.OtpKey, ConfigValue = "{\"subject\":\"History\",\"body\":\"OTP {{otp}}\"}", Description = "Template history", ValueType = "object", Version = 1, IsActive = false, EffectiveFrom = DateTimeOffset.UnixEpoch }); var result = Assert.Single(await Read(f, EmailTemplates.OtpKey)); Assert.Equal("History", result.Value.GetProperty("subject").GetString()); Assert.Equal("OTP {{otp}}", result.Value.GetProperty("body").GetString()); Assert.Equal("object", result.ValueType); Assert.False(result.IsActive); f.NoWrites();
    }

    [Fact, Trait("CaseId", "WAREHOUSE-CONFIG-HISTORY-03"), Trait("Classification", "A")]
    public async Task Unsupported_key_is_rejected_before_the_store()
    {
        using var f = new WarehouseFixture(); await f.Error(() => Read(f, "UNKNOWN.KEY"), "validation_error", "Configuration key 'unknown.key' is not supported."); Assert.Empty(f.Store.Calls);
    }

    [Fact, Trait("CaseId", "WAREHOUSE-CONFIG-HISTORY-04"), Trait("Classification", "B")]
    public async Task Historical_JSON_null_remains_distinct_from_a_missing_version()
    {
        using var f = new WarehouseFixture(); Seed(f); f.Store.Configurations[0].ConfigValue = "null";
        var results = await Read(f); Assert.Equal(2, results.Count);
        var historical = Assert.Single(results.Where(row => row.Version == 1));
        Assert.Equal(System.Text.Json.JsonValueKind.Null, historical.Value.ValueKind);
        Assert.False(historical.IsActive); Assert.Equal(Key, historical.Key); f.NoWrites();
    }

    [Fact, Trait("CaseId", "WAREHOUSE-CONFIG-HISTORY-05"), Trait("Classification", "A")]
    public async Task History_provider_failure_is_propagated()
    {
        using var f = new WarehouseFixture(); var error = new IOException("history unavailable"); f.Store.FailingMethod = "ListConfigurationHistoryAsync"; f.Store.Failure = error; Assert.Same(error, await Assert.ThrowsAsync<IOException>(() => Read(f))); f.NoWrites();
    }

    [Fact, Trait("CaseId", "WAREHOUSE-CONFIG-HISTORY-06"), Trait("Classification", "B")]
    public async Task Supported_key_without_versions_returns_an_empty_collection()
    {
        using var f = new WarehouseFixture(); Assert.Empty(await Read(f)); f.NoWrites();
    }

    [Fact, Trait("CaseId", "WAREHOUSE-CONFIG-HISTORY-07"), Trait("Classification", "B")]
    public async Task Surrounding_whitespace_and_uppercase_are_normalized_before_lookup()
    {
        using var f = new WarehouseFixture(); Seed(f); Assert.Equal(new[] { 2, 1 }, (await Read(f, " ALLOCATION.SERVICE_RADIUS_METERS ")).Select(c => c.Version)); Assert.Contains(f.Store.Calls, c => c.Method == "ListConfigurationHistoryAsync" && Equals(c.Argument, Key)); f.NoWrites();
    }

}
