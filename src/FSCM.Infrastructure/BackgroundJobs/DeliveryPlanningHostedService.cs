using FSCM.Application.Features.DeliveryWaves;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace FSCM.Infrastructure.BackgroundJobs;

public sealed record DeliverySupplyPolling(bool Enabled);

public sealed class DeliveryPlanningHostedService(IServiceScopeFactory scopes, TimeProvider clock,
    DeliverySupplyPolling polling, ILogger<DeliveryPlanningHostedService> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(30), clock);
        do
        {
            try
            {
                await using var scope = scopes.CreateAsyncScope();
                // A single pass owns planning and preparation. Keep time-based events
                // (cutoffs, expiry, upcoming dispatch windows and retries) on the local clock.
                if (polling.Enabled)
                    await scope.ServiceProvider.GetRequiredService<IDeliveryPreparationService>()
                        .RunAutomaticAsync(null, stoppingToken);
                else
                    await scope.ServiceProvider.GetRequiredService<IDeliveryPlanningCoordinator>()
                        .SweepDeadlinesAsync(stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { break; }
            catch (Exception error) { logger.LogError(error, "Could not reconcile delivery schedules."); }
        } while (!stoppingToken.IsCancellationRequested && await timer.WaitForNextTickAsync(stoppingToken));
    }
}
