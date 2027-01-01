using System.Globalization;
using System.Text.Json;
using FSCM.Application.Features.Orders;
using FSCM.Application.Features.Payments;
using FSCM.Domain.Entities;

namespace FSCM.UnitTests.Payments;

internal sealed class PaymentPlanFixture : IDisposable
{
    internal static readonly DateTimeOffset Now = new(2027, 1, 10, 3, 0, 0, TimeSpan.Zero);
    internal static readonly Guid OrderId = Guid.Parse("91000000-0000-0000-0000-000000000001");
    internal static readonly Guid Actor = Guid.Parse("92000000-0000-0000-0000-000000000001");
    internal static readonly Guid PaymentId = Guid.Parse("93000000-0000-0000-0000-000000000001");
    private readonly CancellationTokenSource cancellation = new();
    internal CancellationToken Token => cancellation.Token;
    internal void CancelCaller() => cancellation.Cancel();
    internal SalesOrder Order { get; } = new() { Id = OrderId, OrderCode = "DH-001", FinalAmount = 1000m,
        PaymentMethod = OrderPaymentMethods.Credit, CreditTermDays = 14 };
    internal Payment Payment { get; } = new() { Id = PaymentId, SalesOrderId = OrderId, Method = OrderPaymentMethods.Credit,
        Status = PaymentStatuses.Unpaid, Amount = 1000m, AdjustedAmount = 1000m, ConfirmedAmount = 0m,
        FinalApprovalReference = "RUN-001", FinalApprovedAt = Now.AddHours(-1),
        CreatedAt = Now.AddHours(-1), UpdatedAt = Now.AddHours(-1), Version = 2 };
    internal PaymentPlanStore Store { get; } = new();
    internal PaymentPlanService Service => new(Store);
    internal PaymentPlanFixture(bool withLedger = false)
    {
        if (withLedger) Store.View = new(Payment, Order, new Retailer());
    }
    internal Task Create(string reference = "RUN-001") => Service.CreateForFinalApprovedOrderAsync(Order, Actor, Now, reference, Token);
    internal Task Delivered(DateTimeOffset? at = null) => Service.CreateForDeliveredOrderAsync(Order, Actor, at ?? Now, Token);
    internal Task Cancel() => Service.CancelUnpaidAsync(OrderId, "Retailer cancelled before fulfilment", Now, Token);
    internal void ReadWasLocked() => Assert.Equal((OrderId, true, Token), Assert.Single(Store.Reads));
    internal void NoWrites() { Assert.Empty(Store.Added); Assert.Empty(Store.Audits); Assert.Equal(0, Store.Saves); }
    internal async Task Error(Func<Task> action, string code, string message)
    {
        var error = await Assert.ThrowsAsync<PaymentOperationException>(action);
        Assert.Equal(code, error.Code); Assert.Equal(message, error.Message); NoWrites();
    }
    internal void Created(string method, string reference = "RUN-001")
    {
        var payment = Assert.Single(Store.Added); Assert.NotEqual(Guid.Empty, payment.Id);
        Assert.Equal(OrderId, payment.SalesOrderId); Assert.Equal(method, payment.Method); Assert.Equal(PaymentStatuses.Unpaid, payment.Status);
        Assert.Equal((1000m, 1000m, 0m), (payment.Amount, payment.AdjustedAmount, payment.ConfirmedAmount));
        Assert.Equal(reference, payment.FinalApprovalReference); Assert.Equal(Now, payment.FinalApprovedAt);
        Assert.Equal(0, payment.Version); Assert.Equal(Now, payment.CreatedAt); Assert.Equal(Now, payment.UpdatedAt);
        Assert.Null(payment.DeliveredDate); Assert.Null(payment.DueDate); Assert.Null(payment.PaidDate);
        Assert.Null(payment.ConfirmedAt); Assert.Null(payment.ConfirmedByUserId); Assert.Null(payment.CollectionMethod);
        var audit = Audit(payment.Id, "FinalPaymentLedgerCreated", Now);
        Assert.Equal("Khởi tạo sổ thanh toán từ giá trị phân bổ cuối cùng đã được duyệt", audit.Reason);
        using var json = JsonDocument.Parse(audit.NewValues!);
        Assert.Equal(OrderId, json.RootElement.GetProperty("SalesOrderId").GetGuid());
        Assert.Equal(method, json.RootElement.GetProperty("Method").GetString());
        Assert.Equal(1000m, json.RootElement.GetProperty("Amount").GetDecimal());
        Assert.Equal(1000m, json.RootElement.GetProperty("AdjustedAmount").GetDecimal());
        Assert.Equal(0m, json.RootElement.GetProperty("ConfirmedAmount").GetDecimal());
        Assert.Equal(reference, json.RootElement.GetProperty("FinalApprovalReference").GetString());
        Assert.Equal(Now, json.RootElement.GetProperty("FinalApprovedAt").GetDateTimeOffset());
        Assert.Equal(0, json.RootElement.GetProperty("Version").GetInt32());
        Assert.Equal(0, Store.Saves); ReadWasLocked();
    }
    internal void DeliveryRecorded(DateOnly day, DateOnly due, DateTimeOffset? at = null, bool credit = true)
    {
        Assert.Equal(day, Payment.DeliveredDate); Assert.Equal(due, Payment.DueDate);
        Assert.Equal(3, Payment.Version); Assert.Equal(at ?? Now, Payment.UpdatedAt);
        Assert.Equal(PaymentStatuses.Unpaid, Payment.Status); Assert.Equal(0m, Payment.ConfirmedAmount);
        Assert.Equal((1000m, 1000m), (Payment.Amount, Payment.AdjustedAmount));
        Assert.Null(Payment.ConfirmedAt); Assert.Null(Payment.ConfirmedByUserId); Assert.Null(Payment.CollectionMethod);
        Assert.Equal(Now.AddHours(-1), Payment.FinalApprovedAt); Assert.Equal("RUN-001", Payment.FinalApprovalReference);
        Assert.Equal(credit ? "Khoản phải thu bắt đầu tính hạn từ ngày nhận đủ hàng"
            : "Đã ghi nhận ngày giao đủ hàng; trạng thái thanh toán không tự động thay đổi", Payment.Note);
        var audit = Audit(PaymentId, "DeliveryDateRecorded", at ?? Now); Assert.Equal(Payment.Note, audit.Reason);
        using var json = JsonDocument.Parse(audit.NewValues!);
        Assert.Equal(OrderId, json.RootElement.GetProperty("SalesOrderId").GetGuid());
        Assert.Equal(3, json.RootElement.GetProperty("Version").GetInt32());
        Assert.Equal(day.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture), json.RootElement.GetProperty("DeliveredDate").GetString());
        Assert.Equal(due.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture), json.RootElement.GetProperty("DueDate").GetString());
        Assert.Empty(Store.Added); Assert.Equal(0, Store.Saves); ReadWasLocked();
    }
    private AuditLog Audit(Guid id, string action, DateTimeOffset at)
    {
        var audit = Assert.Single(Store.Audits); Assert.NotEqual(Guid.Empty, audit.Id); Assert.Equal(Actor, audit.UserAccountId);
        Assert.Equal("Payment", audit.EntityName); Assert.Equal(id, audit.EntityId); Assert.Equal(action, audit.Action);
        Assert.Equal(at, audit.CreatedAt); Assert.Null(audit.OldValues); return audit;
    }
    internal void Cancelled()
    {
        Assert.Equal(PaymentStatuses.Cancelled, Payment.Status); Assert.Equal(0m, Payment.AdjustedAmount);
        Assert.Equal(1000m, Payment.Amount); Assert.Equal(0m, Payment.ConfirmedAmount);
        Assert.Equal("Retailer cancelled before fulfilment", Payment.Note); Assert.Equal(Now, Payment.UpdatedAt);
        Assert.Equal(3, Payment.Version); Assert.Equal(1, Store.Saves); Assert.Empty(Store.Added); Assert.Empty(Store.Audits);
    }
    public void Dispose() => cancellation.Dispose();
}

internal sealed class PaymentPlanStore : IPaymentStore
{
    internal PaymentView? View { get; set; }
    internal Exception? ReadFailure { get; set; }
    internal Exception? SaveFailure { get; set; }
    internal Action? BeforeSave { get; set; }
    internal List<(Guid, bool, CancellationToken)> Reads { get; } = [];
    internal List<Payment> Added { get; } = [];
    internal List<AuditLog> Audits { get; } = [];
    internal List<CancellationToken> SaveTokens { get; } = [];
    internal int Saves { get; private set; }
    public Task<PaymentView?> FindByOrderAsync(Guid orderId, bool forUpdate, CancellationToken cancellationToken)
    { Reads.Add((orderId, forUpdate, cancellationToken)); if (ReadFailure is not null) throw ReadFailure; cancellationToken.ThrowIfCancellationRequested(); return Task.FromResult(View); }
    public void Add(Payment payment) => Added.Add(payment);
    public void AddAuditLog(AuditLog auditLog) => Audits.Add(auditLog);
    public Task SaveChangesAsync(CancellationToken cancellationToken)
    { Saves++; SaveTokens.Add(cancellationToken); if (SaveFailure is not null) throw SaveFailure; BeforeSave?.Invoke(); cancellationToken.ThrowIfCancellationRequested(); return Task.CompletedTask; }
    public Task<PaymentView?> FindByOperationKeyAsync(string operationKey, CancellationToken cancellationToken) => throw Unexpected();
    public Task<PaymentView?> FindByPayOsOrderCodeAsync(long payOsOrderCode, bool forUpdate, CancellationToken cancellationToken) => throw Unexpected();
    public Task<IReadOnlyCollection<PaymentView>> ListAsync(Guid actorUserId, string actorRole, CancellationToken cancellationToken) => throw Unexpected();
    public Task<bool> CanViewAsync(PaymentView view, Guid actorUserId, string actorRole, CancellationToken cancellationToken) => throw Unexpected();
    public Task<string> NextReceiptCodeAsync(DateTimeOffset issuedAt, CancellationToken cancellationToken) => throw Unexpected();
    public void AddReceipt(PaymentReceipt receipt, PaymentReceiptAllocation allocation) => throw Unexpected();
    public Task ExecuteInTransactionAsync(Func<CancellationToken, Task> operation, CancellationToken cancellationToken) => throw Unexpected();
    public void ClearTracking() => throw Unexpected();
    private static InvalidOperationException Unexpected() => new("Payment plan must not perform collection/provider/transaction operations.");
}
