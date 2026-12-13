using System.Security.Claims;
using FSCM.Application.Features.DeliveryWaves;
using FSCM.Application.Features.Orders;
using FSCM.Domain.Authorization;
using FSCM.Persistence.DeliveryWaves;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace FSCM.API.Controllers;

[ApiController, Authorize, Route("api/v1/orders/{orderId:guid}/delivery-plan")]
public sealed class DeliveryPlansController(DeliveryPlanningStore plans, OrderService orders) : ControllerBase
{
    [HttpGet]
    public Task<DeliveryPlanResult> Get(Guid orderId, CancellationToken ct) => plans.GetAsync(orderId, Actor(), Role(), ct);

    [HttpPost("propose")]
    public Task<DeliveryPlanResult> Propose(Guid orderId, DeliveryPlanVersion request, CancellationToken ct) =>
        plans.ProposeAsync(orderId, request.ExpectedVersion, Actor(), Role(), ct);

    [HttpPost("allocate-now")]
    public Task<DeliveryPlanResult> AllocateNow(Guid orderId, DeliveryPlanVersion request, CancellationToken ct) =>
        plans.AllocateNowAsync(orderId, request.ExpectedVersion, Actor(), Role(), ct);

    [HttpPut]
    public Task<DeliveryPlanResult> Update(Guid orderId, UpdateDeliveryPlan request, CancellationToken ct) =>
        plans.UpdateAsync(orderId, request, Actor(), Role(), ct);

    [HttpPost("approve")]
    public Task<DeliveryPlanResult> Approve(Guid orderId, DeliveryPlanVersion request, CancellationToken ct) =>
        plans.ApproveAsync(orderId, request.ExpectedVersion, Actor(), Role(), ct, request.WarningOverrideReason);

    [HttpPost("confirm")]
    public Task<DeliveryPlanResult> Confirm(Guid orderId, DeliveryPlanVersion request, CancellationToken ct) =>
        plans.ConfirmAsync(orderId, request.ExpectedVersion, Actor(), Role(), ct, request.TermsAcknowledgement);

    [HttpPost("holds/renew")]
    public Task<DeliveryPlanResult> RenewHold(Guid orderId, DeliveryPlanVersion request, CancellationToken ct) =>
        plans.RenewHoldAsync(orderId, request.ExpectedVersion, Actor(), Role(), ct);

    [HttpPost("holds/release")]
    public Task<DeliveryPlanResult> ReleaseHold(Guid orderId, ReleaseDeliveryHold request, CancellationToken ct) =>
        plans.ReleaseHoldAsync(orderId, request.ExpectedVersion, request.Reason, Actor(), Role(), ct);

    [HttpPost("waves/{waveId:guid}/prepare")]
    public async Task<DeliveryPlanResult> Prepare(Guid orderId, Guid waveId, DeliveryPlanVersion request, CancellationToken ct)
    {
        var executionId = await plans.PrepareAsync(orderId, waveId, request.ExpectedVersion, Actor(), Role(),
            async (root, wave, lines, token) =>
            {
                var captured = await orders.CreateAsync(new(wave.Id, root.RetailerId, null,
                    wave.DeliveryDate, root.DeliveryAddress, root.Note,
                    lines.GroupBy(x => x.ProductId).Select(g => new CreateOrderLineData(g.Key, checked((int)g.Sum(x => x.Quantity)))).ToArray())
                {
                    Execution = new(root.Id, wave.Id, wave.WarehouseId!.Value,
                        $"DO-{root.OrderCode}-{wave.Sequence:00}", root.ResponsibleSalesUserIdAtOrder, DeferAllocation: true)
                }, root.CreatedByUserId, token, SystemRoles.Admin);
                return captured.Id;
            }, ct);
        // Stock allocation owns a separate retryable transaction, after DO capture is durable.
        var execution = await orders.GetAsync(executionId, Actor(), Role(), ct);
        if (execution.Status is "Allocating" or "OutOfStock" or "AllocationFailed" or "AllocationConflict")
            await orders.RetryAllocationAsync(execution.Id, execution.Version, Actor(), Role(), ct);
        return await plans.GetAsync(orderId, Actor(), Role(), ct);
    }

    [HttpPost("waves/{waveId:guid}/approve-quote")]
    public Task<DeliveryPlanResult> ApproveQuote(Guid orderId, Guid waveId, DeliveryPlanVersion request, CancellationToken ct) =>
        plans.ApproveQuoteAsync(orderId, waveId, request.ExpectedVersion, Actor(), Role(), ct);

    private Guid Actor() => Guid.TryParse(User.FindFirstValue(ClaimTypes.NameIdentifier), out var id)
        ? id : throw OrderOperationException.Forbidden("Tài khoản không hợp lệ.");
    private string Role() => User.FindFirstValue(ClaimTypes.Role) ?? "";
}
