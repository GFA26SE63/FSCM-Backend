using System.Text.Json;
using FSCM.Application.Features.Picking;
using FSCM.Domain.Entities;
using Microsoft.EntityFrameworkCore;

namespace FSCM.Persistence.WarehouseWork;

public sealed record FactoryCartonCount(Guid LineId, int ReceivedCount, string[]? MissingCodes = null,
    string[]? DamagedCodes = null, string? Reason = null, string? QuarantineLocation = null);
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
            if (manifest.Pallet.Id != line.PalletId || manifest.Cartons.Length != line.CartonCount)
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

    internal static ReceiptCartonInspection[] InspectCartonCount(PalletManifest manifest, FactoryCartonCount count)
    {
        var codes = manifest.Cartons.Select(carton => carton.Code).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var received = count.ReceivedCount;
        if (received is < 0 or > 9999)
            throw PickingOperationException.Validation("Số thùng thực nhận phải từ 0 đến 9.999.");
        var missing = ReadCartonCodes(count.MissingCodes, codes);
        var damaged = ReadCartonCodes(count.DamagedCodes, codes);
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
            : damaged.Contains(carton.Code)
                ? new ReceiptCartonInspection(carton.Code, "Damaged", reason, location)
                : new ReceiptCartonInspection(carton.Code, "Accepted", null, null)).ToArray();
    }

    private static HashSet<string> ReadCartonCodes(string[]? input, HashSet<string> expected)
    {
        var codes = (input ?? []).Select(code => code?.Trim() ?? "").ToHashSet(StringComparer.OrdinalIgnoreCase);
        if (codes.Count != (input?.Length ?? 0) || !codes.IsSubsetOf(expected))
            throw PickingOperationException.Validation("Mã thùng phải thuộc dòng hàng và không được nhập trùng.");
        return codes;
    }
}
