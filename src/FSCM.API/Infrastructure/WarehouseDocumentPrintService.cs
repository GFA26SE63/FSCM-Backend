using System.Net;
using FSCM.Application.Features.QrLabels;
using FSCM.Persistence.WarehouseWork;

namespace FSCM.API.Infrastructure;

public sealed class WarehouseDocumentPrintService(WarehouseWorkService service, IQrCodeRenderer qr, QrLabelService labels)
{
    public async Task<string> ReceiptPrint(Guid id, Guid actor, string role, CancellationToken ct)
    {
        var work = await service.GetAsync(id, actor, role, ct);
        var info = await service.ReceiptPrintInfoAsync(id, actor, role, ct);
        var reports = await service.ReceiptReportsAsync(id, actor, role, ct);
        var expectation = await service.FactoryExpectationAsync(id, actor, role, ct);
        var cartonLines = expectation?.Pallets.Where(line => line.PalletCode.StartsWith("CDL-", StringComparison.Ordinal)).ToArray() ?? [];
        var legacy = reports.Any(row => !row.PalletCode.StartsWith("CDL-", StringComparison.Ordinal));
        var scans = legacy ? await service.ReceiptScansAsync(id, actor, role, ct) : [];
        static string E(string? s) => WebUtility.HtmlEncode(s ?? "—");
        static string At(DateTimeOffset? t) => t?.ToOffset(TimeSpan.FromHours(7)).ToString("dd/MM/yyyy HH:mm:ss") ?? "—";
        var d = work.Document;
        var transfer = d.Reason == "Transfer" && d.Kind == "Receipt";
        var html = new System.Text.StringBuilder("<!doctype html><html lang='vi'><meta charset='utf-8'><title>Phiếu nhập kho</title><style>body{font:14px Arial;padding:24px;color:#111}table{width:100%;border-collapse:collapse;margin:16px 0}th,td{border:1px solid #aaa;padding:8px;text-align:left;overflow-wrap:anywhere}td{max-width:260px}@media print{button{display:none}}</style><button onclick='window.print()'>In / Lưu PDF</button><h1>PHIẾU NHẬP KHO</h1>");
        html.Append($"<p>Số phiếu: <b>{E(d.Code)}</b></p><p>Kho nhận: {E(info.Warehouse)} · Người lập: {E(info.Creator)}</p><p>Ngày lập: {At(d.CreatedAt)} · Ngày hoàn tất: {At(d.PostedAt)} (UTC+7)</p><p>Trạng thái: {E(d.Status == "Open" ? "Đang xử lý — chưa hoàn tất" : d.Status == "Posted" ? "Đã ghi sổ" : d.Status)}</p><p>{E(d.Note)}</p>");
        html.Append("<h2>Hàng nhập thực tế</h2><table><tr><th>SKU / sản phẩm</th><th>Batch / nguồn</th><th>NSX / HSD</th><th>Đơn vị tính</th><th>Số lượng đạt</th></tr>");
        foreach (var l in work.Lines)
        {
            var accepted = transfer ? work.Cartons.Count(c => c.LineId == l.Id &&
                (c.ReceiptDisposition == "Accepted" || d.Status == "Posted" && c.ReceiptDisposition is null && c.ScannedAt.HasValue))
                : l.Quantity;
            html.Append($"<tr><td>{E(l.Sku)} · {E(l.ProductName)}</td><td>{E(l.BatchCode)} / {E(l.SourceLotCode)}</td><td>{l.ProductionDate:dd/MM/yyyy} / {l.ExpirationDate:dd/MM/yyyy}</td><td>Thùng carton</td><td>{accepted}</td></tr>");
        }
        html.Append("</table>");
        if (cartonLines.Length != 0)
        {
            html.Append($"<h2>Đối chiếu phiếu xuất {E(expectation!.DispatchCode)}</h2>");
            html.Append("<table><tr><th>SKU / lô</th><th>Thùng dự kiến</th><th>Đạt</th><th>Thiếu</th><th>Hỏng</th><th>Dư</th></tr>");
            foreach (var line in cartonLines)
                html.Append($"<tr><td>{E(line.Sku)} / {E(line.BatchCode)}</td><td>{line.CartonCount}</td><td>{line.AcceptedCount}</td><td>{line.MissingCount}</td><td>{line.DamagedCount}</td><td>{line.ExcessCount}</td></tr>");
            html.Append("</table>");
        }
        if (reports.Length != 0 || transfer)
        {
            html.Append("<h2>Biên bản kiểm đếm</h2><table><tr><th>Mã thùng (CID)</th><th>Kết quả</th><th>Lý do</th><th>Vị trí cách ly</th></tr>");
            foreach (var report in reports)
                foreach (var carton in report.Cartons)
                    html.Append($"<tr><td>{E(carton.CartonCode)}</td><td>{E(carton.Disposition == "Accepted" ? "Đạt" : carton.Disposition == "Damaged" ? "Hỏng — cách ly" : "Thiếu")}</td><td>{E(carton.Reason)}</td><td>{E(carton.QuarantineLocation)}</td></tr>");
            if (transfer)
                foreach (var c in work.Cartons)
                {
                    var outcome = c.ReceiptDisposition switch
                    {
                        "Accepted" => "Đạt",
                        "Damaged" => "Hỏng — cách ly",
                        "Missing" => "Thiếu",
                        _ when d.Status == "Posted" && c.ScannedAt.HasValue => "Đạt",
                        _ => "Chờ ghi nhận"
                    };
                    html.Append($"<tr><td>{E(c.CartonId)}</td><td>{outcome}</td><td>{E(c.ReceiptReason)}</td><td>{E(c.QuarantineLocation)}</td></tr>");
                }
            html.Append("</table>");
        }
        if (scans.Length != 0)
        {
            html.Append("<h2>Lịch sử quét đối chiếu</h2><table><tr><th>Pallet</th><th>Người quét</th><th>Thời gian máy chủ (UTC+7)</th></tr>");
            foreach (var scan in scans)
                html.Append($"<tr><td>{E(scan.PalletCode)}</td><td>{E(scan.ScannedByName)} ({scan.ScannedByUserId})</td><td>{At(scan.ScannedAt)}</td></tr>");
            html.Append("</table>");
        }
        return html.Append("<p>Người giao hàng: __________________ &nbsp; Người nhận hàng: __________________</p></html>").ToString();
    }

    public async Task<string> IssuePrint(Guid id, Guid actor, string role, CancellationToken ct)
    {
        var work = await service.GetAsync(id, actor, role, ct);
        var info = await service.ReceiptPrintInfoAsync(id, actor, role, ct);
        static string E(string? s) => WebUtility.HtmlEncode(s ?? "—");
        static string At(DateTimeOffset? t) => t?.ToOffset(TimeSpan.FromHours(7)).ToString("dd/MM/yyyy HH:mm:ss") ?? "—";
        var d = work.Document;
        var html = new System.Text.StringBuilder("<!doctype html><html lang='vi'><meta charset='utf-8'><title>Phiếu xuất kho</title><style>body{font:14px Arial;padding:24px;color:#111}table{width:100%;border-collapse:collapse;margin:16px 0}th,td{border:1px solid #aaa;padding:8px;text-align:left;overflow-wrap:anywhere}td{max-width:260px}@media print{button{display:none}}</style><button onclick='window.print()'>In / Lưu PDF</button><h1>PHIẾU XUẤT KHO</h1>");
        html.Append($"<p>Số phiếu: <b>{E(d.Code)}</b></p><p>Kho xuất: {E(info.Warehouse)} · Người lập: {E(info.Creator)}</p><p>Ngày lập: {At(d.CreatedAt)} · Ngày xuất kho: {At(d.PostedAt)} (UTC+7)</p><p>Trạng thái: {E(d.Status == "Posted" ? "Đã ghi sổ" : d.Status)}</p><p>{E(d.Note)}</p>");
        html.Append("<h2>Chi tiết hàng xuất kho</h2><table><tr><th>Đơn hàng</th><th>SKU / sản phẩm</th><th>Batch / Lô</th><th>NSX / HSD</th><th>Số carton</th></tr>");
        foreach (var l in work.Lines)
            html.Append($"<tr><td>{E(l.OrderCode)}</td><td>{E(l.Sku)} · {E(l.ProductName)}</td><td>{E(l.BatchCode ?? l.SourceLotCode)}</td><td>{l.ProductionDate:dd/MM/yyyy} / {l.ExpirationDate:dd/MM/yyyy}</td><td>{l.Quantity}</td></tr>");
        html.Append("</table><h2>Danh sách thùng carton (CID) đã quét xuất</h2><table><tr><th>Mã thùng (CID)</th><th>Thời gian quét</th></tr>");
        foreach (var c in work.Cartons)
            html.Append($"<tr><td>{E(c.CartonId)}</td><td>{At(c.ScannedAt)}</td></tr>");
        return html.Append("</table><p>Người giao hàng / Thủ kho: __________________ &nbsp; Người nhận / Tài xế: __________________</p></html>").ToString();
    }

    public async Task<string> StockLabels(Guid id, Guid actor, string role, CancellationToken ct)
    {
        var work = await service.GetAsync(id, actor, role, ct);
        var html = new System.Text.StringBuilder("<!doctype html><html lang='vi'><meta charset='utf-8'><title>Nhãn carton hàng tồn</title><style>body{font-family:Arial,sans-serif}article{display:inline-block;width:280px;margin:8px;border:1px solid;padding:12px;break-inside:avoid}svg{width:180px;height:180px}small{display:block;overflow-wrap:anywhere}</style>");
        foreach (var batch in work.Lines.Where(x => x.BatchId.HasValue).GroupBy(x => x.BatchId!.Value))
            foreach (var label in (await labels.ListAsync(actor, role, work.Document.WarehouseId, batch.Key, ct))
                .Where(x => x.Status == QrLabelStatuses.Available && x.Quantity == 1).Take((int)batch.Sum(x => x.Quantity)))
                html.Append($"<article>{qr.RenderSvg(label.QrCode)}<small>{WebUtility.HtmlEncode(label.QrCode)}</small><p>SKU {WebUtility.HtmlEncode(label.Sku)} · Batch {WebUtility.HtmlEncode(label.BatchCode)}</p><p>1 carton · HSD {label.ExpirationDate:dd/MM/yyyy}</p></article>");
        return html.Append("</html>").ToString();
    }

    public async Task<string> Labels(Guid id, Guid actor, string role, CancellationToken ct)
    {
        var result = await service.GetAsync(id, actor, role, ct);
        // Print button in its own toolbar row on top, styled like the Portal primary button (.btn.btn-primary).
        var html = new System.Text.StringBuilder("<!doctype html><html lang='vi'><meta charset='utf-8'><title>Carton QR</title><style>" +
            "*{box-sizing:border-box}body{font:14px Arial,sans-serif;margin:0;padding:0 8px 8px;color:#1b1f1d}" +
            ".print-toolbar{position:sticky;top:0;z-index:1;display:flex;gap:8px;padding:12px 8px;margin:0 -8px 4px;background:#fff;border-bottom:1px solid #e3e7e4}" +
            ".print-toolbar button{display:inline-flex;align-items:center;justify-content:center;height:38px;padding:0 14px;border-radius:8px;border:1px solid #14655b;background:#14655b;color:#fff;font:inherit;font-size:13.5px;font-weight:600;cursor:pointer}" +
            ".print-toolbar button:hover{background:#0e4b43;border-color:#0e4b43}.print-toolbar button:focus-visible{outline:2px solid #14655b;outline-offset:2px}" +
            "article{display:inline-block;width:280px;padding:16px;margin:8px;border:1px solid;break-inside:avoid;vertical-align:top}svg{width:180px;height:180px}small{overflow-wrap:anywhere;display:block}" +
            "@media print{.print-toolbar{display:none}body{padding:0}}</style>" +
            "<div class='print-toolbar'><button type='button' onclick='window.print()'>In nhãn carton</button></div>");
        foreach (var carton in result.Cartons)
        {
            var line = result.Lines.Single(x => x.Id == carton.LineId);
            html.Append($"<article>{qr.RenderSvg(carton.CartonId)}<small>{WebUtility.HtmlEncode(carton.CartonId)}</small><p>SKU: {WebUtility.HtmlEncode(line.Sku)} · 1 carton</p><p>Batch / lot: {WebUtility.HtmlEncode(line.BatchCode ?? line.SourceLotCode)}</p><p>NSX: {line.ProductionDate:dd/MM/yyyy} · HSD: {line.ExpirationDate:dd/MM/yyyy}</p></article>");
        }
        return html.Append("</html>").ToString();
    }
}
