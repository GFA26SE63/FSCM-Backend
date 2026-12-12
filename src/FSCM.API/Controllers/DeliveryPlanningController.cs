using System.Security.Claims;
using FSCM.Application.Features.DeliveryWaves;
using FSCM.Domain.Authorization;
using FSCM.Persistence.DeliveryWaves;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace FSCM.API.Controllers;

[ApiController, Authorize, Route("api/v1/delivery-planning")]
public sealed class DeliveryPlanningController(DeliveryPlanningStore plans) : ControllerBase
{
    [HttpGet("batches")]
    public Task<IReadOnlyCollection<DeliveryPlanningBatch>> Batches(CancellationToken ct) =>
        plans.ListBatchesAsync(Guid.Parse(User.FindFirstValue(ClaimTypes.NameIdentifier)!), User.FindFirstValue(ClaimTypes.Role)!, ct);

    [HttpPost("run")]
    public async Task<object> Run(CancellationToken ct)
    {
        DeliveryWaveRules.RequireStaff(User.FindFirstValue(ClaimTypes.Role) ?? "");
        return new { processed = await plans.ReconcileAsync(ct) };
    }
}
