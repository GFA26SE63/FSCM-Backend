using FSCM.Application.Features.QrLabels;
using FSCM.Domain.Authorization;
using FSCM.Domain.Entities;
using System.Net;
using System.Text.RegularExpressions;
using static FSCM.UnitTests.QrLabels.QrFixture;
namespace FSCM.UnitTests.QrLabels;

internal static class QrPrintAssertions
{
    internal static void Label(QrLabelPrintResult result, string? receipt = "RCPT01") => Assert.Equal(new QrLabelPrintResult("TEM-001000", "B01", "SKU01", "Milk", "WH-01", "Warehouse", receipt, 4, new(2027, 2, 1), "<svg data-test=\"qr\"></svg>"), result);
    internal static void Html(QrLabelPrintDocument document, int count)
    {
        Assert.Equal("text/html", document.ContentType); Assert.Equal(count, document.Labels.Count); Assert.Equal(count, Regex.Matches(document.Html, "<div class=\"label\">").Count);
        Assert.Contains("@page{size:70mm 50mm;margin:2mm}", document.Html); Assert.Contains(".label:last-child{break-after:auto;page-break-after:auto}", document.Html); Assert.Contains("<svg data-test=\"qr\"></svg>", document.Html); Assert.Contains("HSD: 01/02/2027", document.Html); Assert.EndsWith("</body></html>", document.Html);
    }
    internal static BatchQrLabel Other(QrFixture f, string status = "Available")
    {
        var label = new BatchQrLabel { Id = Guid.Parse("ba000000-0000-0000-0000-000000000030"), BatchId = BatchId, CurrentWarehouseId = WarehouseId, QrCode = "TEM-000999", Quantity = 2, Status = status, Version = 1, GeneratedAt = Now.AddDays(-1), UpdatedAt = Now.AddHours(-1) }; label.RootLabelId = label.Id; f.Store.Labels.Add(label); return label;
    }
}

[Trait("ProductionMethod", "QrLabelService.RenderPrintableAsync(string qrCode, Guid userId, string role, CancellationToken cancellationToken)")]
public sealed class QrSinglePrintableTests
{
    private static Task<QrLabelPrintDocument> Print(QrFixture f, string code = "TEM-001000") => f.Service.RenderPrintableAsync(code, Actor, SystemRoles.WarehouseKeeper, f.Token);
    [Fact, Trait("CaseId", "QR-PRINT-SINGLE-01"), Trait("Classification", "N")]
    public async Task Available_label_document_contains_the_rendered_SVG_and_print_metadata()
    {
        using var f = new QrFixture(); var result = await Print(f); QrPrintAssertions.Label(Assert.Single(result.Labels)); QrPrintAssertions.Html(result, 1); Assert.Equal("TEM-TEM-001000.html", result.FileName); Assert.Equal(new[] { "TEM-001000" }, f.Renderer.Payloads); f.NoWrites();
    }

    [Fact, Trait("CaseId", "QR-PRINT-SINGLE-02"), Trait("Classification", "N")]
    public async Task Picked_label_can_still_be_reprinted()
    {
        using var f = new QrFixture(); f.Row.Status = "Picked"; f.Existing("picked-01", "Picked", "PK-0001"); var result = await Print(f); QrPrintAssertions.Label(Assert.Single(result.Labels)); QrPrintAssertions.Html(result, 1); f.NoWrites();
    }

    [Fact, Trait("CaseId", "QR-PRINT-SINGLE-03"), Trait("Classification", "A")]
    public async Task Unknown_label_is_reported_before_rendering()
    {
        using var f = new QrFixture(); await f.Error(() => Print(f, "TEM-OTHER"), "not_found", "QR label was not found."); Assert.Empty(f.Renderer.Payloads);
    }

    [Fact, Trait("CaseId", "QR-PRINT-SINGLE-04"), Trait("Classification", "A")]
    public async Task Keeper_without_warehouse_scope_cannot_print()
    {
        using var f = new QrFixture(); f.Store.Accessible = false; await f.Error(() => Print(f), "forbidden", "You are not assigned to this warehouse."); Assert.Empty(f.Renderer.Payloads);
    }

    [Fact, Trait("CaseId", "QR-PRINT-SINGLE-05"), Trait("Classification", "A")]
    public async Task Invalidated_label_cannot_be_printed()
    {
        using var f = new QrFixture(); f.Row.Status = "Invalidated"; f.Row.InvalidatedAt = Now.AddMinutes(-10); await f.Error(() => Print(f), "conflict", "Tem đã hết hiệu lực. Hãy in các tem con thay thế."); Assert.Empty(f.Renderer.Payloads);
    }

    [Fact, Trait("CaseId", "QR-PRINT-SINGLE-06"), Trait("Classification", "A")]
    public async Task Split_source_label_cannot_be_printed()
    {
        using var f = new QrFixture(); f.Row.Status = "Split"; f.Row.InvalidatedAt = Now.AddMinutes(-10); await f.Error(() => Print(f), "conflict", "Tem đã hết hiệu lực. Hãy in các tem con thay thế."); Assert.Empty(f.Renderer.Payloads);
    }

    [Fact, Trait("CaseId", "QR-PRINT-SINGLE-07"), Trait("Classification", "A")]
    public async Task Renderer_failure_is_propagated_without_writes()
    {
        using var f = new QrFixture(); var error = new IOException("SVG unavailable"); f.Renderer.Failure = error; Assert.Same(error, await Assert.ThrowsAsync<IOException>(() => Print(f))); Assert.Equal(new[] { "TEM-001000" }, f.Renderer.Payloads); f.NoWrites();
    }

    [Fact, Trait("CaseId", "QR-PRINT-SINGLE-08"), Trait("Classification", "B")]
    public async Task Code_whitespace_and_case_are_normalized_before_lookup()
    {
        using var f = new QrFixture(); var result = await Print(f, " tem-001000 "); QrPrintAssertions.Label(Assert.Single(result.Labels)); Assert.Contains(f.Store.Calls, c => c.Method == "FindByCodeAsync" && Equals(c.Argument, "TEM-001000")); f.NoWrites();
    }

    [Fact, Trait("CaseId", "QR-PRINT-SINGLE-09"), Trait("Classification", "B")]
    public async Task Missing_receipt_omits_the_receipt_line_from_the_document()
    {
        using var f = new QrFixture(); f.Row.GoodsReceiptId = null; var result = await Print(f); QrPrintAssertions.Label(Assert.Single(result.Labels), null); Assert.DoesNotContain("Phiếu nhập:", WebUtility.HtmlDecode(result.Html)); f.NoWrites();
    }

    [Fact, Trait("CaseId", "QR-PRINT-SINGLE-10"), Trait("Classification", "B")]
    public async Task Blank_QR_code_is_rejected_before_store_and_renderer_calls()
    {
        using var f = new QrFixture(); await f.Error(() => Print(f, " "), "validation_error", "QR code is required."); Assert.Empty(f.Store.Calls); Assert.Empty(f.Renderer.Payloads);
    }

}

[Trait("ProductionMethod", "QrLabelService.RenderBatchPrintableAsync(Guid batchId, Guid userId, string role, CancellationToken cancellationToken)")]
public sealed class QrBatchPrintableTests
{
    private static Task<QrLabelPrintDocument> Print(QrFixture f) => f.Service.RenderBatchPrintableAsync(BatchId, Actor, SystemRoles.WarehouseKeeper, f.Token);
    [Fact, Trait("CaseId", "QR-PRINT-BATCH-01"), Trait("Classification", "N")]
    public async Task Batch_print_preserves_provider_code_order_and_prints_each_label_once()
    {
        using var f = new QrFixture(); QrPrintAssertions.Other(f); var result = await Print(f); QrPrintAssertions.Html(result, 2); Assert.Equal("TEM-B01.html", result.FileName); Assert.Equal(new[] { "TEM-000999", "TEM-001000" }, result.Labels.Select(l => l.QrCode)); Assert.Equal(new[] { "TEM-000999", "TEM-001000" }, f.Renderer.Payloads); QrPrintAssertions.Label(result.Labels.Last()); f.NoWrites();
    }

    [Fact, Trait("CaseId", "QR-PRINT-BATCH-02"), Trait("Classification", "N")]
    public async Task Retired_labels_are_filtered_before_SVG_rendering()
    {
        using var f = new QrFixture(); QrPrintAssertions.Other(f, "Invalidated"); var result = await Print(f); QrPrintAssertions.Html(result, 1); QrPrintAssertions.Label(Assert.Single(result.Labels)); Assert.Equal(new[] { "TEM-001000" }, f.Renderer.Payloads); f.NoWrites();
    }

    [Fact, Trait("CaseId", "QR-PRINT-BATCH-03"), Trait("Classification", "N")]
    public async Task In_transit_label_is_still_printable_under_the_current_status_filter()
    {
        using var f = new QrFixture(); f.Row.Status = "InTransit"; var result = await Print(f); QrPrintAssertions.Html(result, 1); QrPrintAssertions.Label(Assert.Single(result.Labels)); f.NoWrites();
    }

    [Fact, Trait("CaseId", "QR-PRINT-BATCH-04"), Trait("Classification", "A")]
    public async Task Unknown_batch_is_reported_before_label_query()
    {
        using var f = new QrFixture(); f.Store.Batch = null; await f.Error(() => Print(f), "not_found", "Batch was not found."); Assert.DoesNotContain(f.Store.Calls, c => c.Method == "ListAsync"); Assert.Empty(f.Renderer.Payloads);
    }

    [Fact, Trait("CaseId", "QR-PRINT-BATCH-05"), Trait("Classification", "A")]
    public async Task Keeper_without_warehouse_scope_cannot_print_the_batch()
    {
        using var f = new QrFixture(); f.Store.Accessible = false; await f.Error(() => Print(f), "forbidden", "You are not assigned to this warehouse."); Assert.Empty(f.Renderer.Payloads);
    }

    [Fact, Trait("CaseId", "QR-PRINT-BATCH-06"), Trait("Classification", "A")]
    public async Task Batch_without_any_labels_has_a_specific_not_found_error()
    {
        using var f = new QrFixture(); f.Store.Labels.Clear(); await f.Error(() => Print(f), "not_found", "The batch has no QR labels to print."); Assert.Empty(f.Renderer.Payloads);
    }

    [Fact, Trait("CaseId", "QR-PRINT-BATCH-07"), Trait("Classification", "A")]
    public async Task Batch_containing_only_retired_labels_has_no_printable_document()
    {
        using var f = new QrFixture(); f.Row.Status = "Split"; QrPrintAssertions.Other(f, "Invalidated"); await f.Error(() => Print(f), "not_found", "The batch has no printable QR labels."); Assert.Empty(f.Renderer.Payloads);
    }

    [Fact, Trait("CaseId", "QR-PRINT-BATCH-08"), Trait("Classification", "A")]
    public async Task SVG_failure_does_not_write_a_partial_document()
    {
        using var f = new QrFixture(); var error = new IOException("batch SVG unavailable"); f.Renderer.Failure = error; Assert.Same(error, await Assert.ThrowsAsync<IOException>(() => Print(f))); f.NoWrites();
    }

    [Fact, Trait("CaseId", "QR-PRINT-BATCH-09"), Trait("Classification", "B")]
    public async Task One_label_produces_one_printable_page_without_an_extra_label_box()
    {
        using var f = new QrFixture(); var result = await Print(f); QrPrintAssertions.Html(result, 1); Assert.Single(f.Renderer.Payloads); f.NoWrites();
    }

    [Fact, Trait("CaseId", "QR-PRINT-BATCH-10"), Trait("Classification", "A")]
    public async Task Product_name_HTML_is_encoded_in_the_printed_text()
    {
        using var f = new QrFixture(); f.Store.Product.Name = "Milk <b>A&B</b>"; var result = await Print(f); Assert.Equal("Milk <b>A&B</b>", Assert.Single(result.Labels).ProductName); Assert.Contains("Milk &lt;b&gt;A&amp;B&lt;/b&gt;", result.Html); Assert.DoesNotContain("Milk <b>", result.Html); f.NoWrites();
    }

}
