using System.Net;
using System.Text;

namespace FSCM.API.Infrastructure;

/// <summary>Shared receipt / issue / invoice HTML print shell. PDF saving belongs to the print dialog.</summary>
public static class HtmlPrintDocument
{
    public static StringBuilder Begin(string title, string heading, bool showHeading = true, bool styledPrintToolbar = false) => new(
        "<!doctype html><html lang='vi'><meta charset='utf-8'><title>" + WebUtility.HtmlEncode(title) +
        "</title><style>body{font:14px Arial;padding:24px;color:#111}table{width:100%;border-collapse:collapse;margin:16px 0}" +
        "th,td{border:1px solid #aaa;padding:8px;text-align:left;overflow-wrap:anywhere}td{max-width:260px}" +
        "@media print{button{display:none}}</style>" +
        (styledPrintToolbar
            ? "<div class='print-toolbar'><button class='print-button' type='button' onclick='window.print()'><svg width='16' height='16' viewBox='0 0 24 24' fill='none' stroke='currentColor' stroke-width='2' stroke-linecap='round' stroke-linejoin='round' aria-hidden='true'><path d='M6 9V3h12v6'/><path d='M6 18H4a2 2 0 0 1-2-2v-5a2 2 0 0 1 2-2h16a2 2 0 0 1 2 2v5a2 2 0 0 1-2 2h-2'/><path d='M6 14h12v8H6z'/></svg>In / Lưu PDF</button></div>"
            : "<button onclick='window.print()'>In / Lưu PDF</button>") +
        (showHeading ? "<h1>" + WebUtility.HtmlEncode(heading) + "</h1>" : ""));
}
