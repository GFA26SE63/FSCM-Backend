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

    [HttpGet("schedule")]
    public Task<string[]> Schedule(CancellationToken ct) => batches.GetCutoffTimesAsync(ct);

    [HttpPost("approve")]
    public async Task<IActionResult> Approve(ApprovePurchaseOrderBatch request, CancellationToken ct)
    {
        if (!Guid.TryParse(User.FindFirstValue(ClaimTypes.NameIdentifier), out var actor)) return Forbid();
        return Ok(new { quotesIssued = await batches.ApproveAsync(request.CutoffAt, actor, ct) });
    }
}

public sealed record ApprovePurchaseOrderBatch(DateTimeOffset CutoffAt);
