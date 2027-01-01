using System.Text.Json;
using FSCM.Application.Features.Orders;
using FSCM.Domain.Authorization;
using FSCM.Domain.Entities;
using static FSCM.UnitTests.Orders.OrderCaptureFixture;

namespace FSCM.UnitTests.Orders;

[Trait("ProductionMethod", "OrderService.RetryAllocationAsync(Guid orderId, int version, Guid actor, string role, CancellationToken ct)")]
public sealed class OrderRetryAllocationTests
{
    [Fact, Trait("CaseId", "ORDER-RETRYALLOCATION-01"), Trait("Classification", "N")]
    public async Task Failed_pending_purchase_request_is_queued_with_history_and_same_identity()
    {
        using var f = new OrderReadFixture(); f.Order.IsDemandOrder = false; f.Order.OrderCode = "YC-0000000002"; f.Order.Status = OrderStatuses.AllocationFailed;
        f.Retried(await f.Retry()); Assert.Equal("YC-0000000002", f.Order.OrderCode);
    }

    [Fact, Trait("CaseId", "ORDER-RETRYALLOCATION-02"), Trait("Classification", "N")]
    public async Task Conflicted_pending_purchase_request_is_returned_to_allocating()
    {
        using var f = new OrderReadFixture(); f.Order.IsDemandOrder = false; f.Order.OrderCode = "PO-0000000002"; f.Order.Status = OrderStatuses.AllocationConflict;
        f.Retried(await f.Retry(), OrderStatuses.AllocationConflict);
    }

    [Fact, Trait("CaseId", "ORDER-RETRYALLOCATION-03"), Trait("Classification", "N")]
    public async Task Completed_order_is_returned_without_version_validation_or_retry()
    {
        using var f = new OrderReadFixture(); f.Order.IsDemandOrder = false; f.Order.Status = OrderStatuses.Completed;
        var result = await f.Retry(99); Assert.Equal(OrderStatuses.Completed, result.Status); Assert.Equal(1, result.Version); Assert.Equal("Allocated", result.AllocationState); f.NoCommandWrites(0);
    }

    [Fact, Trait("CaseId", "ORDER-RETRYALLOCATION-04"), Trait("Classification", "A")]
    public async Task Missing_order_is_rejected_before_retry_transaction()
    {
        using var f = new OrderReadFixture(); f.Store.Orders.Clear(); f.Store.ReadView = null; await f.CommandError(() => f.Retry(), "not_found", "Order was not found.", 0);
    }

    [Fact, Trait("CaseId", "ORDER-RETRYALLOCATION-05"), Trait("Classification", "A")]
    public async Task Sales_cannot_retry_another_creators_order()
    {
        using var f = new OrderReadFixture(); f.Order.CreatedByUserId = Responsible; await f.CommandError(() => f.Retry(), "forbidden", "User cannot access this order.", 0);
    }

    [Fact, Trait("CaseId", "ORDER-RETRYALLOCATION-06"), Trait("Classification", "A")]
    public async Task Nonpending_execution_retry_requires_an_available_allocator()
    {
        using var f = new OrderReadFixture(); f.Order.IsDemandOrder = false; f.Order.Status = OrderStatuses.AllocationFailed; await f.CommandError(() => f.Retry(), "conflict", "Allocation service is unavailable.", 0);
    }

    [Fact, Trait("CaseId", "ORDER-RETRYALLOCATION-07"), Trait("Classification", "A")]
    public async Task Version_changed_before_lock_acquisition_is_rejected_on_the_tracked_read()
    {
        using var f = new OrderReadFixture(); f.Order.IsDemandOrder = false; f.Order.OrderCode = "YC-0000000002"; f.Order.Status = OrderStatuses.AllocationFailed; f.Store.AfterLock = () => f.Order.Version = 2;
        await f.CommandError(() => f.Retry(), "conflict", "Order version is 2; refresh and retry with the current version.", 1); Assert.Equal(2, f.Order.Version); Assert.Equal(OrderStatuses.AllocationFailed, f.Order.Status);
    }

    [Fact, Trait("CaseId", "ORDER-RETRYALLOCATION-08"), Trait("Classification", "B")]
    public async Task Stale_expected_version_is_rejected_before_opening_a_retry_transaction()
    {
        using var f = new OrderReadFixture(); f.Order.IsDemandOrder = false; f.Order.OrderCode = "YC-0000000002"; f.Order.Status = OrderStatuses.AllocationFailed;
        await f.CommandError(() => f.Retry(0), "conflict", "Order version is 1; refresh and retry with the current version.", 0);
    }

    [Fact, Trait("CaseId", "ORDER-RETRYALLOCATION-09"), Trait("Classification", "B")]
    public async Task Already_allocating_pending_request_creates_zero_extra_attempts_or_history()
    {
        using var f = new OrderReadFixture(); f.Order.IsDemandOrder = false; f.Order.OrderCode = "YC-0000000002";
        var result = await f.Retry(); Assert.Equal(OrderStatuses.Allocating, result.Status); Assert.Equal(1, result.Version); Assert.Equal(Now.AddMinutes(-5), result.UpdatedAt); Assert.Single(result.History); f.NoCommandWrites(0);
    }

    [Fact, Trait("CaseId", "ORDER-RETRYALLOCATION-10"), Trait("Classification", "B")]
    public async Task Initial_persisted_version_zero_can_make_its_first_retry_transition()
    {
        using var f = new OrderReadFixture(); f.Order.IsDemandOrder = false; f.Order.OrderCode = "YC-0000000002"; f.Order.Status = OrderStatuses.AllocationFailed; f.Order.Version = 0;
        f.Retried(await f.Retry(0), version: 1);
    }

}

[Trait("ProductionMethod", "OrderService.ReviseShortageAsync(Guid id, int expectedVersion, CreateAssistedOrderData data, Guid actor, string role, CancellationToken ct)")]
public sealed class OrderReviseShortageTests
{
    [Fact, Trait("CaseId", "ORDER-REVISESHORTAGE-01"), Trait("Classification", "N")]
    public async Task Sales_revision_replaces_lines_and_preserves_original_capture_identity()
    {
        using var f = new OrderReadFixture(); f.Shortage(); var originalLine = f.Line.Id; var result = await f.Revise(); f.Revised(result); Assert.NotEqual(originalLine, f.Line.Id);
        using var json = JsonDocument.Parse(Assert.Single(f.Store.AddedAudits).NewValues!); Assert.Equal("A83447097E234332477A2E1FB9A34634A8CB97E974AFEFEB3C09BB8B439167C3", json.RootElement.GetProperty("requestHash").GetString()); Assert.Equal(1, json.RootElement.GetProperty("expectedVersion").GetInt32());
        var line = Assert.Single(json.RootElement.GetProperty("lines").EnumerateArray()); Assert.Equal(ProductId, line.GetProperty("productId").GetGuid()); Assert.Equal(3, line.GetProperty("quantity").GetInt32());
    }

    [Fact, Trait("CaseId", "ORDER-REVISESHORTAGE-02"), Trait("Classification", "N")]
    public async Task Retailer_revision_uses_the_linked_context_and_returns_masked_MLOR()
    {
        using var f = new OrderReadFixture(); f.Shortage(); var result = await f.Revise(role: SystemRoles.Retailer); f.Revised(result);
        Assert.Equal("", Assert.Single(result.Lines).Mlor.SourceScope); Assert.Equal((Actor, RetailerId), f.Store.Calls.Single(c => c.Method == "FindLinkedRetailerContextAsync").Argument);
    }

    [Fact, Trait("CaseId", "ORDER-REVISESHORTAGE-03"), Trait("Classification", "N")]
    public async Task Identical_revision_replay_uses_the_saved_request_version_without_another_write()
    {
        using var f = new OrderReadFixture(); f.Shortage(); f.SavedRevision("A83447097E234332477A2E1FB9A34634A8CB97E974AFEFEB3C09BB8B439167C3");
        var result = await f.Revise(); Assert.Equal(OrderStatuses.Allocating, result.Status); Assert.Equal(2, result.Version); Assert.Equal(300m, result.FinalAmount); Assert.Equal(3m, Assert.Single(result.Lines).Quantity);
        f.NoCommandWrites(1, 1); Assert.Empty(f.Pricing.Calls); Assert.Equal(new string('A', 64), f.Order.RequestHash);
    }

    [Fact, Trait("CaseId", "ORDER-REVISESHORTAGE-04"), Trait("Classification", "A")]
    public async Task Admin_role_cannot_revise_shortage_even_when_it_can_normally_view_the_order()
    {
        using var f = new OrderReadFixture(); f.Shortage(); await f.CommandError(() => f.Revise(role: SystemRoles.Admin), "forbidden", "Chỉ người đặt được điều chỉnh đơn thiếu hàng của mình.", 1); Assert.DoesNotContain(f.Store.Calls, c => c.Method == "CanViewAsync");
    }

    [Fact, Trait("CaseId", "ORDER-REVISESHORTAGE-05"), Trait("Classification", "A")]
    public async Task Quoted_order_is_not_eligible_for_shortage_revision()
    {
        using var f = new OrderReadFixture(); f.Shortage(); f.Order.Status = OrderStatuses.Quoted; await f.CommandError(() => f.Revise(), "conflict", "Chỉ được điều chỉnh đơn thiếu hàng chưa có giữ tồn, báo giá hoặc thanh toán.", 1); Assert.Equal(2m, f.Line.OrderedQuantity); Assert.Empty(f.Pricing.Calls);
    }

    [Fact, Trait("CaseId", "ORDER-REVISESHORTAGE-06"), Trait("Classification", "A")]
    public async Task Revision_key_with_different_saved_content_is_rejected()
    {
        using var f = new OrderReadFixture(); f.Shortage(); f.SavedRevision("28971B46270675515963F4DEFF04018DAA45704FA05445DE976201934B904E1B", 4, 400);
        await f.CommandError(() => f.Revise(), "conflict", "Mã lần gửi đã được dùng với nội dung khác.", 1); Assert.Equal(OrderStatuses.Allocating, f.Order.Status); Assert.Equal(2, f.Order.Version); Assert.Equal(4m, f.Line.OrderedQuantity); Assert.Empty(f.Pricing.Calls);
    }

    [Fact, Trait("CaseId", "ORDER-REVISESHORTAGE-07"), Trait("Classification", "B")]
    public async Task Stale_revision_version_is_rejected_before_context_or_price_resolution()
    {
        using var f = new OrderReadFixture(); f.Shortage(); await f.CommandError(() => f.Revise(version: 0), "conflict", "Order version is 1; refresh and retry with the current version.", 1); Assert.DoesNotContain(f.Store.Calls, c => c.Method.Contains("RetailerContext"));
    }

    [Fact, Trait("CaseId", "ORDER-REVISESHORTAGE-08"), Trait("Classification", "B")]
    public async Task Original_delivery_date_one_day_in_the_past_blocks_revision_even_if_new_date_is_current()
    {
        using var f = new OrderReadFixture(); f.Shortage(); f.Order.RequestedDeliveryDate = Today.AddDays(-1); await f.CommandError(() => f.Revise(), "validation_error", "Ngày giao dự kiến không được trong quá khứ.", 1); Assert.Empty(f.Pricing.Calls); Assert.Equal(Today.AddDays(-1), f.Order.RequestedDeliveryDate);
    }

    [Fact, Trait("CaseId", "ORDER-REVISESHORTAGE-09"), Trait("Classification", "B")]
    public async Task Existing_delivery_address_at_1000_characters_is_preserved_by_revision()
    {
        using var f = new OrderReadFixture(); f.Shortage(); var address = new string('a', 1000); f.Order.DeliveryAddress = address; f.Revised(await f.Revise(), address);
    }

    [Fact, Trait("CaseId", "ORDER-REVISESHORTAGE-10"), Trait("Classification", "B")]
    public async Task New_input_address_at_1001_characters_is_rejected_before_it_could_be_replaced_by_the_existing_address()
    {
        using var f = new OrderReadFixture(); f.Shortage(); await f.CommandError(() => f.Revise(f.Revision with { DeliveryAddress = new string('a', 1001) }), "validation_error", "Text cannot exceed 1000 characters.", 0); Assert.Empty(f.Store.Calls);
    }

}

[Trait("ProductionMethod", "OrderService.CancelAsync(Guid orderId, int expectedVersion, Guid actorUserId, string actorRole, string? reason, CancellationToken cancellationToken)")]
public sealed class OrderCancelTests
{
    // The new-withdrawal release path still needs a replaceable OrderReleaseService seam.
    [Fact, Trait("CaseId", "ORDER-CANCEL-01"), Trait("Classification", "N")]
    public async Task Already_withdrawn_order_is_returned_without_release_or_second_history()
    {
        using var f = new OrderReadFixture(); f.Order.Status = OrderStatuses.Withdrawn; var result = await f.Withdraw(); Assert.Equal(OrderStatuses.Withdrawn, result.Status); Assert.Equal(1, result.Version); Assert.Equal("NotApplicable", result.AllocationState); Assert.Single(result.History); f.NoCommandWrites(1, 1);
    }

    [Fact, Trait("CaseId", "ORDER-CANCEL-02"), Trait("Classification", "A")]
    public async Task Missing_order_is_rejected_inside_the_transaction()
    {
        using var f = new OrderReadFixture(); f.Store.Orders.Clear(); f.Store.ReadView = null; await f.CommandError(() => f.Withdraw(), "not_found", "Order was not found.", 1);
    }

    [Fact, Trait("CaseId", "ORDER-CANCEL-03"), Trait("Classification", "A")]
    public async Task Sales_ownership_failure_prevents_withdrawal()
    {
        using var f = new OrderReadFixture(); f.Order.CreatedByUserId = Responsible; await f.CommandError(() => f.Withdraw(), "forbidden", "User cannot access this order.", 1);
    }

    [Fact, Trait("CaseId", "ORDER-CANCEL-04"), Trait("Classification", "A")]
    public async Task Demand_with_existing_execution_cannot_be_withdrawn()
    {
        using var f = new OrderReadFixture(); f.Store.HasDemandExecution = true; await f.CommandError(() => f.Withdraw(), "conflict", "SO đã có PO hoặc DO. Hãy điều chỉnh phần chưa giao và yêu cầu retailer xác nhận.", 1);
    }

    [Fact, Trait("CaseId", "ORDER-CANCEL-05"), Trait("Classification", "A")]
    public async Task Sales_cannot_withdraw_its_own_quoted_order()
    {
        using var f = new OrderReadFixture(); f.Order.IsDemandOrder = false; f.Order.Status = OrderStatuses.Quoted; await f.CommandError(() => f.Withdraw(), "forbidden", "Sales can only withdraw their own allocating or out-of-stock order.", 1);
    }

    [Fact, Trait("CaseId", "ORDER-CANCEL-06"), Trait("Classification", "A")]
    public async Task Operator_must_reject_a_quote_instead_of_withdrawing_it()
    {
        using var f = new OrderReadFixture(); f.Order.IsDemandOrder = false; f.Order.Status = OrderStatuses.Quoted; await f.CommandError(() => f.Withdraw(role: SystemRoles.Operator), "conflict", "Only an order that has not been quoted can be withdrawn; reject the quote instead.", 1);
    }

    [Fact, Trait("CaseId", "ORDER-CANCEL-07"), Trait("Classification", "B")]
    public async Task Stale_version_is_rejected_before_picking_or_release()
    {
        using var f = new OrderReadFixture(); f.Order.IsDemandOrder = false; await f.CommandError(() => f.Withdraw(0), "conflict", "Order version is 1; refresh and retry with the current version.", 1);
    }

    [Fact, Trait("CaseId", "ORDER-CANCEL-08"), Trait("Classification", "B")]
    public async Task Reason_at_1000_characters_is_accepted_for_an_idempotent_withdrawal()
    {
        using var f = new OrderReadFixture(); f.Order.Status = OrderStatuses.Withdrawn; var result = await f.Withdraw(reason: new string('r', 1000)); Assert.Equal(OrderStatuses.Withdrawn, result.Status); Assert.Equal(1, result.Version); Assert.Null(result.RejectionReason); f.NoCommandWrites(1, 1);
    }

    [Fact, Trait("CaseId", "ORDER-CANCEL-09"), Trait("Classification", "B")]
    public async Task Reason_at_1001_characters_is_rejected_before_transaction()
    {
        using var f = new OrderReadFixture(); await f.CommandError(() => f.Withdraw(reason: new string('r', 1001)), "validation_error", "Text cannot exceed 1000 characters.", 0); Assert.Empty(f.Store.Calls);
    }

    [Fact, Trait("CaseId", "ORDER-CANCEL-10"), Trait("Classification", "B")]
    public async Task Already_withdrawn_order_returns_idempotently_even_with_a_stale_expected_version()
    {
        using var f = new OrderReadFixture(); f.Order.Status = OrderStatuses.Withdrawn;
        var result = await f.Withdraw(0);
        Assert.Equal(OrderStatuses.Withdrawn, result.Status); Assert.Equal(1, result.Version);
        Assert.Equal("NotApplicable", result.AllocationState); Assert.Single(result.History);
        f.NoCommandWrites(1, 1);
    }

}
