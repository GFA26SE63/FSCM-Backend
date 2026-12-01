using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using FSCM.Domain.Authorization;
using FSCM.Persistence.WarehouseWork;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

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
        var secret = configuration["Traceability:ApiKey"];
        var supplied = Request.Headers["X-Traceability-Key"].ToString();
        if (string.IsNullOrWhiteSpace(secret) || secret.Length < 32 || !CryptographicOperations.FixedTimeEquals(
            SHA256.HashData(Encoding.UTF8.GetBytes(secret)), SHA256.HashData(Encoding.UTF8.GetBytes(supplied))))
            return Unauthorized();
        if (batchIds.Length is < 1 or > 100 || batchIds.Contains(Guid.Empty))
            return BadRequest();
        return await recalls.ListHeldProductionIdsAsync(batchIds, ct);
    }
}
