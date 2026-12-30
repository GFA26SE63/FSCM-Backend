using FSCM.Application.Features.ProductionPlanning;
using FSCM.Application.Features.Reports;
using System.Net.Http.Json;
using System.Net;
using System.Text.Json;
using FSCM.Application.Features.Picking;
using FSCM.Domain.Entities;

namespace FSCM.Persistence.WarehouseWork;

public sealed record FactorySourceTrace(FactoryProductionBatch Batch, string Sku, FactoryPallet? Pallet, FactoryCarton? Carton,
    FactoryProductUnit? Unit, FactoryProductUnit[] Units, string[] CartonCodes, Guid[] DestinationWarehouseIds);

/// <summary>Dispatch note (PXN) a pallet left the factory on; null for pallets dispatched before dispatch notes existed.</summary>
public sealed record FactoryPalletDispatchInfo(Guid PalletId, Guid? DispatchNoteId, string? DispatchCode);
public interface IFactoryGateway
{
    Task<FactoryStandards?> PlanningStandardsAsync(CancellationToken ct) =>
        Task.FromResult<FactoryStandards?>(null);
    Task<FSCM.Application.Features.DeliveryWaves.ProductionDeliverySupply[]> ProductionSupplyAsync(DateOnly from, CancellationToken ct) =>
        Task.FromResult(Array.Empty<FSCM.Application.Features.DeliveryWaves.ProductionDeliverySupply>());
    Task<FactoryInboundPallet[]> DispatchedAsync(Guid[] warehouseIds, CancellationToken ct);
    Task<FactoryProductionActualsReport> ProductionActualsAsync(DateOnly from, DateOnly to, CancellationToken ct) =>
        Task.FromResult(new FactoryProductionActualsReport(from, to, [], []));
    Task<PalletManifest> ManifestAsync(string code, CancellationToken ct);
    Task<FactoryReplacementDispatch[]> ReplacementDispatchesAsync(Guid receiptId, CancellationToken ct);
    Task<FactorySourceTrace> TraceAsync(string code, CancellationToken ct);
    Task<Guid> AcknowledgeReceiptAsync(FactoryReceiptSync receipt, CancellationToken ct);
    Task AcknowledgeSupplementAsync(FactoryReceiptSupplementSync receipt, CancellationToken ct);
    Task<FactoryPalletDispatchInfo[]> PalletDispatchInfoAsync(Guid[] palletIds, CancellationToken ct);
}

public sealed class FactoryHttpGateway(HttpClient http, ProductionSupplyCache? cache = null,
    IProductionSupplyVersion? version = null) : IFactoryGateway
{
    public async Task<FactoryStandards?> PlanningStandardsAsync(CancellationToken ct) =>
        await Send<FactoryStandards>(HttpMethod.Get, "api/integration/planning-standards", null, ct);

    public Task<FSCM.Application.Features.DeliveryWaves.ProductionDeliverySupply[]> ProductionSupplyAsync(DateOnly from, CancellationToken ct)
    {
        Task<FSCM.Application.Features.DeliveryWaves.ProductionDeliverySupply[]> Legacy() =>
            Send<FSCM.Application.Features.DeliveryWaves.ProductionDeliverySupply[]>(HttpMethod.Get,
                $"api/integration/production-supply?from={from:yyyy-MM-dd}", null, ct);
        if (cache == null || version == null) return Legacy();
        return cache.ReadAsync(http, version, hashes => Send<ProductionSupplyChanges>(HttpMethod.Post,
            "api/integration/production-supply/changes", new { from, hashes, includeProductionDate = true }, ct), Legacy, ct);
    }

    private async Task<T> Send<T>(HttpMethod method, string path, object? body, CancellationToken ct)
    {
        using var request = new HttpRequestMessage(method, path);
        if (body is not null) request.Content = JsonContent.Create(body);
        try
        {
            using var response = await http.SendAsync(request, ct);
            if (response.StatusCode == System.Net.HttpStatusCode.NotFound) throw PickingOperationException.NotFound("Không tìm thấy mã trong hệ thống traceability.");
            if (response.StatusCode == HttpStatusCode.Conflict)
                throw PickingOperationException.Conflict("Traceability từ chối thao tác do trạng thái dữ liệu đã thay đổi. Làm mới và thử lại.");
            if (!response.IsSuccessStatusCode)
                throw PickingOperationException.ServiceUnavailable("Dịch vụ nhà máy chưa sẵn sàng. Vui lòng thử lại sau hoặc liên hệ quản trị viên.");
            return await response.Content.ReadFromJsonAsync<T>(ct) ?? throw PickingOperationException.BadGateway("Dữ liệu phản hồi từ nhà máy không hợp lệ.");
        }
        catch (HttpRequestException) { throw PickingOperationException.ServiceUnavailable("Không kết nối được dịch vụ nhà máy. Vui lòng thử lại sau."); }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested) { throw PickingOperationException.ServiceUnavailable("Dịch vụ nhà máy phản hồi quá thời gian chờ. Vui lòng thử lại sau."); }
        catch (JsonException) { throw PickingOperationException.BadGateway("Dữ liệu phản hồi từ nhà máy không hợp lệ."); }
    }
    public Task<PalletManifest> ManifestAsync(string code, CancellationToken ct) => Send<PalletManifest>(HttpMethod.Get, $"api/integration/pallets/{Uri.EscapeDataString(code)}/manifest", null, ct);
    public async Task<FactoryReplacementDispatch[]> ReplacementDispatchesAsync(Guid receiptId, CancellationToken ct)
    {
        try
        {
            return await Send<FactoryReplacementDispatch[]>(HttpMethod.Get,
                $"api/integration/receipts/{receiptId}/replacement-dispatches", null, ct);
        }
        catch (PickingOperationException error) when (error.Code == "not_found")
        {
            throw PickingOperationException.BadGateway("Dịch vụ Traceability chưa cung cấp số liệu xuất bù. Kiểm tra phiên bản dịch vụ nhà máy.");
        }
    }
    public Task<FactoryInboundPallet[]> DispatchedAsync(Guid[] warehouseIds, CancellationToken ct) =>
        warehouseIds.Length == 0 ? Task.FromResult(Array.Empty<FactoryInboundPallet>()) :
        Send<FactoryInboundPallet[]>(HttpMethod.Get, "api/integration/dispatches?" +
            string.Join("&", warehouseIds.Distinct().Select(id => $"warehouseIds={id:D}")), null, ct);
    public Task<FactoryProductionActualsReport> ProductionActualsAsync(DateOnly from, DateOnly to, CancellationToken ct) =>
        Send<FactoryProductionActualsReport>(HttpMethod.Get,
            $"api/integration/production-actuals?from={from:yyyy-MM-dd}&to={to:yyyy-MM-dd}", null, ct);
    public Task<FactorySourceTrace> TraceAsync(string code, CancellationToken ct) => Send<FactorySourceTrace>(HttpMethod.Get, $"api/integration/trace?code={Uri.EscapeDataString(code)}", null, ct);
    public async Task<Guid> AcknowledgeReceiptAsync(FactoryReceiptSync receipt, CancellationToken ct)
    {
        var response = await Send<Acknowledgement>(HttpMethod.Post, "api/integration/receipts", new {
            receipt.PalletId, receipt.ReceiptDocumentId, receipt.WarehouseId, receipt.ReceivedAt, receipt.ReceiptInspectionJson
        }, ct);
        if (response.ReceiptInspectionJson != receipt.ReceiptInspectionJson)
            throw PickingOperationException.Conflict("Traceability chưa xác nhận chi tiết kiểm đếm; cần cập nhật dịch vụ nguồn.");
        return response.Id;
    }
    public async Task AcknowledgeSupplementAsync(FactoryReceiptSupplementSync receipt, CancellationToken ct)
    {
        var response = await Send<SupplementAcknowledgement>(HttpMethod.Post, "api/integration/receipt-supplements", new {
            receipt.ReceiptDocumentId, receipt.ReceiptCode, receipt.OriginalReceiptDocumentId, receipt.OriginalPalletId,
            receipt.ReceivedPalletId, receipt.WarehouseId, receipt.CoveredCartonCodes, receipt.ReceivedCartonCodes, receipt.ReceivedAt
        }, ct);
        if (response.Id != receipt.ReceiptDocumentId)
            throw PickingOperationException.Conflict("Traceability chưa xác nhận đúng phiếu nhận bổ sung.");
    }
    public Task<FactoryPalletDispatchInfo[]> PalletDispatchInfoAsync(Guid[] palletIds, CancellationToken ct) =>
        palletIds.Length == 0 ? Task.FromResult(Array.Empty<FactoryPalletDispatchInfo>()) :
        Send<FactoryPalletDispatchInfo[]>(HttpMethod.Get, "api/integration/pallets/dispatch-info?" +
            string.Join("&", palletIds.Distinct().Select(id => $"palletIds={id:D}")), null, ct);
    private sealed record Acknowledgement(Guid Id, string? ReceiptInspectionJson);
    private sealed record SupplementAcknowledgement(Guid Id);
}
