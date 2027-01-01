using FSCM.Application.Features.Complaints;
using FSCM.Application.Features.Orders;
using FSCM.UnitTests.Payments;
using FSCM.UnitTests.Refunds;
using static FSCM.UnitTests.Complaints.ComplaintFixture;
namespace FSCM.UnitTests.Complaints;
[Trait("ProductionMethod", "ComplaintService.CompleteHandlingAsync(Guid id, Guid actor, CompleteRequestHandlingData data, CancellationToken ct)")]
public sealed class ComplaintHandlingSuccessTests
{
    private static CompleteRequestHandlingData Data(decimal quantity = 1) => new(1, quantity, Now, "Warehouse posted", "PN-01");
    internal static ComplaintResult Prepare(ComplaintTransitionFixture f, string type = "FinancialAdjustment", decimal quantity = 1,
        string note = "Warehouse posted", string evidence = "PN-01")
    {
        var documents = new List<ReturnHandlingDocumentResult>
        { new(Guid.NewGuid(), "TH-01", "CollectionOrder", "Completed", 1, quantity, Now, note, evidence) };
        if (type != "Replacement") documents.Add(new(Guid.NewGuid(), "RT-01", "ReturnOrder", "Completed", 1, quantity, Now, note, evidence));
        var result = f.Prepare("Approved", type, handled: true, amount: type == "Replacement" ? 0 : quantity * 100) with
        {
            RequiresCollection = true, WarehouseReceiptRequired = true, HandledQuantity = quantity,
            Documents = documents
        };
        f.Claim.Store.Results[0] = result with { Version = 1, PhysicalHandlingCompleted = false, HandledQuantity = null,
            Documents = documents.Select(d => d with { Status = "Pending", ActualQuantity = null, CompletedAt = null, Note = null, EvidenceReference = null }).ToArray() };
        f.Claim.Store.TransitionResult = result; return result;
    }
    private static void Called(ComplaintTransitionFixture f, CompleteRequestHandlingData data)
    {
        Assert.Equal((Id, Actor, data, Now), f.Claim.Store.Calls.Single(c => c.Method == "CompleteHandlingAsync").Argument);
        Assert.Equal(1, f.Claim.Store.Transactions); Assert.Empty(f.Notices.Rows);
    }
    [Fact, Trait("CaseId", "COMPLAINT-HANDLING-03"), Trait("Classification", "N")]
    public async Task Completed_replacement_handling_skips_financial_settlement_and_rechecks_completion()
    {
        using var f = new ComplaintTransitionFixture(); var expected = Prepare(f, "Replacement"); var data = Data();
        Assert.Equal(expected, await f.Service.CompleteHandlingAsync(Id, Actor, data, f.Claim.Token));
        Assert.Empty(f.Claim.Store.Settlements); f.CompletionHeld(); Called(f, data);
    }
    [Fact, Trait("CaseId", "COMPLAINT-HANDLING-04"), Trait("Classification", "N")]
    public async Task Physical_evidence_stays_approved_while_other_parts_have_not_activated_the_ledger()
    {
        using var f = new ComplaintTransitionFixture(); using var payment = new PaymentCoreFixture(); using var refund = new RefundFixture();
        var expected = Prepare(f); var data = Data();
        payment.View.Order.Id = f.Completion.Order; payment.View.Order.OrderCode = "DH-0000000001";
        payment.View.Order.RetailerId = f.Completion.Points.Retailer; payment.View.Retailer.Id = f.Completion.Points.Retailer;
        payment.View.Retailer.UserAccountId = Actor; payment.View.Order.Status = OrderStatuses.Delivering;
        payment.View.Payment.SalesOrderId = f.Completion.Order; payment.View.Payment.Status = "Unpaid";
        payment.View.Payment.ConfirmedAmount = 0; payment.View.Payment.DeliveredDate = null; payment.View.Payment.DueDate = null;
        payment.View = payment.View with { InvoiceCode = null };
        f.Completion.Store.View = f.Completion.Store.View! with { Status = OrderStatuses.Delivering };
        f.Completion.Points.Set(f.Completion.Points.View() with { OrderStatus = OrderStatuses.Delivering, PaymentSettled = false, Program = null });
        f.Payments = payment.Service; f.Refunds = refund.Service;
        Assert.Equal(expected, await f.Service.CompleteHandlingAsync(Id, Actor, data, f.Claim.Token));
        Assert.Empty(f.Claim.Store.Settlements); Assert.Equal(0, payment.Store.Saves);
        Assert.Empty(refund.Store.Calls); f.CompletionHeld(); Called(f, data);
    }
    [Fact, Trait("CaseId", "COMPLAINT-HANDLING-05"), Trait("Classification", "A")]
    public async Task Ready_nonzero_adjustment_without_financial_services_does_not_mark_settlement()
    {
        using var f = new ComplaintTransitionFixture(); Prepare(f);
        var error = await Assert.ThrowsAsync<ComplaintOperationException>(() => f.Service.CompleteHandlingAsync(Id, Actor, Data(), f.Claim.Token));
        Assert.Equal("conflict", error.Code); Assert.Equal("Dịch vụ đối soát tài chính chưa sẵn sàng.", error.Message);
        Assert.Empty(f.Claim.Store.Settlements); Assert.Empty(f.Completion.Store.Reads);
    }
    [Fact, Trait("CaseId", "COMPLAINT-HANDLING-06"), Trait("Classification", "B")]
    public async Task Verified_zero_quantity_handling_settles_zero_amount_and_preserves_the_counted_quantity()
    {
        using var f = new ComplaintTransitionFixture(); Prepare(f, quantity: 0); var data = Data(0);
        var result = await f.Service.CompleteHandlingAsync(Id, Actor, data, f.Claim.Token);
        Assert.Equal("Resolved", result.Status); Assert.Equal(0m, result.HandledQuantity); Assert.Equal(0m, result.AdjustmentAmount);
        Assert.Equal(0m, result.DebtOffsetAmount); Assert.Equal(0m, result.RefundAmount); Assert.Equal(3, result.Version);
        Assert.Equal((Id, 0m, 0m, (Guid?)null, Now, f.Claim.Token), Assert.Single(f.Claim.Store.Settlements)); f.CompletionHeld(); Called(f, data);
    }
    [Fact, Trait("CaseId", "COMPLAINT-HANDLING-07"), Trait("Classification", "A")]
    public async Task Completion_read_failure_propagates_after_physical_handling()
    {
        using var f = new ComplaintTransitionFixture(); Prepare(f, "Replacement"); var error = new IOException("completion unavailable"); f.Completion.Store.ReadFailure = error;
        Assert.Same(error, await Assert.ThrowsAsync<IOException>(() => f.Service.CompleteHandlingAsync(Id, Actor, Data(), f.Claim.Token)));
        Assert.True(Assert.Single(f.Claim.Store.Results).PhysicalHandlingCompleted); Assert.Empty(f.Claim.Store.Settlements); Assert.Empty(f.Notices.Rows);
    }
    [Fact, Trait("CaseId", "COMPLAINT-HANDLING-08"), Trait("Classification", "A")]
    public async Task Settlement_write_failure_stops_before_completion()
    {
        using var f = new ComplaintTransitionFixture(); Prepare(f, quantity: 0); var error = new IOException("settlement unavailable");
        f.Claim.Store.FailingMethod = "RecordSettlementAsync"; f.Claim.Store.Failure = error;
        Assert.Same(error, await Assert.ThrowsAsync<IOException>(() => f.Service.CompleteHandlingAsync(Id, Actor, Data(0), f.Claim.Token)));
        Assert.Empty(f.Completion.Store.Reads); Assert.Empty(f.Claim.Store.Settlements);
    }
    [Fact, Trait("CaseId", "COMPLAINT-HANDLING-09"), Trait("Classification", "B")]
    public async Task Replay_of_already_resolved_handling_returns_its_version_without_another_settlement()
    {
        using var f = new ComplaintTransitionFixture(); var expected = Prepare(f) with { Status = "Resolved", Version = 3, FinancialAdjustmentApplied = true };
        f.Claim.Store.Results[0] = expected; f.Claim.Store.TransitionResult = expected; var data = Data();
        Assert.Equal(expected, await f.Service.CompleteHandlingAsync(Id, Actor, data, f.Claim.Token));
        Assert.Empty(f.Claim.Store.Settlements); f.CompletionHeld(); Called(f, data);
    }
    [Fact, Trait("CaseId", "COMPLAINT-HANDLING-10"), Trait("Classification", "B")]
    public async Task Cancellation_before_transaction_entry_prevents_handling_and_completion()
    {
        using var f = new ComplaintTransitionFixture(); using var cancellation = new CancellationTokenSource(); cancellation.Cancel();
        var error = await Assert.ThrowsAnyAsync<OperationCanceledException>(() => f.Service.CompleteHandlingAsync(Id, Actor, Data(), cancellation.Token));
        Assert.Equal(cancellation.Token, error.CancellationToken); Assert.Equal("ExecuteInTransactionAsync", Assert.Single(f.Claim.Store.Calls).Method);
        Assert.Empty(f.Completion.Store.Reads); Assert.Empty(f.Claim.Store.Settlements);
    }
}
