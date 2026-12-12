using System.Text.Json;
using System.Text.Json.Serialization;
using FSCM.Application.Features.Picking;
using FSCM.Domain.Entities;
using Microsoft.EntityFrameworkCore;

namespace FSCM.Persistence.WarehouseWork;

public sealed record FactoryCartonCount(Guid LineId, int ReceivedCount, string[]? MissingCodes = null,
    string[]? DamagedCodes = null, string? Reason = null, string? QuarantineLocation = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string[]? ReceivedCodes = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] ReceiptCartonInspection[]? DamagedCartons = null);
public sealed record FactoryCartonCountRequest(int ExpectedVersion, Guid RequestId, FactoryCartonCount Line);

public sealed partial class WarehouseWorkService
{
    private const string CartonCountAction = "FactoryCartonCountConfirmed";

    internal static bool IsCartonLine(string code) => code.StartsWith("CDL-", StringComparison.Ordinal);

    public Task<Guid> ReceiveFactoryCartonCountAsync(Guid id, FactoryCartonCountRequest request, Guid actor, string role, CancellationToken ct) =>
        Atomic(async () =>
        {
            var document = await Find(id, ct);
            await Access(document.WarehouseId, actor, role, ct);
            if (document.Kind != "Receipt" || document.Reason != "Factory" || document.GoodsReceiptId is not null)
                throw PickingOperationException.Conflict("Chọn phiếu nhập từ nhà máy.");
            if (request.RequestId == Guid.Empty || request.Line is null)
                throw PickingOperationException.Validation("Thiếu mã thao tác hoặc dòng kiểm đếm.");
            var hash = JsonSerializer.Serialize(Hash(request, actor));
            var existing = await db.AuditLogRecords.AsNoTracking()
                .SingleOrDefaultAsync(row => row.Id == request.RequestId && row.Action == CartonCountAction && row.EntityId == id, ct);
            if (existing is not null)
            {
                if (existing.OldValues != hash)
                    throw PickingOperationException.Conflict("Lần kiểm đếm đã được xác nhận với nội dung khác.");
                return id;
            }
            var expectation = await ExpectationOf(document, ct);
            var line = expectation?.Pallets.SingleOrDefault(x => x.PalletId == request.Line.LineId && IsCartonLine(x.PalletCode))
                ?? throw PickingOperationException.Conflict("Dòng carton không thuộc phiếu xuất của phiếu nhập này.");
            if (line.Received || document.Status != "Open")
                throw PickingOperationException.Conflict("Dòng carton đã được xác nhận hoặc phiếu đã đóng.");
            Version(document, request.ExpectedVersion);
            var manifest = await factory.ManifestAsync(line.PalletCode, ct);
            if (manifest.Pallet.Id != line.PalletId || manifest.Pallet.Code != line.PalletCode ||
                manifest.Batch.Code != line.BatchCode || manifest.Cartons.Length != line.CartonCount)
                throw PickingOperationException.Conflict("Danh sách carton nguồn đã thay đổi.");
            var inspection = InspectCartonCount(manifest, request.Line);
            var result = await ReceiveFactoryPallet(document, line.PalletCode, request.ExpectedVersion, actor, ct, inspection);
            db.AuditLogRecords.Add(new AuditLog
            {
                Id = request.RequestId, EntityName = nameof(WarehouseDocument), EntityId = id, UserAccountId = actor,
                Action = CartonCountAction, OldValues = hash, Reason = request.Line.Reason?.Trim(),
                CreatedAt = clock.GetUtcNow(),
                NewValues = JsonSerializer.Serialize(new { line.PalletId, request.Line.ReceivedCount,
                    ExcessCount = Math.Max(0, request.Line.ReceivedCount - line.CartonCount) })
            });
            await db.SaveChangesAsync(ct);
            return result;
        }, ct);

    public async Task<string[]> FactoryReceiptCartonCodesAsync(Guid id, string lineCode, string? originalLineCode,
        Guid actor, string role, CancellationToken ct)
    {
        var document = await Find(id, ct);
        await Access(document.WarehouseId, actor, role, ct);
        if (document.Kind != "Receipt" || document.Reason != "Factory" || document.GoodsReceiptId is not null ||
            document.OperationKey.StartsWith("factory-supplement:", StringComparison.Ordinal) ||
            lineCode.Trim().Length is 0 or > 200)
            throw PickingOperationException.Validation("Chọn dòng hàng trên phiếu nhập nhà máy.");

        var code = lineCode.Trim();
        if (string.IsNullOrWhiteSpace(originalLineCode))
        {
            var expected = document.Status == "Open" ? await ExpectationOf(document, ct) : null;
            var line = expected?.Pallets.SingleOrDefault(p => p.PalletCode == code && !p.Received && IsCartonLine(p.PalletCode))
                ?? throw PickingOperationException.Conflict("Dòng thùng không còn chờ kiểm đếm trên phiếu nhập này.");
            var manifest = await factory.ManifestAsync(code, ct);
            if (manifest.Pallet.Id != line.PalletId || manifest.Pallet.Code != code || manifest.Cartons.Length != line.CartonCount ||
                manifest.Batch.Code != line.BatchCode || manifest.Pallet.DestinationWarehouseId != document.WarehouseId)
                throw PickingOperationException.Conflict("Danh sách thùng nguồn không khớp dòng lô trên phiếu nhập.");
            return manifest.Cartons.Select(c => c.Code).ToArray();
        }

        var source = await db.Set<FactoryPallet>().AsNoTracking().SingleOrDefaultAsync(p =>
            p.ReceiptDocumentId == id && p.Code == originalLineCode.Trim(), ct)
            ?? throw PickingOperationException.NotFound("Không tìm thấy dòng hàng thiếu trên phiếu nhập gốc.");
        if (document.Status is not ("Open" or "Posted"))
            throw PickingOperationException.Conflict("Phiếu nhập gốc không còn nhận bổ sung được.");

        var supplement = await factory.ManifestAsync(code, ct);
        var originalBatch = await db.Set<FactoryProductionBatch>().AsNoTracking().SingleAsync(p => p.Id == source.ProductionBatchId, ct);
        if (supplement.Pallet.Code != code || supplement.Pallet.DestinationWarehouseId != document.WarehouseId ||
            !MatchesFactorySupplementBatch(supplement, originalBatch) ||
            (supplement.Replacement is { } replacement && (replacement.OriginalReceiptId != id || replacement.OriginalPalletId != source.Id)) ||
            (IsCartonLine(code) && (supplement.Replacement is null || document.Status != "Posted")))
            throw PickingOperationException.Conflict("Dòng xuất bù không khớp phiếu gốc, lô, kho hoặc sản phẩm.");

        var codes = supplement.Cartons.Select(c => c.Code).ToArray();
        if (supplement.Pallet.Id == source.Id)
        {
            var missing = ReceiptInspection.Read(source.ReceiptInspectionJson ?? "[]")
                .Where(row => row.Disposition == "Missing").Select(row => row.CartonCode);
            codes = codes.Intersect(missing, StringComparer.OrdinalIgnoreCase).ToArray();
        }
        var received = await db.BatchQrLabelRecords.AsNoTracking().Where(row => codes.Contains(row.QrCode))
            .Select(row => row.QrCode).ToArrayAsync(ct);
        return codes.Except(received, StringComparer.OrdinalIgnoreCase).ToArray();
    }

    internal static ReceiptCartonInspection[] InspectCartonCount(PalletManifest manifest, FactoryCartonCount count)
    {
        var codes = manifest.Cartons.Select(carton => carton.Code).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var received = count.ReceivedCount;
        if (received is < 0 or > 9999)
            throw PickingOperationException.Validation("Số thùng thực nhận phải từ 0 đến 9.999.");
        var missing = ReadCartonCodes(count.MissingCodes, codes);
        if (count.ReceivedCodes is not null)
        {
            var scanned = ReadCartonCodes(count.ReceivedCodes, codes);
            if (scanned.Count != received || missing.Count != 0)
                throw PickingOperationException.Validation("Số thùng thực nhận phải khớp số mã quét; không nhập mã thiếu khi quét thùng nhận.");
            missing.UnionWith(codes.Except(scanned, StringComparer.OrdinalIgnoreCase));
        }
        var damaged = ReadCartonCodes(count.DamagedCodes, codes);
        var damage = ReadFactoryDamage(count.DamagedCartons, codes);
        if (damaged.Overlaps(damage.Keys) || missing.Overlaps(damage.Keys))
            throw PickingOperationException.Validation("Thùng hỏng phải thực nhận và chỉ được cách ly một lần.");
        if (received == 0 && missing.Count == 0) missing.UnionWith(codes);
        if (missing.Overlaps(damaged) || missing.Count != Math.Max(0, codes.Count - received))
            throw PickingOperationException.Validation("Mã thùng thiếu phải khớp chênh lệch và không được trùng mã thùng hỏng.");
        var reason = count.Reason?.Trim();
        var location = count.QuarantineLocation?.Trim();
        if (reason?.Length > 300 || location?.Length > 100 ||
            ((received != codes.Count || damaged.Count > 0) && string.IsNullOrWhiteSpace(reason)) ||
            (damaged.Count > 0 && string.IsNullOrWhiteSpace(location)))
            throw PickingOperationException.Validation("Nhập lý do chênh lệch và vị trí cách ly nếu có thùng hỏng.");
        return manifest.Cartons.Select(carton => missing.Contains(carton.Code)
            ? new ReceiptCartonInspection(carton.Code, "Missing", reason, null)
            : damage.TryGetValue(carton.Code, out var item)
                ? item with { CartonCode = carton.Code }
                : damaged.Contains(carton.Code)
                    ? new ReceiptCartonInspection(carton.Code, "Damaged", reason, location)
                    : new ReceiptCartonInspection(carton.Code, "Accepted", null, null)).ToArray();
    }

    private static Dictionary<string, ReceiptCartonInspection> ReadFactoryDamage(
        ReceiptCartonInspection[]? input, HashSet<string> received)
    {
        var result = new Dictionary<string, ReceiptCartonInspection>(StringComparer.OrdinalIgnoreCase);
        foreach (var row in input ?? [])
        {
            var code = row?.CartonCode?.Trim() ?? "";
            var reason = row?.Reason?.Trim();
            var location = row?.QuarantineLocation?.Trim();
            if (row?.Disposition != "Damaged" || !received.Contains(code) ||
                string.IsNullOrEmpty(reason) || reason.Length > 300 || string.IsNullOrEmpty(location) || location.Length > 100 ||
                !result.TryAdd(code, new ReceiptCartonInspection(code, "Damaged", reason, location)))
                throw PickingOperationException.Validation("Thùng cách ly phải thực nhận, không được trùng và cần lý do cùng vị trí cách ly.");
        }
        return result;
    }

    private static HashSet<string> ReadCartonCodes(string[]? input, HashSet<string> expected)
    {
        var codes = (input ?? []).Select(code => code?.Trim() ?? "").ToHashSet(StringComparer.OrdinalIgnoreCase);
        if (codes.Count != (input?.Length ?? 0) || !codes.IsSubsetOf(expected))
            throw PickingOperationException.Validation("Mã thùng phải thuộc dòng hàng và không được nhập trùng.");
        return codes;
    }
}
