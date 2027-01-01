using System.Text.Json;
using FSCM.Application.Features.DeliveryWaves;
using FSCM.Application.Features.WarehouseConfiguration;
using FSCM.UnitTests.WarehouseConfiguration;

namespace FSCM.UnitTests.Orders;

[Trait("ProductionMethod", "DeliveryPreparationSettings.ReadAsync(IWarehouseConfigurationStore store, CancellationToken ct)")]
public sealed class DeliveryPreparationReaderTests
{
    private static async Task<DeliveryPreparationSettings> Read(ConfigurationReadStore store)
    {
        using var cancellation = new CancellationTokenSource();
        try { return await DeliveryPreparationSettings.ReadAsync(store, cancellation.Token); }
        finally
        {
            var call = Assert.Single(store.Calls);
            Assert.Equal("delivery.preparation", call.Key);
            Assert.Equal(cancellation.Token, call.Token);
        }
    }

    private static ConfigurationReadStore Saved(string json)
    {
        var store = new ConfigurationReadStore();
        store.Values["delivery.preparation"] = json;
        return store;
    }

    [Fact, Trait("CaseId", "PREP-READ-01"), Trait("Classification", "N")]
    public async Task Missing_configuration_uses_enabled_24_hour_lead_and_15_minute_retry()
    {
        Assert.Equal(new DeliveryPreparationSettings(true, 24, 15), await Read(new()));
    }

    [Fact, Trait("CaseId", "PREP-READ-02"), Trait("Classification", "N")]
    public async Task Saved_configuration_preserves_disabled_flag_and_custom_durations()
    {
        Assert.Equal(new DeliveryPreparationSettings(false, 48, 30),
            await Read(Saved("{\"enabled\":false,\"leadHours\":48,\"retryMinutes\":30}")));
    }

    [Fact, Trait("CaseId", "PREP-READ-03"), Trait("Classification", "N")]
    public async Task A_later_read_observes_the_changed_configuration()
    {
        var store = Saved("{\"enabled\":true,\"leadHours\":12,\"retryMinutes\":20}");
        Assert.Equal(new DeliveryPreparationSettings(true, 12, 20), await Read(store));
        store.Calls.Clear();
        store.Values["delivery.preparation"] = "{\"enabled\":false,\"leadHours\":36,\"retryMinutes\":10}";
        Assert.Equal(new DeliveryPreparationSettings(false, 36, 10), await Read(store));
    }

    [Fact, Trait("CaseId", "PREP-READ-04"), Trait("Classification", "A")]
    public async Task Store_failure_propagates_without_falling_back_to_defaults()
    {
        var error = new IOException("configuration unavailable");
        Assert.Same(error, await Assert.ThrowsAsync<IOException>(() => Read(new() { Failure = error })));
    }

    [Fact, Trait("CaseId", "PREP-READ-05"), Trait("Classification", "A")]
    public async Task Caller_cancellation_is_propagated_without_returning_default_settings()
    {
        using var cancellation = new CancellationTokenSource(); cancellation.Cancel();
        var store = new ConfigurationReadStore();
        var error = await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            DeliveryPreparationSettings.ReadAsync(store, cancellation.Token));
        Assert.Equal(cancellation.Token, error.CancellationToken);
        var call = Assert.Single(store.Calls);
        Assert.Equal("delivery.preparation", call.Key); Assert.Equal(cancellation.Token, call.Token);
    }

    [Fact, Trait("CaseId", "PREP-READ-06"), Trait("Classification", "A")]
    public async Task A_string_enabled_flag_is_rejected_instead_of_coerced()
    {
        var error = await Assert.ThrowsAsync<WarehouseConfigurationOperationException>(() =>
            Read(Saved("{\"enabled\":\"true\",\"leadHours\":24,\"retryMinutes\":15}")));
        Assert.Equal("validation_error", error.Code);
    }

    [Fact, Trait("CaseId", "PREP-READ-07"), Trait("Classification", "B")]
    public async Task JSON_null_is_distinct_from_a_missing_configuration_row()
    {
        var error = await Assert.ThrowsAsync<WarehouseConfigurationOperationException>(() => Read(Saved("null")));
        Assert.Equal("validation_error", error.Code);
    }

    [Fact, Trait("CaseId", "PREP-READ-08"), Trait("Classification", "B")]
    public async Task An_empty_object_does_not_supply_implicit_field_defaults()
    {
        var error = await Assert.ThrowsAsync<WarehouseConfigurationOperationException>(() => Read(Saved("{}")));
        Assert.Equal("validation_error", error.Code);
    }

    [Fact, Trait("CaseId", "PREP-READ-09"), Trait("Classification", "B")]
    public async Task Zero_lead_hours_and_one_retry_minute_are_accepted()
    {
        Assert.Equal(new DeliveryPreparationSettings(true, 0, 1),
            await Read(Saved("{\"enabled\":true,\"leadHours\":0,\"retryMinutes\":1}")));
    }

    [Fact, Trait("CaseId", "PREP-READ-10"), Trait("Classification", "B")]
    public async Task Maximum_lead_and_retry_values_are_preserved()
    {
        Assert.Equal(new DeliveryPreparationSettings(true, 168, 1440),
            await Read(Saved("{\"enabled\":true,\"leadHours\":168,\"retryMinutes\":1440}")));
    }
}
