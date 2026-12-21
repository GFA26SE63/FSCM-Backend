namespace FSCM.Application.Features.Shipments;

public sealed partial class ShipmentService
{
    public async Task<ReceiptInspectionOptions> ReceiptOptionsAsync(Guid id, Guid actor, string role, CancellationToken ct)
    {
        var view = await store.FindByIdAsync(id, false, ct)
            ?? throw ShipmentOperationException.NotFound("Không tìm thấy chuyến giao.");
        if (!await store.CanViewOrderAsync(view.Order.Id, actor, role, ct))
            throw ShipmentOperationException.Forbidden("Bạn không có quyền kiểm hàng của chuyến này.");
        var usesInvoice = await store.UsesReceiptInvoiceAsync(view.Order.Id, ct);
        // Preserve the separate retry / replacement outcome workflow.
        if (view.Shipment.ReplacementCaseId.HasValue || view.Shipment.RetryOfShipmentId.HasValue ||
            !string.IsNullOrEmpty(view.Shipment.DeliveryOutcomeJson)) usesInvoice = false;
        var labels = await store.ListLabelsAsync(id, false, ct);
        var byBatch = view.Lines.GroupBy(l => l.BatchId).ToDictionary(g => g.Key, g => g.Select(l => (l.OrderLineId, l.Sku)).Distinct().ToArray());
        if (labels.Any(l => !byBatch.TryGetValue(l.BatchId, out var lines) || lines.Length != 1))
            throw ShipmentOperationException.Conflict("Chưa đối chiếu được thùng với sản phẩm của chuyến giao.");
        return new(usesInvoice, labels.OrderBy(l => l.Label.QrCode, StringComparer.Ordinal).Select(l =>
            new ReceiptCartonOption(l.Label.QrCode, byBatch[l.BatchId][0].OrderLineId, l.BatchId, byBatch[l.BatchId][0].Sku, l.Label.Quantity)).ToArray());
    }
}
