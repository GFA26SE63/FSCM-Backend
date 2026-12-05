using FSCM.Application.Features.Picking;
using Microsoft.EntityFrameworkCore;

namespace FSCM.Persistence.WarehouseWork;

public sealed record PickWarehousePalletRequest(Guid OperationId, string PalletCode, string ContentToken,
    string Mode, int Quantity, string[]? ExcludedCartonCodes, int ExpectedVersion);

public sealed partial class WarehouseWorkService
{
    public async Task<WarehousePalletDetail> PickingPalletAsync(Guid documentId, string code, Guid actor, string role, CancellationToken ct)
    {
        var document = await Find(documentId, ct);
        await Access(document.WarehouseId, actor, role, ct);
        RequirePalletPickingDocument(document);
        return await ReadWarehousePallet(await FindWarehousePallet(document.WarehouseId, code, ct), ct);
    }

    public Task<Guid> PickWarehousePalletAsync(Guid documentId, PickWarehousePalletRequest request, Guid actor, string role, CancellationToken ct)
        => Atomic(async () =>
        {
            var document = await Find(documentId, ct);
            await Access(document.WarehouseId, actor, role, ct);
            var replay = await PalletReplay(request.OperationId, "PalletPicked", actor, new { documentId, request }, ct);
            if (replay.HasValue) return replay.Value;
            RequirePalletPickingDocument(document);
            Version(document, request.ExpectedVersion);
            var pallet = await FindWarehousePallet(document.WarehouseId, request.PalletCode, ct);
            var view = await ReadWarehousePallet(pallet, ct);
            RequirePalletToken(view, request.ContentToken);
            var selected = PalletPickSelection.Select(view.Cartons.Select(c => c.Code).ToArray(), request.Mode, request.Quantity, request.ExcludedCartonCodes);
            var members = await db.BatchQrLabelRecords.AsNoTracking().Where(l => l.CurrentPalletId == pallet.Id).ToArrayAsync(ct);
            var labels = members.Where(l => selected.Contains(l.QrCode)).ToArray();
            if (labels.Length != selected.Length || labels.Any(l => l.CurrentWarehouseId != document.WarehouseId ||
                l.Status != "Available" || l.Quantity != 1))
                throw PickingOperationException.Conflict("Có thùng được chọn không khả dụng. Để lại thùng bị khóa khi soạn một phần pallet.");
            var lines = await Lines.AsNoTracking().Where(l => l.DocumentId == documentId).ToArrayAsync(ct);
            var already = await Cartons.AsNoTracking().Where(c => c.DocumentId == documentId).ToArrayAsync(ct);
            foreach (var group in labels.GroupBy(l => l.BatchId))
            {
                var remaining = lines.Where(l => l.BatchId == group.Key).Sum(l => l.Quantity - already.Count(c => c.LineId == l.Id));
                if (group.Count() > remaining)
                    throw PickingOperationException.Conflict("Carton trên pallet sai batch phân bổ hoặc vượt số lượng phiếu còn cần.");
            }
            // Reuse every single-carton guard and picking/shipment event; the outer transaction rolls all members back on failure.
            var version = document.Version;
            foreach (var code in selected)
            {
                await ScanCore(documentId, code, version, actor, role, ct);
                var carton = await Cartons.SingleAsync(c => c.DocumentId == documentId && c.CartonId == code, ct);
                carton.ScanMethod = request.Mode == "Negative" ? "NegativePallet" : "FullPallet";
                await db.SaveChangesAsync(ct);
                version++;
            }
            PalletAudit(request.OperationId, "PalletPicked", "WarehouseDocument", documentId, actor, new { documentId, request },
                new { Pallet = view.Code, request.Mode, SelectedCartonCodes = selected, RetainedCartonCodes = request.ExcludedCartonCodes ?? [] });
            await db.SaveChangesAsync(ct);
            return documentId;
        }, ct);

    private static void RequirePalletPickingDocument(FSCM.Domain.Entities.WarehouseDocument document)
    {
        if (document.Kind is not ("Picking" or "Issue") || document.Reason is not ("Order" or "Transfer") || document.Status != "Open")
            throw PickingOperationException.Conflict("Chỉ quét soạn pallet trên phiếu xuất bán hàng hoặc luân chuyển đang mở.");
    }
}
