using System.Security.Claims;
using FSCM.Application.Features.Inventory;
using FSCM.Application.Features.ProductionPlanning;
using FSCM.Domain.Authorization;
using FSCM.Persistence.ProductionPlanning;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace FSCM.API.Controllers;

[ApiController]
[Authorize]
[Route("api/v1/production-plans")]
public sealed class ProductionPlansController(ProductionPlanService service) : ControllerBase
{
    [HttpGet]
    public Task<ProductionPlanSummary[]> List(CancellationToken ct)
    {
        Actor();
        return service.ListAsync(ct);
    }

    [ActionName(nameof(List))]
    [HttpGet("settings")]
    public Task<ProductionPlanSettings> Settings(CancellationToken ct)
    {
        Actor();
        return service.SettingsAsync(ct);
    }

    [HttpGet("{id:guid}")]
    public Task<ProductionPlanDetail> Get(Guid id, CancellationToken ct)
    {
        Actor();
        return service.GetAsync(id, ct);
    }

    [HttpGet("{id:guid}/analysis")]
    public Task<ProductionSkuAnalysis> Analysis(Guid id, [FromQuery] Guid productId, CancellationToken ct)
    {
        Actor();
        return service.AnalysisAsync(id, productId, ct);
    }

    [HttpGet("{id:guid}/orders")]
    public Task<ProductionOrderDetail> Orders(Guid id, [FromQuery] Guid productId, [FromQuery] Guid warehouseId,
        [FromQuery] DateOnly? month, CancellationToken ct)
    {
        Actor();
        return service.OrdersAsync(id, productId, warehouseId, month, ct);
    }

    [HttpPost]
    public Task<ProductionPlanDetail> Generate(GenerateProductionPlan request, CancellationToken ct) =>
        service.GenerateAsync(request, Actor(), ct);

    [HttpPost("{id:guid}/adjust")]
    public Task<ProductionPlanDetail> Adjust(Guid id, AdjustProductionPlan request, CancellationToken ct) =>
        service.AdjustAsync(id, request, Actor(), ct);

    [HttpPost("{id:guid}/approve")]
    public Task<ProductionPlanDetail> Approve(Guid id, CancellationToken ct) =>
        service.ReviewAsync(id, Actor(), null, ct);

    [HttpPost("{id:guid}/reject")]
    public Task<ProductionPlanDetail> Reject(Guid id, RejectProductionPlan request, CancellationToken ct) =>
        service.ReviewAsync(id, Actor(), request, ct);

    private ProductionPlanner Actor()
    {
        var role = User.FindFirstValue(ClaimTypes.Role);
        if (role is not (SystemRoles.Admin or SystemRoles.Operator) ||
            !Guid.TryParse(User.FindFirstValue(ClaimTypes.NameIdentifier), out var id))
            throw InventoryOperationException.Forbidden("Kế hoạch sản xuất chỉ dành cho phạm vi điều hành liên kho.");
        return new(id, User.Identity?.Name ?? role, role);
    }
}
