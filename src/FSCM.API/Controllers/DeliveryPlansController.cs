using System.Security.Claims;
using FSCM.Application.Features.DeliveryWaves;
using FSCM.Application.Features.Orders;
using FSCM.Domain.Authorization;
using FSCM.Persistence.DeliveryWaves;
using FSCM.Persistence.DbContexts;
using FSCM.API.Infrastructure;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace FSCM.API.Controllers;

[ApiController, Authorize, Route("api/v1/orders/{orderId:guid}/delivery-plan")]
public sealed class DeliveryPlansController(DeliveryPlanningStore plans, IDeliveryPreparationService preparation) : ControllerBase
{
    // Get already exposes these issued invoices in the SO delivery-plan response.
    // Printing that same scoped document must not require a separate Billing grant.
    [ActionName(nameof(Get))]
    [HttpGet("invoices/{invoiceId:guid}/print")]
    public async Task<IActionResult> InvoicePrint(Guid orderId, Guid invoiceId, [FromServices] AppDbContext db, CancellationToken ct)
    {
        var document = await ReceiptInvoiceReader.DocumentAsync(db, orderId, invoiceId, Actor(), Role(), ct)
            ?? throw OrderOperationException.NotFound("Không tìm thấy hóa đơn trong phạm vi truy cập.");
        return Content(InvoiceHtmlRenderer.Render(document), "text/html; charset=utf-8");
    }
    [HttpGet]
    public Task<DeliveryPlanResult> Get(Guid orderId, CancellationToken ct) => plans.GetAsync(orderId, Actor(), Role(), ct);

    // Same invoice projection is embedded in Get; use the same live screen/read grant for DO reads.
    [ActionName(nameof(Get))]
    [HttpGet("billing")]
    public async Task<ActionResult<DeliveryBillingView>> Billing(Guid orderId, CancellationToken ct)
    {
        var result = await plans.BillingAsync(orderId, Actor(), Role(), ct);
        return result == null ? NoContent() : Ok(result);
    }

    [HttpGet("~/api/v1/orders/delivery-plan/billing/statuses")]
    public Task<BillingSummary[]> BillingStatuses([FromQuery] Guid[] ids, CancellationToken ct) =>
        plans.BillingStatusesAsync(ids, Actor(), Role(), ct);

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
    // The background sweep prepares confirmed waves without delaying the retailer's response.
    public Task<DeliveryPlanResult> Confirm(Guid orderId, DeliveryPlanVersion request, CancellationToken ct) =>
        plans.ConfirmAsync(orderId, request.ExpectedVersion, Actor(), Role(), ct, request.TermsAcknowledgement);

    [HttpPost("prepare-ready")]
    public Task<DeliveryPreparationBatch> PrepareReady(Guid orderId, CancellationToken ct) =>
        preparation.PrepareReadyAsync(orderId, Actor(), Role(), ct);

    [HttpPost("holds/renew")]
    public Task<DeliveryPlanResult> RenewHold(Guid orderId, DeliveryPlanVersion request, CancellationToken ct) =>
        plans.RenewHoldAsync(orderId, request.ExpectedVersion, Actor(), Role(), ct);

    [HttpPost("holds/release")]
    public Task<DeliveryPlanResult> ReleaseHold(Guid orderId, ReleaseDeliveryHold request, CancellationToken ct) =>
        plans.ReleaseHoldAsync(orderId, request.ExpectedVersion, request.Reason, Actor(), Role(), ct);

    [HttpPost("waves/{waveId:guid}/prepare")]
    public Task<DeliveryPlanResult> Prepare(Guid orderId, Guid waveId, DeliveryPlanVersion request, CancellationToken ct) =>
        preparation.PrepareAsync(orderId, waveId, request.ExpectedVersion, Actor(), Role(), ct);

    [HttpPost("waves/{waveId:guid}/approve-quote")]
    public Task<DeliveryPlanResult> ApproveQuote(Guid orderId, Guid waveId, DeliveryPlanVersion request, CancellationToken ct) =>
        plans.ApproveQuoteAsync(orderId, waveId, request.ExpectedVersion, Actor(), Role(), ct);

    private Guid Actor() => Guid.TryParse(User.FindFirstValue(ClaimTypes.NameIdentifier), out var id)
        ? id : throw OrderOperationException.Forbidden("Tài khoản không hợp lệ.");
    private string Role() => User.FindFirstValue(ClaimTypes.Role) ?? "";
}
