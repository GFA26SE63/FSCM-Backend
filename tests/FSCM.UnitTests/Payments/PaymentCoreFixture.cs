using System.Globalization;
using System.Text.Json;
using FSCM.Application.Features.Payments;
using FSCM.Domain.Entities;

namespace FSCM.UnitTests.Payments;

internal sealed class PaymentCoreFixture : IDisposable
{
    internal static readonly DateTimeOffset Now = new(2027, 1, 10, 17, 0, 0, TimeSpan.Zero);
    internal static readonly DateOnly Today = new(2027, 1, 11);
    internal static readonly Guid PaymentId = Guid.Parse("f1000000-0000-0000-0000-000000000001");
    internal static readonly Guid OrderId = Guid.Parse("f2000000-0000-0000-0000-000000000001");
    internal static readonly Guid RetailerId = Guid.Parse("f3000000-0000-0000-0000-000000000001");
    internal static readonly Guid Sales = Guid.Parse("f4000000-0000-0000-0000-000000000001");
    internal static readonly Guid Actor = Guid.Parse("f5000000-0000-0000-0000-000000000001");
    internal static readonly Guid RetailerUser = Guid.Parse("f6000000-0000-0000-0000-000000000001");
    internal const string CollectHash = "76b97da3d11bb685e617d9ddf0eb85c90f3cb5ce62fdfe19cb40031b925ec983";
    internal const string FullLegacyHash = "cb6498f85188cf9da22e6a1d6e63c4fc7e888a047f275567fbff111903178340";
    internal const string ReceiptKey = "collect:BAC751C4D902D46CB0600E2F4D4062D08A7DB9F50719869761ACD19F8BCF3DAF";
    private readonly CancellationTokenSource cancellation = new();
    private readonly CultureInfo previousCulture = CultureInfo.CurrentCulture;
    internal CancellationToken Token => cancellation.Token;
    internal PaymentCoreStore Store { get; } = new();
    internal PaymentCoreGateway Gateway { get; } = new();
    // Explicitly exercises the supported constructor defaults for optional orchestration services.
    // Their configured integration with this command is not claimed to be covered by these units.
    internal PaymentService Service => new(Store, Gateway, new Clock());
    internal PaymentView View { get => Store.Current!; set => Store.Current = value; }
    internal PaymentCoreFixture()
    {
        CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;
        View = new(new Payment { Id = PaymentId, SalesOrderId = OrderId, Method = "Credit", Status = "PartiallyPaid",
            Amount = 1000m, AdjustedAmount = 1000m, ConfirmedAmount = 200m, Version = 3,
            FinalApprovedAt = Now.AddDays(-2), FinalApprovalReference = "APP-01", DeliveredDate = Today.AddDays(-1), DueDate = Today.AddDays(13),
            CreatedAt = Now.AddDays(-2), UpdatedAt = Now.AddDays(-1) },
            new SalesOrder { Id = OrderId, OrderCode = "DO-001", RetailerId = RetailerId,
                RetailerCodeSnapshot = "RT-001", RetailerNameSnapshot = "Cửa hàng An", CreatedByUserId = Sales,
                PaymentMethod = "Credit", CreditTermDays = 14, Status = "Delivered", FinalAmount = 1000m,
                Version = 5, CreatedAt = Now.AddDays(-3), UpdatedAt = Now.AddDays(-1) },
            new Retailer { Id = RetailerId, UserAccountId = RetailerUser, Code = "RT-001", Name = "Cửa hàng An", Status = "Active", CreditTermDays = 14 }) { InvoiceCode = "INV-001" };
    }
    internal static CollectPaymentData CollectData(decimal amount = 300m) => new(" BankTransfer ", 3, "  matched  ", "  FT-001  ", amount);
    internal Task<PaymentResult> Collect(CollectPaymentData? data = null, string role = "Operator", Guid? actor = null) =>
        Service.CollectAsync(OrderId, data ?? CollectData(), " collect-key ", actor ?? Actor, role, Token);
    internal static AdjustReceivableData AdjustData(decimal amount = 100m) => new(amount, "  matched  ", 3);
    internal Task<PaymentResult> Adjust(AdjustReceivableData? data = null, bool closed = false, string role = "Operator") =>
        Service.AdjustReceivableAsync(OrderId, data ?? AdjustData(), " adjust-key ", Actor, role, Token, closed);
    internal void Prepaid()
    {
        View.Payment.Method = "Prepaid"; View.Payment.Status = "Unpaid"; View.Payment.ConfirmedAmount = 0m; View.Payment.DeliveredDate = null;
        View.Payment.DueDate = null; View.Payment.PaidDate = null; View.Payment.CollectionMethod = null;
        View.Order.PaymentMethod = "Prepaid"; View.Order.Status = "PaymentPending"; View.Order.CreditTermDays = 0;
        View = View with { InvoiceCode = null };
    }
    internal void Link()
    { View.Payment.PayOsOrderCode = 123456; View.Payment.PayOsPaymentLinkId = "link-current"; View.Payment.PayOsLinkStatus = "PENDING";
        View.Payment.PayOsCheckoutUrl = "https://checkout.test/current"; View.Payment.PayOsQrCode = "qr-current"; }
    internal Task<PaymentResult> Switch(int version = 3, string role = "Operator") => Service.SwitchToCreditAsync(OrderId, version, Actor, role, Token);
    internal Task<PaymentResult> Get(bool reconcile = true, string role = "Operator") => Service.GetByOrderAsync(OrderId, Actor, role, Token, reconcile);
    internal Task<IReadOnlyCollection<PaymentResult>> List(string? status = null) => Service.ListAsync(Actor, "Operator", status, Token);
    internal Task<PayOsCheckoutResult> Checkout(int version = 3, string role = "Operator") => Service.CreatePayOsCheckoutAsync(OrderId, new(version), Actor, role, Token);
    internal static PayOsWebhookEnvelope WebhookInput() => new("00", "paid", true, new(123456, 1000, "FSCM DO-001", "", "REF-001",
        "2027-01-10 23:59:00", "VND", "link-current", "00", "paid", null, null, null, null, null, null), "fixture-signature");
    internal Task<PayOsWebhookResult> Webhook(PayOsWebhookEnvelope? input = null) => Service.HandlePayOsWebhookAsync(input ?? WebhookInput(), Token);
    internal Task Resolve(string reference = "REF-001", string note = "  done  ", string evidence = "  EV-001  ") =>
        Service.ResolvePayOsReconciliationAsync(reference, note, evidence, Actor, Token);
    internal PrepaidPayOsTransfer SeedTransfer(string? reason = "CheckoutMismatch", string reference = "REF-001")
    {
        var transfer = new PrepaidPayOsTransfer { PaymentId = PaymentId, Reference = reference, OrderCode = 123456, PaymentLinkId = "link-current",
            Amount = 1000, Currency = "VND", TransferredAt = Now.AddMinutes(-1), RecordedAt = Now.AddMinutes(-1), ExceptionReason = reason };
        Store.ExistingTransfers.Add(reference, transfer); return transfer;
    }
    internal static PaymentView Row(string code, DateOnly? due, string status = "Unpaid", decimal confirmed = 0m, decimal adjusted = 1000m)
    {
        var orderId = Guid.NewGuid(); var delivered = due?.AddDays(-14);
        return new(new Payment { Id = Guid.NewGuid(), SalesOrderId = orderId, Method = "Credit", Status = status,
            Amount = 1000m, AdjustedAmount = adjusted, ConfirmedAmount = confirmed, DueDate = due, DeliveredDate = delivered,
            PaidDate = status == "Paid" ? Today.AddDays(-1) : null, CollectionMethod = status == "Paid" ? "BankTransfer" : null,
            FinalApprovedAt = Now.AddDays(-30), FinalApprovalReference = "APP-X", CreatedAt = Now.AddDays(-30), UpdatedAt = Now.AddDays(-1) },
            new SalesOrder { Id = orderId, OrderCode = code, RetailerId = RetailerId, CreatedByUserId = Sales,
                RetailerCodeSnapshot = "RT-001", RetailerNameSnapshot = "Cửa hàng An", PaymentMethod = "Credit", CreditTermDays = 14,
                Status = status == "Cancelled" ? "Cancelled" : delivered.HasValue ? "Delivered" : "Delivering" },
            new Retailer { Id = RetailerId, UserAccountId = RetailerUser, Name = "Cửa hàng An", Code = "RT-001" });
    }
    internal async Task Error(Func<Task> act, string code, string message)
    { var error = await Assert.ThrowsAsync<PaymentOperationException>(act); Assert.Equal(code, error.Code); Assert.Equal(message, error.Message); NoWrites(); }
    internal void NoWrites()
    { Assert.Empty(Store.Receipts); Assert.Empty(Store.Allocations); Assert.Empty(Store.Audits); Assert.Empty(Store.AddedCheckouts); Assert.Empty(Store.AddedTransfers); Assert.Equal(0, Store.Saves); Assert.Equal(0, Store.Clears); Tokens(); }
    internal void Tokens()
    { Assert.All(Store.Calls, c => Assert.Equal(Token, c.Token)); Assert.All(Gateway.Tokens, t => Assert.Equal(Token, t)); }
    internal void Result(PaymentResult result, decimal adjusted, decimal confirmed, decimal outstanding,
        string status, decimal refund = 0m, int daysOverdue = 0)
    {
        Assert.Equal(PaymentId, result.Id); Assert.Equal(OrderId, result.OrderId); Assert.Equal("DO-001", result.OrderCode);
        Assert.Equal(RetailerId, result.RetailerId); Assert.Equal("RT-001", result.RetailerCode); Assert.Equal("Cửa hàng An", result.RetailerName);
        Assert.Equal(Sales, result.SalesUserId); Assert.Equal(View.Payment.Method, result.OrderPaymentMethod);
        Assert.Equal(status, result.Status); Assert.Equal(1000m, result.Amount); Assert.Equal(adjusted, result.AdjustedAmount);
        Assert.Equal(confirmed, result.ConfirmedAmount); Assert.Equal(outstanding, result.OutstandingAmount); Assert.Equal(refund, result.RefundDueAmount);
        Assert.Equal(View.PendingRefundAmount, result.PendingRefundAmount); Assert.Equal(View.RefundedAmount, result.RefundedAmount);
        Assert.Equal(View.Order.CreditTermDays, result.CreditTermDays); Assert.Equal(Now.AddDays(-2), result.FinalApprovedAt); Assert.Equal("APP-01", result.FinalApprovalReference);
        Assert.Equal(View.Payment.DeliveredDate, result.DeliveredDate); Assert.Equal(View.Payment.DueDate, result.DueDate);
        Assert.Equal(daysOverdue, result.DaysOverdue);
        Assert.Equal(View.Payment.PaidDate, result.PaidDate); Assert.Equal(View.Payment.CollectionMethod, result.CollectionMethod);
        Assert.Equal(View.Payment.PayOsOrderCode, result.PayOsOrderCode); Assert.Equal(View.Payment.PayOsPaymentLinkId, result.PayOsPaymentLinkId);
        Assert.Equal(View.Payment.PayOsCheckoutUrl, result.PayOsCheckoutUrl); Assert.Equal(View.Payment.PayOsQrCode, result.PayOsQrCode);
        Assert.Equal(View.Payment.PayOsExpiredAt, result.PayOsExpiredAt); Assert.Equal(View.Payment.PayOsReference, result.PayOsReference);
        Assert.Equal(View.Payment.PayOsLinkStatus, result.PayOsLinkStatus); Assert.Equal(View.Payment.ConfirmedByUserId, result.ConfirmedByUserId);
        Assert.Equal(View.Payment.ConfirmedAt, result.ConfirmedAt); Assert.Equal(View.Payment.Note, result.Note); Assert.Equal(View.Payment.Version, result.Version);
        Assert.Equal(View.Payment.CreatedAt, result.CreatedAt); Assert.Equal(View.Payment.UpdatedAt, result.UpdatedAt);
        Assert.Equal(View.Order.Status, result.OrderStatus); Assert.Equal(View.InvoiceCode, result.InvoiceCode);
    }
    internal AuditLog Audit(string action)
    {
        var audit = Assert.Single(Store.Audits); Assert.NotEqual(Guid.Empty, audit.Id); Assert.Equal(Actor, audit.UserAccountId);
        Assert.Equal("Payment", audit.EntityName); Assert.Equal(PaymentId, audit.EntityId); Assert.Equal(action, audit.Action); Assert.Equal(Now, audit.CreatedAt); return audit;
    }
    internal void Collected(PaymentResult result, decimal amount, decimal confirmed, string status, string hash, bool invoice = true)
    {
        var p = View.Payment; Assert.Equal(confirmed, p.ConfirmedAmount); Assert.Equal(status, p.Status); Assert.Equal(4, p.Version);
        Assert.Equal("BankTransfer", p.CollectionMethod); Assert.Equal(Actor, p.ConfirmedByUserId); Assert.Equal(Now, p.ConfirmedAt);
        Assert.Equal("matched", p.Note); Assert.Equal("collect-key", p.OperationKey); Assert.Equal(hash, p.RequestHash); Assert.Equal(Now, p.UpdatedAt);
        Assert.Equal(status == "Paid" ? Today : (DateOnly?)null, p.PaidDate);
        var receipt = Assert.Single(Store.Receipts); Assert.NotEqual(Guid.Empty, receipt.Id); Assert.Equal("PT-20270111-001", receipt.ReceiptCode);
        Assert.Equal(RetailerId, receipt.RetailerId); Assert.Equal(amount, receipt.ReceivedAmount); Assert.Equal(0m, receipt.UnappliedCreditAmount);
        Assert.Equal(PaymentReceiptStatus.Confirmed, receipt.Status); Assert.Equal("FT-001", receipt.Reference); Assert.Equal("matched", receipt.Note);
        Assert.Equal(Actor, receipt.ConfirmedByUserId); Assert.Equal(Now, receipt.ConfirmedAt); Assert.Equal(1, receipt.Version);
        Assert.Equal(Now, receipt.CreatedAt); Assert.Equal(Now, receipt.UpdatedAt);
        Assert.Equal(invoice ? ReceiptKey : "collect:f1000000000000000000000000000001:3", receipt.OperationKey);
        Assert.Equal(invoice ? hash : null, receipt.CollectionRequestHash);
        var allocation = Assert.Single(Store.Allocations); Assert.NotEqual(Guid.Empty, allocation.Id); Assert.Equal(receipt.Id, allocation.PaymentReceiptId);
        Assert.Equal(PaymentId, allocation.PaymentId); Assert.Equal(amount, allocation.Amount); Assert.Equal(Now, allocation.CreatedAt);
        var audit = Audit("Collected"); Assert.Equal("matched", audit.Reason);
        using var old = JsonDocument.Parse(audit.OldValues!); using var current = JsonDocument.Parse(audit.NewValues!);
        Assert.Equal(invoice ? 200m : 0m, old.RootElement.GetProperty("ConfirmedAmount").GetDecimal()); Assert.Equal(3, old.RootElement.GetProperty("Version").GetInt32());
        Assert.Equal(confirmed, current.RootElement.GetProperty("ConfirmedAmount").GetDecimal()); Assert.Equal(status, current.RootElement.GetProperty("Status").GetString()); Assert.Equal(4, current.RootElement.GetProperty("Version").GetInt32());
        Assert.Equal(1, Store.Transactions); Assert.Equal(1, Store.Saves); Assert.Equal(1, Store.Clears); Assert.Empty(Gateway.Polls); Assert.Empty(Gateway.Cancels);
        Assert.Empty(Gateway.Creates); Assert.Empty(Gateway.Verifications);
        Result(result, 1000m, confirmed, 1000m - confirmed, status); Tokens();
    }
    internal void Adjusted(PaymentResult result, decimal previous, decimal adjusted, decimal confirmed,
        string status, string hash, decimal refund = 0m)
    {
        var p = View.Payment; Assert.Equal(1000m, p.Amount); Assert.Equal(adjusted, p.AdjustedAmount); Assert.Equal(confirmed, p.ConfirmedAmount);
        Assert.Equal(status, p.Status); Assert.Equal(4, p.Version); Assert.Equal(Now, p.UpdatedAt); Assert.Equal("adjust-key", p.OperationKey);
        Assert.Equal(hash, p.RequestHash); Assert.Equal("matched", p.Note); Assert.Empty(Store.Receipts); Assert.Empty(Store.Allocations);
        var audit = Audit("ReceivableAdjusted"); Assert.Equal("matched", audit.Reason);
        using var old = JsonDocument.Parse(audit.OldValues!); using var current = JsonDocument.Parse(audit.NewValues!);
        Assert.Equal(previous, old.RootElement.GetProperty("AdjustedAmount").GetDecimal()); Assert.Equal(3, old.RootElement.GetProperty("Version").GetInt32());
        Assert.Equal(adjusted, current.RootElement.GetProperty("AdjustedAmount").GetDecimal()); Assert.Equal(status, current.RootElement.GetProperty("Status").GetString()); Assert.Equal(4, current.RootElement.GetProperty("Version").GetInt32());
        Assert.Equal(1, Store.Transactions); Assert.Equal(1, Store.Saves); Assert.Equal(1, Store.Clears);
        Assert.Empty(Gateway.Creates); Assert.Empty(Gateway.Verifications); Assert.Empty(Gateway.Polls); Assert.Empty(Gateway.Cancels);
        Result(result, adjusted, confirmed, Math.Max(0, adjusted - confirmed), status, refund); Tokens();
    }
    internal void CheckoutCreated(PayOsCheckoutResult result, long amount = 1000, string? replaced = null)
    {
        var sent = Assert.Single(Gateway.Creates); Assert.Equal(amount, sent.Amount); Assert.Equal("FSCM DO-001", sent.Description);
        Assert.Equal("Cửa hàng An", sent.BuyerName); Assert.Null(sent.ExpiredAt); Assert.True(sent.OrderCode > 0);
        if (replaced is null) Assert.Equal(4239716836704256L, sent.OrderCode);
        else Assert.NotEqual(123456L, sent.OrderCode);
        var row = Assert.Single(Store.AddedCheckouts); Assert.Equal(PaymentId, row.PaymentId); Assert.Equal(sent.OrderCode, row.OrderCode); Assert.Equal("link-new", row.PaymentLinkId);
        var p = View.Payment; Assert.Equal(sent.OrderCode, p.PayOsOrderCode); Assert.Equal("link-new", p.PayOsPaymentLinkId);
        Assert.Equal("https://checkout.test/new", p.PayOsCheckoutUrl); Assert.Equal("qr-new", p.PayOsQrCode); Assert.Equal("PENDING", p.PayOsLinkStatus);
        Assert.Null(p.PayOsExpiredAt); Assert.Equal(4, p.Version); Assert.Equal(Now, p.UpdatedAt); Assert.Equal(0m, p.ConfirmedAmount); Assert.Equal("Unpaid", p.Status);
        Assert.Equal(new PayOsCheckoutResult(PaymentId, OrderId, sent.OrderCode, amount, "link-new", "https://checkout.test/new", "qr-new", "PENDING", null, 4), result);
        var audit = Audit("PayOsCheckoutCreated"); using var json = JsonDocument.Parse(audit.NewValues!);
        Assert.Equal(sent.OrderCode, json.RootElement.GetProperty("PayOsOrderCode").GetInt64()); Assert.Equal("link-new", json.RootElement.GetProperty("PayOsPaymentLinkId").GetString());
        Assert.Equal("PENDING", json.RootElement.GetProperty("PayOsLinkStatus").GetString()); Assert.Equal(4, json.RootElement.GetProperty("Version").GetInt32());
        Assert.Equal(replaced, json.RootElement.GetProperty("ReplacedPaymentLinkId").GetString());
        Assert.Equal(1, Store.Saves); Assert.Equal(1, Store.Clears); Assert.Equal(1, Store.Transactions); Assert.Empty(Store.Receipts); Tokens();
        Assert.Empty(Gateway.Verifications); Assert.Empty(Gateway.Polls); Assert.Empty(Gateway.Cancels);
    }
    internal void Transferred(PayOsWebhookResult result, string reference = "REF-001", string? exception = null)
    {
        Assert.True(result.Processed); Assert.Equal(PaymentId, result.PaymentId);
        var transfer = Assert.Single(Store.AddedTransfers); Assert.Equal(reference, transfer.Reference); Assert.Equal(PaymentId, transfer.PaymentId);
        Assert.Equal(123456L, transfer.OrderCode); Assert.Equal("link-current", transfer.PaymentLinkId); Assert.Equal(1000L, transfer.Amount); Assert.Equal("VND", transfer.Currency);
        Assert.Equal(Now.AddMinutes(-1), transfer.TransferredAt); Assert.Equal(TimeSpan.Zero, transfer.TransferredAt.Offset); Assert.Equal(Now, transfer.RecordedAt);
        Assert.Equal(exception, transfer.ExceptionReason); Assert.Null(transfer.ResolvedAt); Assert.Null(transfer.ResolvedByUserId);
        Assert.Null(transfer.ResolutionNote); Assert.Null(transfer.EvidenceReference);
        Assert.Equal(1, Store.Saves); Assert.Equal(1, Store.Transactions); Assert.Equal(0, Store.Clears); Assert.Empty(Store.Receipts); Assert.Empty(Store.Allocations); Tokens();
    }
    internal void Resolved(PrepaidPayOsTransfer transfer, string note = "done", string evidence = "EV-001")
    {
        Assert.Equal(Now, transfer.ResolvedAt); Assert.Equal(Actor, transfer.ResolvedByUserId); Assert.Equal(note, transfer.ResolutionNote); Assert.Equal(evidence, transfer.EvidenceReference);
        Assert.Equal("CheckoutMismatch", transfer.ExceptionReason); Assert.Equal(1000L, transfer.Amount); Assert.Equal(Now.AddMinutes(-1), transfer.TransferredAt);
        var audit = Audit("PayOsTransferReconciled"); Assert.Equal(note, audit.Reason); Assert.Null(audit.OldValues);
        using var json = JsonDocument.Parse(audit.NewValues!); Assert.Equal(transfer.Reference, json.RootElement.GetProperty("Reference").GetString()); Assert.Equal(evidence, json.RootElement.GetProperty("EvidenceReference").GetString());
        Assert.Equal(1, Store.Transactions); Assert.Equal(1, Store.Saves); Assert.Equal(0, Store.Clears); Assert.Empty(Store.AddedTransfers); Assert.Empty(Store.Receipts); Tokens();
        Assert.Empty(Gateway.Creates); Assert.Empty(Gateway.Verifications); Assert.Empty(Gateway.Polls); Assert.Empty(Gateway.Cancels);
    }
    public void Dispose() { CultureInfo.CurrentCulture = previousCulture; cancellation.Dispose(); }
    private sealed class Clock : TimeProvider { public override DateTimeOffset GetUtcNow() => Now; }
}

internal sealed partial class PaymentCoreStore : IPaymentStore
{
    internal PaymentView? Current { get; set; }
    internal PaymentView? CollectionReplay { get; set; }
    internal PaymentView? OperationReplay { get; set; }
    internal bool CanView { get; set; } = true;
    internal bool ReferenceInUse { get; set; }
    internal Exception? ReadFailure { get; set; }
    internal Exception? ListFailure { get; set; }
    internal IReadOnlyCollection<PaymentView> Rows { get; set; } = [];
    internal List<(string Method, object? Argument, CancellationToken Token)> Calls { get; } = [];
    internal List<PaymentReceipt> Receipts { get; } = [];
    internal List<PaymentReceiptAllocation> Allocations { get; } = [];
    internal List<AuditLog> Audits { get; } = [];
    internal List<PrepaidPayOsCheckout> ExistingCheckouts { get; } = [];
    internal List<PrepaidPayOsCheckout> AddedCheckouts { get; } = [];
    internal Dictionary<string, PrepaidPayOsTransfer> ExistingTransfers { get; } = [];
    internal List<PrepaidPayOsTransfer> AddedTransfers { get; } = [];
    internal int Transactions { get; private set; }
    internal int Saves { get; private set; }
    internal int Clears { get; private set; }
    public Task<PaymentView?> FindByOrderAsync(Guid id, bool update, CancellationToken ct)
    { Calls.Add((nameof(FindByOrderAsync), (id, update), ct)); if (ReadFailure is not null) throw ReadFailure; return Task.FromResult(Current?.Order.Id == id ? Current : null); }
    public Task<IReadOnlyCollection<PaymentView>> ListAsync(Guid actor, string role, CancellationToken ct)
    { Calls.Add((nameof(ListAsync), (actor, role), ct)); if (ListFailure is not null) throw ListFailure; return Task.FromResult(Rows); }
    public Task<PaymentView?> FindCollectionAsync(string key, string hash, CancellationToken ct)
    { Calls.Add((nameof(FindCollectionAsync), (key, hash), ct)); return Task.FromResult(CollectionReplay); }
    public Task<PaymentView?> FindByOperationKeyAsync(string key, CancellationToken ct)
    { Calls.Add((nameof(FindByOperationKeyAsync), key, ct)); return Task.FromResult(OperationReplay); }
    public Task<PaymentView?> FindByPayOsOrderCodeAsync(long code, bool update, CancellationToken ct)
    { Calls.Add((nameof(FindByPayOsOrderCodeAsync), (code, update), ct)); return Task.FromResult(Current is not null && (Current.Payment.PayOsOrderCode == code || ExistingCheckouts.Any(c => c.OrderCode == code && c.PaymentId == Current.Payment.Id)) ? Current : null); }
    public Task<PaymentView?> FindByPayOsLinkIdAsync(string link, CancellationToken ct)
    { Calls.Add((nameof(FindByPayOsLinkIdAsync), link, ct)); return Task.FromResult(Current is not null && (Current.Payment.PayOsPaymentLinkId == link || ExistingCheckouts.Any(c => c.PaymentLinkId == link && c.PaymentId == Current.Payment.Id)) ? Current : null); }
    public void AddPrepaidPayOsCheckout(PrepaidPayOsCheckout checkout) => AddedCheckouts.Add(checkout);
    public void AddPrepaidPayOsTransfer(PrepaidPayOsTransfer transfer) => AddedTransfers.Add(transfer);
    public Task<PrepaidPayOsTransfer?> FindPrepaidPayOsTransferAsync(string reference, bool update, CancellationToken ct)
    { Calls.Add((nameof(FindPrepaidPayOsTransferAsync), (reference, update), ct)); return Task.FromResult(ExistingTransfers.GetValueOrDefault(reference)); }
    public Task<bool> CanViewAsync(PaymentView view, Guid actor, string role, CancellationToken ct)
    { Calls.Add((nameof(CanViewAsync), (view.Payment.Id, actor, role), ct)); return Task.FromResult(CanView); }
    public Task<bool> ReceiptReferenceInUseAsync(Guid retailer, string reference, CancellationToken ct)
    { Calls.Add((nameof(ReceiptReferenceInUseAsync), (retailer, reference), ct)); return Task.FromResult(ReferenceInUse); }
    public Task LockComplaintStateAsync(CancellationToken ct)
    { Calls.Add((nameof(LockComplaintStateAsync), null, ct)); return Task.CompletedTask; }
    public Task<string> NextReceiptCodeAsync(DateTimeOffset at, CancellationToken ct)
    { Calls.Add((nameof(NextReceiptCodeAsync), at, ct)); return Task.FromResult("PT-20270111-001"); }
    public void AddReceipt(PaymentReceipt receipt, PaymentReceiptAllocation allocation) { Receipts.Add(receipt); Allocations.Add(allocation); }
    public void AddAuditLog(AuditLog audit) => Audits.Add(audit);
    public Task ExecuteInTransactionAsync(Func<CancellationToken, Task> operation, CancellationToken ct)
    { Calls.Add((nameof(ExecuteInTransactionAsync), null, ct)); Transactions++; return operation(ct); }
    public Task SaveChangesAsync(CancellationToken ct) { Calls.Add((nameof(SaveChangesAsync), null, ct)); Saves++; return Task.CompletedTask; }
    public void ClearTracking() => Clears++;
}

internal sealed class PaymentCoreGateway : IPayOsGateway
{
    internal string Status { get; set; } = "PENDING";
    internal long AmountPaid { get; set; }
    internal bool PaysDuringCancel { get; set; }
    internal bool InconsistentAmount { get; set; }
    internal Exception? VerifyFailure { get; set; }
    internal List<PayOsCreateLinkData> Creates { get; } = [];
    internal List<PayOsWebhookEnvelope> Verifications { get; } = [];
    internal List<long> Polls { get; } = [];
    internal List<(long, string)> Cancels { get; } = [];
    internal List<CancellationToken> Tokens { get; } = [];
    public Task<PayOsPaymentLinkStatus> GetPaymentLinkStatusAsync(long code, CancellationToken ct)
    { Polls.Add(code); Tokens.Add(ct); return Task.FromResult(new PayOsPaymentLinkStatus(code, "link-current", Status, null, AmountPaid: AmountPaid)); }
    public Task<PayOsPaymentLinkStatus> CancelPaymentLinkAsync(long code, string reason, CancellationToken ct)
    { Cancels.Add((code, reason)); Tokens.Add(ct); return Task.FromResult(new PayOsPaymentLinkStatus(code, "link-current", PaysDuringCancel ? "PAID" : "CANCELLED", null, AmountPaid: PaysDuringCancel ? 1000 : 0)); }
    public Task<PayOsLinkData> CreatePaymentLinkAsync(PayOsCreateLinkData data, CancellationToken ct)
    { Creates.Add(data); Tokens.Add(ct); return Task.FromResult(new PayOsLinkData(data.OrderCode, data.Amount + (InconsistentAmount ? 1 : 0), "link-new", "https://checkout.test/new", "qr-new", "PENDING", data.ExpiredAt)); }
    public Task<PayOsVerifiedWebhook> VerifyWebhookAsync(PayOsWebhookEnvelope webhook, CancellationToken ct)
    { Verifications.Add(webhook); Tokens.Add(ct); if (VerifyFailure is not null) throw VerifyFailure; return Task.FromResult(new PayOsVerifiedWebhook(webhook.Code, webhook.Success, webhook.Data)); }
}
