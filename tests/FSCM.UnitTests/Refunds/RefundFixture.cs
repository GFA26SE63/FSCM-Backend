using System.Globalization;
using System.Text.Json;
using FSCM.Application.Features.Payments;
using FSCM.Application.Features.Refunds;
using FSCM.Domain.Entities;
using static FSCM.UnitTests.Payments.PaymentCoreFixture;

namespace FSCM.UnitTests.Refunds;

internal sealed class RefundFixture : IDisposable
{
    internal static readonly Guid RefundId = Guid.Parse("ab000000-0000-0000-0000-000000000001");
    internal static readonly Guid ClaimId = Guid.Parse("ac000000-0000-0000-0000-000000000001");
    internal static readonly Guid Admin = Guid.Parse("ad000000-0000-0000-0000-000000000001");
    internal static readonly Guid Parent = Guid.Parse("ae000000-0000-0000-0000-000000000001");
    internal const string CreateHash = "7bc7df7ddaa15712637c4a9f83698a8a04df50676fadb894776879ed72c0a6ad";
    internal const string EvidenceHash = "4163aa76d7b990d133811a484bd9b5808474ae0ff5cdf8683700f281e5f7fafd";
    internal const string ApprovedHash = "c3b18368389dc1a7dcd26ba4975cb57a1593b32f908c4ec18f855da5c731a911";
    internal const string RejectedHash = "f1e81459559fe2eb9eb0d15b4d038c447d23be6d787b7481090dc836b8040434";
    private readonly CancellationTokenSource cancellation = new();
    private readonly CultureInfo previousCulture = CultureInfo.CurrentCulture;
    internal CancellationToken Token => cancellation.Token;
    internal RefundStoreSpy Store { get; }
    internal RefundPaymentStore Payments { get; } = new();
    // Notifications are the supported optional default; no real notification service is chained.
    internal RefundService Service => new(Store, Payments, new Clock());
    internal RefundFixture()
    {
        CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;
        Payments.Ledger = new(new Payment { Id = PaymentId, SalesOrderId = OrderId, Method = "Credit", Status = "Paid",
            Amount = 1000m, AdjustedAmount = 800m, ConfirmedAmount = 1000m, Version = 3,
            PaidDate = Today.AddDays(-1), CollectionMethod = "BankTransfer", UpdatedAt = Now.AddDays(-1) },
            new SalesOrder { Id = OrderId, OrderCode = "DO-001", RetailerId = RetailerId, CreatedByUserId = Sales,
                Status = "Delivered", PaymentMethod = "Credit", RetailerCodeSnapshot = "RT-001", RetailerNameSnapshot = "An" },
            new Retailer { Id = RetailerId, UserAccountId = RetailerUser, Name = "An", Code = "RT-001", Status = "Active" });
        Store = new(Payments);
    }
    internal static CreateRefundData Input(decimal amount = 100m) => new(OrderId, amount, "  An  ", "  matched  ");
    internal Task<RefundResult> Create(CreateRefundData? data = null, Guid? actor = null, string role = "Operator") =>
        Service.CreateAsync(data ?? Input(), " refund-create ", actor ?? Actor, role, Token);
    internal static SubmitRefundEvidenceData Evidence(int version = 0) => new(version, Now.AddHours(-1), "  FT-001  ", "  EV-001  ");
    internal Task<RefundResult> Submit(SubmitRefundEvidenceData? data = null) => Service.SubmitEvidenceAsync(RefundId, data ?? Evidence(), " refund-evidence ", Actor, "Operator", Token);
    internal Task<RefundResult> Verify(VerifyRefundData? data = null, Guid? actor = null, string role = "Admin") => Service.VerifyAsync(RefundId, data ?? new(1, true, "  approved  "), " refund-verify ", actor ?? Admin, role, Token);
    internal Task<RefundResult> Get(string role = "Operator") => Service.GetAsync(RefundId, Actor, role, Token);
    internal Task<IReadOnlyCollection<RefundResult>> List(string? status = null) => Service.ListAsync(OrderId, status, Actor, "Operator", Token);
    internal ManualRefund Seed(string status = "PendingRefund")
    {
        var refund = new ManualRefund { Id = RefundId, Code = "HT-OLD", PaymentId = PaymentId, SalesOrderId = OrderId,
            Amount = 100m, Recipient = "An", Reason = "matched", Status = status, CreateOperationKey = "older-create",
            CreateRequestHash = CreateHash,
            CreatedByUserId = Actor, CreatedAt = Now.AddDays(-1), UpdatedAt = Now.AddDays(-1) };
        if (status != "PendingRefund")
        {
            refund.TransferredAt = Now.AddHours(-2); refund.TransactionReference = "FT-OLD"; refund.EvidenceReference = "EV-OLD";
            refund.SubmittedByUserId = Actor; refund.SubmittedAt = Now.AddHours(-1); refund.Version = status == "AwaitingVerification" ? 1 : 2;
            refund.EvidenceOperationKey = "older-evidence";
            refund.EvidenceRequestHash = "287af5d3a36813252c730ccd5c1225b7b0d8888df346426cfc71291246fb43a2";
        }
        if (status == "EvidenceRejected") { refund.VerificationNote = "rejected"; refund.VerificationOperationKey = "older-verify"; refund.VerificationRequestHash = RejectedHash; }
        if (status == "Refunded") { refund.VerifiedByUserId = Admin; refund.VerifiedAt = Now.AddMinutes(-1); refund.VerificationNote = "approved"; refund.VerificationOperationKey = "older-verify"; refund.VerificationRequestHash = ApprovedHash; }
        Store.Rows.Add(refund); return refund;
    }
    internal async Task Error(Func<Task> act, string code, string message)
    { var error = await Assert.ThrowsAsync<RefundOperationException>(act); Assert.Equal(code, error.Code); Assert.Equal(message, error.Message); NoWrites(); }
    internal void Tokens()
    { Assert.All(Store.Calls, c => Assert.Equal(Token, c.Token)); Assert.All(Payments.Calls, c => Assert.Equal(Token, c.Token)); }
    internal void NoWrites()
    { Assert.Empty(Store.Added); Assert.Empty(Store.Audits); Assert.Equal(0, Store.Saves); Assert.Equal(0, Payments.Clears); Assert.Empty(Store.ParentCalls); Tokens(); }
    internal void Result(RefundResult result, ManualRefund refund, decimal pending, decimal refunded, decimal due)
    {
        Assert.Equal(refund.Id, result.Id); Assert.Equal(PaymentId, result.PaymentId); Assert.Equal(OrderId, result.SalesOrderId); Assert.Equal("DO-001", result.OrderCode);
        Assert.Equal(refund.Amount, result.Amount); Assert.Equal(refund.Recipient, result.Recipient); Assert.Equal(refund.Reason, result.Reason); Assert.Equal(refund.Status, result.Status);
        Assert.Equal(refund.TransferredAt, result.TransferredAt); Assert.Equal(refund.TransactionReference, result.TransactionReference); Assert.Equal(refund.EvidenceReference, result.EvidenceReference);
        Assert.Equal(refund.CreatedByUserId, result.CreatedByUserId); Assert.Equal(refund.SubmittedByUserId, result.SubmittedByUserId); Assert.Equal(refund.SubmittedAt, result.SubmittedAt);
        Assert.Equal(refund.VerifiedByUserId, result.VerifiedByUserId); Assert.Equal(refund.VerifiedAt, result.VerifiedAt); Assert.Equal(refund.VerificationNote, result.VerificationNote);
        Assert.Equal(refund.Version, result.Version); Assert.Equal(1000m, result.FinalApprovedAmount); Assert.Equal(800m, result.AdjustedAmount); Assert.Equal(1000m, result.ConfirmedAmount);
        Assert.Equal(pending, result.PendingRefundAmount); Assert.Equal(refunded, result.RefundedAmount); Assert.Equal(due, result.RefundDueAmount);
        Assert.Equal(refund.CreatedAt, result.CreatedAt); Assert.Equal(refund.UpdatedAt, result.UpdatedAt); Assert.Equal(refund.Code, result.Code);
        Assert.Equal(refund.ReceiptDiscrepancyId, result.ReceiptDiscrepancyId); Assert.Equal(refund.ReceiptDiscrepancyId.HasValue ? "KN-001" : null, result.ComplaintCode);
    }
    internal void Audit(ManualRefund refund, Guid actor, string action)
    {
        var audit = Assert.Single(Store.Audits); Assert.NotEqual(Guid.Empty, audit.Id); Assert.Equal(actor, audit.UserAccountId);
        Assert.Equal("ManualRefund", audit.EntityName); Assert.Equal(refund.Id, audit.EntityId); Assert.Equal(action, audit.Action);
        Assert.Null(audit.OldValues); Assert.Equal(refund.Reason, audit.Reason); Assert.Equal(Now, audit.CreatedAt);
        using var json = JsonDocument.Parse(audit.NewValues!); Assert.Equal(refund.Amount, json.RootElement.GetProperty("Amount").GetDecimal());
        Assert.Equal(refund.Status, json.RootElement.GetProperty("Status").GetString()); Assert.Equal(refund.Recipient, json.RootElement.GetProperty("Recipient").GetString());
        Assert.Equal(refund.TransactionReference, json.RootElement.GetProperty("TransactionReference").GetString()); Assert.Equal(refund.EvidenceReference, json.RootElement.GetProperty("EvidenceReference").GetString());
        Assert.Equal(refund.Version, json.RootElement.GetProperty("Version").GetInt32());
    }
    internal void Created(RefundResult result, decimal amount = 100m, string hash = CreateHash, Guid? claim = null)
    {
        var refund = Assert.Single(Store.Added); Assert.NotEqual(Guid.Empty, refund.Id); Assert.Equal("HT-20270111-001", refund.Code);
        Assert.Equal(PaymentId, refund.PaymentId); Assert.Equal(OrderId, refund.SalesOrderId); Assert.Equal(amount, refund.Amount);
        Assert.Equal("An", refund.Recipient); Assert.Equal("matched", refund.Reason); Assert.Equal("PendingRefund", refund.Status);
        Assert.Equal("refund-create", refund.CreateOperationKey); Assert.Equal(hash, refund.CreateRequestHash); Assert.Equal(Actor, refund.CreatedByUserId);
        Assert.Equal(Now, refund.CreatedAt); Assert.Equal(Now, refund.UpdatedAt); Assert.Equal(0, refund.Version); Assert.Equal(claim, refund.ReceiptDiscrepancyId);
        Assert.Null(refund.TransferredAt); Assert.Null(refund.SubmittedByUserId); Assert.Null(refund.VerifiedAt);
        Assert.Equal(4, Payments.Ledger!.Payment.Version); Assert.Equal(Now, Payments.Ledger.Payment.UpdatedAt); Assert.Equal(1000m, Payments.Ledger.Payment.ConfirmedAmount);
        Assert.Equal(1, Payments.Transactions); Assert.Equal(1, Payments.Clears); Assert.Equal(1, Store.Saves); Audit(refund, Actor, "RefundRequested");
        Result(result, refund, 50m + amount, 25m, 175m); Tokens();
    }
    internal void Submitted(RefundResult result, ManualRefund refund, int version = 1, string hash = EvidenceHash,
        DateTimeOffset? transferred = null, string transaction = "FT-001", string evidence = "EV-001")
    {
        Assert.Equal("AwaitingVerification", refund.Status); Assert.Equal(transferred ?? Now.AddHours(-1), refund.TransferredAt);
        Assert.Equal(transaction, refund.TransactionReference); Assert.Equal(evidence, refund.EvidenceReference); Assert.Equal(Actor, refund.SubmittedByUserId); Assert.Equal(Now, refund.SubmittedAt);
        Assert.Equal("refund-evidence", refund.EvidenceOperationKey); Assert.Equal(hash, refund.EvidenceRequestHash); Assert.Null(refund.VerificationNote);
        Assert.Null(refund.VerificationOperationKey); Assert.Null(refund.VerificationRequestHash); Assert.Equal(version, refund.Version); Assert.Equal(Now, refund.UpdatedAt);
        Assert.Equal(1, Payments.Transactions); Assert.Equal(1, Payments.Clears); Assert.Equal(1, Store.Saves); Assert.Empty(Store.ParentCalls);
        Audit(refund, Actor, "RefundEvidenceSubmitted"); Result(result, refund, 150m, 25m, 175m); Tokens();
    }
    internal void Verified(RefundResult result, ManualRefund refund, bool approved = true, Guid? actor = null,
        string note = "approved", string hash = ApprovedHash, bool parent = false)
    {
        var verifier = actor ?? Admin;
        Assert.Equal(approved ? "Refunded" : "EvidenceRejected", refund.Status); Assert.Equal(2, refund.Version); Assert.Equal(Now, refund.UpdatedAt);
        Assert.Equal(approved ? verifier : (Guid?)null, refund.VerifiedByUserId); Assert.Equal(approved ? Now : (DateTimeOffset?)null, refund.VerifiedAt);
        Assert.Equal(note, refund.VerificationNote); Assert.Equal("refund-verify", refund.VerificationOperationKey); Assert.Equal(hash, refund.VerificationRequestHash);
        Assert.Equal(Now.AddHours(-2), refund.TransferredAt); Assert.Equal("FT-OLD", refund.TransactionReference); Assert.Equal("EV-OLD", refund.EvidenceReference);
        Assert.Equal(Now.AddHours(-1), refund.SubmittedAt); Assert.Equal(100m, refund.Amount); Assert.Equal(Now.AddDays(-1), refund.CreatedAt);
        Assert.Equal(3, Payments.Ledger!.Payment.Version); Assert.Equal(1000m, Payments.Ledger.Payment.ConfirmedAmount);
        Assert.Equal(1, Payments.Transactions); Assert.Equal(1, Payments.Clears); Assert.Equal(1, Store.Saves); Assert.Empty(Store.Added);
        if (parent) Assert.Equal((Parent, verifier, Now, Token, 1), Assert.Single(Store.ParentCalls)); else Assert.Empty(Store.ParentCalls);
        Audit(refund, verifier, approved ? "RefundVerified" : "RefundEvidenceRejected");
        Result(result, refund, approved ? 50m : 150m, approved ? 125m : 25m, approved ? 75m : 175m); Tokens();
    }
    public void Dispose() { CultureInfo.CurrentCulture = previousCulture; cancellation.Dispose(); }
    private sealed class Clock : TimeProvider { public override DateTimeOffset GetUtcNow() => Now; }
}

internal sealed class RefundStoreSpy(RefundPaymentStore payments) : IRefundStore
{
    internal List<ManualRefund> Rows { get; } = [];
    internal List<ManualRefund> Added { get; } = [];
    internal List<AuditLog> Audits { get; } = [];
    internal RefundClaimSource? Claim { get; set; }
    internal decimal OtherPending { get; set; } = 50m;
    internal decimal OtherRefunded { get; set; } = 25m;
    internal Exception? ReadFailure { get; set; }
    internal Exception? ListFailure { get; set; }
    internal List<(string Method, object? Argument, CancellationToken Token)> Calls { get; } = [];
    internal List<(Guid, Guid, DateTimeOffset, CancellationToken, int)> ParentCalls { get; } = [];
    internal int Saves { get; private set; }
    private (decimal Pending, decimal Refunded) Totals => (OtherPending + Rows.Where(r => r.Status is "PendingRefund" or "AwaitingVerification" or "EvidenceRejected").Sum(r => r.Amount), OtherRefunded + Rows.Where(r => r.Status == "Refunded").Sum(r => r.Amount));
    private RefundView View(ManualRefund refund) => new(refund, payments.Ledger!.Payment, payments.Ledger.Order, payments.Ledger.Retailer, Totals.Pending, Totals.Refunded)
        { Code = refund.Code, ComplaintCode = refund.ReceiptDiscrepancyId.HasValue ? "KN-001" : null };
    public Task<RefundView?> FindAsync(Guid id, bool update, CancellationToken ct)
    { Calls.Add((nameof(FindAsync), (id, update), ct)); if (ReadFailure is not null) throw ReadFailure; var refund = Rows.SingleOrDefault(r => r.Id == id); return Task.FromResult(refund is null ? null : View(refund)); }
    public Task<RefundView?> FindByOperationKeyAsync(string key, CancellationToken ct)
    { Calls.Add((nameof(FindByOperationKeyAsync), key, ct)); var refund = Rows.SingleOrDefault(r => r.CreateOperationKey == key || r.EvidenceOperationKey == key || r.VerificationOperationKey == key); return Task.FromResult(refund is null ? null : View(refund)); }
    public Task<IReadOnlyCollection<RefundView>> ListAsync(Guid? order, string? status, Guid actor, string role, CancellationToken ct)
    { Calls.Add((nameof(ListAsync), (order, status, actor, role), ct)); if (ListFailure is not null) throw ListFailure; return Task.FromResult<IReadOnlyCollection<RefundView>>(Rows.Where(r => (!order.HasValue || r.SalesOrderId == order) && (status is null || r.Status == status)).Select(View).ToArray()); }
    public Task<(decimal Pending, decimal Refunded)> TotalsAsync(Guid id, CancellationToken ct)
    { Calls.Add((nameof(TotalsAsync), id, ct)); return Task.FromResult(Totals); }
    public Task<RefundClaimSource?> FindClaimSourceAsync(Guid id, CancellationToken ct)
    { Calls.Add((nameof(FindClaimSourceAsync), id, ct)); return Task.FromResult(Claim?.ClaimId == id ? Claim : null); }
    public Task<IReadOnlyCollection<RefundObligationResult>> ListObligationsAsync(Guid actor, string role, CancellationToken ct) => throw new InvalidOperationException("Obligation read forwarding is outside these targets.");
    public Task<string> NextRefundCodeAsync(DateTimeOffset at, CancellationToken ct)
    { Calls.Add((nameof(NextRefundCodeAsync), at, ct)); return Task.FromResult("HT-20270111-001"); }
    public void Add(ManualRefund refund) { Rows.Add(refund); Added.Add(refund); }
    public void AddAuditLog(AuditLog audit) => Audits.Add(audit);
    public Task ReconcileParentAsync(Guid parent, Guid actor, DateTimeOffset at, CancellationToken ct)
    { Calls.Add((nameof(ReconcileParentAsync), (parent, actor, at), ct)); ParentCalls.Add((parent, actor, at, ct, Saves)); return Task.CompletedTask; }
    public Task SaveChangesAsync(CancellationToken ct) { Calls.Add((nameof(SaveChangesAsync), null, ct)); Saves++; return Task.CompletedTask; }
}

internal sealed partial class RefundPaymentStore : IPaymentStore
{
    internal PaymentView? Ledger { get; set; }
    internal bool CanView { get; set; } = true;
    internal Exception? AccessFailure { get; set; }
    internal List<(string Method, object? Argument, CancellationToken Token)> Calls { get; } = [];
    internal int Transactions { get; private set; }
    internal int Clears { get; private set; }
    public Task<PaymentView?> FindByOrderAsync(Guid id, bool update, CancellationToken ct)
    { Calls.Add((nameof(FindByOrderAsync), (id, update), ct)); return Task.FromResult(Ledger?.Order.Id == id ? Ledger : null); }
    public Task<bool> CanViewAsync(PaymentView view, Guid actor, string role, CancellationToken ct)
    { Calls.Add((nameof(CanViewAsync), (view.Payment.Id, actor, role), ct)); if (AccessFailure is not null) throw AccessFailure; return Task.FromResult(CanView); }
    public Task ExecuteInTransactionAsync(Func<CancellationToken, Task> work, CancellationToken ct)
    { Calls.Add((nameof(ExecuteInTransactionAsync), null, ct)); Transactions++; return work(ct); }
    public void ClearTracking() => Clears++;
}
