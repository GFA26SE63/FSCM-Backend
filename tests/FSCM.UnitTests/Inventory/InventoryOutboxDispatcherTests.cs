using FSCM.Application.Features.Inventory;
using FSCM.Domain.Entities;

namespace FSCM.UnitTests.Inventory;

// Replaces all three legacy facts, including the five-invocation retry loop.
// Retry threshold state is arranged directly; each fact has a single dispatch Act.
[Trait("ProductionMethod", "InventoryOutboxDispatcher.DispatchAsync(int batchSize, CancellationToken cancellationToken)")]
public sealed class InventoryOutboxDispatcherTests
{
    [Fact, Trait("CaseId", "OUTBOX-DISPATCH-01"), Trait("Classification", "N")]
    public async Task Valid_expiry_payload_creates_exact_notifications_and_completes_the_message()
    {
        using var f = new OutboxFixture();
        var result = await f.Dispatch(500);
        Assert.Equal(new InventoryOutboxDispatchResult(1, 1, 0), result); f.Processed();
        Assert.Equal(2, f.Store.Notifications.Count);
        f.Notification(Assert.Single(f.Store.Notifications, n => n.UserAccountId == OutboxFixture.FirstUser), OutboxFixture.FirstUser);
        f.Notification(Assert.Single(f.Store.Notifications, n => n.UserAccountId == OutboxFixture.SecondUser), OutboxFixture.SecondUser);
        Assert.Equal((OutboxFixture.Warehouse, f.Token), Assert.Single(f.Store.RecipientCalls));
        Assert.Equal(2, f.Store.ExistsCalls.Count);
        Assert.Contains((OutboxFixture.FirstUser, f.Message.Id, f.Token), f.Store.ExistsCalls);
        Assert.Contains((OutboxFixture.SecondUser, f.Message.Id, f.Token), f.Store.ExistsCalls);
        Assert.Single(f.Store.SaveTokens); Assert.Equal(0, f.Message.RetryCount); f.Read(500); f.Tokens();
    }

    [Fact, Trait("CaseId", "OUTBOX-DISPATCH-02"), Trait("Classification", "N")]
    public async Task Existing_user_message_notifications_are_not_added_again()
    {
        using var f = new OutboxFixture();
        f.Store.Existing.Add((OutboxFixture.FirstUser, f.Message.Id));
        var result = await f.Dispatch();
        Assert.Equal(new InventoryOutboxDispatchResult(1, 1, 0), result); f.Processed();
        f.Notification(Assert.Single(f.Store.Notifications), OutboxFixture.SecondUser);
        Assert.Equal(2, f.Store.ExistsCalls.Count); Assert.Single(f.Store.SaveTokens); f.Read(); f.Tokens();
    }

    [Fact, Trait("CaseId", "OUTBOX-DISPATCH-03"), Trait("Classification", "A")]
    public async Task A_failed_message_does_not_prevent_processing_the_following_message()
    {
        using var f = new OutboxFixture(); f.Message.Payload = OutboxFixture.InvalidPayload();
        var secondBatch = Guid.Parse("c1000000-0000-0000-0000-000000000002");
        var second = OutboxFixture.NewMessage(secondBatch, "B-002");
        f.Store.Messages = [f.Message, second]; f.Store.Recipients = [OutboxFixture.FirstUser];
        var result = await f.Dispatch();
        Assert.Equal(new InventoryOutboxDispatchResult(2, 1, 1), result);
        Assert.Equal(OutboxMessageStatuses.Pending, f.Message.Status); Assert.Equal(1, f.Message.RetryCount);
        Assert.Equal("BatchExpired payload is invalid.", f.Message.LastError);
        Assert.Equal(OutboxMessageStatuses.Processed, second.Status); Assert.Equal(OutboxFixture.Now, second.ProcessedAt);
        f.Notification(Assert.Single(f.Store.Notifications), OutboxFixture.FirstUser, secondBatch, "B-002");
        Assert.Single(f.Store.RecipientCalls); Assert.Single(f.Store.ExistsCalls); Assert.Equal(2, f.Store.SaveTokens.Count);
        f.Read(); f.Tokens();
    }

    [Fact, Trait("CaseId", "OUTBOX-DISPATCH-04"), Trait("Classification", "A")]
    public async Task An_invalid_payload_is_retried_without_loading_recipients()
    {
        using var f = new OutboxFixture(); f.Message.Payload = OutboxFixture.InvalidPayload();
        var result = await f.Dispatch();
        Assert.Equal(new InventoryOutboxDispatchResult(1, 0, 1), result);
        Assert.Equal(1, f.Message.RetryCount); Assert.Equal(OutboxMessageStatuses.Pending, f.Message.Status);
        Assert.Equal("BatchExpired payload is invalid.", f.Message.LastError); Assert.Null(f.Message.ProcessedAt);
        Assert.Empty(f.Store.RecipientCalls); Assert.Empty(f.Store.ExistsCalls); Assert.Empty(f.Store.Notifications);
        Assert.Single(f.Store.SaveTokens); f.Read(); f.Tokens();
    }

    [Fact, Trait("CaseId", "OUTBOX-DISPATCH-05"), Trait("Classification", "A")]
    public async Task A_recipient_lookup_failure_records_a_bounded_monitoring_error()
    {
        using var f = new OutboxFixture();
        f.Store.RecipientFailure = new InvalidOperationException(new string('E', 2100));
        var result = await f.Dispatch();
        Assert.Equal(new InventoryOutboxDispatchResult(1, 0, 1), result);
        Assert.Equal(new string('E', 2000), f.Message.LastError); Assert.Equal(1, f.Message.RetryCount);
        Assert.Equal(OutboxMessageStatuses.Pending, f.Message.Status); Assert.Null(f.Message.ProcessedAt);
        Assert.Equal((OutboxFixture.Warehouse, f.Token), Assert.Single(f.Store.RecipientCalls));
        Assert.Empty(f.Store.ExistsCalls); Assert.Empty(f.Store.Notifications); Assert.Single(f.Store.SaveTokens); f.Read(); f.Tokens();
    }

    [Fact, Trait("CaseId", "OUTBOX-DISPATCH-06"), Trait("Classification", "A")]
    public async Task Caller_cancellation_is_propagated_without_counting_a_retry()
    {
        using var f = new OutboxFixture();
        f.Store.BeforeRecipients = f.Cancel;
        var failure = new OperationCanceledException(f.Token); f.Store.RecipientFailure = failure;
        var error = await Assert.ThrowsAsync<OperationCanceledException>(() => f.Dispatch());
        Assert.Same(failure, error); Assert.Equal(f.Token, error.CancellationToken);
        Assert.Equal(0, f.Message.RetryCount); Assert.Equal(OutboxMessageStatuses.Pending, f.Message.Status);
        Assert.Null(f.Message.LastError); Assert.Null(f.Message.ProcessedAt); Assert.Empty(f.Store.Notifications);
        Assert.Empty(f.Store.SaveTokens); f.Read(); f.Tokens();
    }

    [Fact, Trait("CaseId", "OUTBOX-DISPATCH-07"), Trait("Classification", "B")]
    public async Task Zero_batch_size_is_rejected_before_reading_the_outbox()
    {
        using var f = new OutboxFixture();
        var error = await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => f.Dispatch(0));
        Assert.Equal("batchSize", error.ParamName); Assert.StartsWith("Batch size must be between 1 and 500.", error.Message);
        Assert.Empty(f.Store.Reads); Assert.Empty(f.Store.RecipientCalls); Assert.Empty(f.Store.Notifications); Assert.Empty(f.Store.SaveTokens);
    }

    [Fact, Trait("CaseId", "OUTBOX-DISPATCH-08"), Trait("Classification", "B")]
    public async Task One_over_the_maximum_batch_size_is_rejected_before_reading()
    {
        using var f = new OutboxFixture();
        var error = await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => f.Dispatch(501));
        Assert.Equal("batchSize", error.ParamName); Assert.StartsWith("Batch size must be between 1 and 500.", error.Message);
        Assert.Empty(f.Store.Reads); Assert.Empty(f.Store.RecipientCalls); Assert.Empty(f.Store.Notifications); Assert.Empty(f.Store.SaveTokens);
    }

    [Fact, Trait("CaseId", "OUTBOX-DISPATCH-09"), Trait("Classification", "B")]
    public async Task The_fifth_failure_moves_the_message_to_failed_without_a_retry_loop()
    {
        using var f = new OutboxFixture(); f.Message.RetryCount = 4; f.Message.Payload = OutboxFixture.InvalidPayload();
        var result = await f.Dispatch();
        Assert.Equal(new InventoryOutboxDispatchResult(1, 0, 1), result);
        Assert.Equal(5, f.Message.RetryCount); Assert.Equal(OutboxMessageStatuses.Failed, f.Message.Status);
        Assert.Equal("BatchExpired payload is invalid.", f.Message.LastError); Assert.Null(f.Message.ProcessedAt);
        Assert.Empty(f.Store.Notifications); Assert.Empty(f.Store.RecipientCalls); Assert.Single(f.Store.SaveTokens); f.Read(); f.Tokens();
    }

    [Fact, Trait("CaseId", "OUTBOX-DISPATCH-10"), Trait("Classification", "B")]
    public async Task No_recipients_still_completes_the_message_and_clears_the_previous_error()
    {
        using var f = new OutboxFixture(); f.Store.Recipients = [];
        f.Message.RetryCount = 2; f.Message.LastError = "previous delivery failed";
        var result = await f.Dispatch();
        Assert.Equal(new InventoryOutboxDispatchResult(1, 1, 0), result); f.Processed();
        Assert.Equal(2, f.Message.RetryCount); Assert.Empty(f.Store.Notifications); Assert.Empty(f.Store.ExistsCalls);
        Assert.Equal((OutboxFixture.Warehouse, f.Token), Assert.Single(f.Store.RecipientCalls));
        Assert.Single(f.Store.SaveTokens); f.Read(); f.Tokens();
    }
}
