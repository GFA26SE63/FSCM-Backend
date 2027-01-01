using System.Text.Json;
using FSCM.Application.Features.Identity;
using FSCM.Application.Features.WarehouseConfiguration;
using FSCM.UnitTests.WarehouseConfiguration;
using Microsoft.Extensions.Logging;

namespace FSCM.UnitTests.Identity;

// Replaces the legacy login/configuration/email workflows with independent policy
// parsing, configuration reads, and provider notification targets. The login-to-
// configured-policy collaboration is not claimed as isolated by these tests.

[Trait("ProductionMethod", "PasswordSecurityPolicy.Parse(JsonElement value)")]
public sealed class PasswordPolicyParseTests
{
    [Fact, Trait("CaseId", "PASSWORD-PARSE-01"), Trait("Classification", "N")]
    public void Configured_threshold_duration_and_independent_email_flags_are_preserved()
    {
        using var document = JsonDocument.Parse("{\"maxFailedAttempts\":7,\"lockoutMinutes\":30,\"notifyFailedPassword\":true,\"notifyAccountLocked\":false}");
        var result = PasswordSecurityPolicy.Parse(document.RootElement);
        Assert.Equal(new PasswordSecurityPolicy { MaxFailedAttempts = 7, LockoutMinutes = 30,
            NotifyFailedPassword = true, NotifyAccountLocked = false }, result);
    }

    [Fact, Trait("CaseId", "PASSWORD-PARSE-02"), Trait("Classification", "N")]
    public void The_other_email_toggle_can_be_enabled_independently()
    {
        using var document = JsonDocument.Parse("{\"maxFailedAttempts\":5,\"lockoutMinutes\":15,\"notifyFailedPassword\":false,\"notifyAccountLocked\":true}");
        var result = PasswordSecurityPolicy.Parse(document.RootElement);
        Assert.Equal(new PasswordSecurityPolicy { MaxFailedAttempts = 5, LockoutMinutes = 15,
            NotifyFailedPassword = false, NotifyAccountLocked = true }, result);
    }

    [Fact, Trait("CaseId", "PASSWORD-PARSE-03"), Trait("Classification", "A")]
    public void Unknown_configuration_fields_are_rejected()
    {
        using var document = JsonDocument.Parse("{\"maxFailedAttempts\":5,\"lockoutMinutes\":15,\"notifyFailedPassword\":true,\"notifyAccountLocked\":true,\"extra\":true}");
        var error = Assert.Throws<WarehouseConfigurationOperationException>(() => PasswordSecurityPolicy.Parse(document.RootElement));
        Assert.Equal("validation_error", error.Code);
        Assert.Equal("Cấu hình mật khẩu cần số lần sai tối đa 1–20, thời gian khóa 1–1440 phút và hai tùy chọn email dạng boolean.", error.Message);
    }

    [Fact, Trait("CaseId", "PASSWORD-PARSE-04"), Trait("Classification", "A")]
    public void Missing_required_fields_are_rejected()
    {
        using var document = JsonDocument.Parse("{\"maxFailedAttempts\":5,\"lockoutMinutes\":15,\"notifyFailedPassword\":true}");
        var error = Assert.Throws<WarehouseConfigurationOperationException>(() => PasswordSecurityPolicy.Parse(document.RootElement));
        Assert.Equal("validation_error", error.Code);
        Assert.Equal("Cấu hình mật khẩu cần số lần sai tối đa 1–20, thời gian khóa 1–1440 phút và hai tùy chọn email dạng boolean.", error.Message);
    }

    [Fact, Trait("CaseId", "PASSWORD-PARSE-05"), Trait("Classification", "A")]
    public void Email_flags_must_be_JSON_booleans()
    {
        using var document = JsonDocument.Parse("{\"maxFailedAttempts\":5,\"lockoutMinutes\":15,\"notifyFailedPassword\":true,\"notifyAccountLocked\":\"true\"}");
        var error = Assert.Throws<WarehouseConfigurationOperationException>(() => PasswordSecurityPolicy.Parse(document.RootElement));
        Assert.Equal("validation_error", error.Code);
        Assert.Equal("Cấu hình mật khẩu cần số lần sai tối đa 1–20, thời gian khóa 1–1440 phút và hai tùy chọn email dạng boolean.", error.Message);
    }

    [Fact, Trait("CaseId", "PASSWORD-PARSE-06"), Trait("Classification", "A")]
    public void Attempt_thresholds_must_be_integers()
    {
        using var document = JsonDocument.Parse("{\"maxFailedAttempts\":1.5,\"lockoutMinutes\":15,\"notifyFailedPassword\":true,\"notifyAccountLocked\":true}");
        var error = Assert.Throws<WarehouseConfigurationOperationException>(() => PasswordSecurityPolicy.Parse(document.RootElement));
        Assert.Equal("validation_error", error.Code);
        Assert.Equal("Cấu hình mật khẩu cần số lần sai tối đa 1–20, thời gian khóa 1–1440 phút và hai tùy chọn email dạng boolean.", error.Message);
    }

    [Fact, Trait("CaseId", "PASSWORD-PARSE-07"), Trait("Classification", "B")]
    public void The_minimum_attempt_threshold_is_accepted()
    {
        using var document = JsonDocument.Parse("{\"maxFailedAttempts\":1,\"lockoutMinutes\":15,\"notifyFailedPassword\":true,\"notifyAccountLocked\":true}");
        var result = PasswordSecurityPolicy.Parse(document.RootElement);
        Assert.Equal(new PasswordSecurityPolicy { MaxFailedAttempts = 1, LockoutMinutes = 15,
            NotifyFailedPassword = true, NotifyAccountLocked = true }, result);
    }

    [Fact, Trait("CaseId", "PASSWORD-PARSE-08"), Trait("Classification", "B")]
    public void The_maximum_lockout_duration_is_accepted()
    {
        using var document = JsonDocument.Parse("{\"maxFailedAttempts\":5,\"lockoutMinutes\":1440,\"notifyFailedPassword\":true,\"notifyAccountLocked\":true}");
        var result = PasswordSecurityPolicy.Parse(document.RootElement);
        Assert.Equal(new PasswordSecurityPolicy { MaxFailedAttempts = 5, LockoutMinutes = 1440,
            NotifyFailedPassword = true, NotifyAccountLocked = true }, result);
    }

    [Fact, Trait("CaseId", "PASSWORD-PARSE-09"), Trait("Classification", "B")]
    public void Zero_attempts_is_below_the_minimum()
    {
        using var document = JsonDocument.Parse("{\"maxFailedAttempts\":0,\"lockoutMinutes\":15,\"notifyFailedPassword\":true,\"notifyAccountLocked\":true}");
        var error = Assert.Throws<WarehouseConfigurationOperationException>(() => PasswordSecurityPolicy.Parse(document.RootElement));
        Assert.Equal("validation_error", error.Code);
        Assert.Equal("Cấu hình mật khẩu cần số lần sai tối đa 1–20, thời gian khóa 1–1440 phút và hai tùy chọn email dạng boolean.", error.Message);
    }

    [Fact, Trait("CaseId", "PASSWORD-PARSE-10"), Trait("Classification", "B")]
    public void One_minute_over_the_maximum_duration_is_rejected()
    {
        using var document = JsonDocument.Parse("{\"maxFailedAttempts\":5,\"lockoutMinutes\":1441,\"notifyFailedPassword\":true,\"notifyAccountLocked\":true}");
        var error = Assert.Throws<WarehouseConfigurationOperationException>(() => PasswordSecurityPolicy.Parse(document.RootElement));
        Assert.Equal("validation_error", error.Code);
        Assert.Equal("Cấu hình mật khẩu cần số lần sai tối đa 1–20, thời gian khóa 1–1440 phút và hai tùy chọn email dạng boolean.", error.Message);
    }

}

[Trait("ProductionMethod", "PasswordSecurityService.ReadAsync(CancellationToken ct)")]
public sealed class PasswordPolicyReadTests
{
    [Fact, Trait("CaseId", "PASSWORD-READ-01"), Trait("Classification", "N")]
    public async Task The_saved_policy_is_read_from_the_exact_key_with_the_callers_token()
    {
        using var cancellation = new CancellationTokenSource();
        var store = new ConfigurationReadStore();
        store.Values[PasswordSecurityPolicy.Key] = "{\"maxFailedAttempts\":7,\"lockoutMinutes\":30,\"notifyFailedPassword\":true,\"notifyAccountLocked\":false}";
        var sender = new PolicySender(); var log = new PolicyLogger();
        var result = await new PasswordSecurityService(store, sender, log).ReadAsync(cancellation.Token);
        Assert.Equal(new PasswordSecurityPolicy { MaxFailedAttempts = 7, LockoutMinutes = 30, NotifyFailedPassword = true, NotifyAccountLocked = false }, result);
        Assert.Equal((PasswordSecurityPolicy.Key, cancellation.Token), Assert.Single(store.Calls));
        Assert.Empty(sender.Calls); Assert.Empty(log.Rows);
    }

    [Fact, Trait("CaseId", "PASSWORD-READ-02"), Trait("Classification", "A")]
    public async Task A_configuration_store_failure_is_propagated_without_email()
    {
        using var cancellation = new CancellationTokenSource();
        var failure = new InvalidOperationException("configuration unavailable");
        var store = new ConfigurationReadStore { Failure = failure }; var sender = new PolicySender(); var log = new PolicyLogger();
        Assert.Same(failure, await Assert.ThrowsAsync<InvalidOperationException>(() => new PasswordSecurityService(store, sender, log).ReadAsync(cancellation.Token)));
        Assert.Equal((PasswordSecurityPolicy.Key, cancellation.Token), Assert.Single(store.Calls));
        Assert.Empty(sender.Calls); Assert.Empty(log.Rows);
    }

    [Fact, Trait("CaseId", "PASSWORD-READ-03"), Trait("Classification", "A")]
    public async Task Caller_cancellation_is_propagated_without_email_or_log_side_effects()
    {
        using var cancellation = new CancellationTokenSource();
        var store = new ConfigurationReadStore(); cancellation.Cancel();
        var sender = new PolicySender(); var log = new PolicyLogger();
        var error = await Assert.ThrowsAnyAsync<OperationCanceledException>(() => new PasswordSecurityService(store, sender, log).ReadAsync(cancellation.Token));
        Assert.Equal(cancellation.Token, error.CancellationToken);
        Assert.Equal((PasswordSecurityPolicy.Key, cancellation.Token), Assert.Single(store.Calls)); Assert.Empty(sender.Calls); Assert.Empty(log.Rows);
    }

    [Fact, Trait("CaseId", "PASSWORD-READ-04"), Trait("Classification", "A")]
    public async Task An_invalid_saved_policy_is_not_silently_replaced_with_defaults()
    {
        using var cancellation = new CancellationTokenSource();
        var store = new ConfigurationReadStore(); store.Values[PasswordSecurityPolicy.Key] = "{}";
        var sender = new PolicySender(); var log = new PolicyLogger();
        var error = await Assert.ThrowsAsync<WarehouseConfigurationOperationException>(() => new PasswordSecurityService(store, sender, log).ReadAsync(cancellation.Token));
        Assert.Equal("validation_error", error.Code);
        Assert.Equal("Cấu hình mật khẩu cần số lần sai tối đa 1–20, thời gian khóa 1–1440 phút và hai tùy chọn email dạng boolean.", error.Message);
        Assert.Equal((PasswordSecurityPolicy.Key, cancellation.Token), Assert.Single(store.Calls)); Assert.Empty(sender.Calls); Assert.Empty(log.Rows);
    }

    [Fact, Trait("CaseId", "PASSWORD-READ-05"), Trait("Classification", "B")]
    public async Task No_saved_row_uses_the_documented_defaults()
    {
        using var cancellation = new CancellationTokenSource();
        var store = new ConfigurationReadStore(); var sender = new PolicySender(); var log = new PolicyLogger();
        var result = await new PasswordSecurityService(store, sender, log).ReadAsync(cancellation.Token);
        Assert.Equal(new PasswordSecurityPolicy { MaxFailedAttempts = 5, LockoutMinutes = 15, NotifyFailedPassword = true, NotifyAccountLocked = true }, result);
        Assert.Equal((PasswordSecurityPolicy.Key, cancellation.Token), Assert.Single(store.Calls)); Assert.Empty(sender.Calls); Assert.Empty(log.Rows);
    }

}

[Trait("ProductionMethod", "PasswordSecurityService.NotifyAsync(PasswordSecurityEmail email, PasswordSecurityPolicy policy, CancellationToken ct)")]
public sealed class PasswordPolicyNotificationTests
{
    [Fact, Trait("CaseId", "PASSWORD-NOTIFY-01"), Trait("Classification", "N")]
    public async Task Failed_password_notifications_use_the_failed_flag_independently()
    {
        using var f = new PolicyNotificationFixture();
        await f.Service.NotifyAsync(f.Email, new() { NotifyFailedPassword = true, NotifyAccountLocked = false }, f.Token);
        f.Sent(); Assert.Empty(f.Log.Rows);
    }

    [Fact, Trait("CaseId", "PASSWORD-NOTIFY-02"), Trait("Classification", "N")]
    public async Task Lock_notifications_use_the_lock_flag_independently()
    {
        using var f = new PolicyNotificationFixture(); f.Email = f.Email with { LockedUntil = AuthenticationFixture.Now.AddMinutes(15) };
        await f.Service.NotifyAsync(f.Email, new() { NotifyFailedPassword = false, NotifyAccountLocked = true }, f.Token);
        f.Sent(); Assert.Empty(f.Log.Rows);
    }

    [Fact, Trait("CaseId", "PASSWORD-NOTIFY-03"), Trait("Classification", "A")]
    public async Task A_provider_failure_is_logged_without_rethrowing()
    {
        using var f = new PolicyNotificationFixture(); var failure = new HttpRequestException("provider unavailable"); f.Sender.Failure = failure;
        await f.Service.NotifyAsync(f.Email, new(), f.Token);
        f.Sent(); f.Warning(failure);
    }

    [Fact, Trait("CaseId", "PASSWORD-NOTIFY-04"), Trait("Classification", "A")]
    public async Task A_provider_cancellation_without_caller_cancellation_is_logged()
    {
        using var f = new PolicyNotificationFixture(); var failure = new OperationCanceledException("provider timeout"); f.Sender.Failure = failure;
        await f.Service.NotifyAsync(f.Email, new(), f.Token);
        f.Sent(); f.Warning(failure);
    }

    [Fact, Trait("CaseId", "PASSWORD-NOTIFY-05"), Trait("Classification", "A")]
    public async Task Caller_cancellation_is_propagated_instead_of_logged_as_delivery_failure()
    {
        using var f = new PolicyNotificationFixture(); f.Cancel();
        var failure = new OperationCanceledException(f.Token); f.Sender.Failure = failure;
        Assert.Same(failure, await Assert.ThrowsAsync<OperationCanceledException>(() => f.Service.NotifyAsync(f.Email, new(), f.Token)));
        f.Sent(); Assert.Empty(f.Log.Rows);
    }

    [Fact, Trait("CaseId", "PASSWORD-NOTIFY-06"), Trait("Classification", "A")]
    public async Task Other_provider_errors_are_also_propagated_after_caller_cancellation()
    {
        using var f = new PolicyNotificationFixture(); f.Cancel();
        var failure = new HttpRequestException("provider unavailable"); f.Sender.Failure = failure;
        Assert.Same(failure, await Assert.ThrowsAsync<HttpRequestException>(() => f.Service.NotifyAsync(f.Email, new(), f.Token)));
        f.Sent(); Assert.Empty(f.Log.Rows);
    }

    [Fact, Trait("CaseId", "PASSWORD-NOTIFY-07"), Trait("Classification", "B")]
    public async Task No_lock_expiry_uses_the_disabled_failed_toggle_and_sends_nothing()
    {
        using var f = new PolicyNotificationFixture();
        await f.Service.NotifyAsync(f.Email, new() { NotifyFailedPassword = false, NotifyAccountLocked = true }, f.Token);
        Assert.Empty(f.Sender.Calls); Assert.Empty(f.Log.Rows); Assert.Empty(f.Store.Calls);
    }

    [Fact, Trait("CaseId", "PASSWORD-NOTIFY-08"), Trait("Classification", "B")]
    public async Task A_present_lock_expiry_uses_the_disabled_lock_toggle_and_sends_nothing()
    {
        using var f = new PolicyNotificationFixture(); f.Email = f.Email with { LockedUntil = AuthenticationFixture.Now.AddMinutes(15) };
        await f.Service.NotifyAsync(f.Email, new() { NotifyFailedPassword = true, NotifyAccountLocked = false }, f.Token);
        Assert.Empty(f.Sender.Calls); Assert.Empty(f.Log.Rows); Assert.Empty(f.Store.Calls);
    }

    [Fact, Trait("CaseId", "PASSWORD-NOTIFY-09"), Trait("Classification", "A")]
    public async Task Caller_cancellation_while_delivery_is_pending_changes_the_exception_filter_outcome()
    {
        using var f = new PolicyNotificationFixture();
        var pending = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        f.Sender.Handler = () => pending.Task;
        var notification = f.Service.NotifyAsync(f.Email, new(), f.Token);
        f.Sent(); Assert.False(notification.IsCompleted);
        f.Cancel(); var failure = new HttpRequestException("delivery failed after caller cancelled");
        pending.SetException(failure);
        Assert.Same(failure, await Assert.ThrowsAsync<HttpRequestException>(() => notification));
        Assert.Empty(f.Log.Rows); Assert.Empty(f.Store.Calls);
    }

    [Fact, Trait("CaseId", "PASSWORD-NOTIFY-10"), Trait("Classification", "B")]
    public async Task Disabled_notification_returns_before_observing_a_cancelled_caller_token()
    {
        using var f = new PolicyNotificationFixture(); f.Cancel();
        await f.Service.NotifyAsync(f.Email, new() { NotifyFailedPassword = false, NotifyAccountLocked = true }, f.Token);
        Assert.Empty(f.Sender.Calls); Assert.Empty(f.Log.Rows); Assert.Empty(f.Store.Calls);
    }

}

internal sealed class PolicyNotificationFixture : IDisposable
{
    private readonly CancellationTokenSource cancellation = new();
    internal CancellationToken Token => cancellation.Token;
    internal ConfigurationReadStore Store { get; } = new();
    internal PolicySender Sender { get; } = new();
    internal PolicyLogger Log { get; } = new();
    internal PasswordSecurityEmail Email { get; set; } = new("sales@example.test", "Sales User", 3, 5, 15, AuthenticationFixture.Now, null);
    internal PasswordSecurityService Service => new(Store, Sender, Log);
    internal void Cancel() => cancellation.Cancel();
    internal void Sent() { Assert.Equal((Email, Token), Assert.Single(Sender.Calls)); Assert.Empty(Store.Calls); }
    internal void Warning(Exception failure)
    {
        var row = Assert.Single(Log.Rows); Assert.Equal(LogLevel.Warning, row.Level); Assert.Same(failure, row.Error);
        Assert.Equal("Password security email could not be delivered.", row.Message);
    }
    public void Dispose() => cancellation.Dispose();
}
internal sealed class PolicySender : ITransactionalEmailSender
{
    internal List<(PasswordSecurityEmail, CancellationToken)> Calls { get; } = [];
    internal Exception? Failure { get; set; }
    internal Func<Task>? Handler { get; set; }
    public Task SendPasswordSecurityAsync(PasswordSecurityEmail email, CancellationToken ct)
    { Calls.Add((email, ct)); if (Failure is not null) throw Failure; return Handler?.Invoke() ?? Task.CompletedTask; }
    public Task SendRetailerActivationOtpAsync(string recipientEmail, string recipientName, string otp, CancellationToken cancellationToken) => throw new InvalidOperationException("Unexpected OTP email.");
    public Task SendRetailerAccountCreatedAsync(RetailerAccountCreatedEmail email, CancellationToken cancellationToken) => throw new InvalidOperationException("Unexpected account email.");
    public Task SendPasswordResetAsync(string recipientEmail, string recipientName, string resetLink, int lifetimeMinutes, CancellationToken cancellationToken) => throw new InvalidOperationException("Unexpected reset email.");
}
internal sealed class PolicyLogger : ILogger<PasswordSecurityService>
{
    internal List<(LogLevel Level, Exception? Error, string Message)> Rows { get; } = [];
    public bool IsEnabled(LogLevel logLevel) => true;
    public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
    public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter) =>
        Rows.Add((logLevel, exception, formatter(state, exception)));
}
