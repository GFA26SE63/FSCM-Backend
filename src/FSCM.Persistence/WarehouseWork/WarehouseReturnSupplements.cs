using System.Text.Json;
using FSCM.Application.Features.Picking;
using FSCM.Application.Features.QrLabels;
using FSCM.Domain.Entities;
using FSCM.Persistence.DbContexts;
using Microsoft.EntityFrameworkCore;

namespace FSCM.Persistence.WarehouseWork;

public sealed record OpenReturnSupplementRequest(int ExpectedVersion);
/// <summary>The receipt a supplement belongs to, and which later collection it is.</summary>
public sealed record WarehouseReturnOrigin(Guid ReceiptId, string Code, Guid ClaimId, int Number);
public sealed record WarehouseReturnSupplementSummary(Guid ReceiptId, string Code, int Number, string Status,
    decimal ReceivedQuantity, string? DiscrepancyReason, DateTimeOffset CreatedAt, DateTimeOffset? PostedAt);

public sealed partial class WarehouseWorkService
{
    private const string ClaimSupplement = "ClaimSupplement";
    /// <summary>Received goods are in stock, but the request stays open until the rest arrives or collection is closed.</summary>
    private const string AwaitingSupplement = "AwaitingSupplement";
    private DbSet<WarehouseReturnSupplement> ReturnSupplements => db.Set<WarehouseReturnSupplement>();

    public Task<WarehouseReturnResult> OpenReturnSupplementAsync(Guid id, OpenReturnSupplementRequest request, Guid actor,
        string role, CancellationToken ct) => Atomic(async () =>
    {
        var original = await FindReturnAsync(id, actor, role, ct);
        var open = await (from entry in ReturnSupplements
            join receipt in ReturnReceipts on entry.SupplementReceiptId equals receipt.Id
            where entry.OriginalReceiptId == id && receipt.Status == "Open"
            select receipt).SingleOrDefaultAsync(ct);
        if (open is not null) return await ReturnViewAsync(open, ct);
        if (original.SourceKind != ClaimReturn || original.Status != AwaitingSupplement)
            throw PickingOperationException.Conflict("Chỉ nhận bổ sung cho phiếu nhập trả đã ghi sổ và còn thiếu hàng.");
        if (original.Version != request.ExpectedVersion)
            throw PickingOperationException.Conflict("Phiếu nhập trả đã thay đổi. Hãy tải lại.");
        if (!await db.ReceiptDiscrepancyRecords.AnyAsync(claim => claim.Id == original.SourceId &&
                claim.Status == "Approved" && !claim.PhysicalHandlingCompleted, ct))
            throw PickingOperationException.Conflict("Yêu cầu đã chốt xử lý hàng, không nhận bổ sung được nữa.");
        var remaining = ReadReturnCartons(original).Where(row => !row.Posted).ToArray();
        var labelIds = remaining.Select(row => row.LabelId).ToArray();
        // Another request may have already brought some of these cartons back.
        var delivered = await db.BatchQrLabelRecords.Where(row => labelIds.Contains(row.Id) &&
            row.Status == QrLabelStatuses.Delivered && row.CurrentWarehouseId == original.WarehouseId).Select(row => row.Id).ToArrayAsync(ct);
        var cartons = remaining.Where(row => delivered.Contains(row.LabelId)).Select(Uninspected).ToArray();
        if (cartons.Length == 0)
            throw PickingOperationException.Conflict("Không còn tem hàng nào của phiếu này đủ điều kiện nhận bổ sung.");
        var now = clock.GetUtcNow();
        var link = new WarehouseReturnSupplement
        {
            Id = Guid.NewGuid(), OriginalReceiptId = id, SupplementReceiptId = Guid.NewGuid(), CreatedAt = now,
            Number = await ReturnSupplements.CountAsync(row => row.OriginalReceiptId == id, ct) + 1
        };
        var supplement = new WarehouseReturnReceipt
        {
            Id = link.SupplementReceiptId, SourceKind = ClaimSupplement, SourceId = link.Id, ShipmentId = original.ShipmentId,
            WarehouseId = original.WarehouseId, Code = await BusinessDocumentNumbers.NextCodeAsync(db, "PNK-TRA", now, ct),
            ExpectedQuantity = original.ExpectedQuantity - original.ReceivedQuantity,
            CartonsJson = JsonSerializer.Serialize(cartons), CreatedAt = now, CreatedByUserId = actor
        };
        ReturnReceipts.Add(supplement);
        ReturnSupplements.Add(link);
        // Two people opening a supplement at once must not create two open documents.
        original.Version++;
        db.AuditLogRecords.Add(new AuditLog
        {
            Id = Guid.NewGuid(), EntityName = nameof(WarehouseReturnReceipt), EntityId = id, UserAccountId = actor,
            Action = "SupplementOpened", CreatedAt = now,
            NewValues = JsonSerializer.Serialize(new { SupplementId = supplement.Id, supplement.Code, link.Number, supplement.ExpectedQuantity })
        });
        await db.SaveChangesAsync(ct);
        return await ReturnViewAsync(supplement, ct);
    }, ct);

    /// <summary>Moves a posted supplement into the running total of its original receipt, in the caller's transaction.</summary>
    private async Task ApplySupplementAsync(WarehouseReturnReceipt supplement, IReadOnlyCollection<WarehouseReturnCarton> cartons,
        Guid actor, DateTimeOffset now, CancellationToken ct)
    {
        var original = await (from link in ReturnSupplements
            join receipt in ReturnReceipts on link.OriginalReceiptId equals receipt.Id
            where link.SupplementReceiptId == supplement.Id
            select receipt).SingleAsync(ct);
        var total = original.ReceivedQuantity + supplement.ReceivedQuantity;
        if (original.Status != AwaitingSupplement || total > original.ExpectedQuantity)
            throw PickingOperationException.Conflict("Phiếu nhập trả gốc đã thay đổi. Hãy tải lại.");
        original.ReceivedQuantity = total;
        // The original keeps its own posted cartons plus whatever is still at the retailer.
        original.CartonsJson = JsonSerializer.Serialize(ReadReturnCartons(original).Where(row => row.Posted)
            .Concat(cartons.Where(row => !row.Posted).Select(Uninspected)));
        if (total == original.ExpectedQuantity)
        {
            original.Status = "Posted";
            original.PostedAt = now;
            original.PostedByUserId = actor;
        }
        original.Version++;
        db.AuditLogRecords.Add(new AuditLog
        {
            Id = Guid.NewGuid(), EntityName = nameof(WarehouseReturnReceipt), EntityId = original.Id, UserAccountId = actor,
            Action = "SupplementPosted", CreatedAt = now,
            NewValues = JsonSerializer.Serialize(new { SupplementId = supplement.Id, supplement.Code,
                Received = supplement.ReceivedQuantity, TotalReceived = total, original.Status })
        });
    }

    private static bool IsClaimReturn(WarehouseReturnReceipt receipt) => receipt.SourceKind is ClaimReturn or ClaimSupplement;

    private async Task<Guid> ReturnClaimIdAsync(WarehouseReturnReceipt receipt, CancellationToken ct) =>
        receipt.SourceKind == ClaimReturn ? receipt.SourceId : await (from link in ReturnSupplements
            join original in ReturnReceipts on link.OriginalReceiptId equals original.Id
            where link.SupplementReceiptId == receipt.Id
            select original.SourceId).SingleAsync(ct);

    private static WarehouseReturnCarton Uninspected(WarehouseReturnCarton row) => row with
    { Disposition = null, Note = null, Location = null, InspectedQuantity = null, QuarantineQuantity = null };

    private async Task<WarehouseReturnResult> ReturnViewAsync(WarehouseReturnReceipt receipt, CancellationToken ct) =>
        (await ReturnViewsAsync([receipt], ct))[0];

    private async Task<WarehouseReturnResult[]> ReturnViewsAsync(WarehouseReturnReceipt[] receipts, CancellationToken ct)
    {
        var ids = receipts.Where(IsClaimReturn).Select(row => row.Id).ToArray();
        if (ids.Length == 0) return receipts.Select(ReturnResult).ToArray();
        var links = await (from link in ReturnSupplements.AsNoTracking()
            join original in ReturnReceipts.AsNoTracking() on link.OriginalReceiptId equals original.Id
            join supplement in ReturnReceipts.AsNoTracking() on link.SupplementReceiptId equals supplement.Id
            where ids.Contains(link.OriginalReceiptId) || ids.Contains(link.SupplementReceiptId)
            orderby link.Number
            select new
            {
                link.OriginalReceiptId, link.SupplementReceiptId, link.Number, OriginalCode = original.Code, ClaimId = original.SourceId,
                supplement.Code, supplement.Status, supplement.ReceivedQuantity, supplement.CreatedAt, supplement.PostedAt
            }).ToArrayAsync(ct);
        var reasonIds = receipts.Where(row => row.SourceKind == ClaimReturn &&
                (row.Status == AwaitingSupplement || row.Status == "Posted" && row.ReceivedQuantity < row.ExpectedQuantity)).Select(row => row.Id)
            .Concat(links.SelectMany(row => new[] { row.OriginalReceiptId, row.SupplementReceiptId })).Distinct().ToArray();
        var audits = reasonIds.Length == 0 ? [] : await db.AuditLogRecords.AsNoTracking()
                .Where(row => row.EntityName == nameof(WarehouseReturnReceipt) && reasonIds.Contains(row.EntityId) &&
                    (row.Action == "Posted" || row.Action == "PartiallyPosted" || row.Action == CollectionClosed))
                .OrderBy(row => row.CreatedAt).Select(row => new { row.EntityId, row.Action, row.CreatedAt, row.NewValues }).ToArrayAsync(ct);
        var closures = audits.Where(row => row.Action == CollectionClosed).ToDictionary(row => row.EntityId, row => Closure(row.NewValues!, row.CreatedAt));
        var postings = audits.Where(row => row.Action != CollectionClosed)
            .GroupBy(row => row.EntityId).ToDictionary(group => group.Key,
                group => (At: (DateTimeOffset?)group.First().CreatedAt, Reason: DiscrepancyReason(group.Last().NewValues)));
        var origins = links.ToDictionary(row => row.SupplementReceiptId);
        var supplements = links.ToLookup(row => row.OriginalReceiptId);
        return receipts.Select(row => ReturnResult(row) with
        {
            DiscrepancyReason = postings.GetValueOrDefault(row.Id).Reason,
            FirstPostedAt = postings.GetValueOrDefault(row.Id).At,
            Closure = closures.GetValueOrDefault(row.Id),
            Original = origins.TryGetValue(row.Id, out var origin)
                ? new(origin.OriginalReceiptId, origin.OriginalCode, origin.ClaimId, origin.Number) : null,
            Supplements = supplements[row.Id].Select(link => new WarehouseReturnSupplementSummary(link.SupplementReceiptId, link.Code,
                link.Number, link.Status, link.ReceivedQuantity, postings.GetValueOrDefault(link.SupplementReceiptId).Reason,
                link.CreatedAt, link.PostedAt)).ToArray()
        }).ToArray();
    }

    private static string? DiscrepancyReason(string? values)
    {
        if (values is null) return null;
        using var json = JsonDocument.Parse(values);
        return json.RootElement.TryGetProperty("DiscrepancyReason", out var reason) ? reason.GetString() : null;
    }
}
