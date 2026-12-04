using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using FSCM.Application.Features.InventoryLocks;
using FSCM.Application.Features.Picking;
using FSCM.Domain.Entities;
using FSCM.Persistence.DbContexts;
using Microsoft.EntityFrameworkCore;

namespace FSCM.Persistence.WarehouseWork;

public sealed record WarehousePalletSummary(Guid Id, Guid WarehouseId, string Code, int Version, int CartonCount);
public sealed record WarehousePalletCarton(string Code, Guid BatchId, string BatchCode, string Sku, string Status, DateOnly ExpirationDate);
public sealed record WarehousePalletDetail(Guid Id, Guid WarehouseId, string Code, int Version, string ContentToken, WarehousePalletCarton[] Cartons);
public sealed record CreateWarehousePalletRequest(Guid OperationId, Guid WarehouseId);
public sealed record MoveWarehousePalletRequest(Guid OperationId, Guid WarehouseId, string? SourceCode, string DestinationCode,
    string? SourceToken, string DestinationToken, string[]? CartonCodes, bool MoveAll);

public sealed partial class WarehouseWorkService
{
    public async Task<WarehousePalletSummary[]> WarehousePalletsAsync(Guid warehouseId, Guid actor, string role, CancellationToken ct)
    {
        await Access(warehouseId, actor, role, ct);
        return await db.Set<WarehousePallet>().AsNoTracking().Where(p => p.WarehouseId == warehouseId)
            .OrderBy(p => p.Code).Select(p => new WarehousePalletSummary(p.Id, p.WarehouseId, p.Code, p.Version,
                db.BatchQrLabelRecords.Count(l => l.CurrentPalletId == p.Id && l.CurrentWarehouseId == warehouseId))).ToArrayAsync(ct);
    }

    public async Task<WarehousePalletDetail> WarehousePalletDetailAsync(Guid warehouseId, string code, Guid actor, string role, CancellationToken ct)
    {
        await Access(warehouseId, actor, role, ct);
        return await ReadWarehousePallet(await FindWarehousePallet(warehouseId, code, ct), ct);
    }

    public async Task<WarehousePalletDetail> WarehousePalletByIdAsync(Guid id, Guid actor, string role, CancellationToken ct)
    {
        var pallet = await db.Set<WarehousePallet>().SingleOrDefaultAsync(p => p.Id == id, ct)
            ?? throw PickingOperationException.NotFound("Không tìm thấy pallet tại kho.");
        await Access(pallet.WarehouseId, actor, role, ct);
        return await ReadWarehousePallet(pallet, ct);
    }

    public Task<WarehousePalletDetail> CreateWarehousePalletAsync(CreateWarehousePalletRequest request, Guid actor, string role, CancellationToken ct)
        => Atomic(async () =>
        {
            await Access(request.WarehouseId, actor, role, ct);
            var replay = await PalletReplay(request.OperationId, "PalletCreated", actor, request, ct);
            if (replay.HasValue) return await WarehousePalletByIdAsync(replay.Value, actor, role, ct);
            var now = clock.GetUtcNow();
            var pallet = new WarehousePallet { Id = Guid.NewGuid(), WarehouseId = request.WarehouseId,
                Code = await BusinessDocumentNumbers.NextCodeAsync(db, "WPL", now, ct), CreatedAt = now };
            db.Add(pallet);
            PalletAudit(request.OperationId, "PalletCreated", "WarehousePallet", pallet.Id, actor, request, new { pallet.Code });
            await db.SaveChangesAsync(ct);
            return await ReadWarehousePallet(pallet, ct);
        }, ct);

    public Task<WarehousePalletDetail> MoveWarehousePalletAsync(MoveWarehousePalletRequest request, Guid actor, string role, CancellationToken ct)
        => Atomic(async () =>
        {
            await Access(request.WarehouseId, actor, role, ct);
            var replay = await PalletReplay(request.OperationId, "PalletMoved", actor, request, ct);
            if (replay.HasValue) return await WarehousePalletByIdAsync(replay.Value, actor, role, ct);
            var target = await FindWarehousePallet(request.WarehouseId, request.DestinationCode, ct);
            if (await db.InventoryLockRecords.AnyAsync(hold => hold.PalletId == target.Id &&
                hold.Status == InventoryLockStatuses.Active, ct))
                throw PickingOperationException.Conflict("Pallet đích đang bị khóa.");
            var targetView = await ReadWarehousePallet(target, ct);
            RequirePalletToken(targetView, request.DestinationToken);
            WarehousePallet? source = null;
            WarehousePalletDetail? sourceView = null;
            if (!string.IsNullOrWhiteSpace(request.SourceCode))
            {
                source = await FindWarehousePallet(request.WarehouseId, request.SourceCode, ct);
                if (source.Id == target.Id) throw PickingOperationException.Validation("Pallet nguồn và đích phải khác nhau.");
                sourceView = await ReadWarehousePallet(source, ct);
                RequirePalletToken(sourceView, request.SourceToken);
            }
            if (request.MoveAll && (source is null || request.CartonCodes is { Length: > 0 }))
                throw PickingOperationException.Validation("Chuyển toàn bộ cần pallet nguồn và không kèm danh sách chọn riêng.");
            var codes = request.MoveAll ? sourceView!.Cartons.Select(c => c.Code).ToArray()
                : (request.CartonCodes ?? []).Select(c => c?.Trim() ?? "").ToArray();
            if (codes.Length == 0 || codes.Length > 1000 || codes.Any(string.IsNullOrWhiteSpace) || codes.Distinct().Count() != codes.Length)
                throw PickingOperationException.Validation("Quét từ 1 đến 1.000 carton khác nhau cần chuyển.");
            var labels = await db.BatchQrLabelRecords.Where(l => codes.Contains(l.QrCode)).ToArrayAsync(ct);
            if (labels.Length != codes.Length || labels.Any(l => l.CurrentWarehouseId != request.WarehouseId ||
                l.CurrentPalletId != source?.Id || l.Status != "Available" || l.Quantity != 1))
                throw PickingOperationException.Conflict("Carton phải khả dụng, đúng kho và đúng pallet nguồn đã quét.");
            // Do not merge lots: only the physical container changes.
            foreach (var label in labels)
            {
                label.CurrentPalletId = target.Id; label.Version++; label.UpdatedAt = clock.GetUtcNow();
            }
            target.Version++;
            if (source is not null) source.Version++;
            PalletAudit(request.OperationId, "PalletMoved", "WarehousePallet", target.Id, actor, request,
                new { Source = source?.Code, Destination = target.Code, CartonCodes = codes });
            await db.SaveChangesAsync(ct);
            return await ReadWarehousePallet(target, ct);
        }, ct);

    private async Task<WarehousePallet> FindWarehousePallet(Guid warehouseId, string? code, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(code) || code.Length > 100)
            throw PickingOperationException.Validation("Quét mã pallet hợp lệ.");
        return await db.Set<WarehousePallet>().SingleOrDefaultAsync(p => p.WarehouseId == warehouseId && p.Code == code.Trim(), ct)
            ?? throw PickingOperationException.NotFound("Không tìm thấy pallet tại kho này.");
    }

    private async Task<WarehousePalletDetail> ReadWarehousePallet(WarehousePallet pallet, CancellationToken ct)
    {
        var members = await (from l in db.BatchQrLabelRecords.AsNoTracking()
            join b in db.BatchRecords.AsNoTracking() on l.BatchId equals b.Id
            join p in db.ProductRecords.AsNoTracking() on b.ProductId equals p.Id
            where l.CurrentPalletId == pallet.Id
            orderby l.QrCode
            select new { Label = l, Batch = b, p.Sku }).ToArrayAsync(ct);
        var fingerprint = JsonSerializer.Serialize(new { pallet.Id, pallet.Version,
            Members = members.Select(m => new { m.Label.Id, m.Label.Version, m.Label.Status, m.Label.Quantity,
                m.Label.BatchId, m.Label.CurrentWarehouseId, m.Label.CurrentPalletId }) });
        var token = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(fingerprint)));
        return new(pallet.Id, pallet.WarehouseId, pallet.Code, pallet.Version, token,
            members.Select(m => new WarehousePalletCarton(m.Label.QrCode, m.Batch.Id, m.Batch.BatchCode, m.Sku,
                m.Label.Status, m.Batch.ExpirationDate)).ToArray());
    }

    private static void RequirePalletToken(WarehousePalletDetail view, string? token)
    {
        if (token != view.ContentToken)
            throw PickingOperationException.Conflict("Thành phần pallet đã thay đổi. Hãy quét lại pallet và phần để lại.");
    }

    private async Task<Guid?> PalletReplay(Guid operationId, string action, Guid actor, object request, CancellationToken ct)
    {
        if (operationId == Guid.Empty) throw PickingOperationException.Validation("Thiếu mã thao tác pallet.");
        var prior = await db.AuditLogRecords.AsNoTracking().SingleOrDefaultAsync(a => a.Id == operationId, ct);
        if (prior is null) return null;
        if (prior.Action != action || prior.UserAccountId != actor || prior.OldValues != JsonSerializer.Serialize(PalletRequestHash(request)))
            throw PickingOperationException.Conflict("Mã thao tác đã dùng cho một yêu cầu khác.");
        return prior.EntityId;
    }

    private static string PalletRequestHash(object data) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(data))));

    private void PalletAudit(Guid operationId, string action, string entity, Guid id, Guid actor, object request, object result)
        => db.AuditLogRecords.Add(new() { Id = operationId, EntityName = entity, EntityId = id, UserAccountId = actor,
            Action = action, OldValues = JsonSerializer.Serialize(PalletRequestHash(request)), NewValues = JsonSerializer.Serialize(result), CreatedAt = clock.GetUtcNow() });

    private async Task<WarehousePallet> FactoryStoragePallet(Guid warehouseId, string code, CancellationToken ct)
    {
        var pallet = await db.Set<WarehousePallet>().SingleOrDefaultAsync(p => p.WarehouseId == warehouseId && p.Code == code, ct);
        if (pallet is not null) { pallet.Version++; return pallet; }
        pallet = new() { Id = Guid.NewGuid(), WarehouseId = warehouseId, Code = code, CreatedAt = clock.GetUtcNow() };
        db.Add(pallet);
        return pallet;
    }
}
