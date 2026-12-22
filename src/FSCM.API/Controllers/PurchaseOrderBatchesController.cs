using System.Security.Claims;
using FSCM.Application.Features.AllocationRuns;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace FSCM.API.Controllers;

[ApiController]
[Route("api/v1/allocation/purchase-order-batches")]
[Authorize]
public sealed class PurchaseOrderBatchesController(IPurchaseOrderBatches batches) : ControllerBase
{
    [HttpGet]
    public Task<PurchaseOrderBatch[]> List(CancellationToken ct) => batches.ListAsync(ct);

    /// <summary>Saved evidence for a specific allocation attempt, including real-time execution orders.</summary>
    [HttpGet("{runId:guid}/trace")]
    public Task<AllocationAttemptTrace> Trace(Guid runId, CancellationToken ct) => batches.TraceAsync(runId, ct);

    [HttpGet("schedule")]
    public Task<string[]> Schedule(CancellationToken ct) => batches.GetCutoffTimesAsync(ct);

    /// <summary>Plans the queued requests now instead of waiting for the next cutoff; approval stays a separate step.</summary>
    [HttpPost("run-now")]
    public async Task<IActionResult> RunNow(
        [FromServices] IServiceScopeFactory scopes, [FromServices] TimeProvider clock, CancellationToken ct)
    {
        var now = clock.GetUtcNow();
        var cutoff = new DateTimeOffset(now.UtcTicks - now.UtcTicks % TimeSpan.TicksPerSecond, TimeSpan.Zero);
        var queued = await batches.ListQueuedAsync(cutoff, ct);
        foreach (var order in queued)
        {
            await using var attempt = scopes.CreateAsyncScope();
            await attempt.ServiceProvider.GetRequiredService<IPurchaseOrderPlanner>()
                .PlanPurchaseOrderAsync(order.OrderId, order.ActorId, cutoff, ct);
        }
        return Ok(new { cutoffAt = cutoff, planned = queued.Length });
    }

    [HttpPost("approve")]
    public async Task<IActionResult> Approve(ApprovePurchaseOrderBatch request, CancellationToken ct)
    {
        if (!Guid.TryParse(User.FindFirstValue(ClaimTypes.NameIdentifier), out var actor)) return Forbid();
        return Ok(new { quotesIssued = await batches.ApproveAsync(request.CutoffAt, actor, ct) });
    }
}

public sealed record ApprovePurchaseOrderBatch(DateTimeOffset CutoffAt);
