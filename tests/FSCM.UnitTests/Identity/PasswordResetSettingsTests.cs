using System.Text.Json;
using FSCM.Application.Features.Identity;
using FSCM.Application.Features.WarehouseConfiguration;
using FSCM.UnitTests.WarehouseConfiguration;
namespace FSCM.UnitTests.Identity;
[Trait("ProductionMethod", "PasswordResetSettings.ReadAsync(CancellationToken ct)")]
public sealed class PasswordResetSettingsTests
{
    private const string Key = "auth.password_reset";
    private static void Calls(ConfigurationReadStore store, CancellationToken ct, int count = 1)
    { Assert.Equal(count, store.Calls.Count); Assert.All(store.Calls, c => { Assert.Equal(Key, c.Key); Assert.Equal(ct, c.Token); }); }
    [Fact, Trait("CaseId", "PASSWORDRESET-SETTINGS-01"), Trait("Classification", "N")]
    public async Task Missing_configuration_returns_the_current_literal_defaults()
    { using var token = new CancellationTokenSource(); var store = new ConfigurationReadStore(); Assert.Equal(new PasswordResetPolicy { ResendCooldownSeconds = 60, LinkLifetimeMinutes = 30 }, await new PasswordResetSettings(store).ReadAsync(token.Token)); Calls(store, token.Token); }
    [Fact, Trait("CaseId", "PASSWORDRESET-SETTINGS-02"), Trait("Classification", "N")]
    public async Task Configured_policy_preserves_each_custom_value()
    { using var token = new CancellationTokenSource(); var store = new ConfigurationReadStore(); store.Values[Key] = "{\"resendCooldownSeconds\":120,\"linkLifetimeMinutes\":60}"; Assert.Equal(new PasswordResetPolicy { ResendCooldownSeconds = 120, LinkLifetimeMinutes = 60 }, await new PasswordResetSettings(store).ReadAsync(token.Token)); Calls(store, token.Token); }
    [Fact, Trait("CaseId", "PASSWORDRESET-SETTINGS-03"), Trait("Classification", "N")]
    public async Task Next_read_observes_newly_published_configuration_instead_of_caching()
    { using var token = new CancellationTokenSource(); var store = new ConfigurationReadStore(); var reader = new PasswordResetSettings(store); store.Values[Key] = "{\"resendCooldownSeconds\":60,\"linkLifetimeMinutes\":30}"; Assert.Equal(new PasswordResetPolicy { ResendCooldownSeconds = 60, LinkLifetimeMinutes = 30 }, await reader.ReadAsync(token.Token)); store.Values[Key] = "{\"resendCooldownSeconds\":120,\"linkLifetimeMinutes\":60}"; Assert.Equal(new PasswordResetPolicy { ResendCooldownSeconds = 120, LinkLifetimeMinutes = 60 }, await reader.ReadAsync(token.Token)); Calls(store, token.Token, 2); }
    [Fact, Trait("CaseId", "PASSWORDRESET-SETTINGS-04"), Trait("Classification", "A")]
    public async Task Configuration_read_failure_is_propagated()
    { using var token = new CancellationTokenSource(); var error = new IOException("configuration unavailable"); var store = new ConfigurationReadStore { Failure = error }; Assert.Same(error, await Assert.ThrowsAsync<IOException>(() => new PasswordResetSettings(store).ReadAsync(token.Token))); Calls(store, token.Token); }
    [Fact, Trait("CaseId", "PASSWORDRESET-SETTINGS-05"), Trait("Classification", "A")]
    public async Task Caller_cancellation_is_propagated_without_returning_defaults()
    { using var token = new CancellationTokenSource(); token.Cancel(); var store = new ConfigurationReadStore(); var error = await Assert.ThrowsAnyAsync<OperationCanceledException>(() => new PasswordResetSettings(store).ReadAsync(token.Token)); Assert.Equal(token.Token, error.CancellationToken); Calls(store, token.Token); }
    [Fact, Trait("CaseId", "PASSWORDRESET-SETTINGS-06"), Trait("Classification", "A")]
    public async Task Saved_policy_with_wrong_field_type_is_rejected()
    { using var token = new CancellationTokenSource(); var store = new ConfigurationReadStore(); store.Values[Key] = "{\"resendCooldownSeconds\":\"invalid\",\"linkLifetimeMinutes\":60}"; var error = await Assert.ThrowsAsync<WarehouseConfigurationOperationException>(() => new PasswordResetSettings(store).ReadAsync(token.Token)); Assert.Equal("validation_error", error.Code); Calls(store, token.Token); }
    [Fact, Trait("CaseId", "PASSWORDRESET-SETTINGS-07"), Trait("Classification", "B")]
    public async Task JSON_null_is_not_treated_as_missing_configuration()
    { using var token = new CancellationTokenSource(); var store = new ConfigurationReadStore(); store.Values[Key] = "null"; var error = await Assert.ThrowsAsync<WarehouseConfigurationOperationException>(() => new PasswordResetSettings(store).ReadAsync(token.Token)); Assert.Equal("validation_error", error.Code); Calls(store, token.Token); }
    [Fact, Trait("CaseId", "PASSWORDRESET-SETTINGS-08"), Trait("Classification", "B")]
    public async Task Empty_object_is_not_replaced_with_defaults()
    { using var token = new CancellationTokenSource(); var store = new ConfigurationReadStore(); store.Values[Key] = "{}"; var error = await Assert.ThrowsAsync<WarehouseConfigurationOperationException>(() => new PasswordResetSettings(store).ReadAsync(token.Token)); Assert.Equal("validation_error", error.Code); Calls(store, token.Token); }
    [Fact, Trait("CaseId", "PASSWORDRESET-SETTINGS-09"), Trait("Classification", "B")]
    public async Task Minimum_inclusive_values_are_preserved()
    { using var token = new CancellationTokenSource(); var store = new ConfigurationReadStore(); store.Values[Key] = "{\"resendCooldownSeconds\":30,\"linkLifetimeMinutes\":5}"; Assert.Equal(new PasswordResetPolicy { ResendCooldownSeconds = 30, LinkLifetimeMinutes = 5 }, await new PasswordResetSettings(store).ReadAsync(token.Token)); Calls(store, token.Token); }
    [Fact, Trait("CaseId", "PASSWORDRESET-SETTINGS-10"), Trait("Classification", "B")]
    public async Task Maximum_inclusive_values_are_preserved()
    { using var token = new CancellationTokenSource(); var store = new ConfigurationReadStore(); store.Values[Key] = "{\"resendCooldownSeconds\":3600,\"linkLifetimeMinutes\":1440}"; Assert.Equal(new PasswordResetPolicy { ResendCooldownSeconds = 3600, LinkLifetimeMinutes = 1440 }, await new PasswordResetSettings(store).ReadAsync(token.Token)); Calls(store, token.Token); }
}
