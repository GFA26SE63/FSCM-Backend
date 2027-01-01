using System.Globalization;
using System.Net;
using FSCM.Application.Features.DeliveryWaves;

namespace FSCM.API.Infrastructure;

public static class InvoiceHtmlRenderer
{
    private static readonly Lazy<string> Logo = new(() =>
    {
        using var stream = typeof(InvoiceHtmlRenderer).Assembly.GetManifestResourceStream("FSCM.API.Assets.fscm-logo.png")
            ?? throw new InvalidOperationException("Invoice branding asset is missing.");
        using var buffer = new MemoryStream();
        stream.CopyTo(buffer);
        return "data:image/png;base64," + Convert.ToBase64String(buffer.ToArray());
    });

    public static string Render(InvoicePrintDocument document)
    {
        static string E(string? value) => WebUtility.HtmlEncode(value ?? "—");
        static string N(decimal value) => value.ToString("#,0.###", CultureInfo.GetCultureInfo("vi-VN"));
        static string T(DateTimeOffset value) => value.ToOffset(TimeSpan.FromHours(7)).ToString("dd/MM/yyyy HH:mm", CultureInfo.InvariantCulture);
        static string Field(string label, string? value) => $"<div class='field'><dt>{E(label)}</dt><dd>{E(value)}</dd></div>";
        var h = document.Header;
        var html = HtmlPrintDocument.Begin($"Hóa đơn {h.InvoiceCode}", "HÓA ĐƠN NỘI BỘ", showHeading: false, styledPrintToolbar: true);
        html.Append("""
            <style>
            @page{size:A4;margin:14mm}*{box-sizing:border-box}body{font:14px/1.45 Arial,sans-serif;margin:0;padding:24px;color:#171717;background:#fff}
            .print-toolbar{display:flex;justify-content:flex-end;max-width:760px;margin:0 auto 20px}.print-button{display:inline-flex;align-items:center;justify-content:center;gap:6px;height:38px;padding:0 14px;border:1px solid #cbd5e3;border-radius:8px;background:#fff;color:#14233d;font:600 13.5px 'Segoe UI',system-ui,sans-serif;white-space:nowrap;cursor:pointer;transition:background .12s,border-color .12s}.print-button:hover{background:#f6f8fc;border-color:#a8b9d3}.print-button:focus-visible{outline:2px solid #235bd8;outline-offset:2px}.print-button svg{flex:none}
            .invoice{max-width:760px;margin:16px auto}.invoice h1{font-size:25px;margin:0 0 4px}.invoice h2{font-size:13px;color:#555;margin:0 0 12px;letter-spacing:.3px}.invoice p{margin:4px 0}
            .header{display:flex;justify-content:space-between;gap:24px;align-items:flex-start;padding-bottom:22px;border-bottom:1px solid #777;break-inside:avoid}.brand{display:flex;align-items:center;gap:12px}.brand img{width:58px;height:58px;object-fit:contain}.brand b{font-size:21px}.brand small{display:block;color:#555;font-size:12px}.heading{text-align:right}
            .columns{display:flex;gap:32px;padding:20px 0;border-bottom:1px solid #999;break-inside:avoid}.columns>section{flex:1;min-width:0}.invoice dl{margin:0}.field{margin:0 0 10px}.field:last-child{margin-bottom:0}.field dt{font-size:12px;color:#555}.field dd{margin:2px 0 0;overflow-wrap:anywhere}.muted{color:#666;font-size:12px}
            .invoice .currency{text-align:right;font-size:12px;margin:14px 0 6px}.invoice table{width:100%;border-collapse:collapse;table-layout:fixed;margin:0}.invoice th,.invoice td{border:0;border-bottom:1px solid #aaa;padding:10px 6px;max-width:none;vertical-align:top;text-align:left;overflow-wrap:anywhere}.invoice th{font-size:12px;background:#eee}.invoice .number{text-align:right;white-space:nowrap;overflow-wrap:normal}.invoice td small{display:block;color:#555;font-size:11px;overflow-wrap:anywhere}.invoice thead{display:table-header-group}.invoice tr{break-inside:avoid;page-break-inside:avoid}
            .total{display:flex;justify-content:flex-end;gap:28px;padding:16px 6px;border-bottom:1px solid #777;font-size:16px;font-weight:bold;break-inside:avoid}.reconciliation{margin-top:24px;break-inside:avoid}.reconciliation h2{margin-bottom:8px}.reconciliation dl>div{display:flex;justify-content:space-between;gap:16px;padding:7px 6px;border-bottom:1px solid #aaa}.reconciliation dt,.reconciliation dd{margin:0}.reconciliation dd{white-space:nowrap}.balance{font-weight:bold}.invoice footer{margin-top:24px;border-top:1px solid #aaa;padding-top:8px;color:#666;font-size:11px;break-inside:avoid}
            @media screen and (max-width:540px){body{padding:12px}.columns{flex-direction:column;gap:18px}.header{gap:12px}.invoice h1{font-size:19px}.brand small{max-width:110px}.invoice th,.invoice td{padding:8px 3px;font-size:12px}.invoice .number{white-space:normal}}
            @media print{.print-toolbar{display:none}body{padding:0;font-size:13px;line-height:1.3}.header{padding-bottom:14px}.brand img{width:46px;height:46px}.invoice h1{font-size:22px}.columns{padding:12px 0}.invoice h2{margin-bottom:8px}.invoice th,.invoice td{padding:7px 5px}.field{margin-bottom:8px}.total{padding:12px 5px}.reconciliation{margin-top:14px}.reconciliation dl>div{padding:5px}.invoice footer{margin-top:14px}.invoice{max-width:none;margin:0}.columns{flex-direction:row}.invoice th{print-color-adjust:exact;-webkit-print-color-adjust:exact}.invoice h2{break-after:avoid}}
            </style><main class='invoice'>
            """);
        html.Append($"<header class='header'><div class='brand'><img src='{Logo.Value}' alt='FSCM'><div><b>FSCM</b><small>Hệ thống quản lý phân phối</small></div></div><div class='heading'><h1>HÓA ĐƠN NỘI BỘ</h1><p>{E(h.InvoiceCode)}</p><p class='muted'>Phát hành: {T(h.IssuedAt)} (giờ Việt Nam)</p></div></header>");
        html.Append("<div class='columns'><section><h2>BÊN MUA</h2>");
        html.Append($"<p><b>{E(h.RetailerName)}</b></p><p>Mã nhà bán lẻ: {E(h.RetailerCode)}</p>");
        if (!string.IsNullOrWhiteSpace(document.DeliveryAddress)) html.Append($"<p>Địa chỉ giao hàng: {E(document.DeliveryAddress)}</p>");
        html.Append("</section></div><div class='columns'><section><h2>THAM CHIẾU ĐƠN HÀNG</h2><dl>");
        html.Append(Field("Đơn bán hàng", h.SalesOrderCode) + Field("Đơn mua hàng", h.PurchaseOrderCode) + Field("Đợt giao hàng", h.DocumentCode));
        var method = h.PaymentMethod switch { "Credit" => "Công nợ", "Prepaid" => "Trả trước qua PayOS", _ => "Chưa xác định" };
        html.Append("</dl></section><section><h2>THANH TOÁN</h2><dl>" + Field("Hình thức", method));
        if (h.PaymentMethod == "Credit") html.Append(Field("Kỳ hạn", $"{document.CreditTermDays} ngày") + Field("Hạn thanh toán", document.DueDate?.ToString("dd/MM/yyyy", CultureInfo.InvariantCulture) ?? "Chưa xác định"));
        html.Append("</dl></section></div><p class='currency'>Đơn vị tiền: VND</p><table><colgroup><col style='width:6%'><col style='width:39%'><col style='width:8%'><col style='width:10%'><col style='width:17%'><col style='width:20%'></colgroup><thead><tr><th>STT</th><th>Hàng hóa</th><th>ĐVT</th><th class='number'>Số lượng</th><th class='number'>Đơn giá</th><th class='number'>Thành tiền</th></tr></thead><tbody>");
        var index = 0;
        foreach (var line in document.Lines)
        {
            // Display issued quantities, prices and amounts; never reprice or multiply them here.
            var name = string.IsNullOrWhiteSpace(line.ProductName) ? E(line.Sku) : $"{E(line.Sku)} · {E(line.ProductName)}";
            html.Append($"<tr><td>{++index}</td><td><b>{name}</b><small>Lô: {E(line.BatchCode)}</small><small>HSD tại POD: {N(line.RemainingPercent)}%</small></td><td>Thùng</td><td class='number'>{N(line.Quantity)}</td><td class='number'>{N(line.UnitPrice)}</td><td class='number'>{N(line.Amount)}</td></tr>");
        }
        html.Append($"</tbody></table><div class='total'><span>Tổng giá trị hóa đơn</span><span>{N(h.Amount)} VND</span></div>");
        var readAt = document.ReadAt == default ? DateTimeOffset.UtcNow : document.ReadAt;
        html.Append($"<section class='reconciliation'><h2>Đối soát tại {T(readAt)} (giờ Việt Nam)</h2><dl><div><dt>Nghĩa vụ sau điều chỉnh</dt><dd>{N(h.AdjustedObligation)} VND</dd></div><div><dt>Đã thanh toán</dt><dd>{N(h.PaidAmount)} VND</dd></div><div class='balance'><dt>Còn phải trả</dt><dd>{N(Math.Max(0, h.AdjustedObligation - h.PaidAmount))} VND</dd></div></dl></section>");
        html.Append("<footer>Số lượng, đơn giá và thành tiền theo hóa đơn đã phát hành từ hàng đạt tại POD. Thông tin đối soát phản ánh thời điểm xem/in.</footer></main>");
        return html.Append("</html>").ToString();
    }
}
