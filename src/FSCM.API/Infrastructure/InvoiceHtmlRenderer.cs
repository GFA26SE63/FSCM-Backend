using System.Globalization;
using System.Net;
using FSCM.Application.Features.DeliveryWaves;

namespace FSCM.API.Infrastructure;

public static class InvoiceHtmlRenderer
{
    public static string Render(InvoicePrintDocument document)
    {
        static string E(string? value) => WebUtility.HtmlEncode(value ?? "—");
        static string N(decimal value) => value.ToString("#,0.###", CultureInfo.GetCultureInfo("vi-VN"));
        var h = document.Header;
        var html = HtmlPrintDocument.Begin($"Hóa đơn {h.InvoiceCode}", "HÓA ĐƠN NỘI BỘ");
        html.Append($"<p>Số hóa đơn: <b>{E(h.InvoiceCode)}</b></p><p>Nhà bán lẻ: {E(h.RetailerCode)} · {E(h.RetailerName)}</p>");
        html.Append($"<p>SO: {E(h.SalesOrderCode)} · PO: {E(h.PurchaseOrderCode)} · DO: {E(h.DocumentCode)}</p>");
        html.Append($"<p>Phát hành: {h.IssuedAt.ToOffset(TimeSpan.FromHours(7)):dd/MM/yyyy HH:mm} (giờ Việt Nam)</p>");
        html.Append($"<p>Hình thức thanh toán: {(h.PaymentMethod == "Credit" ? "Công nợ" : "Trả trước qua PayOS")}</p>");
        html.Append("<table><thead><tr><th>SKU / lô đã ghi nhận</th><th>Thùng đạt</th><th>HSD tại POD</th><th>Đơn giá (VND)</th><th>Thành tiền (VND)</th></tr></thead><tbody>");
        foreach (var line in document.Lines)
            // All quantities/prices/amounts are immutable issued invoice fields. No repricing or multiplication here.
            html.Append($"<tr><td>{E(line.Sku)}<br>{E(line.BatchCode)}</td><td>{N(line.Quantity)}</td><td>{N(line.RemainingPercent)}%</td><td>{N(line.UnitPrice)}</td><td>{N(line.Amount)}</td></tr>");
        html.Append($"</tbody></table><p><b>Tổng hóa đơn: {N(h.Amount)} VND</b></p>");
        html.Append("<p>Hóa đơn theo lượng hàng được chấp nhận đã ghi nhận tại POD.</p>");
        return html.Append("</html>").ToString();
    }
}
