using FSCM.Application.Features.Payments;
using FSCM.Domain.Entities;
using static FSCM.UnitTests.Payments.PaymentCoreFixture;

namespace FSCM.UnitTests.Payments;

[Trait("ProductionMethod", "PaymentService.CollectAsync(Guid orderId, CollectPaymentData data, string operationKey, Guid actorUserId, string actorRole, CancellationToken cancellationToken)")]
public sealed class PaymentCoreCollectTests
{
    [Fact, Trait("CaseId", "PAYMENT-CORE-COLLECT-01"), Trait("Classification", "N")]
    public async Task Invoice_installment_creates_a_matched_receipt_and_updates_the_partial_balance()
    {
        using var f = new PaymentCoreFixture(); var result = await f.Collect(); f.Collected(result, 300m, 500m, "PartiallyPaid", CollectHash);
        Assert.Equal((ReceiptKey, CollectHash), Assert.IsType<(string, string)>(f.Store.Calls.Single(c => c.Method == "FindCollectionAsync").Argument));
        Assert.Equal((RetailerId, "FT-001"), Assert.IsType<(Guid, string)>(f.Store.Calls.Single(c => c.Method == "ReceiptReferenceInUseAsync").Argument));
        Assert.Contains(f.Store.Calls, c => c.Method == "LockComplaintStateAsync");
    }

    [Fact, Trait("CaseId", "PAYMENT-CORE-COLLECT-02"), Trait("Classification", "N")]
    public async Task Legacy_without_invoice_requires_full_collection_and_uses_the_versioned_receipt_key()
    {
        using var f = new PaymentCoreFixture(); f.View = f.View with { InvoiceCode = null }; f.View.Payment.ConfirmedAmount = 0m; f.View.Payment.Status = "Unpaid";
        var result = await f.Collect(CollectData(1000m)); f.Collected(result, 1000m, 1000m, "Paid", FullLegacyHash, invoice: false);
        Assert.Equal(Today, result.PaidDate); Assert.False(result.HasDeliveryInvoice);
    }

    [Fact, Trait("CaseId", "PAYMENT-CORE-COLLECT-03"), Trait("Classification", "N")]
    public async Task Delayed_installment_replay_returns_current_state_without_reapplying_the_original_receipt()
    {
        using var f = new PaymentCoreFixture(); f.View.Payment.ConfirmedAmount = 800m; f.View.Payment.Version = 5;
        f.View.Payment.OperationKey = "later-key"; f.View.Payment.RequestHash = "5bff42fce3ea6c2e41935d1360800245a171bb8ba526b633d9525ff53dfd52f9";
        f.View.Payment.CollectionMethod = "BankTransfer"; f.View.Payment.ConfirmedByUserId = Sales; f.View.Payment.ConfirmedAt = Now.AddMinutes(-1); f.View.Payment.UpdatedAt = Now.AddMinutes(-1); f.View.Payment.Note = "later"; f.Store.CollectionReplay = f.View;
        var result = await f.Collect(role: "Sales", actor: Sales); f.Result(result, 1000m, 800m, 200m, "PartiallyPaid");
        Assert.Equal(5, result.Version); Assert.Equal("later-key", f.View.Payment.OperationKey); f.NoWrites();
        Assert.Equal(0, f.Store.Transactions); Assert.DoesNotContain(f.Store.Calls, c => c.Method == "FindByOperationKeyAsync");
        Assert.Equal((ReceiptKey, CollectHash), Assert.IsType<(string, string)>(f.Store.Calls[0].Argument));
    }

    [Fact, Trait("CaseId", "PAYMENT-CORE-COLLECT-04"), Trait("Classification", "A")]
    public async Task Sales_caller_outside_the_orders_scope_cannot_collect_money()
    {
        using var f = new PaymentCoreFixture(); f.Store.CanView = false;
        await f.Error(() => f.Collect(role: "Sales"), "forbidden", "You cannot collect this payment.");
        Assert.Equal(200m, f.View.Payment.ConfirmedAmount); Assert.Equal(3, f.View.Payment.Version);
        Assert.Equal((PaymentId, Actor, "Sales"), Assert.IsType<(Guid, Guid, string)>(f.Store.Calls.Single(c => c.Method == "CanViewAsync").Argument));
    }

    [Fact, Trait("CaseId", "PAYMENT-CORE-COLLECT-05"), Trait("Classification", "A")]
    public async Task Stale_payment_version_is_rejected_before_receipt_or_balance_changes()
    {
        using var f = new PaymentCoreFixture(); await f.Error(() => f.Collect(CollectData() with { ExpectedVersion = 2 }), "conflict", "Payment version is 3; refresh and retry.");
        Assert.Equal(200m, f.View.Payment.ConfirmedAmount); Assert.Equal(3, f.View.Payment.Version);
    }

    [Fact, Trait("CaseId", "PAYMENT-CORE-COLLECT-06"), Trait("Classification", "A")]
    public async Task Open_dispute_blocks_collection_without_creating_a_receipt()
    {
        using var f = new PaymentCoreFixture(); f.View = f.View with { HasOpenDispute = true };
        await f.Error(() => f.Collect(), "conflict", "Đơn công nợ đang có khiếu nại chưa giải quyết. Vui lòng thanh toán sau khi khiếu nại có kết quả."); Assert.Equal(200m, f.View.Payment.ConfirmedAmount);
    }

    [Fact, Trait("CaseId", "PAYMENT-CORE-COLLECT-07"), Trait("Classification", "A")]
    public async Task Cash_method_is_rejected_before_any_store_lookup()
    {
        using var f = new PaymentCoreFixture(); await f.Error(() => f.Collect(CollectData() with { CollectionMethod = "Cash" }), "validation_error", "Collection method must be BankTransfer."); Assert.Empty(f.Store.Calls);
    }

    [Fact, Trait("CaseId", "PAYMENT-CORE-COLLECT-08"), Trait("Classification", "B")]
    public async Task Zero_received_amount_is_rejected_before_store_access()
    {
        using var f = new PaymentCoreFixture(); await f.Error(() => f.Collect(CollectData(0m)), "validation_error", "Payment amount must be positive and have at most two decimal places."); Assert.Empty(f.Store.Calls);
    }

    [Fact, Trait("CaseId", "PAYMENT-CORE-COLLECT-09"), Trait("Classification", "B")]
    public async Task One_cent_over_remaining_invoice_balance_is_rejected()
    {
        using var f = new PaymentCoreFixture(); await f.Error(() => f.Collect(CollectData(800.01m)), "conflict", "Số tiền giao dịch không hợp lệ hoặc vượt dư nợ còn lại của đơn."); Assert.Equal(200m, f.View.Payment.ConfirmedAmount);
    }

    [Fact, Trait("CaseId", "PAYMENT-CORE-COLLECT-10"), Trait("Classification", "B")]
    public async Task One_cent_below_full_legacy_balance_cannot_create_a_partial_legacy_receipt()
    {
        using var f = new PaymentCoreFixture(); f.View = f.View with { InvoiceCode = null }; f.View.Payment.ConfirmedAmount = 0m; f.View.Payment.Status = "Unpaid";
        await f.Error(() => f.Collect(CollectData(999.99m)), "conflict", "Số tiền giao dịch không hợp lệ hoặc vượt dư nợ còn lại của đơn."); Assert.Equal(0m, f.View.Payment.ConfirmedAmount);
    }

}

[Trait("ProductionMethod", "PaymentService.AdjustReceivableAsync(Guid orderId, AdjustReceivableData data, string operationKey, Guid actorUserId, string actorRole, CancellationToken cancellationToken, bool closedUndeliveredShipment = false)")]
public sealed class PaymentCoreAdjustTests
{
    [Fact, Trait("CaseId", "PAYMENT-CORE-ADJUST-01"), Trait("Classification", "N")]
    public async Task Fresh_adjustment_reduces_the_obligation_without_querying_CanView_in_the_current_implementation()
    {
        using var f = new PaymentCoreFixture(); f.Store.CanView = false;
        var result = await f.Adjust(role: "Sales"); f.Adjusted(result, 1000m, 900m, 200m, "PartiallyPaid", "91235b6ed9a3719aca74ebe8112b45ecec68f4694a46a600dab19ab5813810d1");
        Assert.DoesNotContain(f.Store.Calls, c => c.Method == "CanViewAsync"); Assert.Null(f.View.Payment.PaidDate);
    }

    [Fact, Trait("CaseId", "PAYMENT-CORE-ADJUST-02"), Trait("Classification", "N")]
    public async Task Negative_adjustment_restores_the_previously_reduced_obligation_up_to_the_original_amount()
    {
        using var f = new PaymentCoreFixture(); f.View.Payment.AdjustedAmount = 900m;
        var result = await f.Adjust(AdjustData(-100m)); f.Adjusted(result, 900m, 1000m, 200m, "PartiallyPaid", "1c1fb8832b68b34486a294e37244007146548e859020475cf7e4492f05062b87");
        Assert.Null(result.PaidDate);
    }

    [Fact, Trait("CaseId", "PAYMENT-CORE-ADJUST-03"), Trait("Classification", "N")]
    public async Task Reduction_after_full_collection_keeps_paid_state_and_projects_a_refund_obligation()
    {
        using var f = new PaymentCoreFixture(); f.View.Payment.ConfirmedAmount = 1000m; f.View.Payment.Status = "Paid"; f.View.Payment.PaidDate = Today.AddDays(-1);
        f.View.Payment.CollectionMethod = "BankTransfer"; f.View.Payment.ConfirmedByUserId = Actor; f.View.Payment.ConfirmedAt = Now.AddHours(-1); f.View.Payment.UpdatedAt = Now.AddHours(-1);
        var result = await f.Adjust(); f.Adjusted(result, 1000m, 900m, 1000m, "Paid", "91235b6ed9a3719aca74ebe8112b45ecec68f4694a46a600dab19ab5813810d1", 100m);
        Assert.Equal(Today.AddDays(-1), result.PaidDate);
    }

    [Fact, Trait("CaseId", "PAYMENT-CORE-ADJUST-04"), Trait("Classification", "N")]
    public async Task Clearing_uncollected_rejected_delivery_cancels_the_obligation_instead_of_marking_paid()
    {
        using var f = new PaymentCoreFixture(); f.View.Order.Status = "DeliveryRejected"; f.View.Payment.ConfirmedAmount = 0m;
        f.View.Payment.Status = "Unpaid"; f.View.Payment.DeliveredDate = null; f.View.Payment.DueDate = null; f.View = f.View with { InvoiceCode = null };
        var result = await f.Adjust(AdjustData(1000m), closed: true); f.Adjusted(result, 1000m, 0m, 0m, "Cancelled", "b9661132a9c1922f17921fcd7330ac4a653fc2899c0d656c9854d512e45bd583");
        Assert.Null(result.PaidDate);
    }

    [Fact, Trait("CaseId", "PAYMENT-CORE-ADJUST-05"), Trait("Classification", "A")]
    public async Task A_settled_credit_payment_cannot_be_reopened_above_collected_money()
    {
        using var f = new PaymentCoreFixture(); f.View.Payment.AdjustedAmount = 900m; f.View.Payment.ConfirmedAmount = 900m; f.View.Payment.Status = "Paid";
        await f.Error(() => f.Adjust(AdjustData(-100m)), "conflict", "Không thể mở lại dư nợ của đơn đã thanh toán đủ."); Assert.Equal(900m, f.View.Payment.AdjustedAmount); Assert.Equal("Paid", f.View.Payment.Status);
    }

    [Fact, Trait("CaseId", "PAYMENT-CORE-ADJUST-06"), Trait("Classification", "A")]
    public async Task Stale_adjustment_version_is_rejected_before_mutating_the_obligation()
    {
        using var f = new PaymentCoreFixture(); await f.Error(() => f.Adjust(AdjustData() with { ExpectedVersion = 2 }), "conflict", "Payment version is 3; refresh and retry."); Assert.Equal(1000m, f.View.Payment.AdjustedAmount);
    }

    [Fact, Trait("CaseId", "PAYMENT-CORE-ADJUST-07"), Trait("Classification", "B")]
    public async Task Zero_adjustment_is_rejected_before_store_access()
    {
        using var f = new PaymentCoreFixture(); await f.Error(() => f.Adjust(AdjustData(0m)), "validation_error", "Adjustment amount must be a non-zero value with at most two decimal places."); Assert.Empty(f.Store.Calls);
    }

    [Fact, Trait("CaseId", "PAYMENT-CORE-ADJUST-08"), Trait("Classification", "B")]
    public async Task Three_decimal_places_are_rejected_without_rounding_the_adjustment()
    {
        using var f = new PaymentCoreFixture(); await f.Error(() => f.Adjust(AdjustData(0.001m)), "validation_error", "Adjustment amount must be a non-zero value with at most two decimal places."); Assert.Empty(f.Store.Calls);
    }

    [Fact, Trait("CaseId", "PAYMENT-CORE-ADJUST-09"), Trait("Classification", "B")]
    public async Task One_cent_below_zero_obligation_is_rejected()
    {
        using var f = new PaymentCoreFixture(); await f.Error(() => f.Adjust(AdjustData(1000.01m)), "conflict", "Điều chỉnh không được vượt tổng nghĩa vụ thanh toán."); Assert.Equal(1000m, f.View.Payment.AdjustedAmount);
    }

    [Fact, Trait("CaseId", "PAYMENT-CORE-ADJUST-10"), Trait("Classification", "B")]
    public async Task One_cent_above_the_original_approved_total_cannot_be_restored()
    {
        using var f = new PaymentCoreFixture(); f.View.Payment.AdjustedAmount = 900m;
        await f.Error(() => f.Adjust(AdjustData(-100.01m)), "conflict", "Adjustment cannot restore the payment obligation above the approved final total."); Assert.Equal(900m, f.View.Payment.AdjustedAmount);
    }

}

[Trait("ProductionMethod", "PaymentService.SwitchToCreditAsync(Guid orderId, int expectedVersion, Guid actorUserId, string actorRole, CancellationToken cancellationToken)")]
public sealed class PaymentCoreSwitchTests
{
    [Fact, Trait("CaseId", "PAYMENT-CORE-SWITCH-01"), Trait("Classification", "N")]
    public async Task Unpaid_prepaid_without_a_link_switches_payment_and_order_to_approved_credit()
    {
        using var f = new PaymentCoreFixture(); f.Prepaid(); var result = await f.Switch();
        Assert.Equal("Credit", f.View.Payment.Method); Assert.Equal("Credit", f.View.Order.PaymentMethod); Assert.Equal(14, f.View.Order.CreditTermDays);
        Assert.Equal(4, f.View.Payment.Version); Assert.Equal(6, f.View.Order.Version); Assert.Equal(Now, f.View.Payment.UpdatedAt); Assert.Equal(Now, f.View.Order.UpdatedAt);
        Assert.Equal(1, f.Store.Saves); Assert.Equal(1, f.Store.Transactions); Assert.Equal(1, f.Store.Clears);
        var audit = f.Audit("PaymentMethodChangedToCredit"); using var old = System.Text.Json.JsonDocument.Parse(audit.OldValues!); using var current = System.Text.Json.JsonDocument.Parse(audit.NewValues!);
        Assert.Equal("Prepaid", old.RootElement.GetProperty("Method").GetString()); Assert.Equal("Credit", current.RootElement.GetProperty("Method").GetString());
        Assert.Equal(14, current.RootElement.GetProperty("CreditTermDays").GetInt32()); Assert.Equal(4, current.RootElement.GetProperty("Version").GetInt32());
        f.Result(result, 1000m, 0m, 1000m, "Unpaid"); Assert.Empty(f.Gateway.Polls); Assert.Empty(f.Gateway.Cancels); f.Tokens();
    }

    [Fact, Trait("CaseId", "PAYMENT-CORE-SWITCH-02"), Trait("Classification", "N")]
    public async Task Pending_unpaid_link_is_cancelled_before_credit_conversion()
    {
        using var f = new PaymentCoreFixture(); f.Prepaid(); f.Link(); var result = await f.Switch();
        Assert.Equal("Credit", result.OrderPaymentMethod); Assert.Equal("CANCELLED", result.PayOsLinkStatus); Assert.Equal("link-current", result.PayOsPaymentLinkId);
        Assert.Equal(123456L, Assert.Single(f.Gateway.Polls)); Assert.Equal((123456L, "Retailer switched to credit"), Assert.Single(f.Gateway.Cancels));
        Assert.Equal(1, f.Store.Saves); Assert.Equal("PaymentMethodChangedToCredit", Assert.Single(f.Store.Audits).Action); f.Tokens();
    }

    [Fact, Trait("CaseId", "PAYMENT-CORE-SWITCH-03"), Trait("Classification", "N")]
    public async Task Expired_unpaid_link_is_retained_as_expired_without_another_cancel_request()
    {
        using var f = new PaymentCoreFixture(); f.Prepaid(); f.Link(); f.Gateway.Status = "expired"; var result = await f.Switch();
        Assert.Equal("Credit", result.OrderPaymentMethod); Assert.Equal("EXPIRED", result.PayOsLinkStatus); Assert.Single(f.Gateway.Polls); Assert.Empty(f.Gateway.Cancels);
        Assert.Equal(1, f.Store.Saves); Assert.Single(f.Store.Audits); f.Tokens();
    }

    [Fact, Trait("CaseId", "PAYMENT-CORE-SWITCH-04"), Trait("Classification", "N")]
    public async Task Already_credit_payment_replays_without_incrementing_versions_or_saving()
    {
        using var f = new PaymentCoreFixture(); var result = await f.Switch(version: 2);
        Assert.Equal("Credit", result.OrderPaymentMethod); Assert.Equal(3, result.Version); Assert.Equal(5, f.View.Order.Version);
        Assert.Equal(1, f.Store.Transactions); Assert.Equal(0, f.Store.Saves); Assert.Equal(1, f.Store.Clears); Assert.Empty(f.Store.Audits);
        Assert.Empty(f.Gateway.Polls); Assert.Empty(f.Gateway.Cancels); f.Tokens();
    }

    [Fact, Trait("CaseId", "PAYMENT-CORE-SWITCH-05"), Trait("Classification", "A")]
    public async Task Paid_gateway_link_cannot_be_converted_into_credit()
    {
        using var f = new PaymentCoreFixture(); f.Prepaid(); f.Link(); f.Gateway.Status = "PAID";
        await f.Error(() => f.Switch(), "conflict", "PayOS đã ghi nhận tiền cho đơn này. Không thể chuyển sang công nợ."); Assert.Equal("Prepaid", f.View.Payment.Method); Assert.Empty(f.Gateway.Cancels);
    }

    [Fact, Trait("CaseId", "PAYMENT-CORE-SWITCH-06"), Trait("Classification", "A")]
    public async Task Even_pending_link_with_received_money_cannot_be_converted()
    {
        using var f = new PaymentCoreFixture(); f.Prepaid(); f.Link(); f.Gateway.AmountPaid = 1;
        await f.Error(() => f.Switch(), "conflict", "PayOS đã ghi nhận tiền cho đơn này. Không thể chuyển sang công nợ."); Assert.Equal("Prepaid", f.View.Payment.Method); Assert.Empty(f.Gateway.Cancels);
    }

    [Fact, Trait("CaseId", "PAYMENT-CORE-SWITCH-07"), Trait("Classification", "A")]
    public async Task Payment_arriving_during_cancellation_prevents_credit_conversion()
    {
        using var f = new PaymentCoreFixture(); f.Prepaid(); f.Link(); f.Gateway.PaysDuringCancel = true;
        await f.Error(() => f.Switch(), "conflict", "PayOS đã ghi nhận tiền cho đơn này. Không thể chuyển sang công nợ."); Assert.Equal("Prepaid", f.View.Payment.Method); Assert.Single(f.Gateway.Cancels);
    }

    [Fact, Trait("CaseId", "PAYMENT-CORE-SWITCH-08"), Trait("Classification", "A")]
    public async Task Sales_caller_outside_order_scope_is_forbidden_before_conversion()
    {
        using var f = new PaymentCoreFixture(); f.Prepaid(); f.Store.CanView = false;
        await f.Error(() => f.Switch(role: "Sales"), "forbidden", "Bạn không có quyền với đơn hàng này."); Assert.Equal("Prepaid", f.View.Payment.Method); Assert.Empty(f.Gateway.Polls);
    }

    [Fact, Trait("CaseId", "PAYMENT-CORE-SWITCH-09"), Trait("Classification", "B")]
    public async Task One_version_behind_cannot_switch_a_prepaid_payment()
    {
        using var f = new PaymentCoreFixture(); f.Prepaid(); await f.Error(() => f.Switch(version: 2), "conflict", "Thanh toán đã thay đổi. Hãy tải lại đơn."); Assert.Equal("Prepaid", f.View.Payment.Method);
    }

    [Fact, Trait("CaseId", "PAYMENT-CORE-SWITCH-10"), Trait("Classification", "B")]
    public async Task Zero_approved_credit_days_cannot_enable_credit_conversion()
    {
        using var f = new PaymentCoreFixture(); f.Prepaid(); f.View.Retailer.CreditTermDays = 0;
        await f.Error(() => f.Switch(), "conflict", "Cửa hàng chưa được duyệt kỳ hạn công nợ."); Assert.Equal("Prepaid", f.View.Payment.Method); Assert.Empty(f.Gateway.Polls);
    }

}
