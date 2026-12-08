using FSCM.Application.Features.AllocationRuns;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace FSCM.Infrastructure.BackgroundJobs;

public sealed class PurchaseOrderBatchHostedService(IServiceScopeFactory scopes, TimeProvider clock,
    ILogger<PurchaseOrderBatchHostedService> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(30), clock);
        do
        {
            try
            {
                await using var scope = scopes.CreateAsyncScope();
                var due = await scope.ServiceProvider.GetRequiredService<IPurchaseOrderBatches>()
                    .ListDueAsync(clock.GetUtcNow(), stoppingToken);
                foreach (var order in due)
                {
                    await using var attempt = scopes.CreateAsyncScope();
                    await attempt.ServiceProvider.GetRequiredService<IRealTimeAllocationService>().PlanPurchaseOrderAsync(
                        order.OrderId, order.ActorId, PurchaseOrderCutoffs.For(order.QueuedAt), stoppingToken);
                }
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { break; }
            catch (Exception error) { logger.LogError(error, "Could not process purchase order batches."); }
        } while (!stoppingToken.IsCancellationRequested && await timer.WaitForNextTickAsync(stoppingToken));
    }
}
