using FSCM.Application.Features.Payments;
using FSCM.Application.Features.Storage;
using FSCM.Domain.Authorization;
using FSCM.Domain.Entities;

namespace FSCM.UnitTests.Payments;

internal sealed class ReceivableFixture : IDisposable
{
    internal static readonly DateTimeOffset Now = new(2027, 1, 10, 17, 0, 0, TimeSpan.Zero);
    internal static readonly Guid UserId = Guid.Parse("e1000000-0000-0000-0000-000000000001");
    internal static readonly Guid AdminUserId = Guid.Parse("e1000000-0000-0000-0000-000000000002");
    internal static readonly Guid OrderId = Guid.Parse("e2000000-0000-0000-0000-000000000001");
    internal static readonly Guid PaymentId = Guid.Parse("e3000000-0000-0000-0000-000000000001");
    internal static readonly Guid RetailerId = Guid.Parse("e4000000-0000-0000-0000-000000000001");
    internal const string SignedUrl = "https://storage.example.test/claim/proof.jpg?sig=fixture";
    private readonly CancellationTokenSource cancellation = new();
    internal CancellationToken Token => cancellation.Token;
    internal ReceivableReadStore Store { get; } = new();
    internal EvidenceReadStorage Storage { get; } = new();
    // The image service's GetReadUrl method is a forwarding adapter only. Its entire
    // signing/storage boundary is replaced below; no upload/validation workflow runs.
    internal RetailerReceivableService Service => new(Store, new Clock(), new ImageUploadService(Storage));
    internal RetailerReceivableView View { get => Store.Detail!; set => Store.Detail = value; }
    internal ReceivableFixture()
    {
        var row = Row("DO-001", new(2027, 1, 10), PaymentStatuses.PartiallyPaid, 700m, 900m, OrderId);
        row.Payment.Payment.Id = PaymentId;
        View = row with { Disputes = [new(Guid.Parse("e5000000-0000-0000-0000-000000000001"), "Open", 50m, Now.AddHours(-1), null, "Đang tranh chấp"),
            new(Guid.Parse("e5000000-0000-0000-0000-000000000002"), "Resolved", 100m, Now.AddDays(-2), Now.AddDays(-1), "Đã giải quyết")] };
        Store.Rows = [View]; Store.AllRows = [View];
    }
    internal static RetailerReceivableView Row(string code, DateOnly? due, string status = PaymentStatuses.Unpaid,
        decimal confirmed = 0m, decimal adjusted = 1000m, Guid? orderId = null)
    {
        var order = new SalesOrder { Id = orderId ?? Guid.NewGuid(), OrderCode = code, RetailerId = RetailerId, SubtotalAmount = 1100m };
        var payment = new Payment { Id = Guid.NewGuid(), SalesOrderId = order.Id, Method = "Credit", Status = status,
            Amount = 1000m, AdjustedAmount = adjusted, ConfirmedAmount = confirmed, DueDate = due, UpdatedAt = Now.AddHours(-1) };
        return new(new(payment, order, new Retailer { Id = RetailerId, UserAccountId = UserId }),
            confirmed == 0m ? [] : [new(Guid.NewGuid(), "PaymentReceipt", confirmed, "Confirmed", Now.AddHours(-2), "FT-001", "Đã đối soát")], [], []);
    }
    internal static ReceivableRefundHistory Refund(string? reference) => new(Guid.Parse("e6000000-0000-0000-0000-000000000001"),
        100m, "Refunded", Now.AddHours(-3), "RF-001", Now.AddHours(-2), "Hoàn tiền", reference, "REF-001");
    internal void WithRefund(string? reference)
    {
        View.Payment.Payment.ConfirmedAmount = 1000m; View.Payment.Payment.Status = PaymentStatuses.Paid;
        View = View with { Payment = View.Payment with { RefundedAmount = 100m },
            Collections = [View.Collections.Single() with { Amount = 1000m }], Disputes = [], Refunds = [Refund(reference)] };
    }
    internal Task<RetailerReceivableResult> Get(string role = SystemRoles.Retailer, Guid? actor = null) => Service.GetByOrderAsync(actor ?? UserId, OrderId, Token, role);
    internal static RetailerReceivableFilter Filter() => new(null, null, null, null, null);
    internal Task<RetailerReceivablePage> List(RetailerReceivableFilter? filter = null, string role = SystemRoles.Retailer, Guid? actor = null) =>
        Service.ListAsync(actor ?? UserId, filter ?? Filter(), Token, role);
    internal void ScopedGet()
    {
        Assert.Equal((UserId, OrderId, Token), Assert.Single(Store.Finds)); Assert.Empty(Store.AnyFinds);
        Assert.Empty(Store.Lists); Assert.Empty(Store.AllLists);
    }
    internal void ScopedList()
    {
        Assert.Equal((UserId, Token), Assert.Single(Store.Lists)); Assert.Empty(Store.AllLists);
        Assert.Empty(Store.Finds); Assert.Empty(Store.AnyFinds);
    }
    internal void NoReads()
    { Assert.Empty(Store.Lists); Assert.Empty(Store.AllLists); Assert.Empty(Store.Finds); Assert.Empty(Store.AnyFinds); Assert.Empty(Storage.Reads); }
    internal async Task ListError(RetailerReceivableFilter filter, string message)
    {
        var error = await Assert.ThrowsAsync<PaymentOperationException>(() => List(filter));
        Assert.Equal("validation_error", error.Code); Assert.Equal(message, error.Message); NoReads();
    }
    internal void FinancialProjection(RetailerReceivableResult result)
    {
        Assert.Equal(PaymentId, result.Id); Assert.Equal(OrderId, result.OrderId); Assert.Equal("DO-001", result.OrderCode);
        Assert.Equal("Credit", result.PaymentMethod); Assert.Equal(PaymentStatuses.Overdue, result.Status);
        Assert.Equal((1100m, 1000m, 100m, 900m, 700m, 200m, 50m, 150m),
            (result.OriginalOrderAmount, result.FinalApprovedAmount, result.ApprovedAdjustmentAmount, result.AdjustedAmount,
                result.ConfirmedCollectedAmount, result.OutstandingAmount, result.PendingDisputedAmount, result.CollectibleAmount));
        Assert.Equal(new DateOnly(2027, 1, 10), result.DueDate); Assert.True(result.IsOverdue); Assert.Equal(1, result.DaysOverdue);
        Assert.Equal((0m, 0m, 0m), (result.PendingRefundAmount, result.CompletedRefundAmount, result.RefundDueAmount));
        Assert.Equal(View.Collections, result.Collections); Assert.Equal(View.Disputes, result.Disputes); Assert.Empty(result.Refunds);
        Assert.Equal(Now.AddHours(-1), result.UpdatedAt);
    }
    public void Dispose() => cancellation.Dispose();
    private sealed class Clock : TimeProvider { public override DateTimeOffset GetUtcNow() => Now; }
}

internal sealed class ReceivableReadStore : IRetailerReceivableStore
{
    internal RetailerReceivableView? Detail { get; set; }
    internal IReadOnlyCollection<RetailerReceivableView> Rows { get; set; } = [];
    internal IReadOnlyCollection<RetailerReceivableView> AllRows { get; set; } = [];
    internal Exception? ListFailure { get; set; }
    internal Exception? FindFailure { get; set; }
    internal List<(Guid, CancellationToken)> Lists { get; } = [];
    internal List<CancellationToken> AllLists { get; } = [];
    internal List<(Guid, Guid, CancellationToken)> Finds { get; } = [];
    internal List<(Guid, CancellationToken)> AnyFinds { get; } = [];
    public Task<IReadOnlyCollection<RetailerReceivableView>> ListAsync(Guid retailerUserId, CancellationToken cancellationToken)
    { Lists.Add((retailerUserId, cancellationToken)); if (ListFailure is not null) throw ListFailure; return Task.FromResult(Rows); }
    public Task<IReadOnlyCollection<RetailerReceivableView>> ListAllAsync(CancellationToken cancellationToken)
    { AllLists.Add(cancellationToken); if (ListFailure is not null) throw ListFailure; return Task.FromResult(AllRows); }
    public Task<RetailerReceivableView?> FindByOrderAsync(Guid retailerUserId, Guid orderId, CancellationToken cancellationToken)
    { Finds.Add((retailerUserId, orderId, cancellationToken)); if (FindFailure is not null) throw FindFailure; return Task.FromResult(Detail); }
    public Task<RetailerReceivableView?> FindAnyByOrderAsync(Guid orderId, CancellationToken cancellationToken)
    { AnyFinds.Add((orderId, cancellationToken)); if (FindFailure is not null) throw FindFailure; return Task.FromResult(Detail); }
}

internal sealed class EvidenceReadStorage : IImageStorage
{
    internal List<(ImageCategory, string)> Reads { get; } = [];
    public bool IsConfigured => true;
    public string GetReadUrl(ImageCategory category, string blobKey)
    { Reads.Add((category, blobKey)); return ReceivableFixture.SignedUrl; }
    public Task<StoredImage> UploadAsync(ImageCategory category, ImageUpload upload, CancellationToken cancellationToken) => throw new InvalidOperationException("Receivable query must not upload an image.");
    public Task DeleteAsync(ImageCategory category, string blobKey, CancellationToken cancellationToken) => throw new InvalidOperationException("Receivable query must not delete an image.");
}
