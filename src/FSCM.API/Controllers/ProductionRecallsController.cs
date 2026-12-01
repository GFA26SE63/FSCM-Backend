using System.Security.Claims;
using FSCM.Application.Features.Inventory;
using FSCM.Domain.Authorization;
using FSCM.Persistence.WarehouseWork;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace FSCM.API.Controllers;

[ApiController]
[Authorize]
[Route("api/v1/production-recalls")]
public sealed class ProductionRecallsController(ProductionRecallService service) : ControllerBase
{
    [HttpGet]
    public Task<ProductionRecallSummary[]> List(CancellationToken ct)
    {
        EnsureCrossWarehouseScope();
        return service.ListAsync(ct);
    }

    [HttpGet("{id:guid}")]
    public Task<ProductionRecallDetail> Get(Guid id, CancellationToken ct)
    {
        EnsureCrossWarehouseScope();
        return service.GetAsync(id, ct);
    }

    [HttpPost]
    public Task<ProductionRecallDetail> Create(OpenProductionRecallRequest request, CancellationToken ct) =>
        service.CreateAsync(request, Actor(), ct);

    [HttpPost("{id:guid}/refresh")]
    public Task<ProductionRecallDetail> Refresh(Guid id, ChangeProductionRecallRequest request, CancellationToken ct) =>
        service.RefreshAsync(id, request.ExpectedVersion, Actor(), ct);

    [HttpPost("{id:guid}/targets/{targetId:guid}/assign")]
    public Task<ProductionRecallDetail> Assign(Guid id, Guid targetId, AssignProductionRecallRequest request, CancellationToken ct) =>
        service.AssignAsync(id, targetId, request, Actor(), ct);

    [HttpPost("{id:guid}/targets/{targetId:guid}/resolve")]
    public Task<ProductionRecallDetail> Resolve(Guid id, Guid targetId, ResolveProductionRecallRequest request, CancellationToken ct) =>
        service.ResolveAsync(id, targetId, request, Actor(), ct);

    [HttpPost("{id:guid}/close")]
    public Task<ProductionRecallDetail> Close(Guid id, ChangeProductionRecallRequest request, CancellationToken ct) =>
        service.CloseAsync(id, request.ExpectedVersion, Actor(), ct);

    private Guid Actor()
    {
        EnsureCrossWarehouseScope();
        return Guid.TryParse(User.FindFirstValue(ClaimTypes.NameIdentifier), out var id)
            ? id : throw InventoryOperationException.Forbidden("Không xác định được người dùng.");
    }

    private void EnsureCrossWarehouseScope()
    {
        if (User.FindFirstValue(ClaimTypes.Role) is not (SystemRoles.Admin or SystemRoles.Operator))
            throw InventoryOperationException.Forbidden("Hồ sơ thu hồi chỉ dành cho phạm vi điều hành liên kho.");
    }
}
