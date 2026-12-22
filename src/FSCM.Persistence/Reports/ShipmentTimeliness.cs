using FSCM.Domain.Entities;
using FSCM.Persistence.DbContexts;
using Microsoft.EntityFrameworkCore;

namespace FSCM.Persistence.Reports;

internal sealed record ShipmentTimelinessRow(Guid ShipmentId, bool IsOnTime);

/// <summary>The same received-in-period, original-delivery cohort for dashboard and SLA.</summary>
internal static class ShipmentTimeliness
{
    internal const string Definition = "Tỷ lệ giao đúng hạn: chỉ tính phần giao gốc đã nhận trong kỳ và có ETA; " +
        "không gồm giao bù RPL hoặc giao lại. Nhận trước hoặc đúng ETA được tính là đúng hạn.";

    internal static IQueryable<ShipmentTimelinessRow> Read(AppDbContext db, IQueryable<Shipment> scoped,
        DateTimeOffset start, DateTimeOffset end)
    {
        var etas = db.SalesOrderLineRecords.AsNoTracking().GroupBy(l => l.SalesOrderId)
            .Select(g => new { OrderId = g.Key, Eta = g.Max(l => l.EstimatedArrivalAt) });
        return from shipment in scoped
            where shipment.ReplacementCaseId == null && shipment.RetryOfShipmentId == null &&
                shipment.ReceivedAt.HasValue && shipment.ReceivedAt >= start && shipment.ReceivedAt < end
            join eta in etas on shipment.SalesOrderId equals eta.OrderId
            where eta.Eta.HasValue
            select new ShipmentTimelinessRow(shipment.Id, shipment.ReceivedAt!.Value <= eta.Eta!.Value);
    }

    internal static decimal Rate(int onTime, int eligible) => eligible == 0 ? 0m :
        Math.Round(onTime * 100m / eligible, 1, MidpointRounding.AwayFromZero);
}
