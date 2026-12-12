using System.Text.Json;
using System.Text.Json.Serialization;
using FSCM.Application.Features.Picking;
using FSCM.Domain.Entities;
using Microsoft.EntityFrameworkCore;

namespace FSCM.Persistence.WarehouseWork;

public sealed record FactorySupplementRequest(Guid RequestId, string OriginalPalletCode, string[] CartonCodes, string Reason, int? ReceivedCount = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] ReceiptCartonInspection[]? DamagedCartons = null);
public sealed record FactorySupplementHistory(Guid ReceiptId, string ReceiptCode, string OriginalPalletCode,
    string PalletCode, string[] CoveredCodes, string[] ReceivedCodes, string? TraceabilitySyncStatus = null,
    string? DispatchCode = null, int? ClosedDispatchCartonCount = null);

public sealed partial class WarehouseWorkService
{
    private const string FactorySupplementAction = "FactorySupplementReceived";

    public Task<Guid> ReceiveFactorySupplementAsync(Guid id, InspectedPalletRequest request, Guid actor, string role, CancellationToken ct)
        => Atomic(async () =>
    {
        var data = request.Supplement ?? throw PickingOperationException.Validation("Thiếu thông tin nhận bổ sung.");
        var original = await Find(id, ct);
        await Access(original.WarehouseId, actor, role, ct);
        if (original.Kind != "Receipt" || original.Reason != "Factory" || original.OperationKey.StartsWith("factory-supplement:") ||
            original.Status is not ("Open" or "Posted") || original.GoodsReceiptId != null)
            throw PickingOperationException.Conflict("Chọn phiếu nhập gốc từ nhà máy.");
        if (data.RequestId == Guid.Empty)
            throw PickingOperationException.Validation("Thiếu mã lần nhận bổ sung.");
        var key = $"factory-supplement:{id:N}:{data.RequestId:N}";
        var prior = await Documents.AsNoTracking().SingleOrDefaultAsync(row => row.OperationKey == key, ct);
        if (prior is not null)
        {
            if (prior.RequestHash != Hash(request, actor))
                throw PickingOperationException.Conflict("Lần nhận bổ sung đã được ghi với nội dung khác.");
            return prior.Id;
        }

        var reason = data.Reason?.Trim();
        var codes = data.CartonCodes?.Select(code => code?.Trim() ?? "").ToHashSet(StringComparer.OrdinalIgnoreCase) ?? [];
        var byCarton = data.ReceivedCount.HasValue;
        if (string.IsNullOrWhiteSpace(reason) || reason.Length > 300 || (!byCarton && codes.Count == 0) || codes.Contains("") ||
            codes.Count != (data.CartonCodes?.Length ?? 0) || string.IsNullOrWhiteSpace(request.PalletCode))
            throw PickingOperationException.Validation("Nhập dòng hàng, số thùng thực nhận và lý do đối chiếu.");
        Version(original, request.ExpectedVersion);
        var source = await db.Set<FactoryPallet>().AsNoTracking().SingleOrDefaultAsync(row =>
            row.Code == data.OriginalPalletCode && row.ReceiptDocumentId == id, ct)
            ?? throw PickingOperationException.NotFound("Không tìm thấy pallet thiếu trên phiếu gốc.");
        var originalInspection = ReceiptInspection.Read(source.ReceiptInspectionJson ?? "[]");
        var disposed = original.Status == "Posted" ? await FactoryDisposedCartonsAsync([source], ct) : [];
        var outstanding = ReplacementCartonCodes(originalInspection, disposed).ToHashSet();
        var originalMissing = originalInspection.Where(row => row.Disposition == "Missing").Select(row => row.CartonCode).ToHashSet();
        var historyForPallet = (await FactorySupplementHistoryAsync(id, ct)).Where(row => row.OriginalPalletCode == source.Code).ToArray();
        foreach (var previous in historyForPallet) outstanding.ExceptWith(previous.CoveredCodes);

        var manifest = await factory.ManifestAsync(request.PalletCode.Trim(), ct);
        if (byCarton && (!IsCartonLine(manifest.Pallet.Code) || manifest.Replacement is null || original.Status != "Posted"))
            throw PickingOperationException.Conflict("Chọn dòng xuất bù cho phiếu nhập gốc đã ghi sổ.");
        if (!byCarton && IsCartonLine(manifest.Pallet.Code))
            throw PickingOperationException.Validation("Nhập số thùng thực nhận cho dòng xuất bù.");
        if (byCarton)
        {
            var received = data.ReceivedCount!.Value;
            if (received < 0 || received > manifest.Cartons.Length)
                throw PickingOperationException.Validation("Số thùng đạt vượt số thùng trên dòng xuất bù.");
            if (received == manifest.Cartons.Length && codes.Count == 0)
                codes.UnionWith(manifest.Cartons.Select(carton => carton.Code));
            if (codes.Count != received)
                throw PickingOperationException.Validation("Khi nhận thiếu, nhập đủ mã thùng thực nhận.");
        }
        var damage = ReadFactoryDamage(data.DamagedCartons, codes);
        if (manifest.Replacement is { } link && (link.OriginalReceiptId != id || link.OriginalPalletId != source.Id))
            throw PickingOperationException.Conflict("Pallet xuất bù thuộc phiếu nhập hoặc pallet gốc khác.");
        var late = manifest.Pallet.Id == source.Id;
        var relatedReceipts = historyForPallet.Select(row => row.ReceiptId).ToArray();
        var previouslyReceived = late ? source : await db.Set<FactoryPallet>().AsNoTracking().SingleOrDefaultAsync(row =>
            row.Id == manifest.Pallet.Id && row.ReceiptDocumentId.HasValue && relatedReceipts.Contains(row.ReceiptDocumentId.Value), ct);
        var originalBatch = await db.Set<FactoryProductionBatch>().AsNoTracking().SingleAsync(row => row.Id == source.ProductionBatchId, ct);
        var today = FactoryTraceabilityService.VietnamDate(clock.GetUtcNow());
        var matchingCodes = manifest.Cartons.Where(row => codes.Contains(row.Code)).Select(row => row.Code).ToHashSet();
        if (manifest.Pallet.Code != request.PalletCode.Trim() || !MatchesFactorySupplementBatch(manifest, originalBatch) ||
            manifest.Pallet.DestinationWarehouseId != original.WarehouseId ||
            manifest.Batch.ProductionDate > today || manifest.Batch.ExpirationDate < today || matchingCodes.Count != codes.Count ||
            matchingCodes.Count > outstanding.Count || (late && (!matchingCodes.IsSubsetOf(outstanding) || !matchingCodes.IsSubsetOf(originalMissing))))
            throw PickingOperationException.Conflict("Tem sai dòng xuất bù, lô, sản phẩm, kho, hạn sử dụng hoặc vượt phần còn thiếu.");
        if (await db.BatchQrLabelRecords.AnyAsync(row => matchingCodes.Contains(row.QrCode), ct) ||
            await Cartons.AnyAsync(row => relatedReceipts.Contains(row.DocumentId) &&
                row.ReceiptDisposition == "Damaged" && matchingCodes.Contains(row.CartonId), ct))
            throw PickingOperationException.Conflict("Có tem đã được ghi tăng tồn trước đó.");
        if (!late && manifest.Replacement is null && matchingCodes.Count > outstanding.Count(originalMissing.Contains))
            throw PickingOperationException.Conflict("Cần pallet có PXN bù liên kết để thay thùng hỏng đã tiêu hủy.");
        if (byCarton && previouslyReceived is not null)
            throw PickingOperationException.Conflict("Dòng xuất bù đã được đối chiếu trên phiếu nhập bổ sung.");
        if (!late && previouslyReceived is not null && !matchingCodes.IsSubsetOf(ReceiptInspection
            .Read(previouslyReceived.ReceiptInspectionJson ?? "[]").Where(row => row.Disposition == "Missing").Select(row => row.CartonCode)))
            throw PickingOperationException.Conflict("Chỉ nhận tiếp các tem từng báo thiếu trên pallet thay thế.");
        var product = await db.ProductRecords.AsNoTracking().SingleAsync(row => row.Id == manifest.Batch.ProductId, ct);
        if (product.Status != "Published" || product.Sku != manifest.Sku)
            throw PickingOperationException.Conflict("Sản phẩm chưa đủ điều kiện nhận bổ sung.");

        var accepted = matchingCodes.Where(code => !damage.ContainsKey(code)).ToHashSet();
        var sourceCode = byCarton ? originalBatch.Code : source.Code;
        var supplement = await New("Receipt", "Factory", original.WarehouseId, key, request, actor,
            $"Nhận bổ sung cho {original.Code} · {sourceCode} · {reason}", ct);
        Documents.Add(supplement);
        if (previouslyReceived is not null)
        {
            var batch = await db.Set<FactoryProductionBatch>().AsNoTracking().SingleAsync(row => row.Id == previouslyReceived.ProductionBatchId, ct);
            await StockFactoryCartonsAsync(supplement, manifest with { Batch = batch }, accepted, actor, ct);
            if (damage.Count > 0)
            {
                var stockLine = Lines.Local.Single(row => row.DocumentId == supplement.Id);
                foreach (var code in matchingCodes.Where(damage.ContainsKey))
                {
                    var row = damage[code];
                    Cartons.Add(new WarehouseDocumentCarton
                    {
                        Id = Guid.NewGuid(), DocumentId = supplement.Id, LineId = stockLine.Id, CartonId = code,
                        ReceiptDisposition = "Damaged", ReceiptReason = row.Reason!.Trim(),
                        QuarantineLocation = row.QuarantineLocation!.Trim(), ScannedAt = clock.GetUtcNow(), ScannedByUserId = actor
                    });
                }
            }
        }
        else
        {
            if (!byCarton && manifest.Cartons.Length > outstanding.Count)
                throw PickingOperationException.Conflict("Số thùng theo phiếu xuất bù vượt phần thiếu còn mở.");
            var inspection = manifest.Cartons.Select(row => matchingCodes.Contains(row.Code)
                ? damage.TryGetValue(row.Code, out var damaged) ? damaged with { CartonCode = row.Code }
                    : new ReceiptCartonInspection(row.Code, "Accepted", null, null)
                : new ReceiptCartonInspection(row.Code, "Missing", reason, null)).ToArray();
            await ReceiveFactoryPallet(supplement, manifest.Pallet.Code, supplement.Version, actor, ct, inspection, manifest.Replacement);
        }
        supplement.Status = "Posted";
        supplement.PostedAt = clock.GetUtcNow();
        supplement.Version++;
        original.Version++;
        var covered = manifest.Replacement is null ? outstanding.Where(originalMissing.Contains) : outstanding;
        var history = new FactorySupplementHistory(supplement.Id, supplement.Code, source.Code, manifest.Pallet.Code,
            late ? accepted.Order().ToArray() : covered.Order().Take(accepted.Count).ToArray(), accepted.Order().ToArray(),
            DispatchCode: manifest.Replacement?.DispatchCode, ClosedDispatchCartonCount: byCarton ? manifest.Cartons.Length : null);
        if (accepted.Count > 0) db.Add(new FactoryReceiptSupplementSync
        {
            ReceiptDocumentId = supplement.Id, ReceiptCode = supplement.Code, OriginalReceiptDocumentId = original.Id,
            OriginalPalletId = source.Id, ReceivedPalletId = manifest.Pallet.Id, WarehouseId = original.WarehouseId,
            CoveredCartonCodes = history.CoveredCodes, ReceivedCartonCodes = history.ReceivedCodes, ReceivedAt = supplement.PostedAt.Value
        });
        db.AuditLogRecords.Add(new AuditLog { Id = Guid.NewGuid(), EntityName = nameof(WarehouseDocument), EntityId = original.Id,
            Action = FactorySupplementAction, UserAccountId = actor, Reason = reason,
            CreatedAt = clock.GetUtcNow(), NewValues = JsonSerializer.Serialize(history) });
        await db.SaveChangesAsync(ct);
        return supplement.Id;
    }, ct);

    private static bool MatchesFactorySupplementBatch(PalletManifest manifest, FactoryProductionBatch originalBatch) =>
        manifest.Batch.ProductId == originalBatch.ProductId && manifest.Batch.UnitsPerCarton == originalBatch.UnitsPerCarton &&
        (manifest.Batch.Id == originalBatch.Id || manifest.Replacement is not null);

    private async Task<HashSet<string>> FactoryDisposedCartonsAsync(FactoryPallet[] pallets, CancellationToken ct)
    {
        var ids = pallets.Where(pallet => ReceiptInspection.Read(pallet.ReceiptInspectionJson ?? "[]")
            .Any(row => row.Disposition == "Damaged")).Select(pallet => pallet.Id).ToArray();
        if (ids.Length == 0) return [];
        var codes = await (from carton in db.Set<FactoryCarton>().AsNoTracking()
            join log in db.AuditLogRecords.AsNoTracking() on carton.Id equals log.EntityId
            where ids.Contains(carton.PalletId) && log.EntityName == QuarantineAuditEntity && log.Action == QuarantineDisposed
            select carton.Code).ToArrayAsync(ct);
        return codes.ToHashSet(StringComparer.Ordinal);
    }

    private static IEnumerable<string> ReplacementCartonCodes(IEnumerable<ReceiptCartonInspection> inspections, HashSet<string> disposed) =>
        inspections.Where(row => row.Disposition == "Missing" || row.Disposition == "Damaged" && disposed.Contains(row.CartonCode))
            .Select(row => row.CartonCode);

    private async Task<FactorySupplementHistory[]> FactorySupplementHistoryAsync(Guid id, CancellationToken ct)
    {
        var rows = await db.AuditLogRecords.AsNoTracking().Where(row => row.EntityId == id && row.Action == FactorySupplementAction)
            .OrderBy(row => row.CreatedAt).Select(row => row.NewValues).ToArrayAsync(ct);
        return rows.Select(row => JsonSerializer.Deserialize<FactorySupplementHistory>(row!)!).ToArray();
    }
}
