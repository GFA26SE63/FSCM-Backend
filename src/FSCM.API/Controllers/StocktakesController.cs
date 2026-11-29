using System.Security.Claims;
using FSCM.Application.Features.Inventory;
using FSCM.Application.Features.Stocktakes;
using FSCM.Persistence.DbContexts;
using FSCM.Persistence.Stocktakes;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace FSCM.API.Controllers;

[ApiController]
[Authorize]
[Route("api/v1/stocktakes")]
public sealed class StocktakesController(AppDbContext db, TimeProvider clock) : ControllerBase
{
    private StocktakeService Service => new(db, clock);
    private Guid Actor => Guid.TryParse(User.FindFirstValue(ClaimTypes.NameIdentifier), out var actor)
        ? actor : throw InventoryOperationException.Forbidden("Phiên đăng nhập không hợp lệ.");
    private string Role => User.FindFirstValue(ClaimTypes.Role) ?? "";

    [HttpGet]
    public Task<StocktakePage> List([FromQuery] Guid? warehouseId, [FromQuery] string? status,
        [FromQuery] int page = 1, [FromQuery] int pageSize = 20, CancellationToken ct = default) =>
        Service.ListAsync(Actor, Role, warehouseId, status, page, pageSize, ct);

    [HttpGet("warehouses")]
    public Task<StocktakeWarehouse[]> Warehouses(CancellationToken ct) => Service.WarehousesAsync(Actor, Role, ct);

    [HttpGet("candidates")]
    public Task<StocktakeCandidate[]> Candidates([FromQuery] Guid warehouseId, CancellationToken ct) =>
        Service.CandidatesAsync(warehouseId, Actor, Role, ct);

    [HttpGet("{id:guid}")]
    public Task<StocktakeResult> Get(Guid id, CancellationToken ct) => Service.GetAsync(id, Actor, Role, ct);

    [HttpPost]
    public Task<StocktakeResult> Create(CreateStocktakeData data, CancellationToken ct) => Service.CreateAsync(data, Actor, Role, ct);

    [HttpPut("{id:guid}/counts")]
    public Task<StocktakeResult> SaveCounts(Guid id, SaveStocktakeCountsData data, CancellationToken ct) =>
        Service.SaveCountsAsync(id, data, Actor, Role, ct);

    [HttpPost("{id:guid}/submit")]
    public Task<StocktakeResult> Submit(Guid id, StocktakeActionData data, CancellationToken ct) => Service.ActAsync(id, "submit", data, Actor, Role, ct);
    [HttpPost("{id:guid}/refresh")]
    public Task<StocktakeResult> Refresh(Guid id, StocktakeActionData data, CancellationToken ct) => Service.ActAsync(id, "refresh", data, Actor, Role, ct);
    [HttpPost("{id:guid}/cancel")]
    public Task<StocktakeResult> Cancel(Guid id, StocktakeActionData data, CancellationToken ct) => Service.ActAsync(id, "cancel", data, Actor, Role, ct);
    [HttpPost("{id:guid}/approve")]
    public Task<StocktakeResult> Approve(Guid id, StocktakeActionData data, CancellationToken ct) => Service.ActAsync(id, "approve", data, Actor, Role, ct);
    [HttpPost("{id:guid}/reject")]
    public Task<StocktakeResult> Reject(Guid id, StocktakeActionData data, CancellationToken ct) => Service.ActAsync(id, "reject", data, Actor, Role, ct);
}
