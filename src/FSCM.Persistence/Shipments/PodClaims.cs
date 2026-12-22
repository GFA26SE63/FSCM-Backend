using System.Text.Json;
using FSCM.Application.Features.Complaints;
using FSCM.Application.Features.Shipments;
using FSCM.Application.Features.Storage;
using FSCM.Domain.Entities;
using FSCM.Persistence.DbContexts;
using Microsoft.EntityFrameworkCore;

namespace FSCM.Persistence.Shipments;

public sealed partial class ShipmentStore
{
    public Task<bool> UsesReceiptInvoiceAsync(Guid orderId, CancellationToken ct) =>
        dbContext.SalesOrderRecords.AnyAsync(o => o.Id == orderId && o.ParentSalesOrderId != null &&
            dbContext.Set<DeliveryBillingAgreement>().Any(a => a.SalesOrderId == o.ParentSalesOrderId), ct);

    public async Task AddPodClaimsAsync(ShipmentView view, ReceiptConfirmation receipt,
        IReadOnlyCollection<ConfirmShipmentReceiptLineData> lines, IReadOnlyCollection<ShipmentLabelView> labels,
        PodInspectionData inspection, IReadOnlyCollection<StoredImage> photos, Guid actor, DateTimeOffset now, CancellationToken ct)
    {
        if (dbContext.Database.CurrentTransaction is null)
            throw new InvalidOperationException("POD cases require the receipt transaction.");
        var damaged = inspection.DamagedQrCodes.Select(c => c.Trim().ToUpperInvariant()).ToHashSet(StringComparer.Ordinal);
        foreach (var line in lines)
        {
            var expected = view.Lines.Where(l => l.OrderLineId == line.OrderLineId && l.BatchId == line.BatchId).Sum(l => l.Quantity);
            var batchLabels = labels.Where(l => l.BatchId == line.BatchId).ToArray();
            foreach (var issue in new[] { (Type: "Shortage", Quantity: expected - line.ReceivedQuantity), (Type: "Damaged", Quantity: line.DamagedQuantity) })
            {
                if (issue.Quantity <= 0) continue;
                var selected = issue.Type == "Damaged"
                    ? batchLabels.Where(l => damaged.Contains(l.Label.QrCode.Trim().ToUpperInvariant())).ToArray() : [];
                var claim = new ReceiptDiscrepancy {
                    Id = Guid.NewGuid(), Code = await BusinessDocumentNumbers.NextCodeAsync(dbContext, "KN", now, ct),
                    SalesOrderId = view.Order.Id, ReceiptConfirmationId = receipt.Id, ReportedByRetailerUserId = actor,
                    Status = "Submitted", RequestType = "Complaint", SettlementMethod = "None", RequestedQuantity = issue.Quantity,
                    RequiresCollection = issue.Type == "Damaged", Note = inspection.Reason.Trim(), ReportedAt = now,
                };
                dbContext.ReceiptDiscrepancyRecords.Add(claim);
                dbContext.ReceiptDiscrepancyItemRecords.Add(new() {
                    Id = Guid.NewGuid(), ReceiptDiscrepancyId = claim.Id, ShipmentId = view.Shipment.Id, BatchId = line.BatchId,
                    BatchQrLabelId = selected.FirstOrDefault()?.Label.Id ?? batchLabels.First().Label.Id,
                    IssueType = issue.Type, ExpectedQuantity = issue.Quantity, ActualReceivedQuantity = 0,
                    FinalUnitPrice = 0, AdjustmentAmount = 0, CartonCodes = selected.Select(l => l.Label.QrCode).ToArray(),
                    Note = inspection.Reason.Trim(),
                });
                dbContext.AuditLogRecords.Add(new() {
                    Id = Guid.NewGuid(), EntityName = nameof(ReceiptDiscrepancy), EntityId = claim.Id,
                    Action = PodClaimOrigin.AuditAction, UserAccountId = actor, CreatedAt = now,
                    NewValues = JsonSerializer.Serialize(new PodClaimOrigin(view.Order.ParentSalesOrderId!.Value,
                        view.Shipment.Id, receipt.Id, issue.Type == "Damaged" ? inspection.GoodsCustody : null)),
                    Reason = "Phát sinh tại POD; phần hàng chưa được chấp nhận, chưa tính tiền.",
                });
                foreach (var photo in photos)
                    dbContext.ComplaintEvidenceRecords.Add(new() {
                        Id = Guid.NewGuid(), ReceiptDiscrepancyId = claim.Id, UploadedByUserId = actor,
                        BlobKey = photo.BlobKey, FileName = photo.FileName, ContentType = photo.ContentType, UploadedAt = now,
                    });
            }
        }
    }
}
