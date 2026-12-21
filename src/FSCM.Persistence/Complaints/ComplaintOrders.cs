using FSCM.Application.Features.Complaints;
using Microsoft.EntityFrameworkCore;

namespace FSCM.Persistence.Complaints;

public sealed partial class ComplaintStore
{
    public async Task<IReadOnlyCollection<ComplaintOrderOption>> ListEligibleOrdersAsync(
        Guid actor, DateTimeOffset now, CancellationToken ct)
    {
        var cutoff = now.AddDays(-await ClaimWindowDaysAsync(ct));
        // The order list intentionally exposes roots. Support must expose executions with a POD.
        var candidates = await (from o in db.SalesOrderRecords.AsNoTracking()
            join r in db.RetailerRecords on o.RetailerId equals r.Id
            where r.UserAccountId == actor && r.Status == "Active" &&
                db.ReceiptConfirmationRecords.Any(p => p.SalesOrderId == o.Id &&
                    p.ConfirmedAt >= cutoff && p.ShipmentId != null &&
                    (p.Status == "Confirmed" || p.Status == "Exception"))
            orderby o.ServerReceivedAt descending, o.OrderCode descending
            select new ComplaintOrderOption(o.Id, o.OrderCode, o.Status, o.PaymentMethod)).ToArrayAsync(ct);
        var eligible = new List<ComplaintOrderOption>();
        foreach (var order in candidates)
            if ((await ListTargetsAsync(actor, order.Id, now, ct)).Count > 0) eligible.Add(order);
        return eligible;
    }
}
