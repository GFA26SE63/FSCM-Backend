using System.Text.Json;
using FSCM.Application.Features.Picking;
using FSCM.Domain.Authorization;
using FSCM.Domain.Entities;
using Microsoft.EntityFrameworkCore;

namespace FSCM.Persistence.WarehouseWork;

public sealed record ZeroCollectionRequest(int ExpectedVersion, string Decision, string Reason,
    string? Evidence, DateTimeOffset? RetryAt);

public sealed partial class WarehouseWorkService
{
    public Task<WarehouseReturnResult> ResolveZeroCollectionAsync(Guid id, ZeroCollectionRequest request,
        Guid actor, string role, CancellationToken ct) => Atomic(async () =>
    {
        if (role != SystemRoles.Admin && (role != SystemRoles.Operator || request.Decision != "Retry"))
            throw PickingOperationException.Forbidden("Chỉ quản trị viên được chốt hồ sơ hoặc miễn thu hồi.");
        var receipt = await FindReturnAsync(id, actor, role, ct);
        if (receipt.SourceKind != ClaimReturn || receipt.Status != "Posted" || receipt.ReceivedQuantity != 0 ||
            receipt.Version != request.ExpectedVersion)
            throw PickingOperationException.Conflict("Cần phiếu thu hồi đã ghi sổ 0 thùng và phiên bản hiện tại.");
        var claim = await db.ReceiptDiscrepancyRecords.SingleAsync(row => row.Id == receipt.SourceId, ct);
        var replacement = await db.Set<ReplacementCase>().SingleOrDefaultAsync(row => row.ReceiptDiscrepancyId == claim.Id, ct);
        if (claim.Status != "Approved" || claim.ResolutionType != "Replacement" || claim.ZeroCollectionWaived ||
            replacement?.Status != "Approved" || await db.ShipmentRecords.AnyAsync(row => row.ReplacementCaseId == replacement.Id, ct))
            throw PickingOperationException.Conflict("Hồ sơ đã chốt hoặc đã có chuyến đổi hàng.");
        var reason = request.Reason?.Trim();
        var evidence = request.Evidence?.Trim();
        var now = clock.GetUtcNow();
        if (request.Decision is not ("Retry" or "Close" or "Waive") ||
            string.IsNullOrWhiteSpace(reason) || reason.Length > 350 || evidence?.Length > 500 ||
            (request.Decision == "Waive" && string.IsNullOrWhiteSpace(evidence)) ||
            (request.Decision == "Retry" && (!request.RetryAt.HasValue || request.RetryAt <= now)))
            throw PickingOperationException.Validation("Cần lý do, lịch lấy lại trong tương lai hoặc bằng chứng miễn thu hồi tương ứng.");
        var docs = await db.ReturnHandlingDocumentRecords.Where(row => row.ReceiptDiscrepancyId == claim.Id).ToArrayAsync(ct);
        var retry = request.Decision == "Retry";
        db.AuditLogRecords.Add(new AuditLog
        {
            Id = Guid.NewGuid(), EntityName = nameof(ReceiptDiscrepancy), EntityId = claim.Id,
            UserAccountId = actor, Action = $"ZeroCollection{request.Decision}", Reason = reason,
            CreatedAt = now, NewValues = JsonSerializer.Serialize(new { ReceiptId = id, receipt.PostedAt, receipt.ReceivedQuantity,
                Cartons = ReadReturnCartons(receipt), Evidence = evidence, request.RetryAt })
        });
        foreach (var doc in docs)
        {
            doc.Status = retry ? "Pending" : "Completed";
            doc.ActualQuantity = retry ? null : 0;
            doc.CompletedAt = retry ? null : receipt.PostedAt;
            doc.CompletedByUserId = retry ? null : receipt.PostedByUserId;
            doc.Note = retry ? null : reason;
            doc.EvidenceReference = retry ? null : receipt.Code;
        }
        if (retry)
        {
            receipt.Status = "Open";
            receipt.CollectionRetryAt = request.RetryAt?.ToUniversalTime();
            receipt.PostedAt = null;
            receipt.PostedByUserId = null;
            receipt.CartonsJson = JsonSerializer.Serialize(ReadReturnCartons(receipt)
                .Select(row => row with { Disposition = null, Note = null, Location = null }));
            claim.WarehouseReceiptRequired = true;
        }
        else if (request.Decision == "Close")
        {
            claim.Status = "Resolved";
            claim.ResolvedAt = now;
            claim.Note = reason;
            replacement.Status = "Cancelled";
        }
        else
        {
            claim.ZeroCollectionWaived = true;
        }
        claim.HandledQuantity = retry ? null : 0;
        claim.PhysicalHandlingCompleted = !retry;
        claim.Version++;
        replacement.Version++;
        replacement.UpdatedAt = now;
        receipt.Version++;
        await db.SaveChangesAsync(ct);
        return ReturnResult(receipt);
    }, ct);
}
