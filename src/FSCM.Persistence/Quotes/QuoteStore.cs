using FSCM.Application.Features.Quotes;
using FSCM.Application.Features.AllocationRuns;
using FSCM.Application.Features.Inventory;
using FSCM.Application.Features.Orders;
using FSCM.Domain.Allocation;
using FSCM.Domain.Entities;
using FSCM.Persistence.DbContexts;
using Microsoft.EntityFrameworkCore;

namespace FSCM.Persistence.Quotes;

public sealed class QuoteStore(AppDbContext db) : IQuoteStore
{
    public async Task<T> ExecuteDecisionAsync<T>(Guid quoteId, Func<CancellationToken, Task<T>> operation, CancellationToken ct)
    {
        if (db.Database.CurrentTransaction is not null) return await operation(ct);
        T result = default!;
        QuoteOperationException? committedExpiry = null;
        await db.Database.CreateExecutionStrategy().ExecuteAsync(async () =>
        {
            db.ChangeTracker.Clear();
            await using var transaction = await db.Database.BeginTransactionAsync(ct);
            var retailerId = await (from quote in db.SalesOrderQuoteRecords
                join order in db.SalesOrderRecords on quote.SalesOrderId equals order.Id
                where quote.Id == quoteId select (Guid?)order.RetailerId).SingleOrDefaultAsync(ct);
            // Serialize credit commitments for a retailer: two DOs cannot both spend the
            // same remaining limit while independently accepting their quotations.
            if (retailerId.HasValue)
                _ = await db.RetailerRecords.FromSqlInterpolated($"SELECT * FROM \"RETAILER\" WHERE \"Id\" = {retailerId.Value} FOR UPDATE").ToArrayAsync(ct);
            try
            {
                result = await operation(ct);
                await transaction.CommitAsync(ct);
            }
            catch (QuoteOperationException expired) when (expired.PersistExpiry)
            {
                await transaction.CommitAsync(ct);
                committedExpiry = expired;
            }
            catch (DbUpdateConcurrencyException)
            {
                throw QuoteOperationException.Conflict("Báo giá hoặc công nợ đã thay đổi. Tải lại trước khi xác nhận.");
            }
        });
        db.ChangeTracker.Clear();
        if (committedExpiry is not null) throw committedExpiry;
        return result;
    }
    public async Task<QuoteView?> FindAsync(Guid id, bool forUpdate, CancellationToken ct)
    {
        if (!forUpdate)
        {
            return await Build(db.SalesOrderQuoteRecords.AsNoTracking().Where(item => item.Id == id))
                .SingleOrDefaultAsync(ct);
        }

        // Load mutable aggregates separately. Mixing tracked and no-tracking sources in a
        // projected join can leave the quote/order detached, causing an acceptance response
        // to reach the PO gate before the Accepted state has actually been persisted.
        var quote = await db.SalesOrderQuoteRecords.SingleOrDefaultAsync(item => item.Id == id, ct);
        if (quote is null) return null;
        var order = await db.SalesOrderRecords.SingleAsync(item => item.Id == quote.SalesOrderId, ct);
        var retailer = await db.RetailerRecords.AsNoTracking()
            .SingleAsync(item => item.Id == order.RetailerId, ct);
        var purchaseOrder = OrderRequestCodes.IsPending(order.OrderCode)
            ? await db.PurchaseOrderRecords.SingleOrDefaultAsync(item => item.SalesOrderId == order.Id, ct)
            : quote.PurchaseOrderId.HasValue
                ? await db.PurchaseOrderRecords.SingleOrDefaultAsync(item => item.Id == quote.PurchaseOrderId.Value, ct)
                : null;
        return new QuoteView(quote, order, retailer, purchaseOrder);
    }

    public async Task<IReadOnlyCollection<QuoteView>> ListForOrderAsync(Guid orderId, CancellationToken ct) =>
        (await Build(db.SalesOrderQuoteRecords.AsNoTracking().Where(x => x.SalesOrderId == orderId))
            .ToArrayAsync(ct)).OrderByDescending(row => row.Quote.RevisionNumber).ToArray();

    public async Task<IReadOnlyCollection<QuoteView>> ListForRunAsync(Guid runId, CancellationToken ct) =>
        await Build(db.SalesOrderQuoteRecords.AsNoTracking().Where(x => x.AllocationRunId == runId)).ToArrayAsync(ct);

    public Task<bool> CanRetailerAccessAsync(Guid quoteId, Guid userId, CancellationToken ct) =>
        (from quote in db.SalesOrderQuoteRecords
         join order in db.SalesOrderRecords on quote.SalesOrderId equals order.Id
         join retailer in db.RetailerRecords on order.RetailerId equals retailer.Id
         where quote.Id == quoteId && retailer.UserAccountId == userId
         select quote.Id).AnyAsync(ct);

    public Task<Payment?> FindPaymentByOrderAsync(Guid orderId, CancellationToken ct) =>
        db.PaymentRecords.SingleOrDefaultAsync(x => x.SalesOrderId == orderId, ct);

    public void Add(SalesOrderQuote quote) => db.SalesOrderQuoteRecords.Add(quote);
    public void AddPurchaseOrder(PurchaseOrder purchaseOrder) => db.PurchaseOrderRecords.Add(purchaseOrder);
    public void AddPayment(Payment payment) => db.PaymentRecords.Add(payment);
    public void AddHistory(OrderStatusHistory history) => db.OrderStatusHistoryRecords.Add(history);
    public Task SaveChangesAsync(CancellationToken ct) => db.SaveChangesAsync(ct);

    public Task<T> TransactAsync<T>(Func<CancellationToken, Task<T>> operation, CancellationToken ct) =>
        db.Database.CreateExecutionStrategy().ExecuteAsync(async () =>
        {
            db.ChangeTracker.Clear();
            await using var transaction = await db.Database.BeginTransactionAsync(System.Data.IsolationLevel.Serializable, ct);
            await db.Database.ExecuteSqlRawAsync("SELECT pg_advisory_xact_lock(867530912)", ct);
            var result = await operation(ct);
            await transaction.CommitAsync(ct);
            return result;
        });

    private IQueryable<Allocation> Tentative(Guid orderId) =>
        from allocation in db.AllocationRecords
        join line in db.SalesOrderLineRecords on allocation.SalesOrderLineId equals line.Id
        where line.SalesOrderId == orderId && allocation.Status == AllocationInventoryStatuses.Tentative
        select allocation;

    public async Task ClearPurchaseOrderPlanAsync(Guid orderId, CancellationToken ct)
    {
        foreach (var row in await Tentative(orderId).ToArrayAsync(ct)) row.Status = AllocationInventoryStatuses.Released;
    }

    public async Task<bool> ReservePurchaseOrderAsync(Guid orderId, Guid actor, string reference, DateTimeOffset now,
        CancellationToken ct)
    {
        var rows = await (from allocation in Tentative(orderId)
            join balance in db.InventoryBalanceRecords on allocation.BatchId equals balance.BatchId
            join batch in db.BatchRecords on allocation.BatchId equals batch.Id
            join warehouse in db.WarehouseRecords on batch.WarehouseId equals warehouse.Id
            select new { Allocation = allocation, Balance = balance, Batch = batch, warehouse.IsActive }).ToArrayAsync(ct);
        if (rows.Length == 0) return false;
        var batchIds = rows.Select(row => row.Batch.Id).Distinct().ToArray();
        var locked = await db.InventoryLockRecords.Where(row => batchIds.Contains(row.BatchId) && row.Status == "Active")
            .GroupBy(row => row.BatchId).Select(group => new { Id = group.Key, Quantity = group.Sum(row => row.LockedQuantity) })
            .ToDictionaryAsync(row => row.Id, row => row.Quantity, ct);
        var recalled = await db.RecallHeldBatches.Where(row => batchIds.Contains(row.Id)).Select(row => row.Id).ToArrayAsync(ct);
        var planningHolds = await FSCM.Persistence.DeliveryWaves.DeliveryInventoryHolds.ReadAsync(db, null, ct,
            now, includeTentatives: true, excludeOrder: orderId);
        var groups = rows.GroupBy(row => row.Batch.Id).ToArray();
        foreach (var group in groups)
        {
            var item = group.First();
            if (!item.IsActive || item.Batch.ExpiryStatus == BatchExpiryStatuses.Expired ||
                BatchExpiration.ExclusiveEnd(item.Batch.ExpirationDate) <= now || recalled.Contains(group.Key) ||
                group.Sum(row => row.Allocation.AllocatedQuantity) > item.Balance.AvailableQuantity - locked.GetValueOrDefault(group.Key) -
                    planningHolds.Where(x => x.BatchId == group.Key).Sum(x => x.Quantity))
                return false;
        }
        foreach (var group in groups)
        {
            var balance = group.First().Balance;
            foreach (var row in group)
            {
                var allocation = row.Allocation;
                allocation.Status = AllocationInventoryStatuses.Reserved;
                balance.ReservedQuantity += allocation.AllocatedQuantity;
                balance.AvailableQuantity = balance.PhysicalQuantity - balance.ReservedQuantity;
                db.ReservationRecords.Add(new()
                {
                    Id = Guid.NewGuid(), AllocationId = allocation.Id, BatchId = group.Key,
                    Quantity = allocation.AllocatedQuantity, Status = ReservationStatuses.Active, ReservedAt = now
                });
                db.InventoryTransactionRecords.Add(new()
                {
                    Id = Guid.NewGuid(), BatchId = group.Key, WarehouseId = allocation.WarehouseId, ProductId = row.Batch.ProductId,
                    CreatedByUserId = actor, TransactionType = InventoryTransactionTypes.OrderReserve,
                    SourceType = InventoryTransactionSourceTypes.Allocation, SourceId = allocation.Id, ReferenceCode = reference,
                    ReservedQuantityDelta = allocation.AllocatedQuantity, PhysicalQuantityAfter = balance.PhysicalQuantity,
                    ReservedQuantityAfter = balance.ReservedQuantity, AvailableQuantityAfter = balance.AvailableQuantity, OccurredAt = now
                });
            }
            balance.Version++;
            balance.UpdatedAt = now;
        }
        return true;
    }

    private IQueryable<QuoteView> Build(IQueryable<SalesOrderQuote> quotes) =>
        from quote in quotes
        join order in db.SalesOrderRecords.AsNoTracking() on quote.SalesOrderId equals order.Id
        join retailer in db.RetailerRecords.AsNoTracking() on order.RetailerId equals retailer.Id
        join po0 in db.PurchaseOrderRecords.AsNoTracking() on quote.PurchaseOrderId equals po0.Id into pos
        from po in pos.DefaultIfEmpty()
        select new QuoteView(quote, order, retailer, po);
}
