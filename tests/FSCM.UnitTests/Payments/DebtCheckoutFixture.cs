using System.Text.Json;
using FSCM.Application.Features.Payments;
using FSCM.Domain.Authorization;
using FSCM.Domain.Entities;

namespace FSCM.UnitTests.Payments;

// The transaction spy executes callbacks, without simulating database rollback or locking.
internal sealed class DebtCheckoutFixture : IDisposable
{
    internal static readonly DateTimeOffset Now = new(2027, 1, 10, 17, 0, 0, TimeSpan.Zero);
    internal static readonly Guid User = Guid.Parse("91000000-0000-0000-0000-000000000001");
    internal static readonly Guid RetailerId = Guid.Parse("92000000-0000-0000-0000-000000000001");
    internal static readonly Guid PaymentId = Guid.Parse("93000000-0000-0000-0000-000000000001");
    internal static readonly Guid OrderId = Guid.Parse("94000000-0000-0000-0000-000000000001");
    internal static readonly Guid CheckoutId = Guid.Parse("95000000-0000-0000-0000-000000000001");
    internal static readonly Guid ReceiptId = Guid.Parse("96000000-0000-0000-0000-000000000001");
    private readonly CancellationTokenSource cancellation = new();
    internal CancellationToken Token => cancellation.Token;
    internal DebtStore Store { get; } = new();
    internal DebtGateway Gateway { get; } = new();
    internal RetailerDebtPayOsService Service => new(Store, Gateway, new Clock());
    internal DebtCheckoutFixture()
    {
        Store.Retailer = new Retailer { Id = RetailerId, UserAccountId = User, Name = "Cửa hàng An", Code = "RT-01" };
    }
    internal static ReceiptPaymentView Payment(string code = "DH-001", decimal adjusted = 1000m,
        decimal confirmed = 200m) => new(new Payment { Id = PaymentId, SalesOrderId = OrderId,
            Method = "Credit", Status = "PartiallyPaid", Amount = 1000m, AdjustedAmount = adjusted,
            ConfirmedAmount = confirmed, Version = 4, UpdatedAt = Now.AddDays(-1),
            FinalApprovedAt = Now.AddDays(-2), FinalApprovalReference = "APP-01" },
        new SalesOrder { Id = OrderId, RetailerId = RetailerId, OrderCode = code,
            ParentSalesOrderId = Guid.Parse("97000000-0000-0000-0000-000000000001"), Status = "Delivered" });
    internal RetailerDebtCheckoutView Seed(string status = "Pending")
    {
        var payment = Payment();
        if (status == "Paid")
        {
            payment.Payment.ConfirmedAmount = 1000m;
            payment.Payment.Status = "Paid";
            payment.Payment.PaidDate = new DateOnly(2027, 1, 11);
            payment.Payment.CollectionMethod = "BankTransfer";
        }
        var view = new RetailerDebtCheckoutView(new RetailerDebtPayOsCheckout {
            Id = CheckoutId, RetailerId = RetailerId, Amount = 800m, Status = status,
            PayOsOrderCode = 123456, PaymentLinkId = "link-debt", CheckoutUrl = "https://checkout.test/debt",
            QrCode = "qr-debt", OperationKey = "existing-key", Version = 2,
            CreatedAt = Now.AddHours(-1), UpdatedAt = Now.AddHours(-1) }, Store.Retailer!,
            [new RetailerDebtPayOsAllocation { Id = Guid.Parse("98000000-0000-0000-0000-000000000001"),
                CheckoutId = CheckoutId, PaymentId = PaymentId, Amount = 800m }], [payment]);
        Store.Views.Add(view);
        return view;
    }
    internal Task<RetailerDebtPayOsCheckoutResult> Create(CreateRetailerDebtPayOsCheckoutData? data = null,
        string key = "new-key", string role = SystemRoles.Retailer) => Service.CreateAsync(
            data ?? new("Selected", [PaymentId]), key, User, role, Token);
    internal Task<RetailerDebtPayOsCheckoutResult> Get(string role = SystemRoles.Retailer) =>
        Service.GetAsync(CheckoutId, User, role, Token);
    internal Task<RetailerDebtPayOsCheckoutResult> Cancel() => Service.CancelAsync(CheckoutId, User, Token);
    internal Task<IReadOnlyCollection<RetailerDebtPayOsCheckoutResult>> List() => Service.ListPendingAsync(User, Token);
    internal static PayOsVerifiedWebhook Webhook() => new("00", true, new(123456, 800,
        "CN DH-001", "", "REF-001", "2027-01-11 00:30:00", "VND", "link-debt", "00", "paid",
        null, null, null, null, null, null));
    internal Task<PayOsWebhookResult> Webhook(PayOsVerifiedWebhook data) => Service.HandleVerifiedWebhookAsync(data, Token);
    internal async Task Error(Func<Task> act, string code, string message)
    {
        var error = await Assert.ThrowsAsync<PaymentOperationException>(act);
        Assert.Equal(code, error.Code); Assert.Equal(message, error.Message);
    }
    internal void ReadOnly()
    {
        Assert.Empty(Store.Added); Assert.Empty(Store.Allocations); Assert.Empty(Store.Receipts);
        Assert.Empty(Store.ReceiptAllocations); Assert.Empty(Store.Audits);
        Assert.Equal(0, Store.Saves); Assert.Equal(0, Store.Transactions); Assert.Equal(0, Store.Clears);
        Assert.Empty(Gateway.Creates); Assert.Empty(Gateway.Cancels); Tokens();
    }
    internal void Tokens()
    {
        Assert.All(Store.Calls, call => Assert.Equal(Token, call.Token));
        Assert.All(Gateway.Tokens, token => Assert.Equal(Token, token));
    }
    internal static void Projected(RetailerDebtPayOsCheckoutResult result, RetailerDebtCheckoutView view)
    {
        var c = view.Checkout;
        Assert.Equal(c.Id, result.Id); Assert.Equal(c.Status, result.Status); Assert.Equal(c.Amount, result.Amount);
        Assert.Equal(c.PayOsOrderCode, result.PayOsOrderCode); Assert.Equal(c.PaymentLinkId, result.PaymentLinkId);
        Assert.Equal(c.CheckoutUrl, result.CheckoutUrl); Assert.Equal(c.QrCode, result.QrCode);
        Assert.Equal(c.PayOsExpiredAt, result.ExpiredAt); Assert.Equal(c.PayOsReference, result.PayOsReference);
        Assert.Equal(c.PaymentReceiptId, result.PaymentReceiptId); Assert.Equal(c.Version, result.Version);
        Assert.Equal(c.CreatedAt, result.CreatedAt); Assert.Equal(c.UpdatedAt, result.UpdatedAt);
        Assert.Equal(view.Allocations.Select(a => { var p = view.Payments.Single(p => p.Payment.Id == a.PaymentId);
            return new RetailerDebtCheckoutAllocationResult(a.PaymentId, p.Order.Id, p.Order.OrderCode, a.Amount);
        }).OrderBy(a => a.OrderCode, StringComparer.Ordinal), result.Allocations);
    }
    internal void Transition(RetailerDebtCheckoutView view, string status, string source, Guid? actor = null)
    {
        Assert.Equal(status, view.Checkout.Status); Assert.Equal(3, view.Checkout.Version);
        Assert.Equal(Now, view.Checkout.UpdatedAt); Assert.Equal(1, Store.Saves);
        Assert.Equal(1, Store.Transactions); Assert.Equal(1, Store.Clears);
        var audit = Assert.Single(Store.Audits); Assert.NotEqual(Guid.Empty, audit.Id);
        Assert.Equal(CheckoutId, audit.EntityId); Assert.Equal("RetailerDebtPayOsCheckout", audit.EntityName);
        Assert.Equal(actor, audit.UserAccountId); Assert.Equal(status, audit.Action); Assert.Equal(Now, audit.CreatedAt);
        using var json = JsonDocument.Parse(audit.NewValues!);
        Assert.Equal(source, json.RootElement.GetProperty("Source").GetString()); Tokens();
    }
    internal void Paid(RetailerDebtCheckoutView view, string reference = "REF-001",
        DateTimeOffset? paidAt = null)
    {
        var receipt = Assert.Single(Store.Receipts); Assert.NotEqual(Guid.Empty, receipt.Id);
        Assert.Equal("PT-20270111-0001", receipt.ReceiptCode); Assert.Equal(RetailerId, receipt.RetailerId);
        Assert.Equal(800m, receipt.ReceivedAmount); Assert.Equal(0m, receipt.UnappliedCreditAmount);
        Assert.Equal(PaymentReceiptStatus.Confirmed, receipt.Status); Assert.Equal(reference, receipt.Reference);
        Assert.Equal(paidAt ?? new DateTimeOffset(2027, 1, 11, 0, 30, 0, TimeSpan.FromHours(7)), receipt.ConfirmedAt);
        Assert.Equal("payos-debt:95000000000000000000000000000001", receipt.OperationKey);
        Assert.Equal(1, receipt.Version); Assert.Equal(Now, receipt.CreatedAt); Assert.Equal(Now, receipt.UpdatedAt);
        var allocation = Assert.Single(Store.ReceiptAllocations); Assert.NotEqual(Guid.Empty, allocation.Id);
        Assert.Equal(receipt.Id, allocation.PaymentReceiptId); Assert.Equal(PaymentId, allocation.PaymentId);
        Assert.Equal(800m, allocation.Amount); Assert.Equal(Now, allocation.CreatedAt);
        var payment = Assert.Single(view.Payments).Payment;
        Assert.Equal(1000m, payment.ConfirmedAmount); Assert.Equal("Paid", payment.Status);
        Assert.Equal("BankTransfer", payment.CollectionMethod); Assert.Equal(5, payment.Version);
        Assert.Equal(new DateOnly(2027, 1, 11), payment.PaidDate); Assert.Equal(Now, payment.UpdatedAt);
        Assert.Equal("Paid", view.Checkout.Status); Assert.Equal(3, view.Checkout.Version);
        Assert.Equal(reference, view.Checkout.PayOsReference); Assert.Equal(receipt.Id, view.Checkout.PaymentReceiptId);
        Assert.Equal(receipt.ConfirmedAt, view.Checkout.ConfirmedAt); Assert.Equal(Now, view.Checkout.UpdatedAt);
        Assert.Equal(64, view.Checkout.WebhookHash!.Length);
        var audit = Assert.Single(Store.Audits); Assert.Equal("Paid", audit.Action);
        Assert.Equal(CheckoutId, audit.EntityId); Assert.Equal("RetailerDebtPayOsCheckout", audit.EntityName);
        Assert.Equal(Now, audit.CreatedAt); Assert.Equal(receipt.Note, audit.Reason);
        using var json = JsonDocument.Parse(audit.NewValues!);
        Assert.Equal(receipt.Id, json.RootElement.GetProperty("ReceiptId").GetGuid());
        Assert.Equal(800m, json.RootElement.GetProperty("Amount").GetDecimal());
        Assert.Equal(1, Store.Saves); Assert.Equal(1, Store.Transactions); Assert.Equal(1, Store.Clears);
        Tokens();
    }
    public void Dispose() => cancellation.Dispose();
    private sealed class Clock : TimeProvider { public override DateTimeOffset GetUtcNow() => Now; }
}

internal sealed class DebtStore : IRetailerDebtPayOsStore
{
    internal Retailer? Retailer { get; set; }
    internal List<RetailerDebtCheckoutView> Views { get; } = [];
    internal IReadOnlyCollection<ReceiptPaymentView> Collectible { get; set; } = [];
    internal IReadOnlyCollection<RetailerDebtPayOsCheckout>? Pending { get; set; }
    internal Exception? ListFailure { get; set; }
    internal Exception? TransactionFailure { get; set; }
    internal Action? BeforeTransaction { get; set; }
    internal List<(string Method, object? Argument, CancellationToken Token)> Calls { get; } = [];
    internal List<RetailerDebtPayOsCheckout> Added { get; } = [];
    internal List<RetailerDebtPayOsAllocation> Allocations { get; } = [];
    internal List<PaymentReceipt> Receipts { get; } = [];
    internal List<PaymentReceiptAllocation> ReceiptAllocations { get; } = [];
    internal List<AuditLog> Audits { get; } = [];
    internal int Transactions { get; private set; }
    internal int Saves { get; private set; }
    internal int Clears { get; private set; }
    public Task LockComplaintStateAsync(CancellationToken ct)
    { Calls.Add((nameof(LockComplaintStateAsync), null, ct)); return Task.CompletedTask; }
    public Task<Retailer?> FindRetailerByUserAsync(Guid id, CancellationToken ct)
    { Calls.Add((nameof(FindRetailerByUserAsync), id, ct)); return Task.FromResult(Retailer?.UserAccountId == id ? Retailer : null); }
    public Task<Retailer?> FindRetailerByIdAsync(Guid id, CancellationToken ct)
    { Calls.Add((nameof(FindRetailerByIdAsync), id, ct)); return Task.FromResult(Retailer?.Id == id ? Retailer : null); }
    public Task<IReadOnlyCollection<ReceiptPaymentView>> ListCollectibleForUpdateAsync(Guid id, IReadOnlyCollection<Guid>? ids, CancellationToken ct)
    {
        Calls.Add((nameof(ListCollectibleForUpdateAsync), (id, ids?.ToArray()), ct));
        return Task.FromResult<IReadOnlyCollection<ReceiptPaymentView>>(Collectible.Where(p =>
            p.Order.RetailerId == id && (ids is not { Count: > 0 } || ids.Contains(p.Payment.Id))).ToArray());
    }
    public Task<IReadOnlyCollection<RetailerDebtPayOsCheckout>> ListPendingForPaymentsAsync(Guid id, IReadOnlyCollection<Guid>? ids, CancellationToken ct)
    {
        Calls.Add((nameof(ListPendingForPaymentsAsync), (id, ids?.ToArray()), ct));
        if (ListFailure is not null) throw ListFailure;
        return Task.FromResult(Pending ?? (IReadOnlyCollection<RetailerDebtPayOsCheckout>)[]);
    }
    public Task<RetailerDebtCheckoutView?> FindByOperationKeyAsync(string key, bool update, CancellationToken ct)
    { Calls.Add((nameof(FindByOperationKeyAsync), (key, update), ct)); return Task.FromResult(Views.SingleOrDefault(x => x.Checkout.OperationKey == key)); }
    public Task<RetailerDebtCheckoutView?> FindByPayOsOrderCodeAsync(long code, bool update, CancellationToken ct)
    { Calls.Add((nameof(FindByPayOsOrderCodeAsync), (code, update), ct)); return Task.FromResult(Views.SingleOrDefault(x => x.Checkout.PayOsOrderCode == code)); }
    public Task<RetailerDebtCheckoutView?> FindByIdForRetailerAsync(Guid id, Guid retailerId, CancellationToken ct)
    { Calls.Add((nameof(FindByIdForRetailerAsync), (id, retailerId), ct)); return Task.FromResult(Views.SingleOrDefault(x => x.Checkout.Id == id && x.Checkout.RetailerId == retailerId)); }
    public Task<RetailerDebtCheckoutView?> FindByIdAsync(Guid id, CancellationToken ct)
    { Calls.Add((nameof(FindByIdAsync), id, ct)); return Task.FromResult(Views.SingleOrDefault(x => x.Checkout.Id == id)); }
    public void AddCheckout(RetailerDebtPayOsCheckout checkout)
    { Added.Add(checkout); Views.Add(new(checkout, Retailer!, [], [])); }
    public void AddAllocations(IEnumerable<RetailerDebtPayOsAllocation> allocations)
    {
        Allocations.AddRange(allocations);
        foreach (var checkout in Added)
        {
            var index = Views.FindIndex(v => v.Checkout.Id == checkout.Id);
            var rows = Allocations.Where(a => a.CheckoutId == checkout.Id).ToArray();
            Views[index] = Views[index] with { Allocations = rows,
                Payments = Collectible.Where(p => rows.Any(a => a.PaymentId == p.Payment.Id)).ToArray() };
        }
    }
    public Task<string> NextReceiptCodeAsync(DateTimeOffset at, CancellationToken ct)
    { Calls.Add((nameof(NextReceiptCodeAsync), at, ct)); return Task.FromResult("PT-20270111-0001"); }
    public void AddReceipt(PaymentReceipt receipt, IEnumerable<PaymentReceiptAllocation> allocations)
    { Receipts.Add(receipt); ReceiptAllocations.AddRange(allocations); }
    public void AddAuditLog(AuditLog audit) => Audits.Add(audit);
    public Task SaveChangesAsync(CancellationToken ct)
    { Calls.Add((nameof(SaveChangesAsync), null, ct)); Saves++; return Task.CompletedTask; }
    public async Task ExecuteInTransactionAsync(Func<CancellationToken, Task> operation, CancellationToken ct)
    { Calls.Add((nameof(ExecuteInTransactionAsync), null, ct)); Transactions++; BeforeTransaction?.Invoke(); if (TransactionFailure is not null) throw TransactionFailure; await operation(ct); }
    public void ClearTracking() => Clears++;
}

internal sealed class DebtGateway : IPayOsGateway
{
    internal List<PayOsCreateLinkData> Creates { get; } = [];
    internal List<long> Polls { get; } = [];
    internal List<(long, string)> Cancels { get; } = [];
    internal List<CancellationToken> Tokens { get; } = [];
    internal string Status { get; set; } = "PENDING";
    internal Exception? PollFailure { get; set; }
    internal Exception? CancelFailure { get; set; }
    internal Action? BeforeCancel { get; set; }
    internal bool InconsistentLink { get; set; }
    public Task<PayOsLinkData> CreatePaymentLinkAsync(PayOsCreateLinkData data, CancellationToken ct)
    { Creates.Add(data); Tokens.Add(ct); return Task.FromResult(new PayOsLinkData(data.OrderCode, InconsistentLink ? data.Amount + 1 : data.Amount, "link-new", "https://checkout.test/new", "qr-new", "PENDING", data.ExpiredAt)); }
    public Task<PayOsVerifiedWebhook> VerifyWebhookAsync(PayOsWebhookEnvelope webhook, CancellationToken ct) =>
        throw new InvalidOperationException("This service accepts an already verified webhook.");
    public Task<PayOsPaymentLinkStatus> GetPaymentLinkStatusAsync(long code, CancellationToken ct)
    { Polls.Add(code); Tokens.Add(ct); if (PollFailure is not null) throw PollFailure; return Task.FromResult(new PayOsPaymentLinkStatus(code, "link-debt", Status, null)); }
    public Task<PayOsPaymentLinkStatus> CancelPaymentLinkAsync(long code, string reason, CancellationToken ct)
    { Cancels.Add((code, reason)); Tokens.Add(ct); BeforeCancel?.Invoke(); if (CancelFailure is not null) throw CancelFailure; return Task.FromResult(new PayOsPaymentLinkStatus(code, "link-debt", "CANCELLED", null)); }
}
