using FSCM.Application.Features.Complaints;
using FSCM.Application.Features.Loyalty;
using FSCM.Application.Features.Notifications;
using FSCM.Application.Features.Orders;
using FSCM.Application.Features.Storage;
using FSCM.Application.Features.Payments;
using FSCM.Application.Features.Refunds;
using FSCM.Domain.Entities;
using FSCM.UnitTests.Orders;
namespace FSCM.UnitTests.Complaints;
internal sealed class ComplaintTransitionFixture : IDisposable
{
    internal readonly ComplaintFixture Claim = new();
    internal readonly CompletionFixture Completion = new();
    internal readonly NoticeStore Notices = new();
    internal PaymentService? Payments;
    internal RefundService? Refunds;
    internal ComplaintService Service => new(Claim.Store,
        new OrderCompletionService(Completion.Store, new LoyaltyAccrualService(Completion.Points.Store, new Clock()), new Clock()),
        new Clock(), new ImageUploadService(Claim.Images), payments: Payments,
        notifications: new OrderNotificationService(Notices, new Clock()), refunds: Refunds);
    internal ComplaintTransitionFixture()
    {
        Claim.Store.Header!.SalesOrderId = Completion.Order;
        Claim.Store.Results[0] = Claim.Store.Results[0] with { SalesOrderId = Completion.Order, OrderPaymentMethod = "Credit" };
        Completion.Store.View = Completion.Store.View! with { PaymentSettled = false };
        Completion.Points.Set(Completion.Points.View() with { OrderStatus = OrderStatuses.Delivered, PaymentSettled = false, Program = null });
        Notices.Order = Completion.Order;
    }
    internal ComplaintResult Prepare(string status, string resolution = "FinancialAdjustment", bool handled = false, decimal amount = 100)
    {
        var result = Claim.Store.Results[0] with { Status = status, ReviewStatus = status, Version = 2,
            ResolutionType = status == "Rejected" ? null : resolution,
            ApprovedSettlementMethod = status == "Rejected" ? null : resolution == "Replacement" ? "None" : "DebtOffset",
            PhysicalHandlingCompleted = handled, RequiresCollection = status == "Approved" && !handled,
            IssueType = status == "Approved" && !handled ? "Damaged" : "Shortage",
            WarehouseReceiptRequired = status == "Approved" && !handled,
            HandledQuantity = handled ? 1 : null,
            AdjustmentAmount = status == "Rejected" || resolution == "Replacement" ? 0 : amount,
            ApprovedQuantity = status == "Rejected" ? null : 1, Response = "Reviewed" };
        if (status == "Approved" && !handled)
        {
            var documents = new List<ReturnHandlingDocumentResult>();
            if (resolution != "Replacement") documents.Add(new(Guid.NewGuid(), "RT-01", "ReturnOrder", "Pending", 1, null, null, null, null));
            documents.Add(new(Guid.NewGuid(), "TH-01", "CollectionOrder", "Pending", 1, null, null, null, null));
            result = result with { Documents = documents };
        }
        Claim.Store.TransitionResult = result; return result;
    }
    internal void CompletionHeld()
    {
        var read = Assert.Single(Completion.Store.Reads); Assert.Equal((Completion.Order, Claim.Token), read);
        Assert.Empty(Completion.Store.Completed); Assert.Single(Completion.Points.Store.Reads); Completion.Points.NoWrites();
        Assert.All(Completion.Points.Store.Reads, r => Assert.Equal(Claim.Token, r.Token));
    }
    internal void Notice(string type, string title, string message)
    {
        var row = Assert.Single(Notices.Rows); Assert.Equal(ComplaintFixture.Actor, row.UserAccountId);
        Assert.Equal(Completion.Order, row.SalesOrderId); Assert.Equal(ComplaintFixture.Id, row.RelatedEntityId);
        Assert.Equal("SalesOrderEvent", row.RelatedEntityType); Assert.Equal("/retailer/complaints", row.DeepLink);
        Assert.Equal(type, row.Type); Assert.Equal(title, row.Title); Assert.Equal(message, row.Message); Assert.Equal(ComplaintFixture.Now, row.CreatedAt);
        Assert.Equal(1, Notices.Saves); Assert.All(Notices.Tokens, ct => Assert.Equal(Claim.Token, ct));
    }
    public void Dispose() { Claim.Dispose(); Completion.Dispose(); }
    private sealed class Clock : TimeProvider { public override DateTimeOffset GetUtcNow() => ComplaintFixture.Now; }
    internal sealed class NoticeStore : IOrderNotificationStore
    {
        internal Guid Order; internal List<Notification> Rows = []; internal List<CancellationToken> Tokens = [];
        internal Exception? SaveFailure; internal Exception? OwnerFailure;
        internal Guid? Owner = ComplaintFixture.Actor; internal int Saves;
        public Task<Guid?> FindRetailerUserIdAsync(Guid order, CancellationToken ct)
        { Assert.Equal(Order, order); Tokens.Add(ct); if (OwnerFailure is not null) throw OwnerFailure; return Task.FromResult(Owner); }
        public Task<bool> ExistsAsync(Guid user, string type, Guid order, Guid? related, CancellationToken ct)
        { Assert.Equal(ComplaintFixture.Actor, user); Assert.Equal(Order, order); Assert.Equal(ComplaintFixture.Id, related); Tokens.Add(ct); return Task.FromResult(false); }
        public void Add(Notification row) => Rows.Add(row);
        public Task SaveChangesAsync(CancellationToken ct) { Tokens.Add(ct); Saves++; if (SaveFailure is not null) throw SaveFailure; return Task.CompletedTask; }
    }
}
internal sealed partial class ComplaintCaseStore
{
    internal List<(Guid Id, decimal Offset, decimal Refund, Guid? RefundId, DateTimeOffset At, CancellationToken Token)> Settlements = [];
    public Task RecordSettlementAsync(Guid id, decimal debtOffset, decimal refundAmount, Guid? refundId, DateTimeOffset now, CancellationToken ct)
    {
        Call(nameof(RecordSettlementAsync), (id, debtOffset, refundAmount, refundId, now), ct);
        Settlements.Add((id, debtOffset, refundAmount, refundId, now, ct));
        var current = Results.Single(x => x.Id == id);
        var result = current with { Status = "Resolved", DebtOffsetAmount = debtOffset, RefundAmount = refundAmount,
            RefundId = refundId, FinancialAdjustmentApplied = current.ApprovedSettlementMethod != "None", Version = current.Version + 1 };
        Results.Clear(); Results.Add(result); return Task.CompletedTask;
    }
}
