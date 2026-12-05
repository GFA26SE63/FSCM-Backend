using System.Security.Claims;
using FSCM.API.Contracts.Payments;
using FSCM.Application.Features.Payments;
using FSCM.Domain.Authorization;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace FSCM.API.Controllers;

[ApiController]
[Authorize]
[Route("api/v1/payments")]
[Route("api/v1/receivables")]
public sealed class PaymentsController(PaymentService service) : ControllerBase
{
    [HttpGet]
    public Task<IReadOnlyCollection<PaymentResult>> List(
        [FromQuery] string? status,
        CancellationToken cancellationToken) =>
        service.ListAsync(GetActorUserId(), GetActorRole(), status, cancellationToken);

    [HttpGet("orders/{orderId:guid}")]
    public Task<PaymentResult> GetByOrder(Guid orderId, CancellationToken cancellationToken) =>
        service.GetByOrderAsync(orderId, GetActorUserId(), GetActorRole(), cancellationToken);

    [Authorize]
    [HttpPost("orders/{orderId:guid}/collect")]
    public Task<PaymentResult> Collect(
        Guid orderId,
        CollectPaymentRequest request,
        [FromHeader(Name = "Idempotency-Key")] string operationKey,
        CancellationToken cancellationToken) =>
        service.CollectAsync(orderId,
            new(request.CollectionMethod, request.ExpectedVersion, request.Note, request.Reference, request.ReceivedAmount),
            operationKey, GetActorUserId(), GetActorRole(), cancellationToken);

    [Authorize]
    [HttpPost("orders/{orderId:guid}/adjust")]
    public Task<PaymentResult> Adjust(
        Guid orderId,
        AdjustReceivableRequest request,
        [FromHeader(Name = "Idempotency-Key")] string operationKey,
        CancellationToken cancellationToken) =>
        service.AdjustReceivableAsync(orderId,
            new(request.Amount, request.Reason, request.ExpectedVersion),
            operationKey, GetActorUserId(), GetActorRole(), cancellationToken);

    [Authorize]
    [HttpPost("orders/{orderId:guid}/switch-to-credit")]
    public Task<PaymentResult> SwitchToCredit(
        Guid orderId, SwitchToCreditRequest request, CancellationToken cancellationToken) =>
        service.SwitchToCreditAsync(orderId, request.ExpectedVersion,
            GetActorUserId(), GetActorRole(), cancellationToken);

    [HttpPost("orders/{orderId:guid}/payos-checkout")]
    public Task<PayOsCheckoutResult> CreatePayOsCheckout(
        Guid orderId,
        CreatePayOsCheckoutRequest request,
        CancellationToken cancellationToken) =>
        service.CreatePayOsCheckoutAsync(orderId, new(request.ExpectedVersion),
            GetActorUserId(), GetActorRole(), cancellationToken);

    [AllowAnonymous]
    [HttpPost("payos/webhook")]
    public Task<PayOsWebhookResult> PayOsWebhook(
        PayOsWebhookRequest request,
        CancellationToken cancellationToken) =>
        service.HandlePayOsWebhookAsync(new(
            request.Code,
            request.Desc,
            request.Success,
            new(
                request.Data.OrderCode,
                request.Data.Amount,
                request.Data.Description,
                request.Data.AccountNumber,
                request.Data.Reference,
                request.Data.TransactionDateTime,
                request.Data.Currency,
                request.Data.PaymentLinkId,
                request.Data.Code,
                request.Data.Desc,
                request.Data.CounterAccountBankId,
                request.Data.CounterAccountBankName,
                request.Data.CounterAccountName,
                request.Data.CounterAccountNumber,
                request.Data.VirtualAccountName,
                request.Data.VirtualAccountNumber),
            request.Signature), cancellationToken);

    [HttpGet("payos/reconciliations")]
    public Task<IReadOnlyCollection<PayOsReconciliationResult>> ListPayOsReconciliations(
        CancellationToken cancellationToken) => service.ListPayOsReconciliationsAsync(cancellationToken);

    [HttpPost("payos/reconciliations/resolve")]
    public async Task<IActionResult> ResolvePayOsReconciliation(
        ResolvePayOsReconciliationRequest request, CancellationToken cancellationToken)
    {
        await service.ResolvePayOsReconciliationAsync(request.Reference, request.Note,
            request.EvidenceReference, GetActorUserId(), cancellationToken);
        return NoContent();
    }

    private Guid GetActorUserId() =>
        Guid.TryParse(User.FindFirstValue(ClaimTypes.NameIdentifier), out var userId)
            ? userId
            : throw PaymentOperationException.Validation("Authenticated user identifier is invalid.");

    private string GetActorRole() =>
        User.FindFirstValue(ClaimTypes.Role)
        ?? throw PaymentOperationException.Validation("Authenticated user role is invalid.");
}
