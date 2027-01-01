using System.Text.Json;
using FSCM.Application.Features.Payments;
using FSCM.Domain.Entities;

namespace FSCM.UnitTests.Payments;

[Trait("ProductionMethod", "RetailerCreditPolicy.EnsureEligibleAsync(Retailer retailer, decimal additionalDebt, CancellationToken cancellationToken)")]
public sealed class RetailerCreditPolicyTests
{
    private static readonly DateTimeOffset Now = DateTimeOffset.Parse("2026-11-13T03:00:00Z");
    private static readonly Guid RetailerId = Guid.Parse("11111111-1111-1111-1111-111111111111");

    [Fact, Trait("CaseId", "CREDIT-01"), Trait("Classification", "N")]
    public async Task Seven_day_credit_sums_remaining_balances_instead_of_original_amounts()
    {
        var retailer = ApprovedRetailer(1_000_000m, 7);
        var store = new FakeStore([CreditView(retailer, 800_000m, 300_000m), CreditView(retailer, 200_000m, 100_000m)]);
        await Allow(retailer, store, 300_000m);
    }

    [Fact, Trait("CaseId", "CREDIT-02"), Trait("Classification", "N")]
    public async Task Cancelled_and_settled_receivables_do_not_block_thirty_day_credit()
    {
        var retailer = ApprovedRetailer(1_000_000m, 30);
        var cancelled = CreditView(retailer, 2_000_000m, 0m, new(2026, 11, 1));
        cancelled.Payment.Status = PaymentStatuses.Cancelled;
        var store = new FakeStore([cancelled,
            CreditView(retailer, 200_000m, 200_000m, new(2026, 11, 1)),
            CreditView(retailer, 100_000m, 150_000m, new(2026, 11, 1))]);
        await Allow(retailer, store, 900_000m);
    }

    [Fact, Trait("CaseId", "CREDIT-03"), Trait("Classification", "A")]
    public async Task Inactive_retailer_is_rejected_before_reading_or_writing_payments()
    {
        var retailer = ApprovedRetailer(1_000_000m);
        retailer.Status = "Inactive";
        await Reject(retailer, new FakeStore([]), 100_000m, 0);
    }

    [Fact, Trait("CaseId", "CREDIT-04"), Trait("Classification", "A")]
    public async Task Unapproved_credit_term_is_rejected_before_reading_payments() =>
        await Reject(ApprovedRetailer(1_000_000m, 15), new FakeStore([]), 100_000m, 0);

    [Fact, Trait("CaseId", "CREDIT-05"), Trait("Classification", "A")]
    public async Task Missing_approved_credit_limit_is_rejected_before_reading_payments() =>
        await Reject(ApprovedRetailer(0m), new FakeStore([]), 100_000m, 0);

    [Fact, Trait("CaseId", "CREDIT-06"), Trait("Classification", "A")]
    public async Task Nonpositive_commitment_is_rejected_before_reading_payments() =>
        await Reject(ApprovedRetailer(1_000_000m), new FakeStore([]), 0m, 0);

    [Fact, Trait("CaseId", "CREDIT-07"), Trait("Classification", "A")]
    public async Task A_store_failure_propagates_without_writing_or_mutating_the_retailer()
    {
        var retailer = ApprovedRetailer(1_000_000m);
        var failure = new InvalidOperationException("credit-read-unavailable");
        var store = new FakeStore([]) { Failure = failure };
        var before = JsonSerializer.Serialize(retailer);
        using var cancellation = new CancellationTokenSource();
        var policy = new RetailerCreditPolicy(store, new FixedTimeProvider(Now));

        var actual = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            policy.EnsureEligibleAsync(retailer, 100_000m, cancellation.Token));

        Assert.Same(failure, actual);
        Assert.Equal(before, JsonSerializer.Serialize(retailer));
        AssertRead(store, cancellation.Token, 1);
    }

    [Fact, Trait("CaseId", "CREDIT-08"), Trait("Classification", "B")]
    public async Task One_VND_above_the_available_limit_is_rejected()
    {
        var retailer = ApprovedRetailer(1_000_000m);
        await Reject(retailer, new FakeStore([CreditView(retailer, 800_000m)]), 200_001m, 1);
    }

    [Fact, Trait("CaseId", "CREDIT-09"), Trait("Classification", "B")]
    public async Task Exactly_the_available_limit_is_allowed_on_the_receivable_due_date()
    {
        var retailer = ApprovedRetailer(1_000_000m);
        await Allow(retailer, new FakeStore([CreditView(retailer, 800_000m, dueDate: new(2026, 11, 13))]), 200_000m);
    }

    [Fact, Trait("CaseId", "CREDIT-10"), Trait("Classification", "B")]
    public async Task A_receivable_becomes_overdue_at_Vietnam_midnight_even_while_UTC_is_the_previous_day()
    {
        var retailer = ApprovedRetailer(1_000_000m);
        var store = new FakeStore([CreditView(retailer, 100_000m, dueDate: new(2026, 11, 12))]);
        await Reject(retailer, store, 100_000m, 1, DateTimeOffset.Parse("2026-11-12T17:00:00Z"));
    }

    private static async Task Allow(Retailer retailer, FakeStore store, decimal additional)
    {
        var before = JsonSerializer.Serialize(new { retailer, store.Payments });
        using var cancellation = new CancellationTokenSource();
        var policy = new RetailerCreditPolicy(store, new FixedTimeProvider(Now));

        await policy.EnsureEligibleAsync(retailer, additional, cancellation.Token);

        AssertRead(store, cancellation.Token, 1);
        Assert.Equal(before, JsonSerializer.Serialize(new { retailer, store.Payments }));
    }

    private static async Task Reject(Retailer retailer, FakeStore store, decimal additional, int reads, DateTimeOffset? now = null)
    {
        var before = JsonSerializer.Serialize(new { retailer, store.Payments });
        using var cancellation = new CancellationTokenSource();
        var policy = new RetailerCreditPolicy(store, new FixedTimeProvider(now ?? Now));

        var error = await Assert.ThrowsAsync<PaymentOperationException>(() =>
            policy.EnsureEligibleAsync(retailer, additional, cancellation.Token));

        Assert.Equal("conflict", error.Code);
        AssertRead(store, cancellation.Token, reads);
        Assert.Equal(before, JsonSerializer.Serialize(new { retailer, store.Payments }));
    }

    private static void AssertRead(FakeStore store, CancellationToken token, int reads)
    {
        Assert.Equal(reads, store.Reads);
        if (reads == 0) return;
        Assert.Equal(RetailerId, store.RequestedRetailer);
        Assert.Equal(token, store.RequestedToken);
    }

    private static Retailer ApprovedRetailer(decimal creditLimit, int term = 14) => new()
    {
        Id = RetailerId, Status = "Active", CreditTermDays = term, CreditLimit = creditLimit
    };

    private static PaymentView CreditView(Retailer retailer, decimal adjustedAmount, decimal confirmedAmount = 0m,
        DateOnly? dueDate = null) => new(
        new Payment { Method = "Credit", Status = PaymentStatuses.Unpaid, Amount = adjustedAmount,
            AdjustedAmount = adjustedAmount, ConfirmedAmount = confirmedAmount, DueDate = dueDate },
        new SalesOrder { RetailerId = retailer.Id }, retailer);

    // Every non-read boundary fails immediately: rejection and success must never persist anything.
    private sealed class FakeStore(IReadOnlyCollection<PaymentView> payments) : IPaymentStore
    {
        public IReadOnlyCollection<PaymentView> Payments { get; } = payments;
        public int Reads { get; private set; }
        public Guid RequestedRetailer { get; private set; }
        public CancellationToken RequestedToken { get; private set; }
        public Exception? Failure { get; init; }
        public Task<IReadOnlyCollection<PaymentView>> ListCreditForRetailerAsync(Guid retailerId, CancellationToken cancellationToken)
        {
            Reads++;
            RequestedRetailer = retailerId;
            RequestedToken = cancellationToken;
            return Failure is null ? Task.FromResult(Payments) : Task.FromException<IReadOnlyCollection<PaymentView>>(Failure);
        }
        public Task<PaymentView?> FindByOrderAsync(Guid id, bool update, CancellationToken ct) => throw new NotSupportedException();
        public Task<PaymentView?> FindByOperationKeyAsync(string key, CancellationToken ct) => throw new NotSupportedException();
        public Task<PaymentView?> FindByPayOsOrderCodeAsync(long code, bool update, CancellationToken ct) => throw new NotSupportedException();
        public Task<IReadOnlyCollection<PaymentView>> ListAsync(Guid actor, string role, CancellationToken ct) => throw new NotSupportedException();
        public Task<bool> CanViewAsync(PaymentView view, Guid actor, string role, CancellationToken ct) => throw new NotSupportedException();
        public void Add(Payment payment) => throw new NotSupportedException();
        public void AddReceipt(PaymentReceipt receipt, PaymentReceiptAllocation allocation) => throw new NotSupportedException();
        public Task<string> NextReceiptCodeAsync(DateTimeOffset at, CancellationToken ct) => throw new NotSupportedException();
        public void AddAuditLog(AuditLog audit) => throw new NotSupportedException();
        public Task SaveChangesAsync(CancellationToken ct) => throw new NotSupportedException();
        public Task ExecuteInTransactionAsync(Func<CancellationToken, Task> action, CancellationToken ct) => throw new NotSupportedException();
        public void ClearTracking() => throw new NotSupportedException();
    }

    private sealed class FixedTimeProvider(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }
}
