using FSCM.Application.Features.ProductionPlanning;
using FSCM.Application.Features.WarehouseConfiguration;
using FSCM.Persistence.ProductionPlanning;

namespace FSCM.API.Workers;

public sealed class ProductionPlanWorker(IServiceScopeFactory scopes, TimeProvider clock,
    ILogger<ProductionPlanWorker> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        // Read settings like the other FSCM jobs. Check coverage once per Vietnam
        // day, on startup, or immediately after the period is changed or re-enabled.
        (DateOnly Day, string Period, int FiscalYearStartMonth)? lastCheck = null;
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(15), clock);
        do
        {
            try
            {
                await using var scope = scopes.CreateAsyncScope();
                var settings = await scope.ServiceProvider.GetRequiredService<BackgroundJobSettings>()
                    .ReadAsync<ProductionPlanningSettings>(BackgroundJobSettings.ProductionPlanningKey, stoppingToken);
                var current = (ProductionForecast.Today(clock), settings.Period, settings.FiscalYearStartMonth);
                if (!settings.Enabled) lastCheck = null;
                else if (lastCheck != current)
                {
                    var id = await scope.ServiceProvider.GetRequiredService<ProductionPlanService>()
                        .GenerateNextAsync(settings.Period, stoppingToken);
                    lastCheck = current;
                    if (id.HasValue) logger.LogInformation("Published automatic production plan {RunId}", id);
                }
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { break; }
            catch (Exception error) { logger.LogError(error, "Could not generate automatic production plan."); }
        } while (await timer.WaitForNextTickAsync(stoppingToken));
    }
}
