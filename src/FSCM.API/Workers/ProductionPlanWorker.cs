using FSCM.Application.Features.ProductionPlanning;
using FSCM.Application.Features.WarehouseConfiguration;
using FSCM.Persistence.ProductionPlanning;

namespace FSCM.API.Workers;

public sealed class ProductionPlanWorker(IServiceScopeFactory scopes, TimeProvider clock,
    ILogger<ProductionPlanWorker> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        // Read settings like the other FSCM jobs. Check once per Vietnam day, when
        // configuration changes, or when a configured fiscal year crosses its closing time.
        (DateOnly Day, string Fingerprint)? lastCheck = null;
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(15), clock);
        do
        {
            try
            {
                await using var scope = scopes.CreateAsyncScope();
                var settings = await scope.ServiceProvider.GetRequiredService<BackgroundJobSettings>()
                    .ReadAsync<ProductionPlanningSettings>(BackgroundJobSettings.ProductionPlanningKey, stoppingToken);
                var now = clock.GetUtcNow();
                var years = FiscalCalendar.Normalize(settings.FiscalYears, out _);
                var fingerprint = string.Join('|', years.Select(y =>
                    $"{y.Code}:{y.StartDate:O}:{y.EndDate:O}:{y.ClosingAt:O}:{FiscalCalendar.IsClosed(y, now)}"));
                var current = (ProductionForecast.Today(clock), fingerprint);
                if (!settings.Enabled || years.Length == 0) lastCheck = null;
                else if (lastCheck != current)
                {
                    var id = await scope.ServiceProvider.GetRequiredService<ProductionPlanService>()
                        .GenerateNextAsync(stoppingToken);
                    lastCheck = current;
                    if (id.HasValue) logger.LogInformation("Published automatic production plan {RunId}", id);
                }
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { break; }
            catch (Exception error) { logger.LogError(error, "Could not generate automatic production plan."); }
        } while (await timer.WaitForNextTickAsync(stoppingToken));
    }
}
