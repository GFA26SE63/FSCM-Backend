using System.Net;
using System.Text;

namespace FSCM.API.Infrastructure;

/// <summary>Shared receipt / issue / invoice HTML print shell. PDF saving belongs to the print dialog.</summary>
public static class HtmlPrintDocument
{
    public static StringBuilder Begin(string title, string heading, bool showHeading = true) => new(
        "<!doctype html><html lang='vi'><meta charset='utf-8'><title>" + WebUtility.HtmlEncode(title) +
        "</title><style>body{font:14px Arial;padding:24px;color:#111}table{width:100%;border-collapse:collapse;margin:16px 0}" +
        "th,td{border:1px solid #aaa;padding:8px;text-align:left;overflow-wrap:anywhere}td{max-width:260px}" +
        "@media print{button{display:none}}</style><button onclick='window.print()'>In / Lưu PDF</button>" +
        (showHeading ? "<h1>" + WebUtility.HtmlEncode(heading) + "</h1>" : ""));
}
