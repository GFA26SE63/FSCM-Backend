using System.Text.Json;
using FSCM.Application.Features.Deliveries;
using FSCM.Application.Features.Orders;
using FSCM.Application.Features.QrLabels;
using FSCM.Application.Features.Shipments;
using FSCM.Domain.Authorization;
using FSCM.Domain.Entities;
using Microsoft.EntityFrameworkCore;

namespace FSCM.Persistence.WarehouseWork;

public sealed record CorrectReceiptDamage(Guid BatchId, decimal Quantity);
public sealed record CorrectShipmentReceiptRequest(int ExpectedVersion, string Reason, string Evidence,
    string[] ReceivedQrCodes, CorrectReceiptDamage[] Damage);

public sealed partial class WarehouseWorkService
{
    public Task<ShipmentResult> CorrectShipmentReceiptAsync(Guid id, CorrectShipmentReceiptRequest request, Guid actor,
        string role, IShipmentStore shipmentStore, CancellationToken ct) => Atomic(async () =>
    {
        if (role != SystemRoles.Admin)
            throw ShipmentOperationException.Forbidden("Chỉ quản trị viên được điều chỉnh biên nhận.");
        var view = await shipmentStore.FindByIdAsync(id, true, ct)
            ?? throw ShipmentOperationException.NotFound("Không tìm thấy phiếu giao.");
        var shipment = view.Shipment;
        await Access(shipment.WarehouseId, actor, role, ct);
        var receipt = view.Receipt?.Receipt;
        if (view.Order.ParentSalesOrderId != null &&
            (await db.Set<DeliveryInvoice>().AnyAsync(i => i.ExecutionOrderId == view.Order.Id, ct) ||
                await (from p in db.PaymentRecords join audit in db.AuditLogRecords on p.Id equals audit.EntityId
                    where p.SalesOrderId == view.Order.Id && audit.EntityName == nameof(Payment) && audit.Action == "DeliverySettled"
                    select p.Id).AnyAsync(ct)))
            throw ShipmentOperationException.Conflict("DO đã đối soát. Hãy lập yêu cầu điều chỉnh thay vì sửa biên nhận.");
        if (shipment.Version != request.ExpectedVersion || receipt is null ||
            shipment.Status is not (ShipmentStatuses.Received or ShipmentStatuses.Exception) ||
            shipment.ReplacementCaseId != null || shipment.RetryOfShipmentId != null ||
            view.Order.Status == OrderStatuses.Completed ||
            await db.ReceiptDiscrepancyRecords.AnyAsync(row => row.ReceiptConfirmationId == receipt.Id, ct) ||
            await ReturnReceipts.AnyAsync(row => row.ShipmentId == id, ct))
            throw ShipmentOperationException.Conflict("Biên nhận đã đổi, đã phát sinh hồ sơ liên quan hoặc đơn đã hoàn tất. Cần đối soát trước khi điều chỉnh.");
        var reason = request.Reason?.Trim();
        var evidence = request.Evidence?.Trim();
        if (string.IsNullOrWhiteSpace(reason) || reason.Length > 500 || string.IsNullOrWhiteSpace(evidence) ||
            evidence.Length > 500 || request.ReceivedQrCodes is null || request.Damage is null)
            throw ShipmentOperationException.Validation("Cần nhập lý do, bằng chứng, danh sách tem nhận và thông tin hư hỏng.");

        var codes = request.ReceivedQrCodes.Select(code => code?.Trim().ToUpperInvariant() ?? "").ToHashSet();
        if (shipment.DeliveryOutcomeJson is { } outcome)
        {
            using var log = JsonDocument.Parse(outcome);
            var earlier = log.RootElement.GetProperty("Attempts").EnumerateArray()
                .SelectMany(attempt => attempt.GetProperty("Cartons").EnumerateArray())
                .Where(carton => carton.GetProperty("Disposition").GetString() == "Accepted");
            if (earlier.Any(carton => !codes.Contains(carton.GetProperty("QrCode").GetString()!)))
                throw ShipmentOperationException.Conflict("Không thể bỏ tem đã bàn giao ở lượt giao trước khi sửa biên nhận cuối.");
        }
        var labels = (await shipmentStore.ListLabelsAsync(id, true, ct)).Select(row => row.Label).ToArray();
        var lines = await db.ReceiptConfirmationItemRecords.Where(row => row.ReceiptConfirmationId == receipt.Id).ToArrayAsync(ct);
        var links = await db.ReceiptConfirmationQrLabelRecords.Where(row => row.ReceiptConfirmationId == receipt.Id).ToArrayAsync(ct);
        var linked = links.Select(row => row.BatchQrLabelId).ToHashSet();
        var received = labels.Where(label => codes.Contains(label.QrCode.ToUpperInvariant())).ToArray();
        if (labels.Length == 0 || lines.Length == 0 || received.Length != codes.Count || codes.Count != request.ReceivedQrCodes.Length ||
            lines.Select(row => row.BatchId).Distinct().Count() != lines.Length ||
            request.Damage.Select(row => row.BatchId).Distinct().Count() != request.Damage.Length ||
            labels.Any(label => label.CurrentWarehouseId != shipment.WarehouseId ||
                label.Status != (linked.Contains(label.Id) ? QrLabelStatuses.Delivered : QrLabelStatuses.Missing)) ||
            !linked.IsSubsetOf(labels.Select(label => label.Id)))
            throw ShipmentOperationException.Conflict("Tem không khớp phiếu giao hoặc đã chuyển trạng thái sau biên nhận.");
        var receivedByBatch = received.ToLookup(label => label.BatchId);
        var shippedByBatch = labels.ToLookup(label => label.BatchId);
        var damage = request.Damage.ToDictionary(row => row.BatchId, row => row.Quantity);
        if (damage.Keys.Any(batch => !lines.Any(line => line.BatchId == batch)) ||
            lines.Any(line => shippedByBatch[line.BatchId].Sum(label => label.Quantity) != line.ExpectedQuantity ||
                damage.GetValueOrDefault(line.BatchId) < 0 || damage.GetValueOrDefault(line.BatchId) > receivedByBatch[line.BatchId].Sum(label => label.Quantity)))
            throw ShipmentOperationException.Validation("Số hỏng phải nằm trong số thực nhận của từng lô.");

        var now = clock.GetUtcNow();
        var old = JsonSerializer.Serialize(new { receipt.Status, shipment.ReceivedQuantity,
            Lines = lines.Select(row => new { row.BatchId, row.ReceivedQuantity, row.DamagedQuantity, row.MissingQuantity }),
            QrCodes = labels.Where(label => linked.Contains(label.Id)).Select(label => label.QrCode) });
        foreach (var line in lines)
        {
            var batchLabels = receivedByBatch[line.BatchId];
            line.ReceivedQuantity = batchLabels.Sum(label => label.Quantity);
            line.DamagedQuantity = damage.GetValueOrDefault(line.BatchId);
            line.MissingQuantity = line.ExpectedQuantity - line.ReceivedQuantity;
            line.BatchQrLabelId = (batchLabels.FirstOrDefault() ?? shippedByBatch[line.BatchId].First()).Id;
        }
        var confirmed = received.Select(label => label.Id).ToHashSet();
        db.ReceiptConfirmationQrLabelRecords.RemoveRange(links.Where(row => !confirmed.Contains(row.BatchQrLabelId)));
        foreach (var label in labels.Where(label => confirmed.Contains(label.Id) != linked.Contains(label.Id)))
        {
            var accepted = confirmed.Contains(label.Id);
            if (accepted)
                shipmentStore.AddReceiptQrLabel(new ReceiptConfirmationQrLabel
                {
                    Id = Guid.NewGuid(), ReceiptConfirmationId = receipt.Id, BatchQrLabelId = label.Id, ScannedAt = now
                });
            var before = label.Status;
            label.Status = accepted ? QrLabelStatuses.Delivered : QrLabelStatuses.Missing;
            label.Version++;
            label.UpdatedAt = now;
            shipmentStore.AddLabelEvent(new QrLabelEvent
            {
                Id = Guid.NewGuid(), BatchQrLabelId = label.Id, WarehouseId = shipment.WarehouseId, PerformedByUserId = actor,
                OperationKey = $"receipt-correction:{id:N}:{shipment.Version}:{label.Id:N}",
                EventType = accepted ? QrLabelEventTypes.RetailerReceived : QrLabelEventTypes.Missing,
                FromStatus = before, ToStatus = label.Status, Quantity = label.Quantity, ReferenceCode = view.Order.OrderCode,
                Note = reason, OccurredAt = now
            });
        }
        var exception = lines.Any(row => row.MissingQuantity > 0 || row.DamagedQuantity > 0);
        receipt.Status = exception ? ReceiptConfirmationStatuses.Exception : ReceiptConfirmationStatuses.Confirmed;
        shipment.Status = exception ? ShipmentStatuses.Exception : ShipmentStatuses.Received;
        shipment.ExceptionReason = exception ? "Biên nhận điều chỉnh có chênh lệch." : null;
        shipment.ReceivedQuantity = lines.Sum(line => line.ReceivedQuantity);
        shipment.Version++;
        shipment.UpdatedAt = now;
        db.AuditLogRecords.Add(new AuditLog
        {
            Id = Guid.NewGuid(), UserAccountId = actor, EntityName = nameof(ReceiptConfirmation), EntityId = receipt.Id,
            Action = "ReceiptCorrected", Reason = reason, CreatedAt = now, OldValues = old,
            NewValues = JsonSerializer.Serialize(new { Evidence = evidence, QrCodes = codes, Damage = damage, receipt.Status, shipment.ReceivedQuantity })
        });
        await db.SaveChangesAsync(ct);
        return await shipments.GetAsync(id, actor, role, ct);
    }, ct);
}
