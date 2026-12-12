using FSCM.Domain.Entities;

namespace FSCM.Application.Features.Quotes;

public sealed record QuoteView(
    SalesOrderQuote Quote,
    SalesOrder Order,
    Retailer Retailer,
    PurchaseOrder? PurchaseOrder);

public interface IQuoteStore
{
    Task<T> ExecuteDecisionAsync<T>(Guid quoteId, Func<CancellationToken, Task<T>> operation, CancellationToken ct) => operation(ct);
    Task<QuoteView?> FindAsync(Guid id, bool forUpdate, CancellationToken cancellationToken);
    Task<IReadOnlyCollection<QuoteView>> ListForOrderAsync(Guid orderId, CancellationToken cancellationToken);
    Task<IReadOnlyCollection<QuoteView>> ListForRunAsync(Guid runId, CancellationToken cancellationToken);
    Task<bool> CanRetailerAccessAsync(Guid quoteId, Guid userId, CancellationToken cancellationToken);
    Task<Payment?> FindPaymentByOrderAsync(Guid orderId, CancellationToken cancellationToken);
    void Add(SalesOrderQuote quote);
    void AddPurchaseOrder(PurchaseOrder purchaseOrder);
    void AddPayment(Payment payment);
    void AddHistory(OrderStatusHistory history);
    Task SaveChangesAsync(CancellationToken cancellationToken);
    Task<T> TransactAsync<T>(Func<CancellationToken, Task<T>> operation, CancellationToken ct) => operation(ct);
    Task<bool> ReservePurchaseOrderAsync(Guid orderId, Guid actor, string reference, DateTimeOffset now, CancellationToken ct) =>
        throw new NotSupportedException();
    Task ClearPurchaseOrderPlanAsync(Guid orderId, CancellationToken ct) => Task.CompletedTask;
}
