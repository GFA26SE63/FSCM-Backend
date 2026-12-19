using System.Security.Claims;
using FSCM.Persistence.WarehouseWork;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace FSCM.API.Controllers;

[ApiController]
[Authorize]
[Route("api/v1/replenishment-requests")]
public sealed class ReplenishmentRequestsController(ReplenishmentService service) : ControllerBase
{
    [HttpGet]
    public Task<ReplenishmentView[]> List(CancellationToken ct) => service.ListAsync(Actor(), Role(), ct);

    [HttpGet("options")]
    public Task<ReplenishmentOptions> Options(CancellationToken ct) => service.OptionsAsync(Actor(), Role(), ct);

    [HttpGet("shortages")]
    public Task<ReplenishmentShortage[]> Shortages(CancellationToken ct) => service.ShortagesAsync(Actor(), Role(), ct);

    [HttpPost("batch")]
    public Task<ReplenishmentView[]> CreateBatch(CreateReplenishmentBatchRequest request, CancellationToken ct) =>
        service.CreateBatchAsync(request, Actor(), Role(), ct);

    [HttpPost("manual")]
    public Task<ReplenishmentView> CreateManual(CreateManualReplenishmentRequest request, CancellationToken ct) =>
        service.CreateManualAsync(request, Actor(), Role(), ct);

    [HttpPost("claims/{claimId:guid}")]
    public Task<ReplenishmentView> Create(Guid claimId, CreateReplenishmentRequest request, CancellationToken ct) =>
        service.CreateAsync(claimId, request, Actor(), Role(), ct);

    [HttpPost("{id:guid}/review")]
    public Task<ReplenishmentView> Review(Guid id, ReviewReplenishmentRequest request, CancellationToken ct) =>
        service.ReviewAsync(id, request, Actor(), Role(), ct);

    [HttpPost("{id:guid}/cancel")]
    public Task<ReplenishmentView> Cancel(Guid id, ChangeReplenishmentRequest request, CancellationToken ct) =>
        service.CancelAsync(id, request.ExpectedVersion, Actor(), Role(), ct);

    private Guid Actor() => Guid.Parse(User.FindFirstValue(ClaimTypes.NameIdentifier)!);
    private string Role() => User.FindFirstValue(ClaimTypes.Role)!;
}
