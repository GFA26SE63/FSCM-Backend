using System.Security.Claims;
using FSCM.API.Contracts.Shipments;
using FSCM.API.Infrastructure;
using System.Text.Json;
using FSCM.Application.Features.Shipments;
using FSCM.Domain.Authorization;
using FSCM.Persistence.WarehouseWork;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace FSCM.API.Controllers;

[ApiController]
[Authorize]
[Route("api/v1/shipments")]
public sealed class ShipmentsController(ShipmentService service) : ControllerBase
{
    [ActionName(nameof(Get))]
    [HttpGet("{id:guid}/receipt-options")]
    public Task<ReceiptInspectionOptions> ReceiptOptions(Guid id, CancellationToken ct) =>
        service.ReceiptOptionsAsync(id, GetActorUserId(), GetActorRole(), ct);

    [ActionName(nameof(ConfirmReceipt))]
    [HttpPost("{id:guid}/pod")]
    [RequestSizeLimit(53 * 1024 * 1024)]
    [RequestFormLimits(MultipartBodyLengthLimit = 53 * 1024 * 1024)]
    public async Task<ShipmentResult> ConfirmPod(Guid id, [FromForm] ConfirmPodForm form,
        [FromHeader(Name = "Idempotency-Key")] string? operationKey, CancellationToken ct)
    {
        ConfirmShipmentReceiptRequest request;
        try { request = JsonSerializer.Deserialize<ConfirmShipmentReceiptRequest>(form.Data, new JsonSerializerOptions(JsonSerializerDefaults.Web))
            ?? throw new JsonException(); }
        catch (JsonException) { throw ShipmentOperationException.Validation("Kết quả kiểm hàng POD không hợp lệ."); }
        if (request.Inspection is null || request.Outcome is not null || form.Files.Count > 5)
            throw ShipmentOperationException.Validation("Cần kết quả kiểm hàng POD và tối đa 5 ảnh.");
        var uploads = new List<DisposableImageUpload>();
        try
        {
            foreach (var file in form.Files) uploads.Add(await file.ToImageUploadAsync(ct));
            return await service.ConfirmReceiptAsync(id, new(request.QrCodes ?? [],
                (request.Lines ?? []).Select(l => new ConfirmShipmentReceiptLineData(l.OrderLineId, l.BatchId, l.ReceivedQuantity, l.DamagedQuantity)).ToArray(),
                request.ExpectedVersion, request.Note, request.Inspection), operationKey ?? "", GetActorUserId(), GetActorRole(), ct,
                uploads.Select(u => u.Upload).ToArray());
        }
        finally { foreach (var upload in uploads) await upload.DisposeAsync(); }
    }
    [HttpGet]
    public Task<IReadOnlyCollection<ShipmentResult>> List(
        [FromQuery] Guid? orderId,
        [FromQuery] Guid? warehouseId,
        [FromQuery] string? status,
        CancellationToken cancellationToken) =>
        service.ListAsync(GetActorUserId(), GetActorRole(), orderId, warehouseId, status, cancellationToken);

    [HttpGet("{id:guid}")]
    public Task<ShipmentResult> Get(Guid id, CancellationToken cancellationToken) =>
        service.GetAsync(id, GetActorUserId(), GetActorRole(), cancellationToken);

    /// <summary>
    /// F93: whether this order may leave the warehouses, and which part is holding it if not.
    /// </summary>
    [HttpGet("orders/{orderId:guid}/readiness")]
    public Task<OrderShipmentReadinessResult> OrderReadiness(Guid orderId, CancellationToken cancellationToken) =>
        service.GetOrderReadinessAsync(orderId, GetActorUserId(), GetActorRole(), cancellationToken);

    /// <summary>F96: confirm the goods left this warehouse; stock falls here and nowhere else.</summary>
    [HttpPost("{id:guid}/issue")]
    public Task<ShipmentResult> ConfirmIssue(
        Guid id, ConfirmShipmentIssueRequest request, CancellationToken cancellationToken) =>
        service.ConfirmIssueAsync(
            id, new ConfirmShipmentIssueData(request.ExpectedVersion),
            GetActorUserId(), GetActorRole(), cancellationToken);

    /// <summary>F60: retailer delivery view of one order — per-warehouse shipments + payment status.</summary>
    [HttpGet("orders/{orderId:guid}/delivery-view")]
    public Task<RetailerOrderDeliveryResult> OrderDeliveryView(Guid orderId, CancellationToken cancellationToken) =>
        service.GetRetailerOrderDeliveryAsync(orderId, GetActorUserId(), GetActorRole(), cancellationToken);

    [Authorize]
    [HttpPost("orders/{orderId:guid}/sync")]
    public Task<IReadOnlyCollection<ShipmentResult>> Sync(Guid orderId, CancellationToken cancellationToken) =>
        service.SyncOrderAsync(orderId, GetActorRole(), cancellationToken, GetActorUserId());

    [Authorize]
    [HttpPatch("{id:guid}/exception")]
    public Task<ShipmentResult> FlagException(
        Guid id, [FromBody] FlagShipmentExceptionRequest request, CancellationToken cancellationToken) =>
        request.Outcome is { } outcome
            ? service.RecordDeliveryOutcomeAsync(id, outcome, GetActorUserId(), GetActorRole(), cancellationToken)
            : service.FlagExceptionAsync(id,
                new FlagShipmentExceptionData(request.Reason, request.ExpectedVersion),
                GetActorRole(), cancellationToken);

    /// <summary>F92: settle a shipment exception; the part leaves Exception and the order can reach Delivered.</summary>
    [Authorize]
    [HttpPost("{id:guid}/exception/resolve")]
    public Task<ShipmentResult> ResolveException(
        Guid id, [FromBody] ResolveShipmentExceptionRequest request, CancellationToken cancellationToken) =>
        service.ResolveExceptionAsync(id,
            new ResolveShipmentExceptionData(request.Reason, request.ExpectedVersion),
            GetActorUserId(), GetActorRole(), cancellationToken);

    [Authorize]
    [HttpPatch("{id:guid}/assignment")]
    public Task<ShipmentResult> Assign(
        Guid id, [FromBody] AssignShipmentRequest request, CancellationToken cancellationToken) =>
        service.AssignAsync(id,
            new AssignShipmentData(request.DriverId, request.VehicleId, request.ExpectedVersion, request.Reason),
            GetActorRole(), cancellationToken, GetActorUserId());

    /// <summary>
    /// Starts delivery after stock has been issued and a driver/vehicle have been assigned.
    /// This transition does not deduct inventory again; it only hands the picked QR labels to
    /// transport and changes them to InTransit.
    /// </summary>
    [Authorize]
    [HttpPost("{id:guid}/dispatch")]
    public Task<ShipmentResult> Dispatch(
        Guid id, [FromBody] DispatchShipmentRequest request, CancellationToken cancellationToken)
    {
        var actor = GetActorUserId();
        var role = GetActorRole();
        if (request.ScheduledRetryAt is { } scheduledAt)
            return service.ScheduleDeliveryRetryAsync(id, new(request.ExpectedVersion, scheduledAt), actor, role, cancellationToken);
        if (request.StartRetry)
            return service.StartDeliveryRetryAsync(id, request.ExpectedVersion, actor, role, cancellationToken);
        return service.DispatchAsync(id, new DispatchShipmentData(request.ExpectedVersion), actor, role, cancellationToken);
    }

    /// <summary>
    /// F61: confirms actual received and damaged quantities for one warehouse shipment.
    /// Missing quantity is calculated by the server and the order completes only after every
    /// shipment is received without an exception.
    /// </summary>
    [Authorize]
    [HttpPost("{id:guid}/receipt")]
    public Task<ShipmentResult> ConfirmReceipt(
        Guid id,
        [FromBody] ConfirmShipmentReceiptRequest request,
        [FromHeader(Name = "Idempotency-Key")] string? operationKey,
        CancellationToken cancellationToken) =>
        request.Outcome is { } outcome
            ? service.RecordDeliveryOutcomeAsync(id, outcome, GetActorUserId(), GetActorRole(), cancellationToken)
            : service.ConfirmReceiptAsync(id,
                new ConfirmShipmentReceiptData(
                    request.QrCodes ?? [],
                    (request.Lines ?? []).Select(line => new ConfirmShipmentReceiptLineData(
                        line.OrderLineId, line.BatchId, line.ReceivedQuantity, line.DamagedQuantity)).ToArray(),
                    request.ExpectedVersion,
                    request.Note, request.Inspection),
                operationKey ?? string.Empty, GetActorUserId(), GetActorRole(), cancellationToken);

    [HttpPost("{id:guid}/receipt/correct")]
    public Task<ShipmentResult> CorrectReceipt(Guid id, CorrectShipmentReceiptRequest request, [FromServices] WarehouseWorkService work,
        [FromServices] IShipmentStore store, CancellationToken ct) =>
        work.CorrectShipmentReceiptAsync(id, request, GetActorUserId(), GetActorRole(), store, ct);

    private Guid GetActorUserId() =>
        Guid.TryParse(User.FindFirstValue(ClaimTypes.NameIdentifier), out var userId)
            ? userId
            : throw ShipmentOperationException.Validation("Authenticated user identifier is invalid.");

    private string GetActorRole() =>
        User.FindFirstValue(ClaimTypes.Role)
        ?? throw ShipmentOperationException.Validation("Authenticated user role is invalid.");
}

