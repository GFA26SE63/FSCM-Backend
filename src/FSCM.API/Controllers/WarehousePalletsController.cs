using System.Net;
using System.Security.Claims;
using FSCM.Application.Features.QrLabels;
using FSCM.Persistence.WarehouseWork;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace FSCM.API.Controllers;

[ApiController]
[Route("api/v1/warehouse-pallets")]
[Authorize]
public sealed class WarehousePalletsController(WarehouseWorkService service, IQrCodeRenderer qr) : ControllerBase
{
    private Guid Actor => Guid.Parse(User.FindFirstValue(ClaimTypes.NameIdentifier)!);
    private string Role => User.FindFirstValue(ClaimTypes.Role)!;

    [HttpGet]
    public Task<WarehousePalletSummary[]> List(Guid warehouseId, CancellationToken ct)
        => service.WarehousePalletsAsync(warehouseId, Actor, Role, ct);

    [HttpGet("detail")]
    public Task<WarehousePalletDetail> Detail(Guid warehouseId, string code, CancellationToken ct)
        => service.WarehousePalletDetailAsync(warehouseId, code, Actor, Role, ct);

    [HttpPost]
    public Task<WarehousePalletDetail> Create(CreateWarehousePalletRequest request, CancellationToken ct)
        => service.CreateWarehousePalletAsync(request, Actor, Role, ct);

    [HttpPost("move")]
    public Task<WarehousePalletDetail> Move(MoveWarehousePalletRequest request, CancellationToken ct)
        => service.MoveWarehousePalletAsync(request, Actor, Role, ct);

    [HttpGet("{id:guid}/qr")]
    public async Task<object> Qr(Guid id, CancellationToken ct)
    {
        var pallet = await service.WarehousePalletByIdAsync(id, Actor, Role, ct);
        return new { pallet.Code, Svg = qr.RenderSvg(pallet.Code) };
    }

    [HttpGet("{id:guid}/label")]
    public async Task<ContentResult> Label(Guid id, CancellationToken ct)
    {
        var pallet = await service.WarehousePalletByIdAsync(id, Actor, Role, ct);
        return Content("<!doctype html><html lang='vi'><meta charset='utf-8'><title>Nhãn pallet kho</title>" +
            "<style>body{font:16px Arial;padding:24px}article{width:320px;border:1px solid;padding:16px;text-align:center}svg{width:240px;height:240px}@media print{button{display:none}}</style>" +
            "<button onclick='window.print()'>In nhãn pallet</button><article><h1>Pallet kho</h1>" + qr.RenderSvg(pallet.Code) +
            $"<p>{WebUtility.HtmlEncode(pallet.Code)}</p></article></html>", "text/html; charset=utf-8");
    }
}
