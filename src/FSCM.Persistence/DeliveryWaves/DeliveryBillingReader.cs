using FSCM.Application.Features.DeliveryWaves;
using FSCM.Application.Features.Orders;
using FSCM.Application.Features.Refunds;
using FSCM.Domain.Authorization;
using FSCM.Domain.Entities;
using FSCM.Persistence.DbContexts;
using Microsoft.EntityFrameworkCore;

namespace FSCM.Persistence.DeliveryWaves;

public sealed partial class DeliveryPlanningStore
{
    public async Task<DeliveryBillingView?> BillingAsync(Guid id, Guid actor, string role, CancellationToken ct) =>
        await BillingForAccessibleAsync(await Accessible(id, actor, role, ct), actor, role, ct);

    private async Task<DeliveryBillingView?> BillingForAccessibleAsync(SalesOrder order, Guid actor, string role, CancellationToken ct)
    {
        var id = order.ParentSalesOrderId ?? order.Id;
        if (!order.IsDemandOrder && !order.ParentSalesOrderId.HasValue) return null;
        var allowed = await DeliveryBillingReader.Visible(db, actor, role).AnyAsync(x => x.Id == id, ct);
        if (!allowed) return null;
        return (await DeliveryBillingReader.ReadAsync(db, [id], Today, true, ct)).GetValueOrDefault(id);
    }

    public async Task<BillingSummary[]> BillingStatusesAsync(Guid[] ids, Guid actor, string role, CancellationToken ct)
    {
        if (ids.Length > 100) throw OrderOperationException.Conflict("Mỗi lần xem tối đa 100 đơn.");
        var allowed = await DeliveryBillingReader.Visible(db, actor, role).Where(o => ids.Contains(o.Id)).Select(o => o.Id).ToArrayAsync(ct);
        return (await DeliveryBillingReader.ReadSummariesAsync(db, allowed, Today, ct)).Values.ToArray();
    }
}

internal static class DeliveryBillingReader
{
    internal static async Task<Dictionary<Guid, BillingSummary>> ReadSummariesAsync(
        AppDbContext db, Guid[] ids, DateOnly today, CancellationToken ct)
    {
        var views = await ReadAsync(db, ids, today, false, ct);
        var result = views.ToDictionary(x => x.Key, x => new BillingSummary(x.Key,
            x.Value.FulfillmentStatus, x.Value.PaymentStatus, x.Value.PurchaseOrderCode,
            x.Value.QuotedAmount, x.Value.QuoteStatus));
        if (ids.Length == 0) return result;

        // Legacy SOs have no billing agreement/invoice. Read their existing DO ledgers;
        // never manufacture an invoice or write the aggregate back onto the root SO.
        var closed = await db.SalesOrderRecords.AsNoTracking().Where(o => ids.Contains(o.Id) && o.IsDemandOrder &&
            (o.Status == OrderStatuses.Delivered || o.Status == OrderStatuses.Completed))
            .Select(o => new { o.Id, o.Status })
            .ToArrayAsync(ct);
        var closedIds = closed.Select(o => o.Id).ToArray();
        if (closedIds.Length == 0) return result;
        var deliveries = await (from o in db.SalesOrderRecords.AsNoTracking()
            where o.ParentSalesOrderId.HasValue && closedIds.Contains(o.ParentSalesOrderId.Value) &&
                o.Status != OrderStatuses.Withdrawn && o.Status != OrderStatuses.QuoteRejected && o.Status != OrderStatuses.QuoteExpired
            join payment in db.PaymentRecords on o.Id equals payment.SalesOrderId into payments
            from p in payments.DefaultIfEmpty()
            select new { Root = o.ParentSalesOrderId!.Value,
                Amount = p != null ? (decimal?)p.AdjustedAmount : o.FinalPricePendingAllocation ? null : (decimal?)o.FinalAmount,
                Confirmed = p != null ? p.ConfirmedAmount : 0m,
                Due = p != null ? p.DueDate : null,
                Refunded = p != null ? db.ManualRefundRecords.Where(r => r.PaymentId == p.Id && r.Status == RefundStatuses.Refunded)
                    .Sum(r => (decimal?)r.Amount) ?? 0m : 0m }).ToArrayAsync(ct);
        foreach (var root in closed)
        {
            var rows = deliveries.Where(d => d.Root == root.Id).ToArray();
            // Missing prices are unknown, not a zero-valued completed order.
            if (rows.Length == 0 || rows.Any(d => !d.Amount.HasValue)) continue;
            var paid = rows.Sum(d => Math.Min(d.Amount!.Value, d.Confirmed));
            var amount = rows.Sum(d => d.Amount!.Value);
            var status = rows.Any(d => d.Confirmed - d.Amount!.Value - d.Refunded > 0) ? "RefundPending" :
                rows.Any(d => d.Amount > d.Confirmed && d.Due < today) ? "Overdue" :
                paid >= amount ? "Paid" : paid > 0 ? "PartiallyPaid" : "Unpaid";
            result[root.Id] = result.TryGetValue(root.Id, out var current)
                ? current with { DeliveryAmount = amount, PaymentStatus = status }
                : new BillingSummary(root.Id, root.Status,
                    status, null, 0, "NotApplicable", amount);
        }
        return result;
    }

    // Apply commercial status before cursor paging. Technical states remain available
    // for operations on legacy orders and individual executions.
    internal static IQueryable<SalesOrder> Filter(AppDbContext db, IQueryable<SalesOrder> orders, string? filter)
    {
        if (string.IsNullOrWhiteSpace(filter)) return orders;
        var legacy = filter is OrderStatuses.Delivering or OrderStatuses.Delivered or OrderStatuses.Completed
            ? filter : filter == "Cancelled" ? OrderStatuses.Withdrawn : null;
        var children = db.SalesOrderRecords.Where(x => x.Status != OrderStatuses.Withdrawn &&
            x.Status != OrderStatuses.QuoteExpired && x.Status != OrderStatuses.QuoteRejected);
        // Home badges count distinct root orders with an action, even when another
        // delivery on the same PO already has a receipt.
        if (filter == "AwaitingRetailerConfirmation")
            return orders.Where(o => o.Status != OrderStatuses.Withdrawn &&
                (o.Status == OrderStatuses.Quoted && !o.IsDemandOrder ||
                db.DeliveryPlans.Any(p => p.SalesOrderId == o.Id && p.Status == "Approved") ||
                children.Any(c => c.ParentSalesOrderId == o.Id && c.Status == OrderStatuses.Quoted && c.ReviewedAt != null)));
        if (filter == "AwaitingPrepayment")
            return orders.Where(o => o.Status == OrderStatuses.PaymentPending ||
                children.Any(c => c.ParentSalesOrderId == o.Id && c.Status == OrderStatuses.PaymentPending &&
                    c.PaymentMethod == OrderPaymentMethods.Prepaid));
        if (filter == "AwaitingReceipt")
            return orders.Where(o => o.Status == OrderStatuses.Delivering ||
                children.Any(c => c.ParentSalesOrderId == o.Id && c.Status == OrderStatuses.Delivering));
        var balances = from line in db.SalesOrderLineRecords
            join plan in db.DeliveryPlans on line.SalesOrderId equals plan.SalesOrderId
            let closed = db.Set<DeliveryDemandCancellation>().Where(c => c.DeliveryPlanId == plan.Id && c.ProductId == line.ProductId)
                .Sum(c => (decimal?)c.Quantity) ?? 0
            let received = (from i in db.Set<DeliveryInvoice>() join l in db.Set<DeliveryInvoiceLine>() on i.Id equals l.InvoiceId
                where i.SalesOrderId == line.SalesOrderId && l.ProductId == line.ProductId select (decimal?)l.Quantity).Sum() ?? 0
            select new { line.SalesOrderId, closed, Due = line.OrderedQuantity - received - closed };
        // List tabs: "Active" = not yet delivered or closed, "History" = the rest.
        if (filter is OrderListGroups.Active or OrderListGroups.History)
        {
            var activeStatuses = new[] { OrderStatuses.Allocating, OrderStatuses.AwaitingAllocationApproval,
                OrderStatuses.Quoted, OrderStatuses.PaymentPending, OrderStatuses.ConvertedToPo,
                OrderStatuses.Picking, OrderStatuses.Issued, OrderStatuses.Delivering };
            // A demand order with a billing agreement follows its fulfillment, not its own status.
            var active = orders.Where(o =>
                o.IsDemandOrder && db.Set<DeliveryBillingAgreement>().Any(a => a.SalesOrderId == o.Id)
                    ? o.Status != OrderStatuses.Withdrawn && balances.Any(b => b.SalesOrderId == o.Id && b.Due > 0)
                    : activeStatuses.Contains(o.Status));
            return filter == OrderListGroups.Active
                ? active
                : orders.Where(o => !active.Select(x => x.Id).Contains(o.Id));
        }
        var matching = from agreement in db.Set<DeliveryBillingAgreement>()
            join o in db.SalesOrderRecords on agreement.SalesOrderId equals o.Id
            let done = !balances.Any(b => b.SalesOrderId == o.Id && b.Due > 0)
            let state = o.Status == OrderStatuses.Withdrawn ? "Cancelled" :
                done && balances.Any(b => b.SalesOrderId == o.Id && b.closed > 0) ? "ShortClosed" :
                done && o.Status == OrderStatuses.Completed ? "Completed" : done ? "Delivered" :
                db.Set<DeliveryInvoice>().Any(i => i.SalesOrderId == o.Id) ? "PartiallyDelivered" :
                children.Any(c => c.ParentSalesOrderId == o.Id && c.Status == OrderStatuses.Delivering) ? "Delivering" :
                children.Any(c => c.ParentSalesOrderId == o.Id) ? "Processing" :
                agreement.AcceptedRevision != null ? "Scheduled" : "Planning"
            where state == filter select o.Id;
        return orders.Where(o => matching.Contains(o.Id) || legacy != null && o.Status == legacy &&
            !db.Set<DeliveryBillingAgreement>().Any(a => a.SalesOrderId == o.Id));
    }

    internal static Task<bool> HasOutstandingRefundAsync(AppDbContext db, Guid root, CancellationToken ct) =>
        (from child in db.SalesOrderRecords join p in db.PaymentRecords on child.Id equals p.SalesOrderId
         where child.ParentSalesOrderId == root && p.ConfirmedAmount > p.AdjustedAmount &&
             p.ConfirmedAmount - p.AdjustedAmount > (db.ManualRefundRecords.Where(r =>
                 r.PaymentId == p.Id && r.Status == RefundStatuses.Refunded).Sum(r => (decimal?)r.Amount) ?? 0)
         select p.Id).AnyAsync(ct);

    internal static async Task SyncPurchaseAsync(AppDbContext db, Guid root, DateTimeOffset now, CancellationToken ct)
    {
        var poId = await db.Set<DeliveryBillingAgreement>().Where(a => a.SalesOrderId == root)
            .Select(a => a.PurchaseOrderId).SingleOrDefaultAsync(ct);
        if (!poId.HasValue) return;
        // Serialize sibling deliveries before rolling up the quantities across all DOs.
        if (db.Database.CurrentTransaction != null)
            await db.Database.ExecuteSqlInterpolatedAsync($"SELECT 1 FROM \"PURCHASE_ORDER\" WHERE \"Id\" = {poId.Value} FOR UPDATE", ct);
        var summary = (await ReadAsync(db, [root], DateOnly.FromDateTime(now.ToOffset(TimeSpan.FromHours(7)).DateTime), false, ct))
            .GetValueOrDefault(root);
        if (summary == null) return;
        var status = summary.FulfillmentStatus switch
        {
            "Planning" or "Processing" or "Scheduled" => "Issued",
            var other => other
        };
        var po = await db.PurchaseOrderRecords.SingleAsync(p => p.Id == poId.Value, ct);
        if (po.Status == status) return;
        po.Status = status;
        po.UpdatedAt = now;
        po.Version++;
        await db.SaveChangesAsync(ct);
    }

    internal static IQueryable<SalesOrder> Visible(AppDbContext db, Guid actor, string role)
    {
        var query = db.SalesOrderRecords.AsNoTracking().Where(x => x.IsDemandOrder);
        return role switch
        {
            SystemRoles.Admin or SystemRoles.Operator => query,
            SystemRoles.Sales => query.Where(x => x.CreatedByUserId == actor),
            SystemRoles.SalesManager => query.Where(x => ReportingScopeQueries.ManagedGroups(db, actor).Any(g => g.Id == x.SalesGroupId)),
            SystemRoles.Retailer => query.Where(x => db.RetailerRecords.Any(r => r.Id == x.RetailerId && r.UserAccountId == actor)),
            _ => query.Where(x => false)
        };
    }

    internal static async Task<Dictionary<Guid, DeliveryBillingView>> ReadAsync(AppDbContext db, Guid[] ids, DateOnly today,
        bool details, CancellationToken ct)
    {
        Dictionary<Guid, DeliveryBillingView> result = [];
        if (ids.Length == 0) return result;
        var roots = await (from a in db.Set<DeliveryBillingAgreement>().AsNoTracking()
            join order in db.SalesOrderRecords on a.SalesOrderId equals order.Id
            join plan in db.DeliveryPlans on a.SalesOrderId equals plan.SalesOrderId
            where ids.Contains(a.SalesOrderId)
            let offered = plan.Status == "Approved"
            select new { order.Id, order.Status, order.OrderCode, a.AcceptedRevision, offered,
                Po = db.PurchaseOrderRecords.Where(x => x.Id == a.PurchaseOrderId).Select(x => x.PurchaseOrderCode).SingleOrDefault(),
                Json = db.Set<DeliveryBillingRevision>().Where(v => v.SalesOrderId == order.Id &&
                    v.Revision == (offered ? a.OfferedRevision : a.AcceptedRevision)).Select(v => v.PricesJson).SingleOrDefault()
            }).ToArrayAsync(ct);
        if (roots.Length == 0) return result;
        var demand = await (from line in db.SalesOrderLineRecords
            join plan in db.DeliveryPlans on line.SalesOrderId equals plan.SalesOrderId
            where ids.Contains(line.SalesOrderId)
            select new { line.SalesOrderId, line.ProductId, line.OrderedQuantity,
                Closed = db.Set<DeliveryDemandCancellation>().Where(c => c.DeliveryPlanId == plan.Id && c.ProductId == line.ProductId)
                    .Sum(c => (decimal?)c.Quantity) ?? 0 }).ToArrayAsync(ct);
        var children = await db.SalesOrderRecords.AsNoTracking().Where(o => o.ParentSalesOrderId.HasValue &&
            ids.Contains(o.ParentSalesOrderId.Value) && o.Status != OrderStatuses.Withdrawn &&
            o.Status != OrderStatuses.QuoteRejected && o.Status != OrderStatuses.QuoteExpired)
            .Select(o => new { o.Id, o.ParentSalesOrderId, o.OrderCode, o.Status }).ToArrayAsync(ct);
        var received = await (from i in db.Set<DeliveryInvoice>() join l in db.Set<DeliveryInvoiceLine>() on i.Id equals l.InvoiceId
            where ids.Contains(i.SalesOrderId) group l by new { i.SalesOrderId, l.ProductId } into g
            select new { g.Key.SalesOrderId, g.Key.ProductId, Qty = g.Sum(x => x.Quantity) }).ToArrayAsync(ct);
        var query = db.Set<DeliveryInvoice>().AsNoTracking().Where(x => ids.Contains(x.SalesOrderId));
        var invoices = await (details ? query.Include(x => x.Lines) : query).OrderBy(x => x.IssuedAt).ToArrayAsync(ct);
        var keys = children.Select(x => x.Id).ToArray();
        var balances = await db.PaymentRecords.AsNoTracking().Where(p => keys.Contains(p.SalesOrderId))
            .Select(p => new { p.Id, p.SalesOrderId, p.Method, p.ConfirmedAmount, p.AdjustedAmount, p.DueDate,
                Refunded = db.ManualRefundRecords.Where(r => r.PaymentId == p.Id && r.Status == RefundStatuses.Refunded)
                    .Sum(r => (decimal?)r.Amount) ?? 0 }).ToArrayAsync(ct);
        foreach (var root in roots)
        {
            var signed = BillingSnapshots.Read(root.Json);
            var orders = children.Where(x => x.ParentSalesOrderId == root.Id).ToDictionary(x => x.Id);
            var ledger = balances.Where(p => orders.ContainsKey(p.SalesOrderId)).ToDictionary(p => p.Id);
            var billed = invoices.Where(i => i.SalesOrderId == root.Id).Select(i =>
            {
                var p = ledger[i.PaymentId];
                var net = Math.Min(i.Amount, p.AdjustedAmount);
                var paid = Math.Min(net, p.ConfirmedAmount);
                var credit = Math.Max(0, p.ConfirmedAmount - net - p.Refunded);
                var status = credit > 0 ? "RefundPending" : net <= paid ? "Paid" :
                    p.DueDate < today ? "Overdue" : paid > 0 ? "PartiallyPaid" : "Unpaid";
                return new DeliveryInvoiceView(i.Id, i.InvoiceCode, i.ExecutionOrderId, orders[i.ExecutionOrderId].OrderCode,
                    i.IssuedAt, "Issued", p.Method, status, p.DueDate, i.Amount, paid, net - paid, credit,
                    i.Lines.OrderBy(l => l.Sku).ThenBy(l => l.BatchCode).Select(l => new DeliveryInvoiceItemView(
                        l.ProductId, l.Sku, l.BatchCode, l.Quantity, l.RemainingPercent, l.CeilingUnitPrice,
                        l.ActualUnitPrice, l.UnitPrice, l.Amount)).ToArray());
            }).ToArray();
            var rows = demand.Where(x => x.SalesOrderId == root.Id).ToArray();
            var delivered = received.Where(x => x.SalesOrderId == root.Id).ToDictionary(x => x.ProductId, x => x.Qty);
            var done = rows.Length > 0 && rows.All(x => delivered.GetValueOrDefault(x.ProductId) + x.Closed >= x.OrderedQuantity);
            var creditDue = ledger.Values.Sum(p => Math.Max(0, p.ConfirmedAmount - p.AdjustedAmount - p.Refunded));
            var outstanding = billed.Sum(x => x.OutstandingAmount);
            var paidAmount = billed.Sum(x => x.PaidAmount);
            var state = root.Status == OrderStatuses.Withdrawn ? "Cancelled" :
                done && rows.Any(x => x.Closed > 0) ? "ShortClosed" :
                done && root.Status == OrderStatuses.Completed && creditDue == 0 && outstanding == 0 ? "Completed" :
                done ? "Delivered" : delivered.Count > 0 ? "PartiallyDelivered" :
                orders.Values.Any(x => x.Status == OrderStatuses.Delivering) ? "Delivering" :
                orders.Count > 0 ? "Processing" : root.AcceptedRevision.HasValue ? "Scheduled" : "Planning";
            var payment = creditDue > 0 ? "RefundPending" : billed.Any(x => x.PaymentStatus == "Overdue") ? "Overdue" :
                billed.Length > 0 && outstanding == 0 ? "Paid" : paidAmount > 0 ? "PartiallyPaid" : "Unpaid";
            result[root.Id] = new(root.Po, root.OrderCode, state, payment,
                root.offered ? "Issued" : root.AcceptedRevision != null ? "Accepted" : "Draft",
                signed.Sum(l => l.ProjectedAmount), billed.Sum(x => x.Amount), paidAmount, outstanding, creditDue,
                details ? signed.Select(l => new DeliveryBillingLine(l.WaveId, l.ProductId, l.Sku, l.Quantity,
                    l.SourceKind, l.ProductionDate, l.ExpirationDate, l.DeliveryDate, l.BaseUnitPrice,
                    l.ExpirationDate == null ? null : l.RemainingPercent, l.CeilingUnitPrice, l.ProjectedAmount, l.MlorEligible)).ToArray() : [],
                billed);
        }
        return result;
    }
}
