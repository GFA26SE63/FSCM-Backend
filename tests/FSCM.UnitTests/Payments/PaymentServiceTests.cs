using FSCM.Application.Features.Orders;
using FSCM.Application.Features.Payments;
using FSCM.Domain.Authorization;
using FSCM.Domain.Entities;
using FSCM.Application.Features.Loyalty;
using FSCM.UnitTests.Loyalty;
using FSCM.UnitTests.Orders;

namespace FSCM.UnitTests.Payments;

public sealed class PaymentServiceTests
{
    private static readonly DateTimeOffset Now = new(2026, 10, 15, 3, 0, 0, TimeSpan.Zero);

    [Fact]
    public async Task Retailer_switches_unpaid_prepaid_to_approved_credit_idempotently()
    {
        var fixture = new Fixture(OrderPaymentMethods.Prepaid);
        fixture.Order.Status = OrderStatuses.PaymentPending;
        fixture.Retailer.CreditTermDays = 14;
        var first = await fixture.Service.SwitchToCreditAsync(
            fixture.Order.Id, 0, fixture.RetailerUserId, SystemRoles.Retailer, default);
        var replay = await fixture.Service.SwitchToCreditAsync(
            fixture.Order.Id, 0, fixture.RetailerUserId, SystemRoles.Retailer, default);
        Assert.Equal(OrderPaymentMethods.Credit, fixture.Payment!.Method);
        Assert.Equal(14, fixture.Order.CreditTermDays);
        Assert.Equal(0m, fixture.Payment.ConfirmedAmount);
        Assert.Equal(first.Version, replay.Version);
        Assert.Single(fixture.Store.Audits);
    }

    [Theory]
    [InlineData(false, 0, 0)]
    [InlineData(true, 0, 14)]
    [InlineData(false, 1, 14)]
    public async Task Credit_switch_rejects_ineligible_or_unverifiable_payments(
        bool linkedCheckout, int confirmedAmount, int creditDays)
    {
        var fixture = new Fixture(OrderPaymentMethods.Prepaid);
        fixture.Order.Status = OrderStatuses.PaymentPending;
        fixture.Retailer.CreditTermDays = creditDays;
        fixture.Payment!.ConfirmedAmount = confirmedAmount;
        fixture.Payment.PayOsPaymentLinkId = linkedCheckout ? "active-link" : null;
        await Assert.ThrowsAsync<PaymentOperationException>(() =>
            fixture.Service.SwitchToCreditAsync(fixture.Order.Id, 0,
                fixture.RetailerUserId, SystemRoles.Retailer, default));
        Assert.Equal(OrderPaymentMethods.Prepaid, fixture.Payment.Method);
    }

    [Theory]
    [InlineData("PENDING", "CANCELLED", 1)]
    [InlineData("EXPIRED", "EXPIRED", 0)]
    public async Task Credit_switch_closes_only_an_unpaid_checkout(
        string payOsStatus, string expectedStatus, int cancellations)
    {
        var fixture = new Fixture(OrderPaymentMethods.Prepaid);
        fixture.Order.Status = OrderStatuses.PaymentPending;
        fixture.Retailer.CreditTermDays = 14;
        fixture.Payment!.PayOsOrderCode = 123;
        fixture.Payment.PayOsPaymentLinkId = "test-link";
        fixture.Gateway.LinkStatus = payOsStatus;

        var result = await fixture.Service.SwitchToCreditAsync(
            fixture.Order.Id, 0, fixture.RetailerUserId, SystemRoles.Retailer, default);

        Assert.Equal(OrderPaymentMethods.Credit, result.OrderPaymentMethod);
        Assert.Equal(expectedStatus, result.PayOsLinkStatus);
        Assert.Equal("test-link", result.PayOsPaymentLinkId);
        Assert.Equal(cancellations, fixture.Gateway.CancelCount);
    }

    [Theory]
    [InlineData("PAID", 0, false)]
    [InlineData("PENDING", 1, false)]
    [InlineData("PENDING", 0, true)]
    public async Task Credit_switch_refuses_collected_money_including_a_payment_during_cancellation(
        string payOsStatus, long amountPaid, bool paysDuringCancellation)
    {
        var fixture = new Fixture(OrderPaymentMethods.Prepaid);
        fixture.Order.Status = OrderStatuses.PaymentPending;
        fixture.Retailer.CreditTermDays = 14;
        fixture.Payment!.PayOsOrderCode = 123;
        fixture.Payment.PayOsPaymentLinkId = "test-link";
        fixture.Gateway.LinkStatus = payOsStatus;
        fixture.Gateway.AmountPaid = amountPaid;
        fixture.Gateway.PayDuringCancellation = paysDuringCancellation;

        await Assert.ThrowsAsync<PaymentOperationException>(() =>
            fixture.Service.SwitchToCreditAsync(
                fixture.Order.Id, 0, fixture.RetailerUserId, SystemRoles.Retailer, default));

        Assert.Equal(OrderPaymentMethods.Prepaid, fixture.Payment.Method);
        Assert.Equal(paysDuringCancellation ? 1 : 0, fixture.Gateway.CancelCount);
        Assert.Empty(fixture.Store.Audits);
    }

    [Fact]
    public async Task Credit_switch_rejects_another_retailer()
    {
        var fixture = new Fixture(OrderPaymentMethods.Prepaid);
        fixture.Order.Status = OrderStatuses.PaymentPending;
        fixture.Retailer.CreditTermDays = 14;
        await Assert.ThrowsAsync<PaymentOperationException>(() =>
            fixture.Service.SwitchToCreditAsync(fixture.Order.Id, 0,
                Guid.NewGuid(), SystemRoles.Retailer, default));
        Assert.Equal(OrderPaymentMethods.Prepaid, fixture.Payment!.Method);
    }

    [Fact]
    public async Task Final_approval_creates_ledger_and_delivery_sets_credit_due_date()
    {
        var fixture = new Fixture(OrderPaymentMethods.Credit, creditTermDays: 14, withPayment: false);

        await fixture.Plan.CreateForFinalApprovedOrderAsync(
            fixture.Order, fixture.RetailerUserId, Now.AddHours(-1), "RUN-20261015-01", default);
        await fixture.Plan.CreateForDeliveredOrderAsync(
            fixture.Order, fixture.RetailerUserId, Now, default);

        var payment = Assert.Single(fixture.Store.Payments);
        Assert.Equal(PaymentStatuses.Unpaid, payment.Status);
        Assert.Equal(new DateOnly(2026, 10, 29), payment.DueDate);
        Assert.Null(payment.ConfirmedByUserId);
        Assert.Equal(2, fixture.Store.Audits.Count);
        Assert.Equal("FinalPaymentLedgerCreated", fixture.Store.Audits[0].Action);
        Assert.Equal("DeliveryDateRecorded", fixture.Store.Audits[1].Action);
        Assert.Equal(fixture.RetailerUserId, fixture.Store.Audits[1].UserAccountId);
    }

    [Theory]
    [InlineData(OrderPaymentMethods.Prepaid)]
    public async Task Delivered_non_credit_order_is_not_settled_automatically(string method)
    {
        var fixture = new Fixture(method, creditTermDays: 0, withPayment: false);

        await fixture.Plan.CreateForFinalApprovedOrderAsync(
            fixture.Order, fixture.RetailerUserId, Now.AddHours(-1), "RUN-20261015-01", default);
        await fixture.Plan.CreateForDeliveredOrderAsync(
            fixture.Order, fixture.RetailerUserId, Now, default);

        var payment = Assert.Single(fixture.Store.Payments);
        Assert.Equal(PaymentStatuses.Unpaid, payment.Status);
        Assert.Equal(0, payment.ConfirmedAmount);
        Assert.Null(payment.CollectionMethod);
        Assert.Null(payment.ConfirmedByUserId);
        Assert.Equal("DeliveryDateRecorded", fixture.Store.Audits[1].Action);
    }

    [Fact]
    public async Task Cash_collection_method_is_rejected()
    {
        var fixture = new Fixture();

        var exception = await Assert.ThrowsAsync<PaymentOperationException>(() => fixture.CollectAsync(
            Guid.NewGuid(), SystemRoles.Operator, PaymentCollectionMethods.Cash));

        Assert.Equal("validation_error", exception.Code);
    }

    [Fact]
    public async Task Full_credit_collection_closes_delivered_order_during_complaint_window()
    {
        var fixture = new Fixture();
        fixture.CompletionStore.Views[fixture.Order.Id] = new(
            fixture.Order.Id, OrderStatuses.Delivered, PaymentSettled: true, HasOpenComplaint: false,
            DeliveredAt: Now.AddHours(-1), CompletionGraceDays: 3, HasCollectedCreditPayment: true);

        await fixture.CollectAsync(
            Guid.NewGuid(), SystemRoles.Operator, PaymentCollectionMethods.BankTransfer);

        Assert.Equal(OrderStatuses.Completed, fixture.Order.Status);
        Assert.Contains(fixture.Order.Id, fixture.CompletionStore.Completed);
        Assert.Matches(@"^PT-\d{8}-0001$", Assert.Single(fixture.Store.Receipts).ReceiptCode);
    }

    [Fact]
    public async Task Bank_transfer_correction_rejects_a_partial_amount_without_creating_a_receipt()
    {
        var fixture = new Fixture();
        var error = await Assert.ThrowsAsync<PaymentOperationException>(() => fixture.Service.CollectAsync(
            fixture.Order.Id, new(PaymentCollectionMethods.BankTransfer, 0, null, "BANK-001", 1m),
            "partial-amount", Guid.NewGuid(), SystemRoles.Operator, default));
        Assert.Equal("conflict", error.Code);
        Assert.Empty(fixture.Store.Receipts);
        Assert.Equal(0m, fixture.Payment!.ConfirmedAmount);
    }

    [Fact]
    public async Task Correction_of_a_paid_delivered_order_reevaluates_without_a_second_receipt()
    {
        var fixture = new Fixture();
        fixture.Payment!.Status = PaymentStatuses.Paid;
        fixture.Payment.ConfirmedAmount = fixture.Payment.AdjustedAmount;
        fixture.CompletionStore.Views[fixture.Order.Id] = new(
            fixture.Order.Id, OrderStatuses.Delivered, PaymentSettled: true, HasOpenComplaint: false,
            DeliveredAt: Now.AddHours(-1), CompletionGraceDays: 3, HasCollectedCreditPayment: true);
        await fixture.CollectAsync(Guid.NewGuid(), SystemRoles.Operator, PaymentCollectionMethods.BankTransfer);
        Assert.Equal(OrderStatuses.Completed, fixture.Order.Status);
        Assert.Empty(fixture.Store.Receipts);
    }

    [Fact]
    public async Task Increasing_a_settled_credit_obligation_cannot_reopen_its_balance()
    {
        var fixture = new Fixture();
        fixture.Payment!.Status = PaymentStatuses.Paid;
        fixture.Payment.AdjustedAmount -= 100_000m;
        fixture.Payment.ConfirmedAmount = fixture.Payment.AdjustedAmount;
        var error = await Assert.ThrowsAsync<PaymentOperationException>(() => fixture.Service.AdjustReceivableAsync(
            fixture.Order.Id, new(-100_000m, "Khôi phục nghĩa vụ cũ", 0),
            "restore-paid", Guid.NewGuid(), SystemRoles.Operator, default));
        Assert.Equal("conflict", error.Code);
        Assert.Equal(PaymentStatuses.Paid, fixture.Payment.Status);
        Assert.Equal(fixture.Payment.ConfirmedAmount, fixture.Payment.AdjustedAmount);
    }

    [Theory]
    [InlineData(OrderStatuses.DeliveryRejected, 0, PaymentStatuses.Cancelled)]
    [InlineData(OrderStatuses.DeliveryRejected, 100_000, PaymentStatuses.Paid)]
    [InlineData(OrderStatuses.Delivering, 0, PaymentStatuses.Paid)]
    public async Task Clearing_the_obligation_cancels_only_an_uncollected_rejected_order(
        string orderStatus, int confirmed, string expected)
    {
        var fixture = new Fixture();
        fixture.Order.Status = orderStatus;
        fixture.Payment!.ConfirmedAmount = confirmed;

        var result = await fixture.Service.AdjustReceivableAsync(
            fixture.Order.Id, new(fixture.Payment.AdjustedAmount, "Ngừng giao", 0),
            "close-rejected", Guid.NewGuid(), SystemRoles.Operator, default, closedUndeliveredShipment: true);

        Assert.Equal(expected, result.Status);
        Assert.Equal(expected == PaymentStatuses.Cancelled, fixture.Payment.PaidDate is null);
    }

    [Fact]
    public async Task Operator_records_bank_transfer_collection()
    {
        var fixture = new Fixture();
        var operatorUserId = Guid.NewGuid();

        var result = await fixture.CollectAsync(
            operatorUserId, SystemRoles.Operator, PaymentCollectionMethods.BankTransfer);

        Assert.Equal(PaymentStatuses.Paid, result.Status);
        Assert.Equal(fixture.Order.FinalAmount, result.Amount);
        Assert.Equal(PaymentCollectionMethods.BankTransfer, result.CollectionMethod);
        Assert.Equal(operatorUserId, result.ConfirmedByUserId);
        Assert.Equal(1, result.Version);
        var audit = Assert.Single(fixture.Store.Audits);
        Assert.Equal("Collected", audit.Action);
        Assert.Equal(operatorUserId, audit.UserAccountId);
        Assert.Contains("Thu đủ công nợ", audit.Reason);
    }

    [Fact]
    public async Task Delegated_collection_can_record_bank_transfer()
    {
        var fixture = new Fixture();
        var result = await fixture.CollectAsync(fixture.SalesUserId, SystemRoles.Sales, PaymentCollectionMethods.BankTransfer);
        Assert.NotNull(result);
    }

    [Fact]
    public async Task Sales_cannot_collect_another_sales_order()
    {
        var fixture = new Fixture();

        var exception = await Assert.ThrowsAsync<PaymentOperationException>(() => fixture.CollectAsync(
            Guid.NewGuid(), SystemRoles.Sales, PaymentCollectionMethods.BankTransfer));

        Assert.Equal("forbidden", exception.Code);
    }

    [Fact]
    public async Task Past_due_unpaid_receivable_is_reported_as_overdue()
    {
        var fixture = new Fixture();
        fixture.Payment!.DueDate = new DateOnly(2026, 10, 12);

        var result = Assert.Single(await fixture.Service.ListAsync(
            fixture.SalesUserId, SystemRoles.Sales, PaymentStatuses.Overdue, default));

        Assert.Equal(PaymentStatuses.Overdue, result.Status);
        Assert.Equal(3, result.DaysOverdue);
    }

    [Fact]
    public async Task Repeated_collection_key_is_idempotent_and_payload_change_conflicts()
    {
        var fixture = new Fixture();
        var operatorUserId = Guid.NewGuid();
        var first = await fixture.CollectAsync(
            operatorUserId, SystemRoles.Operator, PaymentCollectionMethods.BankTransfer);
        var repeated = await fixture.CollectAsync(
            operatorUserId, SystemRoles.Operator, PaymentCollectionMethods.BankTransfer, expectedVersion: 0);

        Assert.Equal(first.Id, repeated.Id);
        var exception = await Assert.ThrowsAsync<PaymentOperationException>(() =>
            fixture.Service.CollectAsync(fixture.Order.Id,
                new(PaymentCollectionMethods.BankTransfer, 1, "Nội dung khác", "BANK-001", fixture.Order.FinalAmount),
                "payment-test-001", operatorUserId, SystemRoles.Operator, default));
        Assert.Equal("conflict", exception.Code);
    }

    [Fact]
    public async Task Collection_rejects_stale_version()
    {
        var fixture = new Fixture();

        var exception = await Assert.ThrowsAsync<PaymentOperationException>(() => fixture.CollectAsync(
            Guid.NewGuid(), SystemRoles.Operator, PaymentCollectionMethods.BankTransfer, expectedVersion: 2));

        Assert.Equal("conflict", exception.Code);
    }

    [Fact]
    public async Task Collection_is_blocked_while_order_has_an_unresolved_dispute()
    {
        var fixture = new Fixture();
        fixture.Store.HasOpenDispute = true;

        var exception = await Assert.ThrowsAsync<PaymentOperationException>(() => fixture.CollectAsync(
            Guid.NewGuid(), SystemRoles.Operator, PaymentCollectionMethods.BankTransfer));

        Assert.Equal("conflict", exception.Code);
        Assert.Equal(PaymentStatuses.Unpaid, fixture.Payment!.Status);
    }

    [Fact]
    public async Task Scoped_user_creates_payos_qr_checkout_for_final_approved_prepaid_order()
    {
        var fixture = new Fixture(OrderPaymentMethods.Prepaid);

        var result = await fixture.Service.CreatePayOsCheckoutAsync(
            fixture.Order.Id, new(0), fixture.SalesUserId, SystemRoles.Sales, default);
        var replay = await fixture.Service.CreatePayOsCheckoutAsync(
            fixture.Order.Id, new(0), fixture.SalesUserId, SystemRoles.Sales, default);

        Assert.Equal(fixture.Payment!.Amount, result.Amount);
        Assert.Equal(result.PaymentLinkId, replay.PaymentLinkId);
        Assert.Equal("https://pay.payos.vn/web/test-link", result.CheckoutUrl);
        Assert.Equal("PAYOS-QR", result.QrCode);
        Assert.Equal("PENDING", result.Status);
        Assert.Equal(1, result.PaymentVersion);
        Assert.Equal("PayOsCheckoutCreated", Assert.Single(fixture.Store.Audits).Action);
    }

    [Fact]
    public async Task Verified_payos_webhook_records_bank_transfer_idempotently()
    {
        var fixture = new Fixture(OrderPaymentMethods.Prepaid);
        var checkout = await fixture.Service.CreatePayOsCheckoutAsync(
            fixture.Order.Id, new(0), fixture.SalesUserId, SystemRoles.Sales, default);
        var webhook = fixture.Gateway.CreateWebhook(checkout);

        var first = await fixture.Service.HandlePayOsWebhookAsync(webhook, default);
        var repeated = await fixture.Service.HandlePayOsWebhookAsync(webhook, default);

        Assert.True(first.Processed);
        Assert.True(repeated.Processed);
        Assert.Equal(PaymentStatuses.Paid, fixture.Payment!.Status);
        Assert.Equal(fixture.Payment.Amount, fixture.Payment.ConfirmedAmount);
        Assert.Equal(PaymentCollectionMethods.BankTransfer, fixture.Payment.CollectionMethod);
        Assert.Equal("FT-PAYOS-001", fixture.Payment.PayOsReference);
        Assert.Equal(2, fixture.Payment.Version);
        Assert.Equal(2, fixture.Store.Audits.Count);
        Assert.Equal("PayOsPaymentConfirmed", fixture.Store.Audits[1].Action);
        Assert.Null(Assert.Single(fixture.Store.Transfers).ExceptionReason);
    }

    [Fact]
    public async Task Report5_NFR03_unverified_payment_stays_unpaid_and_verified_replay_confirms_once()
    {
        var fixture = new Fixture(OrderPaymentMethods.Prepaid);
        var checkout = await fixture.Service.CreatePayOsCheckoutAsync(
            fixture.Order.Id, new(0), fixture.SalesUserId, SystemRoles.Sales, default);

        Assert.Equal(PaymentStatuses.Unpaid, fixture.Payment!.Status);
        Assert.Equal(0m, fixture.Payment.ConfirmedAmount);
        Assert.Empty(fixture.Store.Receipts);

        var webhook = fixture.Gateway.CreateWebhook(checkout);
        await fixture.Service.HandlePayOsWebhookAsync(webhook, default);
        await fixture.Service.HandlePayOsWebhookAsync(webhook, default);

        Assert.Equal(PaymentStatuses.Paid, fixture.Payment.Status);
        Assert.Equal(fixture.Payment.AdjustedAmount, fixture.Payment.ConfirmedAmount);
        Assert.Equal(2, fixture.Payment.Version);
        Assert.Equal(2, fixture.Store.Audits.Count);
        Assert.Single(fixture.Store.Audits, audit => audit.Action == "PayOsPaymentConfirmed");
        Assert.Empty(fixture.Store.Receipts);
    }

    [Theory]
    [InlineData("CANCELLED")]
    [InlineData("EXPIRED")]
    public async Task Replaced_prepaid_link_transfer_goes_to_finance_and_the_new_link_can_pay(string closedStatus)
    {
        var fixture = new Fixture(OrderPaymentMethods.Prepaid);
        var first = await fixture.Service.CreatePayOsCheckoutAsync(
            fixture.Order.Id, new(0), fixture.RetailerUserId, SystemRoles.Retailer, default);
        fixture.Gateway.LinkStatus = closedStatus;
        var read = await fixture.Service.GetByOrderAsync(
            fixture.Order.Id, fixture.RetailerUserId, SystemRoles.Retailer, default);

        var second = await fixture.Service.CreatePayOsCheckoutAsync(
            fixture.Order.Id, new(read.Version), fixture.RetailerUserId, SystemRoles.Retailer, default);

        Assert.Equal(closedStatus, read.PayOsLinkStatus);
        Assert.NotEqual(first.PaymentLinkId, second.PaymentLinkId);
        Assert.NotEqual(first.OrderCode, second.OrderCode);
        Assert.Equal("PENDING", second.Status);
        Assert.Equal(2, fixture.Gateway.CreateCount);

        var staleWebhook = fixture.Gateway.CreateWebhook(first, "FT-OLD-LINK");
        Assert.True((await fixture.Service.HandlePayOsWebhookAsync(staleWebhook, default)).Processed);
        Assert.True((await fixture.Service.HandlePayOsWebhookAsync(staleWebhook, default)).Processed);
        Assert.Equal(PaymentStatuses.Unpaid, fixture.Payment!.Status);
        Assert.Equal(second.PaymentLinkId, fixture.Payment.PayOsPaymentLinkId);
        Assert.Equal(0, fixture.Payment.ConfirmedAmount);
        Assert.Equal("CheckoutMismatch", Assert.Single(fixture.Store.Transfers).ExceptionReason);
        Assert.Equal(2, fixture.Store.Checkouts.Count);

        await fixture.Service.HandlePayOsWebhookAsync(fixture.Gateway.CreateWebhook(second), default);
        Assert.Equal(PaymentStatuses.Paid, fixture.Payment.Status);
        Assert.Equal(2, fixture.Store.Transfers.Count);
    }

    [Fact]
    public async Task Cancelled_order_records_transfer_once_and_finance_can_resolve_it()
    {
        var fixture = new Fixture(OrderPaymentMethods.Prepaid);
        var checkout = await fixture.Service.CreatePayOsCheckoutAsync(
            fixture.Order.Id, new(0), fixture.RetailerUserId, SystemRoles.Retailer, default);
        fixture.Order.Status = OrderStatuses.Withdrawn;
        fixture.Payment!.Status = PaymentStatuses.Cancelled;
        var webhook = fixture.Gateway.CreateWebhook(checkout);

        Assert.True((await fixture.Service.HandlePayOsWebhookAsync(webhook, default)).Processed);
        Assert.True((await fixture.Service.HandlePayOsWebhookAsync(webhook, default)).Processed);
        var transfer = Assert.Single(fixture.Store.Transfers);
        Assert.Equal("OrderCancelled", transfer.ExceptionReason);
        Assert.Equal(webhook.Data.Reference, transfer.Reference);
        Assert.Equal(webhook.Data.Amount, transfer.Amount);
        Assert.Equal(PaymentStatuses.Cancelled, fixture.Payment.Status);
        Assert.Equal(OrderStatuses.Withdrawn, fixture.Order.Status);
        Assert.Equal(0, fixture.Payment.ConfirmedAmount);
        Assert.DoesNotContain(fixture.Store.Audits, audit => audit.Action == "PayOsPaymentConfirmed");

        await fixture.Service.ResolvePayOsReconciliationAsync(
            transfer.Reference, "Đã hoàn qua ngân hàng", "REFUND-01", fixture.SalesUserId, default);
        await fixture.Service.ResolvePayOsReconciliationAsync(
            transfer.Reference, "Đã hoàn qua ngân hàng", "REFUND-01", fixture.SalesUserId, default);
        Assert.True((await fixture.Service.HandlePayOsWebhookAsync(webhook, default)).Processed);
        Assert.Single(fixture.Store.Transfers);
        Assert.Equal(fixture.SalesUserId, transfer.ResolvedByUserId);
        Assert.NotNull(transfer.ResolvedAt);
        Assert.Equal("REFUND-01", transfer.EvidenceReference);
        Assert.Single(fixture.Store.Audits, audit => audit.Action == "PayOsTransferReconciled");
    }

    [Fact]
    public async Task Only_verified_known_transfers_enter_reconciliation()
    {
        var fixture = new Fixture(OrderPaymentMethods.Prepaid);
        var checkout = await fixture.Service.CreatePayOsCheckoutAsync(
            fixture.Order.Id, new(0), fixture.RetailerUserId, SystemRoles.Retailer, default);
        var webhook = fixture.Gateway.CreateWebhook(checkout);

        var unknown = webhook with { Data = webhook.Data with { OrderCode = 1, PaymentLinkId = "unknown" } };
        Assert.False((await fixture.Service.HandlePayOsWebhookAsync(unknown, default)).Processed);
        Assert.False((await fixture.Service.HandlePayOsWebhookAsync(webhook with { Success = false }, default)).Processed);
        Assert.Empty(fixture.Store.Transfers);

        var unmatched = webhook with { Data = webhook.Data with { Amount = webhook.Data.Amount - 1 } };
        Assert.True((await fixture.Service.HandlePayOsWebhookAsync(unmatched, default)).Processed);
        Assert.Equal("AmountOrCurrencyMismatch", Assert.Single(fixture.Store.Transfers).ExceptionReason);
        Assert.Equal(PaymentStatuses.Unpaid, fixture.Payment!.Status);
    }

    [Fact]
    public async Task Pending_prepaid_link_is_reused_without_creating_another()
    {
        var fixture = new Fixture(OrderPaymentMethods.Prepaid);
        var first = await fixture.Service.CreatePayOsCheckoutAsync(
            fixture.Order.Id, new(0), fixture.RetailerUserId, SystemRoles.Retailer, default);
        var read = await fixture.Service.GetByOrderAsync(
            fixture.Order.Id, fixture.RetailerUserId, SystemRoles.Retailer, default);

        var again = await fixture.Service.CreatePayOsCheckoutAsync(
            fixture.Order.Id, new(read.Version), fixture.RetailerUserId, SystemRoles.Retailer, default);

        Assert.Equal(first.CheckoutUrl, again.CheckoutUrl);
        Assert.Equal(1, fixture.Gateway.CreateCount);
    }

    [Fact]
    public async Task Reading_prepaid_payment_reconciles_paid_link_when_webhook_is_delayed()
    {
        var fixture = new Fixture(OrderPaymentMethods.Prepaid);
        var checkout = await fixture.Service.CreatePayOsCheckoutAsync(
            fixture.Order.Id, new(0), fixture.RetailerUserId, SystemRoles.Retailer, default);
        var webhook = fixture.Gateway.CreateWebhook(checkout);
        fixture.Gateway.Transactions = [new(webhook.Data.Reference, webhook.Data.Amount, webhook.Data.TransactionDateTime)];
        fixture.Gateway.LinkStatus = "PAID";

        var result = await fixture.Service.GetByOrderAsync(
            fixture.Order.Id, fixture.RetailerUserId, SystemRoles.Retailer, default);

        Assert.Equal(PaymentStatuses.Paid, result.Status);
        Assert.Equal(result.Amount, result.ConfirmedAmount);
        Assert.Equal("PAID", result.PayOsLinkStatus);
        Assert.Equal(webhook.Data.Reference, result.PayOsReference);
        await fixture.Service.HandlePayOsWebhookAsync(webhook, default);
        Assert.Null(Assert.Single(fixture.Store.Transfers).ExceptionReason);
    }

    [Fact]
    public async Task Reading_a_paid_prepaid_payment_finishes_a_stranded_po_conversion()
    {
        // Paid was committed but the PO gate never finished: the order sat in PaymentPending.
        var fixture = new Fixture(OrderPaymentMethods.Prepaid);
        fixture.Order.Status = OrderStatuses.PaymentPending;
        fixture.Payment!.Status = PaymentStatuses.Paid;
        fixture.Payment.ConfirmedAmount = fixture.Payment.Amount;
        var gateStore = new GateStore(fixture.Order, fixture.Payment);
        var service = new PaymentService(fixture.Store, fixture.Gateway, new FixedTimeProvider(Now),
            new PurchaseOrderGateService(gateStore, new FixedTimeProvider(Now)));

        var result = await service.GetByOrderAsync(
            fixture.Order.Id, fixture.RetailerUserId, SystemRoles.Retailer, default);
        await service.GetByOrderAsync(
            fixture.Order.Id, fixture.RetailerUserId, SystemRoles.Retailer, default);

        Assert.Equal(PaymentStatuses.Paid, result.Status);
        Assert.Equal(OrderStatuses.ConvertedToPo, fixture.Order.Status);
        Assert.Equal(1, gateStore.PurchaseOrderAddCount);
    }

    [Fact]
    public async Task Manual_collection_is_blocked_after_payos_checkout_is_created()
    {
        var fixture = new Fixture(OrderPaymentMethods.Prepaid);
        await fixture.Service.CreatePayOsCheckoutAsync(
            fixture.Order.Id, new(0), fixture.SalesUserId, SystemRoles.Sales, default);

        var exception = await Assert.ThrowsAsync<PaymentOperationException>(() => fixture.CollectAsync(
            Guid.NewGuid(), SystemRoles.Operator, PaymentCollectionMethods.BankTransfer,
            expectedVersion: 1));

        Assert.Equal("conflict", exception.Code);
    }

    [Fact]
    public async Task Approved_claim_reduces_credit_receivable_outstanding()
    {
        var fixture = new Fixture();

        var result = await fixture.Service.AdjustReceivableAsync(
            fixture.Order.Id, new AdjustReceivableData(300_000, "Khiếu nại thiếu 2 thùng được duyệt", 0),
            "adjust-test-001", Guid.NewGuid(), SystemRoles.Operator, default);

        Assert.Equal(fixture.Order.FinalAmount - 300_000, result.AdjustedAmount);
        Assert.Equal(fixture.Order.FinalAmount - 300_000, result.OutstandingAmount);
        Assert.Equal("ReceivableAdjusted", Assert.Single(fixture.Store.Audits).Action);
    }

    [Fact]
    public async Task Rejected_claim_restores_a_prior_reduction()
    {
        var fixture = new Fixture();
        var reduced = await fixture.Service.AdjustReceivableAsync(
            fixture.Order.Id, new AdjustReceivableData(300_000, "Duyệt tạm", 0),
            "adjust-reduce", Guid.NewGuid(), SystemRoles.Operator, default);

        var restored = await fixture.Service.AdjustReceivableAsync(
            fixture.Order.Id, new AdjustReceivableData(-300_000, "Khiếu nại bị từ chối, khôi phục", reduced.Version),
            "adjust-restore", Guid.NewGuid(), SystemRoles.Operator, default);

        Assert.Equal(fixture.Order.FinalAmount, restored.AdjustedAmount);
    }

    [Fact]
    public async Task Adjustment_cannot_restore_above_approved_total()
    {
        var fixture = new Fixture();

        var exception = await Assert.ThrowsAsync<PaymentOperationException>(() =>
            fixture.Service.AdjustReceivableAsync(
                fixture.Order.Id, new AdjustReceivableData(-100_000, "Khôi phục quá mức", 0),
                "adjust-over", Guid.NewGuid(), SystemRoles.Operator, default));

        Assert.Equal("conflict", exception.Code);
    }

    [Fact]
    public async Task Adjustment_after_full_collection_creates_a_refund_obligation()
    {
        var fixture = new Fixture();
        // Collect in full first so ConfirmedAmount == AdjustedAmount.
        await fixture.CollectAsync(Guid.NewGuid(), SystemRoles.Operator, PaymentCollectionMethods.BankTransfer);

        var result = await fixture.Service.AdjustReceivableAsync(
            fixture.Order.Id, new AdjustReceivableData(100_000, "Giảm sau khi đã thu đủ", 1),
            "adjust-below", Guid.NewGuid(), SystemRoles.Operator, default);

        Assert.Equal(PaymentStatuses.Paid, result.Status);
        Assert.Equal(fixture.Order.FinalAmount - 100_000, result.AdjustedAmount);
        Assert.Equal(100_000, result.RefundDueAmount);
    }

    [Fact]
    public async Task Delegated_adjustment_retains_amount_validation()
    {
        var fixture = new Fixture();
        var result = await fixture.Service.AdjustReceivableAsync(fixture.Order.Id,
            new AdjustReceivableData(100_000, "Điều chỉnh được cấp quyền", 0), "adjust-delegated",
            fixture.SalesUserId, SystemRoles.Sales, default);
        Assert.Equal(fixture.Order.FinalAmount - 100_000, result.AdjustedAmount);
    }

    private sealed class Fixture
    {
        public Guid SalesUserId { get; } = Guid.NewGuid();
        public Guid RetailerUserId { get; } = Guid.NewGuid();
        public Retailer Retailer { get; }
        public SalesOrder Order { get; }
        public Payment? Payment { get; }
        public FakePaymentStore Store { get; }
        public PaymentPlanService Plan { get; }
        public PaymentService Service { get; }
        public FakePayOsGateway Gateway { get; }
        public FakeOrderCompletionStore CompletionStore { get; }

        public Fixture(
            string method = OrderPaymentMethods.Credit,
            int creditTermDays = 7,
            bool withPayment = true)
        {
            Retailer = new Retailer
            {
                Id = Guid.NewGuid(),
                UserAccountId = RetailerUserId,
                Code = "10004127",
                Name = "Cửa hàng An Phú"
            };
            Order = new SalesOrder
            {
                Id = Guid.NewGuid(),
                OrderCode = "DH-001041",
                RetailerId = Retailer.Id,
                RetailerCodeSnapshot = Retailer.Code,
                RetailerNameSnapshot = Retailer.Name,
                CreatedByUserId = SalesUserId,
                PaymentMethod = method,
                CreditTermDays = creditTermDays,
                FinalAmount = 2_318_400,
                Status = OrderStatuses.Delivered
            };
            Payment = withPayment ? new Payment
            {
                Id = Guid.NewGuid(),
                SalesOrderId = Order.Id,
                Method = method,
                Status = PaymentStatuses.Unpaid,
                Amount = Order.FinalAmount,
                AdjustedAmount = Order.FinalAmount,
                ConfirmedAmount = 0,
                FinalApprovedAt = Now.AddHours(-1),
                FinalApprovalReference = "RUN-20261015-01",
                DeliveredDate = new DateOnly(2026, 10, 15),
                DueDate = new DateOnly(2026, 10, 22),
                Version = 0,
                CreatedAt = Now,
                UpdatedAt = Now
            } : null;
            Store = new FakePaymentStore(this);
            Gateway = new FakePayOsGateway();
            Plan = new PaymentPlanService(Store);
            CompletionStore = new FakeOrderCompletionStore
            {
                OnCompleted = id =>
                {
                    if (id == Order.Id) Order.Status = OrderStatuses.Completed;
                }
            };
            Service = new PaymentService(
                Store,
                Gateway,
                new FixedTimeProvider(Now),
                null,
                new OrderCompletionService(
                    CompletionStore,
                    new LoyaltyAccrualService(
                        new FakeLoyaltyAccrualStore(), new FixedTimeProvider(Now)),
                    new FixedTimeProvider(Now)));
        }

        public Task<PaymentResult> CollectAsync(
            Guid actorUserId,
            string role,
            string collectionMethod,
            int expectedVersion = 0) => Service.CollectAsync(Order.Id,
            new(collectionMethod, expectedVersion, "Thu đủ công nợ", "BANK-001", Payment!.AdjustedAmount),
            "payment-test-001", actorUserId, role, default);
    }

    private sealed class GateStore(SalesOrder order, Payment payment) : IPurchaseOrderGateStore
    {
        private readonly SalesOrderQuote quote = new()
        {
            Id = Guid.NewGuid(), Status = FSCM.Application.Features.Quotes.SalesOrderQuoteStatuses.Accepted,
            RevisionNumber = 1, AcceptedByUserId = Guid.NewGuid()
        };
        private readonly FSCM.Domain.Entities.Allocation allocation = new()
        {
            Id = Guid.NewGuid(), BatchId = Guid.NewGuid(), WarehouseId = Guid.NewGuid(), AllocatedQuantity = 1m
        };
        private PurchaseOrder? purchaseOrder;
        public int PurchaseOrderAddCount { get; private set; }

        public Task<PurchaseOrderGateView?> LoadForUpdateAsync(Guid orderId, CancellationToken cancellationToken) =>
            Task.FromResult<PurchaseOrderGateView?>(new(order, quote, payment, purchaseOrder,
                [allocation], new Dictionary<Guid, string> { [allocation.WarehouseId] = "WH-A" }));
        public void AddPurchaseOrder(PurchaseOrder value) { purchaseOrder = value; PurchaseOrderAddCount++; }
        public void AddPickingList(PickingList pickingList) { }
        public void AddPickingItem(PickingItem pickingItem) { }
        public void AddHistory(OrderStatusHistory history) { }
        public Task SaveChangesAsync(CancellationToken cancellationToken) => Task.CompletedTask;
        public Task ExecuteInTransactionAsync(Func<CancellationToken, Task> operation, CancellationToken cancellationToken) =>
            operation(cancellationToken);
        public void ClearTracking() { }
    }

    private sealed class FakePaymentStore : IPaymentStore
    {
        private readonly Fixture fixture;
        public List<Payment> Payments { get; } = [];
        public List<AuditLog> Audits { get; } = [];
        public List<PrepaidPayOsCheckout> Checkouts { get; } = [];
        public List<PrepaidPayOsTransfer> Transfers { get; } = [];
        public bool HasOpenDispute { get; set; }

        public FakePaymentStore(Fixture fixture)
        {
            this.fixture = fixture;
            if (fixture.Payment is not null) Payments.Add(fixture.Payment);
        }

        public Task<PaymentView?> FindByOrderAsync(Guid orderId, bool forUpdate,
            CancellationToken cancellationToken) => Task.FromResult<PaymentView?>(
            Payments.SingleOrDefault(item => item.SalesOrderId == orderId) is { } payment
                ? new(payment, fixture.Order, fixture.Retailer, HasOpenDispute: HasOpenDispute)
                : null);

        public Task<PaymentView?> FindByOperationKeyAsync(string operationKey,
            CancellationToken cancellationToken) => Task.FromResult<PaymentView?>(
            Payments.SingleOrDefault(item => item.OperationKey == operationKey) is { } payment
                ? new(payment, fixture.Order, fixture.Retailer)
                : null);

        public Task<PaymentView?> FindByPayOsOrderCodeAsync(long payOsOrderCode, bool forUpdate,
            CancellationToken cancellationToken) => Task.FromResult<PaymentView?>(
            Payments.SingleOrDefault(item => item.PayOsOrderCode == payOsOrderCode ||
                Checkouts.Any(link => link.PaymentId == item.Id && link.OrderCode == payOsOrderCode)) is { } payment
                ? new(payment, fixture.Order, fixture.Retailer)
                : null);

        public Task<PaymentView?> FindByPayOsLinkIdAsync(string linkId, CancellationToken cancellationToken) =>
            Task.FromResult<PaymentView?>(Payments.SingleOrDefault(item => item.PayOsPaymentLinkId == linkId ||
                Checkouts.Any(link => link.PaymentId == item.Id && link.PaymentLinkId == linkId)) is { } payment
                ? new(payment, fixture.Order, fixture.Retailer)
                : null);

        public void AddPrepaidPayOsCheckout(PrepaidPayOsCheckout checkout) => Checkouts.Add(checkout);

        public void AddPrepaidPayOsTransfer(PrepaidPayOsTransfer transfer) => Transfers.Add(transfer);

        public Task<PrepaidPayOsTransfer?> FindPrepaidPayOsTransferAsync(
            string reference, bool forUpdate, CancellationToken cancellationToken) =>
            Task.FromResult(Transfers.SingleOrDefault(transfer => transfer.Reference == reference));

        public Task<IReadOnlyCollection<PaymentView>> ListAsync(Guid actorUserId, string actorRole,
            CancellationToken cancellationToken) => Task.FromResult<IReadOnlyCollection<PaymentView>>(
            Payments.Select(item => new PaymentView(item, fixture.Order, fixture.Retailer)).ToArray());

        public Task<bool> CanViewAsync(PaymentView view, Guid actorUserId, string actorRole,
            CancellationToken cancellationToken) => Task.FromResult(
            actorRole is SystemRoles.Admin or SystemRoles.Operator or SystemRoles.SalesManager ||
            actorRole == SystemRoles.Sales && view.Order.CreatedByUserId == actorUserId ||
            actorRole == SystemRoles.Retailer && view.Retailer.UserAccountId == actorUserId);

        public void Add(Payment payment) => Payments.Add(payment);
        public List<PaymentReceipt> Receipts { get; } = [];
        public List<PaymentReceiptAllocation> ReceiptAllocations { get; } = [];
        public Task<string> NextReceiptCodeAsync(DateTimeOffset issuedAt, CancellationToken ct) =>
            Task.FromResult($"PT-{issuedAt:yyyyMMdd}-{Receipts.Count + 1:D4}");
        public void AddReceipt(PaymentReceipt receipt, PaymentReceiptAllocation allocation) { Receipts.Add(receipt); ReceiptAllocations.Add(allocation); }
        public void AddAuditLog(AuditLog auditLog) => Audits.Add(auditLog);
        public Task SaveChangesAsync(CancellationToken cancellationToken) => Task.CompletedTask;
        public Task ExecuteInTransactionAsync(Func<CancellationToken, Task> operation,
            CancellationToken cancellationToken) => operation(cancellationToken);
        public void ClearTracking() { }
    }

    private sealed class FixedTimeProvider(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }

    private sealed class FakePayOsGateway : IPayOsGateway
    {
        public string LinkStatus { get; set; } = "PENDING";
        public IReadOnlyCollection<PayOsLinkTransaction>? Transactions { get; set; }
        public long AmountPaid { get; set; }
        public bool PayDuringCancellation { get; set; }
        public int CreateCount { get; private set; }
        public int CancelCount { get; private set; }
        public Task<PayOsLinkData> CreatePaymentLinkAsync(
            PayOsCreateLinkData data,
            CancellationToken cancellationToken)
        {
            var linkId = ++CreateCount == 1 ? "test-link" : $"test-link-{CreateCount}";
            return Task.FromResult(new PayOsLinkData(
                data.OrderCode, data.Amount, linkId, $"https://pay.payos.vn/web/{linkId}",
                "PAYOS-QR", "PENDING", 1_797_000_000));
        }

        public Task<PayOsVerifiedWebhook> VerifyWebhookAsync(
            PayOsWebhookEnvelope webhook,
            CancellationToken cancellationToken) => Task.FromResult(
                new PayOsVerifiedWebhook(webhook.Code, webhook.Success, webhook.Data));

        public Task<PayOsPaymentLinkStatus> GetPaymentLinkStatusAsync(
            long orderCode,
            CancellationToken cancellationToken) => Task.FromResult(
                new PayOsPaymentLinkStatus(orderCode, "test-link", LinkStatus, null, Transactions, AmountPaid));

        public Task<PayOsPaymentLinkStatus> CancelPaymentLinkAsync(
            long orderCode, string reason, CancellationToken cancellationToken)
        {
            CancelCount++;
            LinkStatus = PayDuringCancellation ? "PAID" : "CANCELLED";
            if (PayDuringCancellation)
                throw PaymentOperationException.Gateway("Payment was made before cancellation.");
            return GetPaymentLinkStatusAsync(orderCode, cancellationToken);
        }

        public PayOsWebhookEnvelope CreateWebhook(PayOsCheckoutResult checkout, string reference = "FT-PAYOS-001") => new(
            "00", "success", true,
            new(checkout.OrderCode, decimal.ToInt64(checkout.Amount), "FSCM DH-001041",
                "123456789", reference, "2026-10-15 10:05:00", "VND",
                checkout.PaymentLinkId, "00", "Thành công", null, null, null, null, null, null),
            "valid-test-signature");
    }
}
