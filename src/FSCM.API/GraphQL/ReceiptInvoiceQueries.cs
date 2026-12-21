using FSCM.Application.Features.DeliveryWaves;
using FSCM.Persistence.DbContexts;
using FSCM.Persistence.DeliveryWaves;
using HotChocolate.Authorization;
using Microsoft.EntityFrameworkCore;

namespace FSCM.API.GraphQL;

public sealed partial class SystemQuery
{
    [Authorize(Policy = "operation:DeliveryPlans.Billing")]
    public async Task<ReceiptInvoicePage> ReceiptInvoiceReads(int page, int pageSize, string? search,
        [Service] AppDbContext db, [Service] IHttpContextAccessor http, CancellationToken ct)
    {
        if (page is < 1 or > 1_000_000 || pageSize is not (10 or 20 or 50))
            throw new GraphQLException("Trang hoặc số hóa đơn mỗi trang không hợp lệ.");
        var query = ReceiptInvoiceReader.Query(db, CurrentUser.Id(http), CurrentUser.Role(http));
        if (!string.IsNullOrWhiteSpace(search))
        {
            var term = search.Trim();
            query = query.Where(i => i.InvoiceCode.Contains(term) || i.DocumentCode.Contains(term) ||
                i.SalesOrderCode.Contains(term) || i.PurchaseOrderCode.Contains(term) ||
                i.RetailerCode.Contains(term) || i.RetailerName.Contains(term));
        }
        var count = await query.CountAsync(ct);
        var items = await query.OrderByDescending(i => i.IssuedAt).ThenBy(i => i.InvoiceCode).ThenBy(i => i.Id)
            .Skip((page - 1) * pageSize).Take(pageSize).ToArrayAsync(ct);
        return new(items, count);
    }
}

public sealed record ReceiptInvoicePage(ReceiptInvoiceRead[] Items, int TotalCount);
