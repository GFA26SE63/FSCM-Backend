using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using FSCM.Application.Features.ProductionPlanning;
using FSCM.Domain.Authorization;
using FSCM.Persistence.DbContexts;
using FSCM.Persistence.ProductionPlanning;
using FSCM.Persistence.WarehouseWork;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace FSCM.API.Controllers;

[ApiController]
[Route("api/v1/factory-traceability")]
[Authorize]
public sealed class FactoryTraceabilityController(FactoryTraceabilityService service, ProductionRecallService recalls,
    IConfiguration configuration) : ControllerBase
{
    [HttpGet("application")]
    public object Application() => new { url = configuration["Traceability:PublicUrl"] ?? configuration["Traceability:BaseUrl"] ?? "http://localhost:5250/" };
    [HttpGet("trace")]
    public Task<FactoryTraceResult> Trace([FromQuery] string code, CancellationToken ct) => service.TraceAsync(code,
        Guid.Parse(User.FindFirstValue(ClaimTypes.NameIdentifier)!), User.FindFirstValue(ClaimTypes.Role)!, ct);

    [AllowAnonymous]
    [HttpPost("production-holds")]
    public async Task<ActionResult<Guid[]>> ProductionHolds([FromBody] Guid[] batchIds, CancellationToken ct)
    {
        if (!HasIntegrationKey())
            return Unauthorized();
        if (batchIds.Length is < 1 or > 100 || batchIds.Contains(Guid.Empty))
            return BadRequest();
        return await recalls.ListHeldProductionIdsAsync(batchIds, ct);
    }

    [AllowAnonymous]
    [HttpGet("sku-master")]
    public async Task<ActionResult<FactorySkuMasterItem[]>> SkuMaster([FromServices] AppDbContext db, CancellationToken ct)
    {
        if (!HasIntegrationKey()) return Unauthorized();
        return await db.ProductRecords.AsNoTracking().Where(product => product.Status == "Published")
            .OrderBy(product => product.Id)
            .Select(product => new FactorySkuMasterItem(product.Id, product.Sku, product.Name, product.Status,
                product.ShelfLifeHours, product.UpdatedAt)).ToArrayAsync(ct);
    }

    [AllowAnonymous]
    [HttpGet("production-schedules")]
    public async Task<ActionResult<FactoryScheduleItem[]>> ProductionSchedules([FromQuery] DateOnly from,
        [FromQuery] DateOnly to, [FromServices] ProductionPlanService planning, CancellationToken ct)
    {
        if (!HasIntegrationKey()) return Unauthorized();
        return await planning.ScheduleAsync(from, to, ct);
    }

    [AllowAnonymous]
    [HttpGet("production-schedules/active")]
    public async Task<ActionResult<FactoryScheduleFeed>> ActiveProductionSchedules(
        [FromServices] ProductionPlanService planning, CancellationToken ct)
    {
        if (!HasIntegrationKey()) return Unauthorized();
        return await planning.ActiveScheduleAsync(ct);
    }

    [AllowAnonymous]
    [HttpPost("production-schedules/changes")]
    public async Task<ActionResult<ScheduleDelta>> ScheduleChanges([FromBody] ScheduleCursor cursor,
        [FromServices] ProductionPlanService planning, CancellationToken ct)
    {
        if (!HasIntegrationKey()) return Unauthorized();
        if (cursor.Months is null || cursor.Months.Any(x => x.Key.Day != 1 || x.Value is not { Length: 64 }))
            return BadRequest();
        var delta = await planning.ScheduleChangesAsync(cursor, ct);
        return delta is null ? NoContent() : Ok(delta);
    }

    [AllowAnonymous]
    [HttpGet("replenishments")]
    public async Task<ActionResult<ReplenishmentView[]>> Replenishments([FromServices] ReplenishmentService replenishments, CancellationToken ct)
    {
        if (!HasIntegrationKey()) return Unauthorized();
        return await replenishments.ListForFactoryAsync(ct);
    }

    [AllowAnonymous]
    [HttpPost("replenishments/{id:guid}/start")]
    public async Task<ActionResult<ReplenishmentView>> StartReplenishment(Guid id,
        [FromServices] ReplenishmentService replenishments, CancellationToken ct)
    {
        if (!HasIntegrationKey()) return Unauthorized();
        return await replenishments.StartProductionAsync(id, ct);
    }

    [AllowAnonymous]
    [HttpPost("replenishments/{id:guid}/complete")]
    public async Task<ActionResult<ReplenishmentView>> CompleteReplenishment(Guid id, CompleteReplenishmentRequest request,
        [FromServices] ReplenishmentService replenishments, CancellationToken ct)
    {
        if (!HasIntegrationKey()) return Unauthorized();
        return await replenishments.CompleteProductionAsync(id, request, ct);
    }

    private bool HasIntegrationKey()
    {
        var secret = configuration["Traceability:ApiKey"];
        var supplied = Request.Headers["X-Traceability-Key"].ToString();
        return !string.IsNullOrWhiteSpace(secret) && secret.Length >= 32 && CryptographicOperations.FixedTimeEquals(
            SHA256.HashData(Encoding.UTF8.GetBytes(secret)), SHA256.HashData(Encoding.UTF8.GetBytes(supplied)));
    }

    public sealed record FactorySkuMasterItem(Guid Id, string Sku, string Name, string Status, int ShelfLifeHours, DateTimeOffset UpdatedAt);
}
