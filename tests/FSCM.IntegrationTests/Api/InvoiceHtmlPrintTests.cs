using System.Net;
using FSCM.API.Infrastructure;
using FSCM.Application.Features.DeliveryWaves;
using FSCM.Persistence.DbContexts;
using FSCM.Persistence.DeliveryWaves;
using FSCM.Domain.Authorization;
using Microsoft.EntityFrameworkCore;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.TestHost;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Controllers;
using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.Extensions.DependencyInjection;

namespace FSCM.IntegrationTests.Api;

public sealed class InvoiceHtmlPrintTests
{
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Retailer_invoice_reads_use_the_same_live_grant_as_the_plan_that_displays_its_invoices(bool print)
    {
        using var identity = new IdentityAuthorizationTests.IdentityApiFactory();
        var retailer = identity.AddTestUser("invoice-retailer@test.local", SystemRoles.Retailer);
        using var factory = identity.WithWebHostBuilder(builder => builder.ConfigureTestServices(services =>
            services.Configure<MvcOptions>(options => options.Filters.Add(new InvoicePrintAuthorizationProbe()))));
        using var client = factory.CreateClient();
        var path = $"/api/v1/orders/{Guid.NewGuid()}/delivery-plan/" + (print ? $"invoices/{Guid.NewGuid()}/print" : "billing");
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync(path)).StatusCode);
        client.DefaultRequestHeaders.Authorization = new("Bearer", identity.CreateToken(retailer));
        foreach (var (grants, allowed) in new (string[] Grants, bool Allowed)[] {
            (["mobile-rt-orders", "api:DeliveryPlans.Get"], true),
            (["api:DeliveryPlans.Get"], false),
            (["mobile-rt-orders", "api:DeliveryPlans.Get", "api:DeliveryPlans.Billing"], true),
            (["mobile-rt-orders"], false)
        })
        {
            identity.SetPermissions(SystemRoles.Retailer, grants);
            var response = await client.GetAsync(path);
            Assert.Equal(allowed ? HttpStatusCode.OK : HttpStatusCode.Forbidden, response.StatusCode);
            if (allowed) Assert.Equal("invoice-authorized", await response.Content.ReadAsStringAsync());
        }
    }

    private sealed class InvoicePrintAuthorizationProbe : IAsyncActionFilter
    {
        public Task OnActionExecutionAsync(ActionExecutingContext context, ActionExecutionDelegate next)
        {
            if (context.ActionDescriptor is ControllerActionDescriptor action &&
                action.ControllerName == "DeliveryPlans" && action.MethodInfo.Name is "InvoicePrint" or "Billing")
            {
                Assert.Equal("Get", action.ActionName);
                context.Result = new ContentResult { Content = "invoice-authorized", ContentType = "text/html" };
                return Task.CompletedTask;
            }
            return next();
        }
    }

    [Fact]
    public async Task Invoice_graphql_contract_is_available_and_validates_paging_before_reading_database()
    {
        using var factory = new IdentityAuthorizationTests.IdentityApiFactory();
        using var client = factory.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", factory.CreateToken(factory.Admin));
        var response = await client.PostAsJsonAsync("/graphql", new { query = "{ receiptInvoiceReads(page: 0, pageSize: 10) { totalCount items { id invoiceCode documentCode } } }" });
        var body = await response.Content.ReadFromJsonAsync<JsonElement>();
        var errors = body.GetProperty("errors").EnumerateArray().Select(e => e.GetProperty("message").GetString()).ToArray();
        Assert.Contains(errors, e => e == "Trang hoặc số hóa đơn mỗi trang không hợp lệ.");
    }

    [Theory]
    [InlineData(SystemRoles.Admin)]
    [InlineData(SystemRoles.Retailer)]
    [InlineData(SystemRoles.Sales)]
    public void Invoice_queries_translate_with_scope_filter_sort_paging_and_single_document_guard(string role)
    {
        // SQL translation only. This test never opens a database connection.
        using var db = new AppDbContext(new DbContextOptionsBuilder<AppDbContext>()
            .UseNpgsql("Host=localhost;Database=invoice_translation_only").Options);
        var actor = Guid.NewGuid();
        var query = ReceiptInvoiceReader.Query(db, actor, role);
        if (role == SystemRoles.Retailer)
        {
            var scopedSql = query.ToQueryString();
            Assert.Contains("UserAccountId", scopedSql);
            Assert.Contains(actor.ToString(), scopedSql);
        }
        var sql = query.Where(i => i.InvoiceCode.Contains("INV") || i.RetailerName.Contains("An"))
            .OrderByDescending(i => i.IssuedAt).ThenBy(i => i.InvoiceCode).ThenBy(i => i.Id)
            .Skip(10).Take(10).ToQueryString();
        Assert.Contains("LIMIT", sql);
        Assert.Contains("OFFSET", sql);
        Assert.Contains("ORDER BY", sql);
        var order = Guid.NewGuid();
        var invoice = Guid.NewGuid();
        Assert.Contains("WHERE", query.Where(i => i.Id == invoice &&
            (i.ExecutionOrderId == order || i.SalesOrderId == order)).ToQueryString());
    }

    [Theory]
    [InlineData("Credit", "Công nợ")]
    [InlineData("Prepaid", "Trả trước qua PayOS")]
    public void Print_uses_issued_values_escapes_text_and_keeps_payment_formats(string method, string label)
    {
        var header = new ReceiptInvoiceRead
        {
            Id = Guid.NewGuid(), InvoiceCode = "INV-001", SalesOrderId = Guid.NewGuid(), SalesOrderCode = "SO-001",
            PurchaseOrderId = Guid.NewGuid(), PurchaseOrderCode = "PO-001", ExecutionOrderId = Guid.NewGuid(),
            DocumentCode = "DO-001", RetailerCode = "R-001", RetailerName = "A<script>",
            IssuedAt = DateTimeOffset.Parse("2026-12-21T18:30:00Z"), PaymentMethod = method, PaymentStatus = "Paid",
            Amount = 777m, AdjustedObligation = 500m, PaidAmount = 500m
        };
        // Deliberately different from qty * price, and header differs from line sum:
        // printing must reproduce the issued amounts rather than silently recompute them.
        var line = new DeliveryInvoiceItemView(Guid.NewGuid(), "SKU<003>", "LOT&1", 2m,
            88.5m, 100m, 90m, 90m, 173m) { ProductName = "Tên hàng <script>" };
        var html = InvoiceHtmlRenderer.Render(new(header, [line]) {
            DeliveryAddress = "Địa chỉ <script>", CreditTermDays = 7, DueDate = new(2026, 12, 29),
            ReadAt = DateTimeOffset.Parse("2026-12-24T03:00:00Z") });
        Assert.Contains("<div class='print-toolbar'><button class='print-button' type='button' onclick='window.print()'>", html);
        Assert.Contains("aria-hidden='true'><path", html);
        Assert.Contains("@media print{button{display:none}}", html);
        Assert.Contains("gap:6px;height:38px", html);
        Assert.Contains("@media print{.print-toolbar{display:none}", html);
        Assert.Contains("22/12/2026 01:30", html);
        Assert.Contains(WebUtility.HtmlEncode(label), html);
        Assert.Contains("HSD tại POD: 88,5%", html);
        Assert.Contains("<td class='number'>2</td><td class='number'>90</td><td class='number'>173</td>", html);
        Assert.Contains("<span>Tổng giá trị hóa đơn</span><span>777 VND</span>", html);
        Assert.Contains("Đối soát tại 24/12/2026 10:00", html);
        Assert.Contains("data:image/png;base64,", html);
        Assert.Contains(WebUtility.HtmlEncode(line.ProductName), html);
        Assert.Contains(WebUtility.HtmlEncode("Địa chỉ <script>"), html);
        Assert.DoesNotContain("Chưa cấu hình", html);
        Assert.DoesNotContain("BÊN BÁN", html);
        Assert.DoesNotContain("(SO)", html);
        Assert.DoesNotContain("(PO)", html);
        Assert.DoesNotContain("(DO)", html);
        if (method == "Credit") Assert.Contains("29/12/2026", html);
        else Assert.DoesNotContain("Hạn thanh toán", html);
        Assert.Contains(WebUtility.HtmlEncode(header.RetailerName), html);
        Assert.Contains(WebUtility.HtmlEncode(line.Sku), html);
        Assert.DoesNotContain("<script>", html);
        Assert.DoesNotContain("<span>Tổng giá trị hóa đơn</span><span>500", html);
    }

    [Theory]
    [InlineData("Phiếu nhập kho", "PHIẾU NHẬP KHO")]
    [InlineData("Phiếu xuất kho", "PHIẾU XUẤT KHO")]
    public void Shared_shell_preserves_existing_warehouse_print_markup(string title, string heading)
    {
        var expected = "<!doctype html><html lang='vi'><meta charset='utf-8'><title>" + title +
            "</title><style>body{font:14px Arial;padding:24px;color:#111}table{width:100%;border-collapse:collapse;margin:16px 0}" +
            "th,td{border:1px solid #aaa;padding:8px;text-align:left;overflow-wrap:anywhere}td{max-width:260px}" +
            "@media print{button{display:none}}</style><button onclick='window.print()'>In / Lưu PDF</button><h1>" + heading + "</h1>";
        Assert.Equal(expected, WebUtility.HtmlDecode(HtmlPrintDocument.Begin(title, heading).ToString()));
    }
}
