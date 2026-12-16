using System.Net.Http.Headers;
using FSCM.Application.Features.Identity;
using FSCM.Application.Features.Maps;
using FSCM.Application.Features.QrLabels;
using FSCM.Application.Features.Storage;
using FSCM.Infrastructure.BackgroundJobs;
using FSCM.Infrastructure.ExternalServices;
using FSCM.Application.Features.Payments;
using FSCM.Infrastructure.Identity;
using FSCM.Infrastructure.Maps;
using FSCM.Infrastructure.Payments;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace FSCM.Infrastructure;

public static class DependencyInjection
{
    public static IServiceCollection AddInfrastructureServices(
        this IServiceCollection services,
        IConfiguration configuration)
    {
        services.AddMemoryCache();
        services.AddHttpClient();
        services.Configure<BrevoOptions>(configuration.GetSection(BrevoOptions.SectionName));
        services.AddHttpClient<ITransactionalEmailSender, BrevoTransactionalEmailSender>((provider, client) =>
        {
            var options = provider.GetRequiredService<IOptions<BrevoOptions>>().Value;
            client.BaseAddress = new Uri(options.ApiBaseUrl);
            client.Timeout = TimeSpan.FromSeconds(15);
        });
        services.AddHttpClient<ISmsSender, BrevoSmsSender>((provider, client) =>
        {
            var options = provider.GetRequiredService<IOptions<BrevoOptions>>().Value;
            client.BaseAddress = new Uri(options.ApiBaseUrl);
            client.Timeout = TimeSpan.FromSeconds(15);
        });
        services.AddSingleton(configuration.GetSection(RetailerActivationOptions.SectionName)
            .Get<RetailerActivationOptions>() ?? new RetailerActivationOptions());
        services.AddSingleton(configuration.GetSection(PasswordResetOptions.SectionName)
            .Get<PasswordResetOptions>() ?? new PasswordResetOptions());
        services.AddHttpClient("VietMap", client => client.Timeout = TimeSpan.FromSeconds(10));
        services.AddSingleton<VietMapProvider>();
        services.AddSingleton<IMapProvider>(provider => provider.GetRequiredService<VietMapProvider>());
        services.AddSingleton<IPasswordHasher, BcryptPasswordHasher>();
        services.AddSingleton<IIdentityTokenProvider, JwtIdentityTokenProvider>();
        services.AddSingleton<IQrCodeRenderer, QrCoderQrCodeRenderer>();

        services.Configure<FscmBlobStorageOptions>(configuration.GetSection(FscmBlobStorageOptions.SectionName));
        services.AddSingleton<IImageStorage, AzureBlobImageStorage>();

        services.AddHostedService<DateTrackerHostedService>();
        // The legacy daily worker targets archived RUN_* tables. Retailer POs use the batch worker below.
        services.Configure<AllocationRunOptions>(configuration.GetSection(AllocationRunOptions.SectionName));
        services.AddHostedService<InventoryOutboxHostedService>();
        services.AddHostedService<OrderDeadlineHostedService>();
        services.AddHostedService<AllocationRecoveryHostedService>();
        services.AddHostedService<PurchaseOrderBatchHostedService>();
        var polling = new DeliverySupplyPolling(configuration.GetValue("BackgroundJobs:DeliverySupplyPolling:Enabled", true));
        services.AddSingleton(polling);
        services.AddHostedService<DeliveryPlanningHostedService>();
        // The preparation timer also reconciles the entire queue before it looks for DOs.
        if (polling.Enabled) services.AddHostedService<DeliveryPreparationHostedService>();
        services.AddSingleton<IPayOsGateway>(_ => new PayOsGateway(configuration));

        services.AddHttpClient("OpenAI", client =>
        {
            var baseUrl = configuration["OpenAI:BaseUrl"];
            var apiKey = configuration["OpenAI:ApiKey"];

            if (Uri.TryCreate(baseUrl, UriKind.Absolute, out var uri))
            {
                client.BaseAddress = uri;
            }

            if (!string.IsNullOrWhiteSpace(apiKey))
            {
                client.DefaultRequestHeaders.Authorization =
                    new AuthenticationHeaderValue("Bearer", apiKey);
            }
        });

        return services;
    }
}
