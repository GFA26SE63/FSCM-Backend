using System.Text.Json;
using FSCM.Application.Features.Picking;
using FSCM.Application.Features.Storage;
using FSCM.Domain.Authorization;
using FSCM.Domain.Entities;
using Microsoft.EntityFrameworkCore;

namespace FSCM.Persistence.WarehouseWork;

public sealed record WarehouseCollectionPhotoResult(string? Url);

public sealed partial class WarehouseWorkService
{
    private const string CollectionAuditAction = "Collected";
    private const string CollectionPhotoUpdatedAction = "CollectionPhotoUpdated";

    public async Task<WarehouseReturnResult> CollectReturnWithPhotoAsync(Guid id, int expectedVersion, Guid actor,
        string role, ImageUpload photo, ImageUploadService images, CancellationToken ct, bool replacePhoto = false)
    {
        if (role is not (SystemRoles.Admin or SystemRoles.Operator))
            throw PickingOperationException.Forbidden("Cần quyền điều phối để xác nhận lấy hàng.");

        var auditId = Guid.NewGuid();
        StoredImage? stored = null;
        try
        {
            var (result, recorded) = await Atomic(async () =>
            {
                var receipt = await FindReturnAsync(id, actor, role, ct);
                if (receipt.SourceKind != ClaimReturn)
                    throw PickingOperationException.Conflict("Chỉ xác nhận lấy hàng từ yêu cầu trả hoặc thu hồi.");
                if (receipt.Status == "Collected" && !replacePhoto) return (ReturnResult(receipt), false);
                if (receipt.Status != (replacePhoto ? "Collected" : "Open") || receipt.Version != expectedVersion)
                    throw PickingOperationException.Conflict("Phiếu đã thay đổi hoặc đã ghi sổ. Hãy tải lại.");
                if (!await db.ReceiptDiscrepancyRecords.AnyAsync(claim => claim.Id == receipt.SourceId && claim.Status == "Approved", ct))
                    throw PickingOperationException.Conflict("Yêu cầu trả hoặc thu hồi cần được duyệt trước khi xác nhận lấy hàng.");

                // The execution strategy can retry a transaction without uploading the same photo twice.
                stored ??= await images.ValidateAndUploadAsync(ImageCategory.ClaimEvidence, photo, ct);
                receipt.Status = "Collected";
                receipt.Version++;
                db.Add(new AuditLog
                {
                    Id = auditId, EntityName = nameof(WarehouseReturnReceipt), EntityId = id, UserAccountId = actor,
                    Action = replacePhoto ? CollectionPhotoUpdatedAction : CollectionAuditAction, CreatedAt = clock.GetUtcNow(),
                    NewValues = JsonSerializer.Serialize(new { PhotoBlobKey = stored.BlobKey, ReceiptVersion = receipt.Version })
                });
                await db.SaveChangesAsync(ct);
                return (ReturnResult(receipt), true);
            }, ct);
            if (!recorded && stored is not null)
                await DeleteUnrecordedCollectionPhotoAsync(auditId, stored.BlobKey, images);
            return result;
        }
        catch
        {
            if (stored is not null)
                await DeleteUnrecordedCollectionPhotoAsync(auditId, stored.BlobKey, images);
            throw;
        }
    }

    public async Task<string?> GetReturnCollectionPhotoAsync(Guid id, Guid actor, string role, CancellationToken ct)
    {
        var receipt = await FindReturnAsync(id, actor, role, ct);
        if (receipt.SourceKind != ClaimReturn) return null;

        var metadata = await db.AuditLogRecords.AsNoTracking()
            .Where(audit => audit.EntityName == nameof(WarehouseReturnReceipt) &&
                audit.EntityId == id && (audit.Action == CollectionAuditAction || audit.Action == CollectionPhotoUpdatedAction))
            .OrderByDescending(audit => audit.CreatedAt).ThenByDescending(audit => audit.Id)
            .Select(audit => audit.NewValues).FirstOrDefaultAsync(ct);
        if (metadata is null) return null;
        using var json = JsonDocument.Parse(metadata);
        return json.RootElement.TryGetProperty("PhotoBlobKey", out var key) ? key.GetString() : null;
    }

    private async Task DeleteUnrecordedCollectionPhotoAsync(Guid auditId, string blobKey, ImageUploadService images)
    {
        using var cleanup = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        try
        {
            // Leave the blob intact if the transaction committed before a lost response or cancellation.
            if (!await db.AuditLogRecords.AsNoTracking().AnyAsync(audit => audit.Id == auditId, cleanup.Token))
                await images.DeleteAsync(ImageCategory.ClaimEvidence, blobKey, cleanup.Token);
        }
        catch (Exception)
        {
            // Preserve the photo when commit state is unknown and preserve the original operation result.
        }
    }
}
