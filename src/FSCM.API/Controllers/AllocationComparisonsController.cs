using FSCM.Application.Features.AllocationRuns;
using FSCM.Domain.Allocation;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace FSCM.API.Controllers;

[ApiController]
[Authorize]
[Route("api/v1/allocation-comparisons")]
public sealed class AllocationComparisonsController(AllocationPolicyService policy) : ControllerBase
{
    [HttpGet("weights")]
    public Task<AllocationWeights> Weights(CancellationToken cancellationToken) =>
        policy.WeightsAsync(cancellationToken);

    [HttpPost]
    [RequestSizeLimit(512 * 1024)]
    public async Task<ActionResult<AllocationComparisonReport>> Run(AllocationComparisonRequest request,
        CancellationToken cancellationToken)
    {
        var published = await policy.WeightsAsync(cancellationToken);
        try
        {
            return AllocationComparison.Run(request, published, cancellationToken);
        }
        catch (ArgumentException exception)
        {
            return Problem(title: "Dữ liệu mô phỏng không hợp lệ", detail: exception.Message, statusCode: 400);
        }
    }
}
