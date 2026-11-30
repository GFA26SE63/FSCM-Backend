using System.Security.Claims;
using FSCM.Application.Features.Picking;
using FSCM.API.Infrastructure;
using FSCM.Domain.Authorization;
using FSCM.Persistence.WarehouseWork;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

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
    public Task<PalletReceiptReport[]> ReceiptReports(Guid id, CancellationToken ct) => service.ReceiptReportsAsync(id, Actor, Role, ct);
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
        await Get(await service.ReceiveInspectedPalletAsync(id, request, Actor, Role, ct), ct);
    public sealed record ScanRequest(string CartonId, int ExpectedVersion);
    public sealed record PostRequest(int ExpectedVersion);
    public sealed record RemoveCartonRequest(string CartonCode, string? ReplacementCode, string Reason, int ExpectedVersion);
    [HttpPost("{id:guid}/remove-carton")]
    [Authorize]
    public async Task<WarehouseWorkResult> RemoveCarton(Guid id, RemoveCartonRequest request, CancellationToken ct) =>
        await Get(await service.RemoveCartonAsync(id, request.CartonCode, request.ReplacementCode,
            request.Reason, request.ExpectedVersion, Actor, Role, ct), ct);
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
    public async Task<WarehouseWorkResult> Post(Guid id, PostRequest request, CancellationToken ct) =>
        await Get(await service.PostAsync(id, request.ExpectedVersion, Actor, Role, ct), ct);
    [HttpGet("{id:guid}/labels")]
    public async Task<ContentResult> Labels(Guid id, CancellationToken ct) =>
        Content(await print.Labels(id, Actor, Role, ct), "text/html; charset=utf-8");
}
