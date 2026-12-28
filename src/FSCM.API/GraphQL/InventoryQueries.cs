using FSCM.Application.Features.Inventory;
using FSCM.Application.Features.InventoryLocks;
using FSCM.Application.Features.Picking;
using FSCM.Application.Features.QrLabels;
using FSCM.Application.Features.WarehouseConfiguration;
using FSCM.Persistence.DbContexts;
using FSCM.Persistence.Inventory;
using FSCM.Persistence.WarehouseWork;
using HotChocolate.Authorization;

namespace FSCM.API.GraphQL;

public sealed partial class SystemQuery
{
    [Authorize(Policy = "operation:WarehouseDocuments.ListReturns")]
    public Task<WarehouseReturnResult[]> WarehouseReturnReads([Service] WarehouseWorkService service,
        [Service] IHttpContextAccessor http, CancellationToken ct) =>
        service.ListReturnsAsync(CurrentUser.Id(http), CurrentUser.Role(http), ct);

    [Authorize(Policy = "operation:WarehouseDocuments.ListRedeliveryIssues")]
    public Task<RedeliveryIssueCandidate[]> RedeliveryIssueReads([Service] WarehouseWorkService service,
        [Service] IHttpContextAccessor http, CancellationToken ct) =>
        service.ListRedeliveryIssuesAsync(CurrentUser.Id(http), CurrentUser.Role(http), ct);

    [Authorize(Policy = "operation:WarehouseDocuments.ListReplacementIssues")]
    public Task<ReplacementIssueCandidate[]> ReplacementIssueReads([Service] WarehouseWorkService service,
        [Service] IHttpContextAccessor http, CancellationToken ct) =>
        service.ListReplacementIssuesAsync(CurrentUser.Id(http), CurrentUser.Role(http), ct);

    [Authorize(Policy = "operation:InventoryLocks.Create")]
    public Task<IReadOnlyList<StockLockReasonOption>> InventoryLockReasonOptions(
        [Service] InventoryReasonSettings settings, CancellationToken ct) => settings.LockReasonsAsync(ct);

    [Authorize(Policy = "operation:Disposals.Create")]
    public Task<IReadOnlyList<string>> DisposalReasonOptions(
        [Service] InventoryReasonSettings settings, CancellationToken ct) => settings.DisposalReasonsAsync(ct);

    [Authorize(Policy = "operation:BusinessConfigurations.List")]
    public Task<IReadOnlyList<ReasonSetting>> DisposalReasonSettings(
        [Service] InventoryReasonSettings settings, CancellationToken ct) => settings.DisposalReasonSettingsAsync(ct);

    [Authorize(Policy = "operation:BusinessConfigurations.List")]
    public Task<IReadOnlyList<ReasonSetting>> ReplenishmentReasonSettings(
        [Service] ReplenishmentReasonSettings settings, CancellationToken ct) => settings.SettingsAsync(ct);

    [Authorize(Policy = "operation:BusinessConfigurations.List")]
    public Task<ReceivingReasonLists> ReceivingReasonSettingsRead(
        [Service] ReceivingReasonSettings settings, CancellationToken ct) => settings.SettingsAsync(ct);

    [Authorize(Policy = "operation:WarehouseDocuments.ReceivePallet")]
    public Task<ReceivingReasonLists> ReceivingReasonOptions(
        [Service] ReceivingReasonSettings settings, CancellationToken ct) => settings.OptionsAsync(ct);

    [Authorize(Policy = "operation:WarehouseDocuments.ListReturns")]
    public Task<ReceivingReasonLists> ReturnReceivingReasonOptions(
        [Service] ReceivingReasonSettings settings, [Service] IHttpContextAccessor http, CancellationToken ct)
    {
        if (CurrentUser.Role(http) is not ("Admin" or "Operator" or "WarehouseKeeper"))
            throw new GraphQLException("Không có quyền xem danh mục nhập trả.");
        return settings.ReturnOptionsAsync(ct);
    }

    [Authorize(Policy = "operation:WarehouseDocuments.DisposeReturn")]
    public Task<IReadOnlyList<string>> ReturnDisposalReasonOptions(
        [Service] InventoryReasonSettings settings, CancellationToken ct) => settings.DisposalReasonsAsync(ct);

    [Authorize(Policy = "operation:Inventory.List")]
    public Task<IReadOnlyCollection<BatchInventoryResult>> BatchInventoryReads(
        Guid? warehouseId, Guid? productId, bool includeExpired, [Service] InventoryService service,
        [Service] IHttpContextAccessor http, CancellationToken ct) =>
        service.ListInventoryAsync(CurrentUser.Id(http), CurrentUser.Role(http), warehouseId, productId, includeExpired, ct);

    [Authorize(Policy = "operation:Inventory.GetBatch")]
    public Task<BatchInventoryResult> BatchInventoryRead(Guid id, [Service] InventoryService service,
        [Service] IHttpContextAccessor http, CancellationToken ct) =>
        service.GetBatchAsync(id, CurrentUser.Id(http), CurrentUser.Role(http), ct);

    [Authorize(Policy = "operation:Inventory.History")]
    public Task<IReadOnlyCollection<InventoryHistoryResult>> InventoryHistoryReads(
        Guid? warehouseId, Guid? batchId, [Service] InventoryService service,
        [Service] IHttpContextAccessor http, CancellationToken ct) =>
        service.ListHistoryAsync(CurrentUser.Id(http), CurrentUser.Role(http), warehouseId, batchId, ct);

    [Authorize(Policy = "operation:InventoryLocks.List")]
    public Task<IReadOnlyCollection<InventoryLockResult>> InventoryLockReads(
        Guid? warehouseId, Guid? batchId, string? status, [Service] InventoryLockService service,
        [Service] IHttpContextAccessor http, CancellationToken ct) =>
        service.ListAsync(CurrentUser.Id(http), CurrentUser.Role(http), warehouseId, batchId, status, ct);

    [Authorize(Policy = "operation:InventoryLocks.Get")]
    public Task<InventoryLockResult> InventoryLockRead(Guid id, [Service] InventoryLockService service,
        [Service] IHttpContextAccessor http, CancellationToken ct) =>
        service.GetAsync(id, CurrentUser.Id(http), CurrentUser.Role(http), ct);

    [Authorize(Policy = "operation:InventoryLocks.AllocationHistory")]
    public Task<IReadOnlyList<AllocationRecoveryResult>> InventoryAllocationHistory(Guid lockId,
        [Service] IInventoryAllocationRecovery recovery, [Service] IHttpContextAccessor http, CancellationToken ct) =>
        recovery.ListAsync(lockId, CurrentUser.Id(http), CurrentUser.Role(http), ct);

    [Authorize(Policy = "operation:Disposals.Candidates")]
    public Task<DisposalCandidate[]> DisposalCandidates([Service] AppDbContext db, [Service] TimeProvider clock,
        [Service] IHttpContextAccessor http, CancellationToken ct) =>
        new DisposalService(db, clock).CandidatesAsync(CurrentUser.Id(http), CurrentUser.Role(http), ct);

    [Authorize(Policy = "operation:Disposals.Candidates")]
    public Task<LockedDisposalTarget[]> LockedDisposalTargets([Service] AppDbContext db, [Service] TimeProvider clock,
        [Service] IHttpContextAccessor http, CancellationToken ct) =>
        new DisposalService(db, clock).LockedTargetsAsync(CurrentUser.Id(http), CurrentUser.Role(http), ct);

    [Authorize(Policy = "operation:Disposals.Get")]
    public async Task<DisposalResult> DisposalRead(string code, [Service] AppDbContext db, [Service] TimeProvider clock,
        [Service] IHttpContextAccessor http, CancellationToken ct) =>
        (await new DisposalService(db, clock).ListAsync(CurrentUser.Id(http), CurrentUser.Role(http), code, ct))
            .SingleOrDefault() ?? throw InventoryOperationException.NotFound("Không tìm thấy phiếu xử lý tại kho được phép.");

    [Authorize(Policy = "operation:QrLabels.Print")]
    public async Task<string> QrPrintHtml(string code, [Service] QrLabelService service,
        [Service] IHttpContextAccessor http, CancellationToken ct) =>
        (await service.RenderPrintableAsync(code, CurrentUser.Id(http), CurrentUser.Role(http), ct)).Html;

    [Authorize(Policy = "operation:QrLabels.PrintBatch")]
    public async Task<string> BatchQrPrintHtml(Guid batchId, [Service] QrLabelService service,
        [Service] IHttpContextAccessor http, CancellationToken ct) =>
        (await service.RenderBatchPrintableAsync(batchId, CurrentUser.Id(http), CurrentUser.Role(http), ct)).Html;

    [Authorize(Policy = "operation:WarehouseDocuments.List")]
    public Task<WarehouseWorkResult[]> WarehouseWorkReads([Service] WarehouseWorkService service,
        [Service] IHttpContextAccessor http, CancellationToken ct) =>
        service.ListAsync(CurrentUser.Id(http), CurrentUser.Role(http), ct);

    [Authorize(Policy = "operation:WarehouseDocuments.FactoryReceiptGroups")]
    public Task<FactoryReceiptGroup[]> FactoryReceiptGroups([Service] WarehouseWorkService service,
        [Service] IHttpContextAccessor http, CancellationToken ct) =>
        service.FactoryReceiptGroupsAsync(CurrentUser.Id(http), CurrentUser.Role(http), ct);

    [Authorize(Policy = "operation:WarehouseDocuments.FactoryPendingDispatches")]
    public Task<FactoryInboundDispatch[]> FactoryPendingDispatches([Service] WarehouseWorkService service,
        [Service] IHttpContextAccessor http, CancellationToken ct) =>
        ReadFactoryAsync(() => service.PendingFactoryDispatchesAsync(CurrentUser.Id(http), CurrentUser.Role(http), ct));

    private static async Task<T> ReadFactoryAsync<T>(Func<Task<T>> read)
    {
        try
        {
            return await read();
        }
        catch (PickingOperationException error) when (error.Code is "service_unavailable" or "bad_gateway")
        {
            throw new GraphQLException(ErrorBuilder.New().SetMessage(error.Message).SetCode(error.Code).Build());
        }
    }

    [Authorize(Policy = "operation:WarehouseDocuments.ExpectedPallets")]
    public Task<FactoryReceiptExpectation?> WarehouseExpectedPallets(Guid id, [Service] WarehouseWorkService service,
        [Service] IHttpContextAccessor http, CancellationToken ct) =>
        service.FactoryExpectationAsync(id, CurrentUser.Id(http), CurrentUser.Role(http), ct);

    [Authorize(Policy = "operation:WarehouseDocuments.ReceivePallet")]
    public Task<string[]> WarehouseReceiptCartonCodes(Guid id, string lineCode, string? originalLineCode,
        [Service] WarehouseWorkService service, [Service] IHttpContextAccessor http, CancellationToken ct) =>
        ReadFactoryAsync(() => service.FactoryReceiptCartonCodesAsync(id, lineCode, originalLineCode,
            CurrentUser.Id(http), CurrentUser.Role(http), ct));

    [Authorize(Policy = "operation:WarehouseDocuments.ReceiptReports")]
    public Task<PalletReceiptReport[]> WarehouseReceiptReports(Guid id, [Service] WarehouseWorkService service,
        [Service] IHttpContextAccessor http, CancellationToken ct, bool includeReplacementDispatches = false) =>
        ReadFactoryAsync(() => service.ReceiptReportsAsync(id, CurrentUser.Id(http), CurrentUser.Role(http), ct, includeReplacementDispatches));

    [Authorize(Policy = "operation:WarehouseDocuments.PalletScans")]
    public Task<ReceiptPalletScan[]> WarehousePalletScans(Guid id, [Service] WarehouseWorkService service,
        [Service] IHttpContextAccessor http, CancellationToken ct) =>
        service.ReceiptScansAsync(id, CurrentUser.Id(http), CurrentUser.Role(http), ct);

    [Authorize(Policy = "operation:FactoryTraceability.Trace")]
    public Task<FactoryTraceResult> FactoryTrace(string code, [Service] FactoryTraceabilityService service,
        [Service] IHttpContextAccessor http, CancellationToken ct) =>
        service.TraceAsync(code, CurrentUser.Id(http), CurrentUser.Role(http), ct);

    [Authorize(Policy = "operation:FactoryTraceability.Application")]
    public string FactoryApplicationUrl([Service] IConfiguration configuration) =>
        configuration["Traceability:PublicUrl"] ?? configuration["Traceability:BaseUrl"] ?? "http://localhost:5250/";
    [Authorize(Policy = "operation:WarehouseDocuments.ReceiptPrint")]
    public Task<string> WarehouseReceiptPrintHtml(Guid id, [Service] FSCM.API.Infrastructure.WarehouseDocumentPrintService print,
        [Service] IHttpContextAccessor http, CancellationToken ct) =>
        print.ReceiptPrint(id, CurrentUser.Id(http), CurrentUser.Role(http), ct);

    [Authorize(Policy = "operation:WarehouseDocuments.IssuePrint")]
    public Task<string> WarehouseIssuePrintHtml(Guid id, [Service] FSCM.API.Infrastructure.WarehouseDocumentPrintService print,
        [Service] IHttpContextAccessor http, CancellationToken ct) =>
        print.IssuePrint(id, CurrentUser.Id(http), CurrentUser.Role(http), ct);

    [Authorize(Policy = "operation:WarehouseDocuments.StockLabels")]
    public Task<string> WarehouseStockLabelsHtml(Guid id, [Service] FSCM.API.Infrastructure.WarehouseDocumentPrintService print,
        [Service] IHttpContextAccessor http, CancellationToken ct) =>
        print.StockLabels(id, CurrentUser.Id(http), CurrentUser.Role(http), ct);

    [Authorize(Policy = "operation:WarehouseDocuments.Labels")]
    public Task<string> WarehouseLabelsHtml(Guid id, [Service] FSCM.API.Infrastructure.WarehouseDocumentPrintService print,
        [Service] IHttpContextAccessor http, CancellationToken ct) =>
        print.Labels(id, CurrentUser.Id(http), CurrentUser.Role(http), ct);

}
