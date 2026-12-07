using FSCM.Application.Features.Picking;
using FSCM.Domain.Entities;
using Microsoft.EntityFrameworkCore;
using System.Text.Json;

namespace FSCM.Persistence.WarehouseWork;

public sealed record InspectedPalletRequest(string PalletCode, int ExpectedVersion, ReceiptCartonInspection[] Cartons, Guid? ScanId = null, FactorySupplementRequest? Supplement = null);
public sealed record PalletReceiptReport(string PalletCode, ReceiptCartonInspection[] Cartons,
    string[]? MissingCartonCodes = null, FactorySupplementHistory[]? Supplements = null,
    string? ReceiptCode = null, string? ReceiptStatus = null, FactoryReplacementDispatch[]? ReplacementDispatches = null,
    string? BatchCode = null, string[]? ReplacementCartonCodes = null,
    string[]? OutstandingReplacementCartonCodes = null, string? Sku = null);

public sealed partial class WarehouseWorkService
{
    public async Task<PalletManifest> PreviewPalletAsync(Guid id, string code, Guid actor, string role, CancellationToken ct)
    {
        var d = await Find(id, ct);
        await Access(d.WarehouseId, actor, role, ct);
        if (d.Kind != "Receipt" || d.Reason != "Factory" || d.GoodsReceiptId != null || d.Status != "Open")
            throw PickingOperationException.Conflict("Chỉ kiểm đếm trên phiếu nhập nhà máy đang mở.");
        if (IsCartonLine(code.Trim())) throw PickingOperationException.Validation("Nhập số thùng theo dòng phiếu xuất.");
        var manifest = await factory.ManifestAsync(code.Trim(), ct);
        if (manifest.Replacement is not null)
            throw PickingOperationException.Conflict("Pallet xuất bù phải được nhận bổ sung trên phiếu nhập gốc.");
        await RequireBoundPalletAsync(d, manifest.Pallet.Id, ct);
        if (manifest.Pallet.DestinationWarehouseId != d.WarehouseId || manifest.Pallet.Status != "Dispatched")
            throw PickingOperationException.Conflict("Pallet chưa xuất hoặc không thuộc kho nhận.");
        return manifest;
    }

    public Task<Guid> ReceiveInspectedPalletAsync(Guid id, InspectedPalletRequest request, Guid actor, string role, CancellationToken ct) => Atomic(async () => {
        var d = await Find(id, ct);
        await Access(d.WarehouseId, actor, role, ct);
        if (d.Kind != "Receipt" || d.Reason != "Factory" || d.GoodsReceiptId != null)
            throw PickingOperationException.Conflict("Phiếu không nhận pallet nhà máy.");
        if (request.Cartons is null || string.IsNullOrWhiteSpace(request.PalletCode)) throw PickingOperationException.Validation("Thiếu pallet hoặc kết quả kiểm đếm.");
        if (IsCartonLine(request.PalletCode.Trim())) throw PickingOperationException.Validation("Nhập số thùng theo dòng phiếu xuất.");
        await RequireReceiptScan(id, request, actor, ct);
        var alreadyReceived = await db.Set<FactoryPallet>().AnyAsync(p => p.Code == request.PalletCode.Trim()
            && p.ReceiptDocumentId == id && p.Status == "Received", ct);
        var result = await ReceiveFactoryPallet(d, request.PalletCode.Trim(), request.ExpectedVersion, actor, ct, request.Cartons);
        if (!alreadyReceived)
        {
            db.Add(new AuditLog { Id = Guid.NewGuid(), EntityName = "WarehouseDocument", EntityId = id,
                UserAccountId = actor, Action = "ReceiptPalletConfirmed", CreatedAt = clock.GetUtcNow(),
                NewValues = JsonSerializer.Serialize(new { request.ScanId, request.PalletCode, request.Cartons }) });
            await db.SaveChangesAsync(ct);
        }
        return result;
    }, ct);

    public async Task<PalletReceiptReport[]> ReceiptReportsAsync(Guid id, Guid actor, string role, CancellationToken ct,
        bool includeReplacementDispatches = false)
    {
        var d = await Find(id, ct);
        await Access(d.WarehouseId, actor, role, ct);
        var pallets = await db.Set<FactoryPallet>().AsNoTracking().Where(x => x.ReceiptDocumentId == id &&
            (x.ReceiptInspectionJson != null || x.ReceivedAt.HasValue)).OrderBy(x => x.Code).ToArrayAsync(ct);
        var legacyIds = pallets.Where(pallet => pallet.ReceiptInspectionJson is null).Select(pallet => pallet.Id).ToArray();
        var legacyRows = legacyIds.Length == 0 ? [] : await (
            from item in Cartons.AsNoTracking()
            join carton in db.Set<FactoryCarton>().AsNoTracking() on item.CartonId equals carton.Code
            where item.DocumentId == id && item.ScannedAt != null && legacyIds.Contains(carton.PalletId)
            orderby carton.Code
            select new { carton.PalletId, item.CartonId, item.ReceiptDisposition, item.ReceiptReason, item.QuarantineLocation }
        ).ToArrayAsync(ct);
        var legacyCartons = legacyRows.ToLookup(row => row.PalletId, row => new ReceiptCartonInspection(
            row.CartonId, row.ReceiptDisposition ?? "Accepted", row.ReceiptReason, row.QuarantineLocation));
        var batchIds = pallets.Select(pallet => pallet.ProductionBatchId).Distinct().ToArray();
        var batches = await db.Set<FactoryProductionBatch>().AsNoTracking().Where(batch => batchIds.Contains(batch.Id))
            .ToDictionaryAsync(batch => batch.Id, ct);
        var canReplace = d.Kind == "Receipt" && d.Reason == "Factory" && d.Status is "Open" or "Posted" &&
            !d.OperationKey.StartsWith("factory-supplement:") && d.GoodsReceiptId is null;
        var disposedCodes = canReplace && d.Status == "Posted" ? await FactoryDisposedCartonsAsync(pallets, ct) : [];
        var supplements = await FactorySupplementHistoryAsync(id, ct);
        var dispatches = canReplace && includeReplacementDispatches && pallets.Any(pallet =>
            pallet.ReceiptInspectionJson is { } inspection &&
            ReplacementCartonCodes(ReceiptInspection.Read(inspection), disposedCodes).Any())
            ? await factory.ReplacementDispatchesAsync(id, ct) : [];
        var syncStates = await db.Set<FactoryReceiptSupplementSync>().AsNoTracking()
            .Where(row => row.OriginalReceiptDocumentId == id)
            .Select(row => new { row.ReceiptDocumentId, row.SyncedAt, row.Attempts })
            .ToDictionaryAsync(row => row.ReceiptDocumentId, ct);
        return pallets.Select(pallet =>
        {
            var cartons = pallet.ReceiptInspectionJson is { } inspection
                ? ReceiptInspection.Read(inspection) : legacyCartons[pallet.Id].ToArray();
            var received = supplements.Where(row => row.OriginalPalletCode == pallet.Code).Select(row =>
            {
                var sync = syncStates.GetValueOrDefault(row.ReceiptId);
                return row with { TraceabilitySyncStatus = sync?.SyncedAt != null ? "Synced" : sync?.Attempts > 0 ? "Retrying" : "Pending" };
            }).ToArray();
            var missing = cartons.Where(row => row.Disposition == "Missing").Select(row => row.CartonCode)
                .Except(received.SelectMany(row => row.CoveredCodes)).ToArray();
            var replacement = canReplace && pallet.ReceiptInspectionJson is not null
                ? ReplacementCartonCodes(cartons, disposedCodes).ToArray() : [];
            return new PalletReceiptReport(pallet.Code, cartons, missing, received, d.Code, d.Status,
                dispatches.Where(row => row.OriginalPalletId == pallet.Id).ToArray(),
                batches.GetValueOrDefault(pallet.ProductionBatchId)?.Code, replacement,
                replacement.Except(received.SelectMany(row => row.CoveredCodes)).ToArray(), batches.GetValueOrDefault(pallet.ProductionBatchId)?.Sku);
        }).ToArray();
    }
}
