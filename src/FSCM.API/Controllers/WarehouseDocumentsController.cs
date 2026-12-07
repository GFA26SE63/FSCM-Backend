using System.Security.Claims;
using FSCM.Application.Features.Picking;
using FSCM.API.Infrastructure;
using FSCM.Application.Features.QrLabels;
using FSCM.Application.Features.Payments;
using FSCM.Application.Features.Refunds;
using FSCM.Application.Features.Shipments;
using FSCM.Application.Features.Storage;
using FSCM.Domain.Authorization;
using FSCM.Domain.Entities;
using FSCM.Persistence.WarehouseWork;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.ModelBinding;

namespace FSCM.API.Controllers;

[ApiController]
[Route("api/v1/warehouse-documents")]
[Authorize]
public sealed class WarehouseDocumentsController(WarehouseWorkService service, WarehouseDocumentPrintService print) : ControllerBase
{
    private Guid Actor => Guid.Parse(User.FindFirstValue(ClaimTypes.NameIdentifier)!);
    private string Role => User.FindFirstValue(ClaimTypes.Role)!;
    [HttpGet("issue-workflow")]
    public object IssueWorkflow() => new { Version = 2, IssueBeforeScan = true, StableIssueId = true };
    [HttpGet]
    public Task<WarehouseWorkResult[]> List(CancellationToken ct) => service.ListAsync(Actor, Role, ct);
    [HttpGet("returns")]
    public Task<WarehouseReturnResult[]> ListReturns(CancellationToken ct) => service.ListReturnsAsync(Actor, Role, ct);
    [HttpPost("returns")]
    public Task<WarehouseReturnResult> OpenReturn(OpenWarehouseReturnRequest request, CancellationToken ct) =>
        service.OpenReturnAsync(request, Actor, Role, ct);
    [HttpPost("returns/{id:guid}/collect")]
    [Consumes("multipart/form-data")]
    [RequestSizeLimit(ImageUploadLimits.MaxRequestBytes)]
    public async Task<WarehouseReturnResult> CollectReturn(Guid id, [FromForm, BindRequired] int expectedVersion,
        IFormFile file, [FromServices] ImageUploadService images, CancellationToken ct)
    {
        await using var photo = await file.ToImageUploadAsync(ct);
        return await service.CollectReturnWithPhotoAsync(id, expectedVersion, Actor, Role, photo, images, ct);
    }
    [HttpGet("returns/{id:guid}/collection-photo")]
    public async Task<WarehouseCollectionPhotoResult> CollectionPhoto(Guid id, [FromServices] ImageUploadService images,
        CancellationToken ct)
    {
        var blobKey = await service.GetReturnCollectionPhotoAsync(id, Actor, Role, ct);
        return new(blobKey is null ? null : images.GetReadUrl(ImageCategory.ClaimEvidence, blobKey));
    }
    [HttpPost("replacement-issues/{id:guid}")]
    public Task<ShipmentResult> IssueReplacement(Guid id, IssueReplacementRequest request, CancellationToken ct) =>
        service.IssueReplacementAsync(id, request, Actor, Role, ct);
    [HttpPost("delivery-loss/{id:guid}")]
    public Task<WarehouseReturnResult> ReportDeliveryLoss(Guid id, ReportDeliveryLossRequest request, CancellationToken ct) =>
        service.ReportDeliveryLossAsync(id, request, Actor, Role, ct);
    [HttpPost("delivery-loss/{id:guid}/confirm")]
    public Task<WarehouseReturnResult> ConfirmDeliveryLoss(Guid id, ConfirmDeliveryLossRequest request, CancellationToken ct) =>
        service.ConfirmDeliveryLossAsync(id, request, Actor, Role, ct);
    [HttpGet("redelivery-issues")]
    public Task<RedeliveryIssueCandidate[]> ListRedeliveryIssues(CancellationToken ct) =>
        service.ListRedeliveryIssuesAsync(Actor, Role, ct);
    [HttpPost("redelivery-issues/{id:guid}")]
    public Task<ShipmentResult> IssueRedelivery(Guid id, IssueRedeliveryRequest request, CancellationToken ct) =>
        service.IssueRedeliveryAsync(id, request, Actor, Role, ct);
    [HttpPost("returns/{id:guid}/zero-collection")]
    public Task<WarehouseReturnResult> ResolveZeroCollection(Guid id, ZeroCollectionRequest request, CancellationToken ct) =>
        service.ResolveZeroCollectionAsync(id, request, Actor, Role, ct);
    [HttpGet("replacement-issues")]
    public Task<ReplacementIssueCandidate[]> ListReplacementIssues(CancellationToken ct) =>
        service.ListReplacementIssuesAsync(Actor, Role, ct);
    [HttpPut("replacement-issues/{id:guid}/picking")]
    public Task<ReplacementPickingResult> SaveReplacementPicking(Guid id, SaveReplacementPickingRequest request, CancellationToken ct) =>
        service.SaveReplacementPickingAsync(id, request, Actor, Role, ct);
    [HttpPost("returns/{id:guid}/inspect")]
    public Task<WarehouseReturnResult> InspectReturn(Guid id, InspectWarehouseReturnRequest request, CancellationToken ct) =>
        service.InspectReturnAsync(id, request, Actor, Role, ct);
    [HttpPost("returns/{id:guid}/post")]
    public Task<WarehouseReturnResult> PostReturn(Guid id, PostWarehouseReturnRequest request, CancellationToken ct) =>
        service.PostReturnAsync(id, request, Actor, Role, ct);
    [HttpPost("returns/{id:guid}/dispose")]
    public Task<WarehouseReturnResult> DisposeReturn(Guid id, DisposeWarehouseReturnRequest request, CancellationToken ct) =>
        service.DisposeReturnAsync(id, request, Actor, Role, ct);
    [HttpGet("{id:guid}/quarantine")]
    public Task<DocumentQuarantineCarton[]> ListDocumentQuarantine(Guid id, CancellationToken ct) =>
        service.ListDocumentQuarantineAsync(id, Actor, Role, ct);
    [HttpPost("{id:guid}/quarantine/resolve")]
    public async Task<WarehouseWorkResult> ResolveDocumentQuarantine(Guid id, ResolveDocumentQuarantineRequest request, CancellationToken ct) =>
        await Get(await service.ResolveDocumentQuarantineAsync(id, request, Actor, Role, ct), ct);
    [HttpPost("returns/{id:guid}/close-undelivered")]
    public Task<WarehouseReturnResult> CloseUndeliveredReturn(Guid id, CloseUndeliveredReturnRequest request, [FromServices] PaymentService payments,
        [FromServices] IPaymentPlanService paymentPlan, [FromServices] RefundService refunds, CancellationToken ct) =>
        service.CloseUndeliveredReturnAsync(id, request, Actor, Role, payments, paymentPlan, refunds, ct);
    [HttpGet("{id:guid}")]
    public Task<WarehouseWorkResult> Get(Guid id, CancellationToken ct) => service.GetAsync(id, Actor, Role, ct);
    [HttpGet("factory-pending")]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status502BadGateway)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status503ServiceUnavailable)]
    public Task<FactoryInboundPallet[]> FactoryPending(CancellationToken ct) => service.PendingFactoryAsync(Actor, Role, ct);
    /// <summary>Receipt history: factory PNKs grouped by dispatch note (older per-pallet PNKs of one note form one group).</summary>
    [HttpGet("factory-receipt-groups")]
    public Task<FactoryReceiptGroup[]> FactoryReceiptGroups(CancellationToken ct) => service.FactoryReceiptGroupsAsync(Actor, Role, ct);
    /// <summary>Pending factory goods grouped by dispatch note (PXN): one row per note with all its pallets.</summary>
    [HttpGet("factory-pending-dispatches")]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status502BadGateway)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status503ServiceUnavailable)]
    public Task<FactoryInboundDispatch[]> FactoryPendingDispatches(CancellationToken ct) => service.PendingFactoryDispatchesAsync(Actor, Role, ct);
    /// <summary>Opens the single PNK that receives every pallet of one dispatch note.</summary>
    [HttpPost("factory-receipts/from-dispatch")]
    [Authorize]
    public async Task<WarehouseWorkResult> PrepareFactoryDispatch(PrepareFactoryDispatchReceiptRequest request, CancellationToken ct) =>
        await Get(await service.PrepareFactoryDispatchAsync(request, Actor, Role, ct), ct);
    /// <summary>Pallets a dispatch-note PNK must receive and which are already received; 204 for other receipts.</summary>
    [HttpGet("{id:guid}/expected-pallets")]
    public async Task<ActionResult<FactoryReceiptExpectation>> ExpectedPallets(Guid id, CancellationToken ct) =>
        await service.FactoryExpectationAsync(id, Actor, Role, ct) is { } expectation ? expectation : NoContent();
    [HttpPost("factory-receipts/from-pallet")]
    [Authorize]
    public async Task<WarehouseWorkResult> PrepareFactory(PrepareFactoryReceiptRequest request, CancellationToken ct) =>
        await Get(await service.PrepareFactoryAsync(request, Actor, Role, ct), ct);
    [HttpPost("requests")]
    [Authorize]
    public async Task<WarehouseWorkResult> CreateRequest(CreateWarehouseRequest request,
        [FromHeader(Name = "Idempotency-Key")] string key, CancellationToken ct) =>
        await Get(await service.CreateRequestAsync(request, key, Actor, Role, ct), ct);
    [HttpPost("{id:guid}/create-document")]
    [Authorize]
    public async Task<WarehouseWorkResult> CreateChild(Guid id,
        [FromHeader(Name = "Idempotency-Key")] string key, CancellationToken ct) =>
        await Get(await service.CreateChildAsync(id, key, Actor, Role, ct), ct);
    [HttpPost("factory-receipts")]
    [Authorize]
    public async Task<WarehouseWorkResult> Factory(FactoryReceiptRequest request,
        [FromHeader(Name = "Idempotency-Key")] string key, CancellationToken ct) =>
        await Get(await service.CreateFactoryAsync(request, key, Actor, Role, ct), ct);
    [HttpGet("{id:guid}/pallet-preview")]
    [Authorize]
    public Task<PalletManifest> PreviewPallet(Guid id, string code, CancellationToken ct) => service.PreviewPalletAsync(id, code, Actor, Role, ct);
    [HttpGet("{id:guid}/receipt-reports")]
    public Task<PalletReceiptReport[]> ReceiptReports(Guid id, CancellationToken ct, bool includeReplacementDispatches = false) =>
        service.ReceiptReportsAsync(id, Actor, Role, ct, includeReplacementDispatches);
    [HttpPost("{id:guid}/pallet-scans")]
    [Authorize]
    public Task<ReceiptPalletScan> ScanPallet(Guid id, ReceiptPalletScanRequest request, CancellationToken ct) =>
        service.ScanReceiptPalletAsync(id, request, Actor, Role, Request.Headers.UserAgent.ToString(), ct);
    [HttpGet("{id:guid}/pallet-scans")]
    public Task<ReceiptPalletScan[]> PalletScans(Guid id, CancellationToken ct) => service.ReceiptScansAsync(id, Actor, Role, ct);
    [HttpGet("{id:guid}/receipt-print")]
    public async Task<ContentResult> ReceiptPrint(Guid id, CancellationToken ct) =>
        Content(await print.ReceiptPrint(id, Actor, Role, ct), "text/html; charset=utf-8");
    [HttpGet("{id:guid}/issue-print")]
    public async Task<ContentResult> IssuePrint(Guid id, CancellationToken ct) =>
        Content(await print.IssuePrint(id, Actor, Role, ct), "text/html; charset=utf-8");
    /// <summary>Dispatch-note PNK: records a pallet that never arrived as "Thiếu cả pallet" (all cartons Missing).</summary>
    [HttpPost("{id:guid}/missing-pallet")]
    [Authorize]
    public async Task<WarehouseWorkResult> MissingPallet(Guid id, MissingPalletRequest request, CancellationToken ct) =>
        await Get(await service.MarkPalletMissingAsync(id, request, Actor, Role, ct), ct);
    [HttpPost("{id:guid}/receive-pallet")]
    [Authorize]
    public async Task<WarehouseWorkResult> ReceivePallet(Guid id, InspectedPalletRequest request, CancellationToken ct) =>
        await Get(request.Supplement is null
            ? await service.ReceiveInspectedPalletAsync(id, request, Actor, Role, ct)
            : await service.ReceiveFactorySupplementAsync(id, request, Actor, Role, ct), ct);
    public sealed record ScanRequest(string CartonId, int ExpectedVersion);
    public sealed record PostRequest(int ExpectedVersion, ReceiptCartonInspection[]? CartonExceptions = null,
        TransferReceiptSupplementRequest? TransferSupplement = null);
    public sealed record RemoveCartonRequest(string CartonCode, string? ReplacementCode, string Reason, int ExpectedVersion,
        string? QuarantineLocation = null);
    [HttpPost("{id:guid}/receive-cartons")]
    [ActionName(nameof(ReceivePallet))]
    [Authorize(Policy = "operation:WarehouseDocuments.ReceivePallet")]
    public async Task<WarehouseWorkResult> ReceiveCartons(Guid id, FactoryCartonCountRequest request, CancellationToken ct) =>
        await Get(await service.ReceiveFactoryCartonCountAsync(id, request, Actor, Role, ct), ct);
    [HttpGet("{id:guid}/picking-pallet")]
    public Task<WarehousePalletDetail> PickingPallet(Guid id, string code, CancellationToken ct) =>
        service.PickingPalletAsync(id, code, Actor, Role, ct);
    [HttpPost("{id:guid}/pick-pallet")]
    public async Task<WarehouseWorkResult> PickPallet(Guid id, PickWarehousePalletRequest request, CancellationToken ct) =>
        await Get(await service.PickWarehousePalletAsync(id, request, Actor, Role, ct), ct);
    [HttpPost("{id:guid}/remove-carton")]
    [Authorize]
    public async Task<WarehouseWorkResult> RemoveCarton(Guid id, RemoveCartonRequest request, CancellationToken ct) =>
        await Get(await service.RemoveCartonAsync(id, request.CartonCode, request.ReplacementCode,
            request.Reason, request.ExpectedVersion, Actor, Role, ct, request.QuarantineLocation), ct);
    [HttpPost("{id:guid}/picking-shortages")]
    public async Task<WarehouseWorkResult> ReportPickingShortage(Guid id, ReportPickingShortageRequest request, CancellationToken ct) =>
        await Get(await service.ReportPickingShortageAsync(id, request, Actor, Role, ct), ct);
    [HttpGet("picking-shortages")]
    public Task<PickingShortageQueueRow[]> ListPickingShortages(CancellationToken ct) =>
        service.ListOpenPickingShortagesAsync(Role, ct);
    [HttpPost("{id:guid}/picking-shortages/{shortageId:guid}/lot-price-preview")]
    public Task<PickingLotPrice?> PreviewPickingLotPrice(Guid id, Guid shortageId, ProposePickingLotRequest request, CancellationToken ct) =>
        service.PreviewPickingLotPriceAsync(id, shortageId, request, Actor, Role, ct);
    [HttpPost("{id:guid}/picking-shortages/{shortageId:guid}/lot-offer")]
    public Task<PickingLotOffer> ProposePickingLot(Guid id, Guid shortageId, ProposePickingLotRequest request, CancellationToken ct) =>
        service.ProposePickingLotAsync(id, shortageId, request, Actor, Role, ct);
    [HttpGet("picking-lot-offers/{orderId:guid}")]
    public Task<PickingLotOffer[]> ListPickingLotOffers(Guid orderId, CancellationToken ct) =>
        service.ListPickingLotOffersAsync(orderId, Actor, Role, ct);
    [HttpPost("picking-lot-offers/{orderId:guid}/{offerId:guid}")]
    public Task<bool> DecidePickingLot(Guid orderId, Guid offerId, DecidePickingLotRequest request, CancellationToken ct) =>
        service.DecidePickingLotAsync(orderId, offerId, request, Actor, Role, ct);
    [HttpPost("{id:guid}/picking-backorder")]
    public Task<Guid[]> SplitPickingBackorder(Guid id, SplitPickingBackorderRequest request, CancellationToken ct) =>
        service.SplitPickingBackorderAsync(id, request, Actor, Role, ct);
    [HttpPost("{id:guid}/backorder-stop")]
    public Task<BackorderStopOffer> ProposeBackorderStop(Guid id, ProposeBackorderStopRequest request, CancellationToken ct) =>
        service.ProposeBackorderStopAsync(id, request, Actor, Role, ct);
    [HttpGet("backorder-stop-offers/{orderId:guid}")]
    public Task<BackorderStopOffer[]> ListBackorderStops(Guid orderId, CancellationToken ct) =>
        service.ListBackorderStopsAsync(orderId, Actor, Role, ct);
    [HttpPost("backorder-stop-offers/{orderId:guid}/{offerId:guid}")]
    public Task<BackorderStopDecision> DecideBackorderStop(Guid orderId, Guid offerId, DecideBackorderStopRequest request,
        [FromServices] PaymentService payments, [FromServices] IPaymentPlanService paymentPlan,
        [FromServices] RefundService refunds, CancellationToken ct) =>
        service.DecideBackorderStopAsync(orderId, offerId, request, Actor, Role, payments, paymentPlan, refunds, ct);
    [HttpPost("{id:guid}/picking-shortages/{shortageId:guid}/acknowledge")]
    public async Task<WarehouseWorkResult> AcknowledgePickingShortage(Guid id, Guid shortageId,
        AcknowledgePickingShortageRequest request, CancellationToken ct) =>
        await Get(await service.AcknowledgePickingShortageAsync(id, shortageId, request, Actor, Role, ct), ct);
    [HttpPost("{id:guid}/prepare-cartons")]
    [Authorize]
    public async Task<WarehouseWorkResult> PrepareCartons(Guid id, CancellationToken ct) =>
        await Get(await service.PrepareCartonsAsync(id, Actor, Role, ct), ct);
    [HttpGet("{id:guid}/stock-labels")]
    public async Task<ContentResult> StockLabels(Guid id, CancellationToken ct) =>
        Content(await print.StockLabels(id, Actor, Role, ct), "text/html; charset=utf-8");
    [HttpPost("{id:guid}/cancel")]
    [Authorize]
    public async Task<WarehouseWorkResult> Cancel(Guid id, PostRequest request, CancellationToken ct) =>
        await Get(await service.CancelRequestAsync(id, request.ExpectedVersion, Actor, Role, ct), ct);
    [HttpPost("{id:guid}/scans")]
    [Authorize]
    public async Task<WarehouseWorkResult> Scan(Guid id, ScanRequest request, CancellationToken ct) =>
        await Get(await service.ScanAsync(id, request.CartonId, request.ExpectedVersion, Actor, Role, ct), ct);
    [HttpPost("{id:guid}/post")]
    [Authorize]
    public async Task<WarehouseWorkResult> Post(Guid id, PostRequest request, CancellationToken ct)
    {
        if (request.TransferSupplement is null)
            return await Get(await service.PostAsync(id, request.ExpectedVersion, Actor, Role, ct, request.CartonExceptions), ct);
        if (request.CartonExceptions is { Length: > 0 })
            throw PickingOperationException.Validation("Ghi nhận bổ sung và ghi kết quả kiểm đếm bằng các thao tác riêng.");
        await service.ReceiveTransferSupplementAsync(id, request.ExpectedVersion, request.TransferSupplement, Actor, Role, ct);
        return await Get(id, ct);
    }
    [HttpGet("{id:guid}/labels")]
    public async Task<ContentResult> Labels(Guid id, CancellationToken ct) =>
        Content(await print.Labels(id, Actor, Role, ct), "text/html; charset=utf-8");
}
