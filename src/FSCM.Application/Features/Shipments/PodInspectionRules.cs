namespace FSCM.Application.Features.Shipments;

/// <summary>Quantity and custody checks shared by all POD clients, before creating a receipt.</summary>
public static class PodInspectionRules
{
    public static void Validate(PodInspectionData inspection, IReadOnlyCollection<ConfirmShipmentReceiptLineData> lines,
        IReadOnlyCollection<ShipmentLabelView> labels, ISet<string> scanned, bool hasException, int photoCount)
    {
        if (inspection.Reason.Length > 1000 || hasException && string.IsNullOrWhiteSpace(inspection.Reason))
            throw ShipmentOperationException.Validation("Báo thiếu hoặc hỏng cần lý do, tối đa 1000 ký tự.");
        var codes = inspection.DamagedQrCodes.Select(c => c.Trim().ToUpperInvariant()).ToArray();
        var selected = codes.ToHashSet(StringComparer.Ordinal);
        if (selected.Count != codes.Length || selected.Any(c => !scanned.Contains(c)))
            throw ShipmentOperationException.Validation("CID hỏng không được trùng và phải thuộc các thùng đã kiểm trong chuyến này.");
        var damaged = labels.Where(l => selected.Contains(l.Label.QrCode.Trim().ToUpperInvariant())).ToArray();
        if (damaged.Length != selected.Count || damaged.Any(l => l.Label.Quantity != 1) ||
            lines.GroupBy(l => l.BatchId).Any(g => g.Sum(l => l.DamagedQuantity) != damaged.Where(l => l.BatchId == g.Key).Sum(l => l.Label.Quantity)))
            throw ShipmentOperationException.Validation("Số thùng hỏng phải khớp CID của từng lô, mỗi CID tương ứng một thùng.");
        if (damaged.Length > 0 && inspection.GoodsCustody is not ("Driver" or "Retailer"))
            throw ShipmentOperationException.Validation("Chọn tài xế mang hàng hỏng về hoặc tạm giữ tại nhà bán lẻ.");
        if (damaged.Length > 0 && photoCount == 0)
            throw ShipmentOperationException.Validation("Hàng hỏng cần ít nhất một ảnh bằng chứng.");
        if (lines.Any(l => decimal.Truncate(l.ReceivedQuantity) != l.ReceivedQuantity || decimal.Truncate(l.DamagedQuantity) != l.DamagedQuantity) ||
            lines.GroupBy(l => l.BatchId).Any(g => g.Sum(l => l.ReceivedQuantity) !=
                labels.Where(l => l.BatchId == g.Key && scanned.Contains(l.Label.QrCode.Trim().ToUpperInvariant())).Sum(l => l.Label.Quantity)))
            throw ShipmentOperationException.Validation("Số thực kiểm phải là số thùng nguyên và khớp CID đã kiểm của từng lô.");
    }
}
