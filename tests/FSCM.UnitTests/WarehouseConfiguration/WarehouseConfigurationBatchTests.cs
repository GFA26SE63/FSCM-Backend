using FSCM.Application.Features.WarehouseConfiguration;
using FSCM.Domain.Entities;
using static FSCM.UnitTests.WarehouseConfiguration.WarehouseFixture;
namespace FSCM.UnitTests.WarehouseConfiguration;

[Trait("ProductionMethod", "WarehouseConfigurationService.UpdateConfigurationsAsync(IReadOnlyCollection<ConfigurationValueData> entries, Guid updatedByUserId, CancellationToken cancellationToken)")]
public sealed class WarehouseConfigurationBatchTests
{
    private const string Radius = "allocation.service_radius_meters";
    private const string Step = "order.order_step_cartons";
    private static Task<IReadOnlyCollection<ConfigurationResult>> Update(WarehouseFixture f, IReadOnlyCollection<ConfigurationValueData>? values = null)
        => f.Service.UpdateConfigurationsAsync(values ?? [new(Radius, "2000")], Actor, f.Token);
    private static SystemConfiguration Existing(WarehouseFixture f)
    {
        var row = new SystemConfiguration { Id = Guid.Parse("b9000000-0000-0000-0000-000000000030"), ConfigKey = Radius, ConfigValue = "1000", Description = "Old description", ValueType = "integer", Version = 2, IsActive = true, UpdatedByUserId = Actor, EffectiveFrom = Now.AddDays(-1), CreatedAt = Now.AddDays(-1), UpdatedAt = Now.AddDays(-1) }; f.Store.Configurations.Add(row); return row;
    }
    private static void Saved(WarehouseFixture f, ConfigurationResult result, string key, int value, string description, int version = 1)
    {
        var row = f.Store.AddedConfigurations.Single(c => c.Id == result.Id); Assert.NotEqual(Guid.Empty, row.Id); Assert.Equal(key, row.ConfigKey); Assert.Equal(value.ToString(System.Globalization.CultureInfo.InvariantCulture), row.ConfigValue); Assert.Equal("integer", row.ValueType); Assert.Equal(description, row.Description); Assert.Equal(version, row.Version); Assert.True(row.IsActive); Assert.Equal(Actor, row.UpdatedByUserId); Assert.Equal(Now, row.EffectiveFrom); Assert.Equal(Now, row.CreatedAt); Assert.Equal(Now, row.UpdatedAt);
        Assert.Equal(key, result.Key); Assert.Equal(value, result.Value.GetInt32()); Assert.Equal("integer", result.ValueType); Assert.Equal(description, result.Description); Assert.Equal(version, result.Version); Assert.True(result.IsActive); Assert.Equal(Actor, result.UpdatedByUserId); Assert.Equal(Now, result.EffectiveFrom); Assert.Equal(1, f.Store.Saves); f.Tokens();
    }
    private static async Task Rejected(WarehouseFixture f, IReadOnlyCollection<ConfigurationValueData> values, string message)
    { await f.Error(() => Update(f, values), "validation_error", message); Assert.Empty(f.Store.AddedConfigurations); }
    [Fact, Trait("CaseId", "WAREHOUSE-CONFIG-BATCH-01"), Trait("Classification", "N")]
    public async Task Multiple_valid_keys_create_one_version_each_and_save_once()
    {
        using var f = new WarehouseFixture(); var results = (await Update(f, [new(Radius, "2000"), new(Step, "5")])).ToArray(); Assert.Equal(2, results.Length); Saved(f, results[0], Radius, 2000, "Bán kính phục vụ tối đa mặc định, tính bằng mét"); Saved(f, results[1], Step, 5, "Bước số lượng thùng hợp lệ khi tạo đơn hàng"); Assert.Equal(new[] { Radius, Step }, f.Store.Calls.Where(c => c.Method == "ListConfigurationHistoryAsync").Select(c => c.Argument));
    }

    [Fact, Trait("CaseId", "WAREHOUSE-CONFIG-BATCH-02"), Trait("Classification", "N")]
    public async Task Changed_value_closes_the_current_version_and_normalizes_the_key()
    {
        using var f = new WarehouseFixture(); var old = Existing(f); var result = Assert.Single(await Update(f, [new(" ALLOCATION.SERVICE_RADIUS_METERS ", "2000")])); Saved(f, result, Radius, 2000, "Bán kính phục vụ tối đa mặc định, tính bằng mét", 3); Assert.False(old.IsActive); Assert.Equal(Now, old.UpdatedAt); Assert.Equal("1000", old.ConfigValue); Assert.Equal(2, old.Version);
    }

    [Fact, Trait("CaseId", "WAREHOUSE-CONFIG-BATCH-03"), Trait("Classification", "N")]
    public async Task Equivalent_JSON_keeps_the_current_version_but_still_calls_save()
    {
        using var f = new WarehouseFixture(); var old = Existing(f); var result = Assert.Single(await Update(f, [new(Radius, " 1000 ")])); Assert.Equal(old.Id, result.Id); Assert.Equal(2, result.Version); Assert.Equal(1000, result.Value.GetInt32()); Assert.Equal("Old description", result.Description); Assert.True(old.IsActive); Assert.Equal(Now.AddDays(-1), old.UpdatedAt); Assert.Empty(f.Store.AddedConfigurations); Assert.Equal(1, f.Store.Saves); f.Tokens();
    }

    [Fact, Trait("CaseId", "WAREHOUSE-CONFIG-BATCH-04"), Trait("Classification", "A")]
    public async Task Normalized_duplicate_keys_are_rejected_before_history_reads()
    {
        using var f = new WarehouseFixture(); await Rejected(f, [new(Radius, "2000"), new(" ALLOCATION.SERVICE_RADIUS_METERS ", "3000")], "A configuration key cannot occur more than once."); Assert.Empty(f.Store.Calls);
    }

    [Fact, Trait("CaseId", "WAREHOUSE-CONFIG-BATCH-05"), Trait("Classification", "A")]
    public async Task Malformed_JSON_is_rejected_before_history_reads()
    {
        using var f = new WarehouseFixture(); await Rejected(f, [new(Radius, "{")], "Configuration value must be valid JSON."); Assert.Empty(f.Store.Calls);
    }

    [Fact, Trait("CaseId", "WAREHOUSE-CONFIG-BATCH-06"), Trait("Classification", "A")]
    public async Task Unsupported_key_is_rejected_after_trimming_and_lowercasing()
    {
        using var f = new WarehouseFixture(); await Rejected(f, [new(" UNSUPPORTED.KEY ", "1")], "Configuration key 'unsupported.key' is not supported."); Assert.Empty(f.Store.Calls);
    }

    [Fact, Trait("CaseId", "WAREHOUSE-CONFIG-BATCH-07"), Trait("Classification", "A")]
    public async Task Invalid_second_value_does_not_deactivate_the_first_key()
    {
        using var f = new WarehouseFixture(); var old = Existing(f); await Rejected(f, [new(Radius, "2000"), new(Step, "0")], "Order step must be a positive whole number of cartons."); Assert.True(old.IsActive); Assert.Equal(Now.AddDays(-1), old.UpdatedAt); Assert.Empty(f.Store.Calls);
    }

    [Fact, Trait("CaseId", "WAREHOUSE-CONFIG-BATCH-08"), Trait("Classification", "A")]
    public async Task Failure_reading_second_history_preserves_all_tracked_versions()
    {
        using var f = new WarehouseFixture(); var old = Existing(f); var error = new IOException("second history unavailable"); f.Store.ConfigurationFailureKey = Step; f.Store.Failure = error; Assert.Same(error, await Assert.ThrowsAsync<IOException>(() => Update(f, [new(Radius, "2000"), new(Step, "5")]))); Assert.True(old.IsActive); Assert.Equal(Now.AddDays(-1), old.UpdatedAt); Assert.Empty(f.Store.AddedConfigurations); f.NoWrites();
    }

    [Fact, Trait("CaseId", "WAREHOUSE-CONFIG-BATCH-09"), Trait("Classification", "B")]
    public async Task Empty_batch_is_rejected_without_store_calls()
    {
        using var f = new WarehouseFixture(); await Rejected(f, [], "At least one configuration is required."); Assert.Empty(f.Store.Calls);
    }

    [Fact, Trait("CaseId", "WAREHOUSE-CONFIG-BATCH-10"), Trait("Classification", "B")]
    public async Task Zero_PayOS_lifetime_is_preserved_as_the_no_expiry_setting()
    {
        using var f = new WarehouseFixture(); var result = Assert.Single(await Update(f, [new("payment.payos_link_lifetime_minutes", "0")])); Saved(f, result, "payment.payos_link_lifetime_minutes", 0, "Thời hạn link/QR thanh toán PayOS tính bằng phút; 0 là không đặt hạn");
    }

}
