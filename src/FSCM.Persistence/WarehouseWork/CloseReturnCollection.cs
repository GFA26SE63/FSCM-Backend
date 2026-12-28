using System.Text.Json;
using FSCM.Application.Features.Picking;
using FSCM.Domain.Authorization;
using FSCM.Domain.Entities;
using Microsoft.EntityFrameworkCore;

namespace FSCM.Persistence.WarehouseWork;

public sealed record CloseReturnCollectionRequest(int ExpectedVersion, string Decision, string Reason, string? Evidence = null);
public sealed record WarehouseReturnClosure(string Decision, string Reason, string? Evidence, DateTimeOffset ClosedAt);

public sealed partial class WarehouseWorkService
{
    /// <summary>Exchange or refund everything approved, although the warehouse received less.</summary>
    private const string SettleApprovedQuantity = "ApprovedQuantity";
    /// <summary>The retailer kept the rest, so only the received goods are exchanged or refunded.</summary>
    private const string SettleReceivedQuantity = "ReceivedQuantity";
    private const string CollectionClosed = "CollectionClosed";

    public Task<WarehouseReturnResult> CloseReturnCollectionAsync(Guid id, CloseReturnCollectionRequest request,
        Guid actor, string role, CancellationToken ct) => Atomic(async () =>
    {
        if (role != SystemRoles.Admin)
            throw PickingOperationException.Forbidden("Chỉ quản trị viên được chốt thu hồi.");
        var reason = request.Reason?.Trim();
        var evidence = string.IsNullOrWhiteSpace(request.Evidence) ? null : request.Evidence.Trim();
        if (request.Decision is not (SettleApprovedQuantity or SettleReceivedQuantity))
            throw PickingOperationException.Validation("Chọn cách xử lý phần hàng còn thiếu.");
        if (string.IsNullOrWhiteSpace(reason) || reason.Length > 350 || evidence?.Length > 500)
            throw PickingOperationException.Validation("Cần lý do chốt thu hồi (tối đa 350 ký tự, bằng chứng tối đa 500 ký tự).");
        var receipt = await FindReturnAsync(id, actor, role, ct);
        if (receipt.SourceKind == ClaimReturn && receipt.Status == "Posted")
        {
            // A repeated request whose first response was lost returns the saved result.
            var saved = await ReturnViewAsync(receipt, ct);
            if (saved.Closure is { } closure && closure.Decision == request.Decision && closure.Reason == reason && closure.Evidence == evidence)
                return saved;
        }
        if (receipt.SourceKind != ClaimReturn || receipt.Status != AwaitingSupplement)
            throw PickingOperationException.Conflict("Chỉ chốt thu hồi cho phiếu nhập trả đã ghi sổ và còn thiếu hàng.");
        if (receipt.Version != request.ExpectedVersion)
            throw PickingOperationException.Conflict("Phiếu nhập trả đã thay đổi. Hãy tải lại.");
        var claim = await db.ReceiptDiscrepancyRecords.SingleAsync(row => row.Id == receipt.SourceId, ct);
        if (claim.Status != "Approved" || claim.PhysicalHandlingCompleted)
            throw PickingOperationException.Conflict("Yêu cầu đã chốt xử lý hàng.");
        var replacement = claim.ResolutionType == "Replacement"
            ? await db.Set<ReplacementCase>().SingleAsync(row => row.ReceiptDiscrepancyId == claim.Id, ct) : null;
        var settleApproved = request.Decision == SettleApprovedQuantity;
        if (settleApproved && replacement is null && claim.ApprovedSettlementMethod == "None")
            throw PickingOperationException.Validation("Phần hàng này chưa tính tiền nên chỉ chốt theo số kho thực nhận.");
        if (settleApproved && evidence is null && (replacement is null || receipt.ReceivedQuantity == 0))
            throw PickingOperationException.Validation(replacement is null
                ? "Cần bằng chứng khách đã giao đủ hàng để tính tiền theo số được duyệt."
                : "Cần bằng chứng miễn thu hồi khi kho chưa nhận thùng nào mà vẫn đổi hàng.");

        var draft = await (from link in ReturnSupplements
            join row in ReturnReceipts on link.SupplementReceiptId equals row.Id
            where link.OriginalReceiptId == id && row.Status != "Posted"
            select new { Link = link, Receipt = row }).SingleOrDefaultAsync(ct);
        if (draft is not null)
        {
            if (CartonsReceived(ReadReturnCartons(draft.Receipt)) > 0)
                throw PickingOperationException.Conflict(
                    $"Phiếu bổ sung {draft.Receipt.Code} đang có thùng đã quét nhưng chưa ghi sổ. Hãy ghi sổ phiếu đó trước khi chốt.");
            // Nothing was scanned, so the empty draft goes away; its code stays in the audit log.
            ReturnSupplements.Remove(draft.Link);
            ReturnReceipts.Remove(draft.Receipt);
        }

        var now = clock.GetUtcNow();
        receipt.Status = "Posted";
        receipt.PostedAt = now;
        receipt.PostedByUserId = actor;
        receipt.CollectionRetryAt = null;
        receipt.Version++;
        claim.ZeroCollectionWaived = settleApproved;
        claim.Version++;
        if (replacement is not null && !settleApproved && receipt.ReceivedQuantity == 0)
        {
            // Nothing came back and nothing will be exchanged: the request ends here.
            claim.Status = "Resolved";
            claim.ResolvedAt = now;
            claim.Note = reason;
            claim.HandledQuantity = 0;
            claim.PhysicalHandlingCompleted = true;
            replacement.Status = "Cancelled";
            replacement.Version++;
            replacement.UpdatedAt = now;
            foreach (var document in await db.ReturnHandlingDocumentRecords.Where(row => row.ReceiptDiscrepancyId == claim.Id).ToArrayAsync(ct))
            {
                document.Status = "Completed";
                document.ActualQuantity = 0;
                document.CompletedAt = now;
                document.CompletedByUserId = actor;
                document.Note = reason;
                document.EvidenceReference = receipt.Code;
            }
        }
        db.AuditLogRecords.Add(new AuditLog
        {
            Id = Guid.NewGuid(), EntityName = nameof(WarehouseReturnReceipt), EntityId = id, UserAccountId = actor,
            Action = CollectionClosed, Reason = reason, CreatedAt = now,
            NewValues = JsonSerializer.Serialize(new { request.Decision, Reason = reason, Evidence = evidence, ClaimId = claim.Id,
                receipt.ExpectedQuantity, receipt.ReceivedQuantity, DiscardedSupplement = draft?.Receipt.Code })
        });
        await db.SaveChangesAsync(ct);
        return await ReturnViewAsync(receipt, ct);
    }, ct);

    private static WarehouseReturnClosure Closure(string values, DateTimeOffset closedAt)
    {
        using var json = JsonDocument.Parse(values);
        var root = json.RootElement;
        return new(root.GetProperty("Decision").GetString()!, root.GetProperty("Reason").GetString()!,
            root.GetProperty("Evidence").GetString(), closedAt);
    }
}
