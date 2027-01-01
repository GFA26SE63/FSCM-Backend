using System.Globalization;
using System.Text.Json;
using FSCM.Application.Features.Inventory;
using FSCM.Domain.Entities;

namespace FSCM.UnitTests.Inventory;

internal sealed class OutboxFixture : IDisposable
{
    internal static readonly DateTimeOffset Now = new(2027, 1, 11, 3, 0, 0, TimeSpan.Zero);
    internal static readonly Guid Batch = Guid.Parse("c1000000-0000-0000-0000-000000000001");
    internal static readonly Guid Warehouse = Guid.Parse("c2000000-0000-0000-0000-000000000001");
    internal static readonly Guid Product = Guid.Parse("c3000000-0000-0000-0000-000000000001");
    internal static readonly Guid FirstUser = Guid.Parse("c4000000-0000-0000-0000-000000000001");
    internal static readonly Guid SecondUser = Guid.Parse("c4000000-0000-0000-0000-000000000002");
    private readonly CancellationTokenSource cancellation = new();
    private readonly CultureInfo previousCulture;
    internal CancellationToken Token => cancellation.Token;
    internal DispatchRecordingStore Store { get; } = new();
    internal OutboxMessage Message { get; } = NewMessage(Batch, "B-001");
    internal InventoryOutboxDispatcher Service => new(Store, new Clock());
    internal OutboxFixture()
    {
        // CurrentCulture flows with this test's execution context; no process-wide
        // default is changed, and Dispose restores the caller's culture.
        previousCulture = CultureInfo.CurrentCulture;
        CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("vi-VN");
        Store.Messages = [Message]; Store.Recipients = [FirstUser, SecondUser];
    }
    internal static OutboxMessage NewMessage(Guid batch, string code) => new() { Id = batch,
        EventType = InventoryOutboxEventTypes.BatchExpired, AggregateType = OutboxAggregateTypes.Batch, AggregateId = batch,
        Payload = JsonSerializer.Serialize(new BatchExpiredPayload(batch, code, Warehouse, Product, new(2027, 1, 10), 10m, Now)),
        Status = OutboxMessageStatuses.Pending, CreatedAt = Now };
    internal static string InvalidPayload() => JsonSerializer.Serialize(new BatchExpiredPayload(
        Guid.Empty, "B-001", Warehouse, Product, new(2027, 1, 10), 10m, Now));
    internal Task<InventoryOutboxDispatchResult> Dispatch(int size = 50) => Service.DispatchAsync(size, Token);
    internal void Cancel() => cancellation.Cancel();
    internal void Read(int size = 50) => Assert.Equal((size, Token), Assert.Single(Store.Reads));
    internal void Processed()
    {
        Assert.Equal(OutboxMessageStatuses.Processed, Message.Status); Assert.Equal(Now, Message.ProcessedAt); Assert.Null(Message.LastError);
    }
    internal void Notification(Notification item, Guid user, Guid? batch = null, string code = "B-001")
    {
        var id = batch ?? Batch;
        Assert.NotEqual(Guid.Empty, item.Id); Assert.Equal(user, item.UserAccountId); Assert.Equal(id, item.OutboxMessageId);
        Assert.Equal("Batch", item.RelatedEntityType); Assert.Equal(id, item.RelatedEntityId);
        Assert.Equal($"/inventory/batches/{id}", item.DeepLink); Assert.Equal(InventoryNotificationTypes.BatchExpired, item.Type);
        Assert.Equal("Lô hàng đã hết hạn", item.Title); Assert.Equal($"Lô {code} đã hết hạn ngày 10/01/2027.", item.Message);
        Assert.False(item.IsRead); Assert.Equal(Now, item.CreatedAt);
    }
    internal void Tokens()
    {
        Assert.All(Store.RecipientCalls, x => Assert.Equal(Token, x.Token));
        Assert.All(Store.ExistsCalls, x => Assert.Equal(Token, x.Token)); Assert.All(Store.SaveTokens, x => Assert.Equal(Token, x));
    }
    public void Dispose() { CultureInfo.CurrentCulture = previousCulture; cancellation.Dispose(); }
    private sealed class Clock : TimeProvider { public override DateTimeOffset GetUtcNow() => Now; }
}

internal sealed class DispatchRecordingStore : IInventoryOutboxStore
{
    internal IReadOnlyCollection<OutboxMessage> Messages { get; set; } = [];
    internal IReadOnlyCollection<Guid> Recipients { get; set; } = [];
    internal HashSet<(Guid, Guid)> Existing { get; } = [];
    internal List<(int, CancellationToken)> Reads { get; } = [];
    internal List<(Guid Warehouse, CancellationToken Token)> RecipientCalls { get; } = [];
    internal List<(Guid User, Guid Message, CancellationToken Token)> ExistsCalls { get; } = [];
    internal List<Notification> Notifications { get; } = [];
    internal List<CancellationToken> SaveTokens { get; } = [];
    internal Exception? RecipientFailure { get; set; }
    internal Action? BeforeRecipients { get; set; }
    public Task<IReadOnlyCollection<OutboxMessage>> ListPendingBatchExpiredMessagesAsync(int take, CancellationToken cancellationToken)
    { Reads.Add((take, cancellationToken)); return Task.FromResult(Messages); }
    public Task<IReadOnlyCollection<Guid>> ListExpiryNotificationRecipientsAsync(Guid warehouseId, CancellationToken cancellationToken)
    {
        RecipientCalls.Add((warehouseId, cancellationToken)); BeforeRecipients?.Invoke();
        if (RecipientFailure is not null) throw RecipientFailure;
        return Task.FromResult(Recipients);
    }
    public Task<bool> NotificationExistsAsync(Guid userAccountId, Guid outboxMessageId, CancellationToken cancellationToken)
    { ExistsCalls.Add((userAccountId, outboxMessageId, cancellationToken)); return Task.FromResult(Existing.Contains((userAccountId, outboxMessageId))); }
    public void AddNotification(Notification notification)
    {
        Notifications.Add(notification);
        if (notification.OutboxMessageId is { } messageId) Existing.Add((notification.UserAccountId, messageId));
    }
    public Task SaveChangesAsync(CancellationToken cancellationToken) { SaveTokens.Add(cancellationToken); return Task.CompletedTask; }
}
