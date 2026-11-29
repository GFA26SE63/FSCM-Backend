using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using FSCM.Application.Features.Inventory;
using FSCM.Application.Features.Stocktakes;
using FSCM.Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace FSCM.Persistence.Stocktakes;

public sealed partial class StocktakeService
{
    private async Task<Stocktake> LoadAsync(Guid id, Guid actor, string role, CancellationToken ct, bool tracking = true)
    {
        var query = tracking ? db.Set<Stocktake>().AsTracking() : db.Set<Stocktake>().AsNoTracking();
        var document = await query.Include(d => d.Lines).ThenInclude(l => l.Labels).AsSplitQuery()
            .SingleOrDefaultAsync(d => d.Id == id, ct)
            ?? throw InventoryOperationException.NotFound("Không tìm thấy phiếu kiểm kê.");
        await EnsureScopeAsync(document.WarehouseId, actor, role, ct);
        return document;
    }

    private static void EnsureVersion(Stocktake document, int expected)
    {
        if (document.Version != expected) throw InventoryOperationException.Conflict("Phiếu đã thay đổi. Tải lại trước khi tiếp tục.");
    }

    private static void EnsureState(Stocktake document, params string[] states)
    {
        if (!states.Contains(document.Status)) throw InventoryOperationException.Conflict("Trạng thái phiếu không cho phép thao tác này.");
    }

    private void Touch(Stocktake document) { document.Version++; document.UpdatedAt = clock.GetUtcNow(); }
    private static string Hash(string value) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(value)));

    private static string? Text(string? value)
    {
        var text = value?.Trim();
        if (text?.Length > 1000) throw InventoryOperationException.Validation("Ghi chú/lý do tối đa 1.000 ký tự.");
        return string.IsNullOrEmpty(text) ? null : text;
    }

    private void Audit(Stocktake document, Guid actor, string action, string? reason) => db.AuditLogRecords.Add(new AuditLog {
        Id = Guid.NewGuid(), UserAccountId = actor, EntityName = "Stocktake", EntityId = document.Id,
        Action = action, Reason = reason,
        NewValues = JsonSerializer.Serialize(new { document.Code, document.Status, document.Version,
            document.SnapshotAt, Lines = document.Lines.Select(l => new { l.BatchId, l.SystemQuantity,
                l.ActualQuantity, l.Reason, CountedLabelIds = l.Labels.Where(q => q.Counted).Select(q => q.LabelId).Order() }) }),
        CreatedAt = clock.GetUtcNow()
    });

    private sealed record Names(Dictionary<Guid, string> Warehouses, Dictionary<Guid, string> Users);

    private async Task<Names> NamesAsync(Stocktake[] documents, CancellationToken ct)
    {
        var warehouseIds = documents.Select(d => d.WarehouseId).Distinct().ToArray();
        var userIds = documents.Select(d => d.CreatedByUserId).Concat(documents.Where(d => d.ReviewedByUserId != null)
            .Select(d => d.ReviewedByUserId!.Value)).Distinct().ToArray();
        return new(await db.WarehouseRecords.AsNoTracking().Where(w => warehouseIds.Contains(w.Id))
            .ToDictionaryAsync(w => w.Id, w => w.Name, ct),
            await db.UserAccountRecords.AsNoTracking().Where(u => userIds.Contains(u.Id))
                .ToDictionaryAsync(u => u.Id, u => u.FullName, ct));
    }

    private static StocktakeResult Result(Stocktake d, Names names, StocktakeLineResult[] lines) =>
        new(d.Id, d.Code, d.WarehouseId, names.Warehouses.GetValueOrDefault(d.WarehouseId, ""), d.Status, d.Version,
            d.CreatedByUserId, names.Users.GetValueOrDefault(d.CreatedByUserId, ""), d.CreatedAt, d.SnapshotAt,
            d.SubmittedAt, d.ReviewedAt, d.ReviewedByUserId is { } reviewer ? names.Users.GetValueOrDefault(reviewer) : null,
            d.Note, d.ReviewNote, d.Lines.Count, d.Lines.Count(l => l.ActualQuantity != null && l.ActualQuantity != l.SystemQuantity), lines);

    private static bool StorageConflict(Exception error) => error switch {
        DbUpdateConcurrencyException => true,
        PostgresException { SqlState: "40001" or "40P01" or "23505" } => true,
        _ when error.InnerException is not null => StorageConflict(error.InnerException),
        _ => false
    };
}
