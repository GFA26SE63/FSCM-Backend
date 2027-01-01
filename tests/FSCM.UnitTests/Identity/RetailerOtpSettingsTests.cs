using System.Text.Json;
using FSCM.Application.Features.Identity;
using FSCM.Application.Features.WarehouseConfiguration;
using FSCM.UnitTests.WarehouseConfiguration;
namespace FSCM.UnitTests.Identity;
[Trait("ProductionMethod", "RetailerOtpSettings.ReadAsync(CancellationToken ct)")]
public sealed class RetailerOtpSettingsTests
{
    private const string Key = "auth.retailer_otp";
    private static void Calls(ConfigurationReadStore store, CancellationToken ct, int count = 1)
    { Assert.Equal(count, store.Calls.Count); Assert.All(store.Calls, c => { Assert.Equal(Key, c.Key); Assert.Equal(ct, c.Token); }); }
    [Fact, Trait("CaseId", "RETAILEROTP-SETTINGS-01"), Trait("Classification", "N")]
    public async Task Missing_configuration_returns_the_current_literal_defaults()
    { using var token = new CancellationTokenSource(); var store = new ConfigurationReadStore(); Assert.Equal(new RetailerOtpPolicy { CodeLength = 6, LifetimeMinutes = 5, MaxFailedAttempts = 5, ResendCooldownSeconds = 60, AccountRequestsPerHour = 5, IpRequestsPerHour = 20, SetupTokenLifetimeMinutes = 10 }, await new RetailerOtpSettings(store).ReadAsync(token.Token)); Calls(store, token.Token); }
    [Fact, Trait("CaseId", "RETAILEROTP-SETTINGS-02"), Trait("Classification", "N")]
    public async Task Configured_policy_preserves_each_custom_value()
    { using var token = new CancellationTokenSource(); var store = new ConfigurationReadStore(); store.Values[Key] = "{\"codeLength\":7,\"lifetimeMinutes\":10,\"maxFailedAttempts\":4,\"resendCooldownSeconds\":120,\"accountRequestsPerHour\":10,\"ipRequestsPerHour\":50,\"setupTokenLifetimeMinutes\":20}"; Assert.Equal(new RetailerOtpPolicy { CodeLength = 7, LifetimeMinutes = 10, MaxFailedAttempts = 4, ResendCooldownSeconds = 120, AccountRequestsPerHour = 10, IpRequestsPerHour = 50, SetupTokenLifetimeMinutes = 20 }, await new RetailerOtpSettings(store).ReadAsync(token.Token)); Calls(store, token.Token); }
    [Fact, Trait("CaseId", "RETAILEROTP-SETTINGS-03"), Trait("Classification", "N")]
    public async Task Next_read_observes_newly_published_configuration_instead_of_caching()
    { using var token = new CancellationTokenSource(); var store = new ConfigurationReadStore(); var reader = new RetailerOtpSettings(store); store.Values[Key] = "{\"codeLength\":6,\"lifetimeMinutes\":5,\"maxFailedAttempts\":5,\"resendCooldownSeconds\":60,\"accountRequestsPerHour\":5,\"ipRequestsPerHour\":20,\"setupTokenLifetimeMinutes\":10}"; Assert.Equal(new RetailerOtpPolicy { CodeLength = 6, LifetimeMinutes = 5, MaxFailedAttempts = 5, ResendCooldownSeconds = 60, AccountRequestsPerHour = 5, IpRequestsPerHour = 20, SetupTokenLifetimeMinutes = 10 }, await reader.ReadAsync(token.Token)); store.Values[Key] = "{\"codeLength\":7,\"lifetimeMinutes\":10,\"maxFailedAttempts\":4,\"resendCooldownSeconds\":120,\"accountRequestsPerHour\":10,\"ipRequestsPerHour\":50,\"setupTokenLifetimeMinutes\":20}"; Assert.Equal(new RetailerOtpPolicy { CodeLength = 7, LifetimeMinutes = 10, MaxFailedAttempts = 4, ResendCooldownSeconds = 120, AccountRequestsPerHour = 10, IpRequestsPerHour = 50, SetupTokenLifetimeMinutes = 20 }, await reader.ReadAsync(token.Token)); Calls(store, token.Token, 2); }
    [Fact, Trait("CaseId", "RETAILEROTP-SETTINGS-04"), Trait("Classification", "A")]
    public async Task Configuration_read_failure_is_propagated()
    { using var token = new CancellationTokenSource(); var error = new IOException("configuration unavailable"); var store = new ConfigurationReadStore { Failure = error }; Assert.Same(error, await Assert.ThrowsAsync<IOException>(() => new RetailerOtpSettings(store).ReadAsync(token.Token))); Calls(store, token.Token); }
    [Fact, Trait("CaseId", "RETAILEROTP-SETTINGS-05"), Trait("Classification", "A")]
    public async Task Caller_cancellation_is_propagated_without_returning_defaults()
    { using var token = new CancellationTokenSource(); token.Cancel(); var store = new ConfigurationReadStore(); var error = await Assert.ThrowsAnyAsync<OperationCanceledException>(() => new RetailerOtpSettings(store).ReadAsync(token.Token)); Assert.Equal(token.Token, error.CancellationToken); Calls(store, token.Token); }
    [Fact, Trait("CaseId", "RETAILEROTP-SETTINGS-06"), Trait("Classification", "A")]
    public async Task Saved_policy_with_wrong_field_type_is_rejected()
    { using var token = new CancellationTokenSource(); var store = new ConfigurationReadStore(); store.Values[Key] = "{\"codeLength\":\"invalid\",\"lifetimeMinutes\":10,\"maxFailedAttempts\":4,\"resendCooldownSeconds\":120,\"accountRequestsPerHour\":10,\"ipRequestsPerHour\":50,\"setupTokenLifetimeMinutes\":20}"; var error = await Assert.ThrowsAsync<WarehouseConfigurationOperationException>(() => new RetailerOtpSettings(store).ReadAsync(token.Token)); Assert.Equal("validation_error", error.Code); Calls(store, token.Token); }
    [Fact, Trait("CaseId", "RETAILEROTP-SETTINGS-07"), Trait("Classification", "B")]
    public async Task JSON_null_is_not_treated_as_missing_configuration()
    { using var token = new CancellationTokenSource(); var store = new ConfigurationReadStore(); store.Values[Key] = "null"; var error = await Assert.ThrowsAsync<WarehouseConfigurationOperationException>(() => new RetailerOtpSettings(store).ReadAsync(token.Token)); Assert.Equal("validation_error", error.Code); Calls(store, token.Token); }
    [Fact, Trait("CaseId", "RETAILEROTP-SETTINGS-08"), Trait("Classification", "B")]
    public async Task Empty_object_is_not_replaced_with_defaults()
    { using var token = new CancellationTokenSource(); var store = new ConfigurationReadStore(); store.Values[Key] = "{}"; var error = await Assert.ThrowsAsync<WarehouseConfigurationOperationException>(() => new RetailerOtpSettings(store).ReadAsync(token.Token)); Assert.Equal("validation_error", error.Code); Calls(store, token.Token); }
    [Fact, Trait("CaseId", "RETAILEROTP-SETTINGS-09"), Trait("Classification", "B")]
    public async Task Minimum_inclusive_values_are_preserved()
    { using var token = new CancellationTokenSource(); var store = new ConfigurationReadStore(); store.Values[Key] = "{\"codeLength\":6,\"lifetimeMinutes\":1,\"maxFailedAttempts\":1,\"resendCooldownSeconds\":30,\"accountRequestsPerHour\":1,\"ipRequestsPerHour\":1,\"setupTokenLifetimeMinutes\":5}"; Assert.Equal(new RetailerOtpPolicy { CodeLength = 6, LifetimeMinutes = 1, MaxFailedAttempts = 1, ResendCooldownSeconds = 30, AccountRequestsPerHour = 1, IpRequestsPerHour = 1, SetupTokenLifetimeMinutes = 5 }, await new RetailerOtpSettings(store).ReadAsync(token.Token)); Calls(store, token.Token); }
    [Fact, Trait("CaseId", "RETAILEROTP-SETTINGS-10"), Trait("Classification", "B")]
    public async Task Maximum_inclusive_values_are_preserved()
    { using var token = new CancellationTokenSource(); var store = new ConfigurationReadStore(); store.Values[Key] = "{\"codeLength\":8,\"lifetimeMinutes\":15,\"maxFailedAttempts\":10,\"resendCooldownSeconds\":300,\"accountRequestsPerHour\":20,\"ipRequestsPerHour\":100,\"setupTokenLifetimeMinutes\":30}"; Assert.Equal(new RetailerOtpPolicy { CodeLength = 8, LifetimeMinutes = 15, MaxFailedAttempts = 10, ResendCooldownSeconds = 300, AccountRequestsPerHour = 20, IpRequestsPerHour = 100, SetupTokenLifetimeMinutes = 30 }, await new RetailerOtpSettings(store).ReadAsync(token.Token)); Calls(store, token.Token); }
}
