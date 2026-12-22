using FSCM.Domain.Authorization;
using FSCM.Domain.Entities;
using FSCM.Persistence.DbContexts;
using Microsoft.EntityFrameworkCore;

namespace FSCM.Persistence.Reports;

internal sealed class SalesRevenueAttributionRow
{
    public SalesOrder Order { get; set; } = null!;
    public Guid? SalesUserId { get; set; }
    public Guid SalesGroupId { get; set; }
}

/// <summary>Historical Sales identity shared by dashboard, KPI, ranking and financial report display.</summary>
internal static class SalesRevenueAttribution
{
    internal static IQueryable<SalesRevenueAttributionRow> Read(AppDbContext db) =>
        from order in db.SalesOrderRecords.AsNoTracking()
        join creator in db.UserAccountRecords.AsNoTracking() on order.CreatedByUserId equals creator.Id
        select new SalesRevenueAttributionRow
        {
            Order = order,
            SalesUserId = order.ResponsibleSalesUserIdAtOrder ??
                (creator.Role == SystemRoles.Sales ? (Guid?)creator.Id : null),
            SalesGroupId = order.ResponsibleSalesGroupIdAtOrder ?? order.SalesGroupId
        };
}
