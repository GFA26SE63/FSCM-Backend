using FSCM.Application.Features.Identity;
using FSCM.Application.Features.WarehouseConfiguration;
using FSCM.UnitTests.WarehouseConfiguration;
namespace FSCM.UnitTests.Identity;
[Trait("ProductionMethod", "PasswordSecurityService.ReadAsync(CancellationToken ct)")]
public sealed class PasswordSecurityReaderBoundaryTests
{
    private const string Minimum = "{\"maxFailedAttempts\":1,\"lockoutMinutes\":1,\"notifyFailedPassword\":false,\"notifyAccountLocked\":false}";
    private const string Maximum = "{\"maxFailedAttempts\":20,\"lockoutMinutes\":1440,\"notifyFailedPassword\":true,\"notifyAccountLocked\":true}";
    private static async Task Read(string json, PasswordSecurityPolicy expected)
    {
        using var cancellation = new CancellationTokenSource(); var store = new ConfigurationReadStore(); store.Values[PasswordSecurityPolicy.Key] = json;
        var sender = new PolicySender(); var logger = new PolicyLogger();
        Assert.Equal(expected, await new PasswordSecurityService(store, sender, logger).ReadAsync(cancellation.Token));
        Assert.Equal((PasswordSecurityPolicy.Key, cancellation.Token), Assert.Single(store.Calls)); Assert.Empty(sender.Calls); Assert.Empty(logger.Rows);
    }
    private static async Task Invalid(string json)
    {
        using var cancellation = new CancellationTokenSource(); var store = new ConfigurationReadStore(); store.Values[PasswordSecurityPolicy.Key] = json;
        var sender = new PolicySender(); var logger = new PolicyLogger();
        var error = await Assert.ThrowsAsync<WarehouseConfigurationOperationException>(() => new PasswordSecurityService(store, sender, logger).ReadAsync(cancellation.Token));
        Assert.Equal("validation_error", error.Code);
        Assert.Equal("Cấu hình mật khẩu cần số lần sai tối đa 1–20, thời gian khóa 1–1440 phút và hai tùy chọn email dạng boolean.", error.Message);
        Assert.Equal((PasswordSecurityPolicy.Key, cancellation.Token), Assert.Single(store.Calls)); Assert.Empty(sender.Calls); Assert.Empty(logger.Rows);
    }
    [Fact, Trait("CaseId", "PASSWORD-READ-06"), Trait("Classification", "N")]
    public async Task Reusing_the_service_observes_the_newly_published_policy_without_caching()
    {
        using var cancellation = new CancellationTokenSource(); var store = new ConfigurationReadStore(); var sender = new PolicySender(); var logger = new PolicyLogger();
        var service = new PasswordSecurityService(store, sender, logger);
        store.Values[PasswordSecurityPolicy.Key] = Minimum;
        Assert.Equal(new PasswordSecurityPolicy { MaxFailedAttempts = 1, LockoutMinutes = 1, NotifyFailedPassword = false, NotifyAccountLocked = false }, await service.ReadAsync(cancellation.Token));
        store.Values[PasswordSecurityPolicy.Key] = Maximum;
        Assert.Equal(new PasswordSecurityPolicy { MaxFailedAttempts = 20, LockoutMinutes = 1440, NotifyFailedPassword = true, NotifyAccountLocked = true }, await service.ReadAsync(cancellation.Token));
        Assert.Equal(2, store.Calls.Count); Assert.All(store.Calls, call => Assert.Equal((PasswordSecurityPolicy.Key, cancellation.Token), call));
        Assert.Empty(sender.Calls); Assert.Empty(logger.Rows);
    }
    [Fact, Trait("CaseId", "PASSWORD-READ-07"), Trait("Classification", "A")]
    public Task Boolean_notification_flag_encoded_as_text_is_rejected() =>
        Invalid("{\"maxFailedAttempts\":5,\"lockoutMinutes\":15,\"notifyFailedPassword\":\"true\",\"notifyAccountLocked\":true}");
    [Fact, Trait("CaseId", "PASSWORD-READ-08"), Trait("Classification", "B")]
    public Task Minimum_attempt_and_lockout_values_with_both_emails_disabled_are_preserved() =>
        Read(Minimum, new() { MaxFailedAttempts = 1, LockoutMinutes = 1, NotifyFailedPassword = false, NotifyAccountLocked = false });
    [Fact, Trait("CaseId", "PASSWORD-READ-09"), Trait("Classification", "B")]
    public Task Maximum_attempt_and_lockout_values_are_preserved() =>
        Read(Maximum, new() { MaxFailedAttempts = 20, LockoutMinutes = 1440, NotifyFailedPassword = true, NotifyAccountLocked = true });
    [Fact, Trait("CaseId", "PASSWORD-READ-10"), Trait("Classification", "B")]
    public Task JSON_null_is_rejected_instead_of_using_the_missing_row_defaults() => Invalid("null");
}
