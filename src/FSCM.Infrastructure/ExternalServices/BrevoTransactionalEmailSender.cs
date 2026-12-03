using FSCM.Application.Features.WarehouseConfiguration;
using System.Net.Http.Json;
using FSCM.Application.Features.Identity;
using Microsoft.Extensions.Options;

namespace FSCM.Infrastructure.ExternalServices;

public sealed class BrevoTransactionalEmailSender(
    HttpClient client, IOptions<BrevoOptions> options, IWarehouseConfigurationStore store)
    : ITransactionalEmailSender
{
    public async Task SendPasswordSecurityAsync(PasswordSecurityEmail email, CancellationToken ct)
    {
        static string Number(int value) => value.ToString(System.Globalization.CultureInfo.InvariantCulture);
        static string LocalTime(DateTimeOffset value) => value.ToOffset(TimeSpan.FromHours(7))
            .ToString("dd/MM/yyyy HH:mm:ss 'UTC+07:00'", System.Globalization.CultureInfo.InvariantCulture);
        var rendered = await EmailTemplates.RenderAsync(store,
            email.LockedUntil is null ? EmailTemplates.FailedPasswordKey : EmailTemplates.AccountLockedKey,
            new Dictionary<string, string>
            {
                ["recipientName"] = email.RecipientName, ["occurredAt"] = LocalTime(email.OccurredAt),
                ["failedAttempts"] = Number(email.FailedAttempts), ["maxFailedAttempts"] = Number(email.MaxFailedAttempts),
                ["remainingAttempts"] = Number(Math.Max(0, email.MaxFailedAttempts - email.FailedAttempts)),
                ["lockoutMinutes"] = Number(email.LockoutMinutes),
                ["lockedUntil"] = email.LockedUntil is { } until ? LocalTime(until) : string.Empty
            }, ct);
        await SendAsync(email.RecipientEmail, email.RecipientName, rendered.Subject, rendered.HtmlContent, ct);
    }

    public async Task SendRetailerActivationOtpAsync(
        string recipientEmail, string recipientName, string otp, CancellationToken cancellationToken)
        => await SendRetailerActivationOtpAsync(recipientEmail, recipientName, otp,
            await new RetailerOtpSettings(store).ReadAsync(cancellationToken), cancellationToken);

    public async Task SendRetailerActivationOtpAsync(
        string recipientEmail, string recipientName, string otp, RetailerOtpPolicy policy, CancellationToken cancellationToken)
    {
        var email = await EmailTemplates.RenderAsync(store, EmailTemplates.OtpKey,
            new Dictionary<string, string> { ["recipientName"] = recipientName, ["otp"] = otp }, cancellationToken, policy);
        await SendAsync(recipientEmail, recipientName, email.Subject, email.HtmlContent, cancellationToken);
    }

    public async Task SendRetailerAccountCreatedAsync(
        RetailerAccountCreatedEmail email, CancellationToken cancellationToken)
    {
        var rendered = await EmailTemplates.RenderAsync(store, EmailTemplates.AccountCreatedKey,
            new Dictionary<string, string>
            {
                ["recipientName"] = email.RecipientName, ["retailerName"] = email.RetailerName,
                ["retailerCode"] = email.RetailerCode, ["phone"] = email.Phone
            }, cancellationToken);
        await SendAsync(email.RecipientEmail, email.RecipientName,
            rendered.Subject, rendered.HtmlContent, cancellationToken);
    }

    public async Task SendPasswordResetAsync(
        string recipientEmail, string recipientName, string resetLink, int lifetimeMinutes,
        CancellationToken cancellationToken)
    {
        var rendered = await EmailTemplates.RenderAsync(store, EmailTemplates.PasswordResetKey,
            new Dictionary<string, string>
            {
                ["recipientName"] = recipientName, ["resetLink"] = resetLink,
                ["resetLifetimeMinutes"] = lifetimeMinutes.ToString(System.Globalization.CultureInfo.InvariantCulture)
            }, cancellationToken);
        await SendAsync(recipientEmail, recipientName, rendered.Subject, rendered.HtmlContent, cancellationToken);
    }

    private async Task SendAsync(
        string recipientEmail, string recipientName, string subject, string htmlContent,
        CancellationToken cancellationToken)
    {
        var settings = options.Value;
        if (string.IsNullOrWhiteSpace(settings.ApiKey) || string.IsNullOrWhiteSpace(settings.SenderEmail))
            throw new InvalidOperationException("Brevo transactional email is not configured.");

        using var request = new HttpRequestMessage(HttpMethod.Post, "smtp/email");
        request.Headers.Add("api-key", settings.ApiKey);
        request.Content = JsonContent.Create(new
        {
            sender = new { name = settings.SenderName, email = settings.SenderEmail },
            to = new[] { new { name = recipientName, email = recipientEmail } },
            subject,
            htmlContent
        });
        using var response = await client.SendAsync(request, cancellationToken);
        if (!response.IsSuccessStatusCode)
            throw new HttpRequestException($"Brevo returned HTTP {(int)response.StatusCode}.");
    }
}
