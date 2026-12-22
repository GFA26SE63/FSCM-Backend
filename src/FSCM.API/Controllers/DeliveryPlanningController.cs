using System.Security.Claims;
using FSCM.Application.Features.DeliveryWaves;
using FSCM.Application.Features.Orders;
using FSCM.Domain.Authorization;
using FSCM.Persistence.DeliveryWaves;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace FSCM.API.Controllers;

[ApiController, Authorize, Route("api/v1/delivery-planning")]
public sealed class DeliveryPlanningController(DeliveryPlanningStore plans, IDeliveryPreparationService preparation) : ControllerBase
{
    [HttpGet("batches")]
    public Task<IReadOnlyCollection<DeliveryPlanningBatch>> Batches(CancellationToken ct) =>
        plans.ListBatchesAsync(Guid.Parse(User.FindFirstValue(ClaimTypes.NameIdentifier)!), User.FindFirstValue(ClaimTypes.Role)!, ct);

    [HttpGet("{orderId:guid}/trace")]
    public async Task<ActionResult<DeliveryPlanningTrace>> Trace(Guid orderId, [FromQuery] Guid? runId, CancellationToken ct)
    {
        var trace = await plans.ReadPlanningTraceAsync(orderId, runId, Guid.Parse(User.FindFirstValue(ClaimTypes.NameIdentifier)!),
            User.FindFirstValue(ClaimTypes.Role)!, ct);
        return trace is null ? NoContent() : Ok(trace);
    }

    [HttpPost("run")]
    public async Task<object> Run(CancellationToken ct)
    {
        DeliveryWaveRules.RequireStaff(User.FindFirstValue(ClaimTypes.Role) ?? "");
        return new { processed = await plans.ReconcileAsync(ct) };
    }

    [HttpPost("allocate-now")]
    public async Task<object> AllocateNow(CancellationToken ct)
    {
        if (!Guid.TryParse(User.FindFirstValue(ClaimTypes.NameIdentifier), out var actor))
            throw OrderOperationException.Forbidden("Tài khoản không hợp lệ.");
        return new { processed = await plans.AllocateQueuedNowAsync(actor, User.FindFirstValue(ClaimTypes.Role) ?? "", ct) };
    }

    [HttpPost("prepare-ready")]
    public Task<DeliveryPreparationBatch> PrepareReady(CancellationToken ct) => preparation.PrepareReadyAsync(null,
        Guid.Parse(User.FindFirstValue(ClaimTypes.NameIdentifier)!), User.FindFirstValue(ClaimTypes.Role) ?? "", ct);
}
