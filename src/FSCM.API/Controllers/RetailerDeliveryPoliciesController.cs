using System.Security.Claims;
using FSCM.Application.Features.DeliveryWaves;
using FSCM.Application.Features.Orders;
using FSCM.Persistence.DeliveryWaves;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace FSCM.API.Controllers;

[ApiController, Authorize, Route("api/v1/retailers/{retailerId:guid}/delivery-policy")]
public sealed class RetailerDeliveryPoliciesController(DeliveryPlanningStore plans) : ControllerBase
{
    [HttpGet]
    public Task<DeliveryRetailerPolicyResult> Get(Guid retailerId, CancellationToken ct) => plans.GetRetailerPolicyAsync(retailerId, Role(), ct);

    [HttpPut]
    public Task<DeliveryRetailerPolicyResult> Update(Guid retailerId, UpdateDeliveryRetailerPolicy request, CancellationToken ct) =>
        plans.UpdateRetailerPolicyAsync(retailerId, request, Actor(), Role(), ct);

    private Guid Actor() => Guid.TryParse(User.FindFirstValue(ClaimTypes.NameIdentifier), out var id) ? id
        : throw OrderOperationException.Forbidden("Tài khoản không hợp lệ.");
    private string Role() => User.FindFirstValue(ClaimTypes.Role) ?? "";
}
