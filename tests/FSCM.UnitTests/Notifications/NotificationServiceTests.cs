using System.Text.Json;
using FSCM.Application.Features.Notifications;
using FSCM.Domain.Entities;

namespace FSCM.UnitTests.Notifications;

[Trait("ProductionMethod", "NotificationService.ListAsync(Guid userId, NotificationFilter filter, CancellationToken cancellationToken)")]
public sealed class NotificationListTests
{
    [Fact, Trait("CaseId", "NOTIFY-LIST-01"), Trait("Classification", "N")]
    public async Task Listing_forwards_recipient_filters_and_pagination_and_preserves_the_store_total()
    {
        using var f = new NotificationFixture();
        var type = new string('x', 50);
        f.Own.Type = type;
        f.Own.RelatedEntityType = "DeliveryPlan";
        f.Own.RelatedEntityId = NotificationFixture.Related;
        f.Own.DeepLink = "/delivery-plans/one";
        f.Store.ListResponse = ([f.Own], 37);
        var filter = new NotificationFilter(false, " " + type + " ", 2, 100);
        var before = f.Snapshot();

        var result = await f.Service.ListAsync(NotificationFixture.User, filter, f.Token);

        Assert.Equal((2, 100, 37), (result.Page, result.PageSize, result.TotalCount));
        Assert.Equal(filter with { Type = type }, f.Store.Filter);
        f.AssertRecipient("list");
        var item = Assert.Single(result.Items);
        Assert.Equal(new NotificationResult(f.Own.Id, type, "Title", "Message", false, NotificationFixture.Created,
            null, "DeliveryPlan", NotificationFixture.Related, "/delivery-plans/one"), item);
        Assert.Equal(before, f.Snapshot());
        Assert.Equal(" " + type + " ", filter.Type);
        Assert.Equal(0, f.Store.Saves);
    }

    [Fact, Trait("CaseId", "NOTIFY-LIST-02"), Trait("Classification", "N")]
    public async Task A_whitespace_type_is_removed_and_legacy_order_metadata_keeps_an_explicit_deep_link()
    {
        using var f = new NotificationFixture();
        f.Own.SalesOrderId = NotificationFixture.Related;
        f.Own.DeepLink = "/existing-order-link";
        f.Store.ListResponse = ([f.Own], 1);
        var result = await f.Service.ListAsync(NotificationFixture.User, new(null, " \t "), f.Token);
        Assert.Null(f.Store.Filter!.Type);
        var item = Assert.Single(result.Items);
        Assert.Equal("SalesOrder", item.RelatedEntityType);
        Assert.Equal(NotificationFixture.Related, item.RelatedEntityId);
        Assert.Equal("/existing-order-link", item.DeepLink);
        Assert.Null(f.Own.RelatedEntityId);
        f.AssertRecipient("list");
    }

    [Fact, Trait("CaseId", "NOTIFY-LIST-03"), Trait("Classification", "N")]
    public async Task A_legacy_order_without_a_deep_link_maps_to_its_order_route()
    {
        using var f = new NotificationFixture();
        f.Own.SalesOrderId = NotificationFixture.Related;
        f.Store.ListResponse = ([f.Own], 1);
        var result = await f.Service.ListAsync(NotificationFixture.User, new(null, null), f.Token);
        var item = Assert.Single(result.Items);
        Assert.Equal("SalesOrder", item.RelatedEntityType);
        Assert.Equal(NotificationFixture.Related, item.RelatedEntityId);
        Assert.Equal("/orders/33333333-3333-3333-3333-333333333333", item.DeepLink);
        Assert.Null(f.Own.DeepLink);
        f.AssertRecipient("list");
    }

    [Fact, Trait("CaseId", "NOTIFY-LIST-04"), Trait("Classification", "A")]
    public async Task An_invalid_recipient_is_rejected_before_listing()
    {
        using var f = new NotificationFixture();
        await Reject(f, Guid.Empty, new(null, null));
    }

    [Fact, Trait("CaseId", "NOTIFY-LIST-05"), Trait("Classification", "A")]
    public async Task Page_zero_is_rejected_before_listing()
    {
        using var f = new NotificationFixture();
        await Reject(f, NotificationFixture.User, new(null, null, Page: 0));
    }

    [Fact, Trait("CaseId", "NOTIFY-LIST-06"), Trait("Classification", "A")]
    public async Task Listing_failure_is_propagated_without_writing_notifications()
    {
        using var f = new NotificationFixture();
        await f.AssertFailure("list", () => f.Service.ListAsync(NotificationFixture.User, new(null, null), f.Token));
    }

    [Theory, Trait("Classification", "B")]
    [InlineData("NOTIFY-LIST-07", 0)]
    [InlineData("NOTIFY-LIST-08", 101)]
    public async Task Page_sizes_just_outside_the_allowed_interval_are_rejected(string caseId, int size)
    {
        Assert.StartsWith("NOTIFY-LIST-", caseId);
        using var f = new NotificationFixture();
        await Reject(f, NotificationFixture.User, new(null, null, PageSize: size));
    }

    [Fact, Trait("CaseId", "NOTIFY-LIST-09"), Trait("Classification", "B")]
    public async Task A_trimmed_type_one_character_over_the_limit_is_rejected()
    {
        using var f = new NotificationFixture();
        await Reject(f, NotificationFixture.User, new(null, new string('x', 51)));
    }

    [Fact, Trait("CaseId", "NOTIFY-LIST-10"), Trait("Classification", "B")]
    public async Task An_empty_first_page_with_the_minimum_page_size_preserves_the_zero_total()
    {
        using var f = new NotificationFixture();
        var result = await f.Service.ListAsync(NotificationFixture.User, new(null, null, 1, 1), f.Token);
        Assert.Empty(result.Items);
        Assert.Equal((1, 1, 0), (result.Page, result.PageSize, result.TotalCount));
        f.AssertRecipient("list");
    }

    private static async Task Reject(NotificationFixture f, Guid user, NotificationFilter filter)
    {
        var before = f.Snapshot();
        var error = await Assert.ThrowsAsync<NotificationOperationException>(() => f.Service.ListAsync(user, filter, f.Token));
        Assert.Equal("validation_error", error.Code);
        Assert.Empty(f.Store.Calls);
        Assert.Equal(before, f.Snapshot());
    }
}

[Trait("ProductionMethod", "NotificationService.MarkReadAsync(Guid userId, Guid notificationId, CancellationToken cancellationToken)")]
public sealed class NotificationMarkReadTests
{
    [Fact, Trait("CaseId", "NOTIFY-READ-01"), Trait("Classification", "N")]
    public async Task An_unread_notification_is_marked_read_at_the_controlled_time_and_saved_once()
    {
        using var f = new NotificationFixture();
        var result = await f.Service.MarkReadAsync(NotificationFixture.User, f.Own.Id, f.Token);
        Assert.Equal(new NotificationResult(f.Own.Id, "OrderReviewed", "Title", "Message", true,
            NotificationFixture.Created, NotificationFixture.Now, null, null, null), result);
        Assert.True(f.Own.IsRead);
        Assert.Equal(NotificationFixture.Now, f.Own.ReadAt);
        Assert.Equal(["find", "save"], f.Store.Calls);
        Assert.Equal(f.Own.Id, f.Store.NotificationId);
        f.AssertRecipient("save");
    }

    [Fact, Trait("CaseId", "NOTIFY-READ-02"), Trait("Classification", "N")]
    public async Task Replaying_mark_read_preserves_the_original_timestamp_and_does_not_save_twice()
    {
        using var f = new NotificationFixture();
        var first = await f.Service.MarkReadAsync(NotificationFixture.User, f.Own.Id, f.Token);
        f.Clock.Now = NotificationFixture.Now.AddHours(1);
        var second = await f.Service.MarkReadAsync(NotificationFixture.User, f.Own.Id, f.Token);
        Assert.Equal(first, second);
        Assert.Equal(NotificationFixture.Now, second.ReadAt);
        Assert.Equal(1, f.Store.Saves);
        Assert.Equal(["find", "save", "find"], f.Store.Calls);
    }

    [Fact, Trait("CaseId", "NOTIFY-READ-03"), Trait("Classification", "N")]
    public async Task An_already_read_notification_keeps_its_persisted_read_time_without_saving()
    {
        using var f = new NotificationFixture();
        f.Own.IsRead = true;
        f.Own.ReadAt = NotificationFixture.Created;
        var result = await f.Service.MarkReadAsync(NotificationFixture.User, f.Own.Id, f.Token);
        Assert.True(result.IsRead);
        Assert.Equal(NotificationFixture.Created, result.ReadAt);
        Assert.Equal(0, f.Store.Saves);
        Assert.Equal(["find"], f.Store.Calls);
    }

    [Fact, Trait("CaseId", "NOTIFY-READ-04"), Trait("Classification", "N")]
    public async Task A_legacy_order_notification_maps_its_order_identifier_and_default_route()
    {
        using var f = new NotificationFixture();
        f.Own.SalesOrderId = NotificationFixture.Related;
        var result = await f.Service.MarkReadAsync(NotificationFixture.User, f.Own.Id, f.Token);
        Assert.Equal("SalesOrder", result.RelatedEntityType);
        Assert.Equal(NotificationFixture.Related, result.RelatedEntityId);
        Assert.Equal("/orders/33333333-3333-3333-3333-333333333333", result.DeepLink);
        Assert.Null(f.Own.RelatedEntityType);
        Assert.Null(f.Own.RelatedEntityId);
        Assert.Null(f.Own.DeepLink);
        Assert.Equal(1, f.Store.Saves);
    }

    [Fact, Trait("CaseId", "NOTIFY-READ-05"), Trait("Classification", "N")]
    public async Task Explicit_related_metadata_and_deep_link_take_precedence_over_a_legacy_order()
    {
        using var f = new NotificationFixture();
        f.Own.SalesOrderId = NotificationFixture.Related;
        f.Own.RelatedEntityType = "Shipment";
        f.Own.RelatedEntityId = NotificationFixture.Other;
        f.Own.DeepLink = "/shipments/one";
        var result = await f.Service.MarkReadAsync(NotificationFixture.User, f.Own.Id, f.Token);
        Assert.Equal("Shipment", result.RelatedEntityType);
        Assert.Equal(NotificationFixture.Other, result.RelatedEntityId);
        Assert.Equal("/shipments/one", result.DeepLink);
        Assert.Equal(1, f.Store.Saves);
    }

    [Fact, Trait("CaseId", "NOTIFY-READ-06"), Trait("Classification", "A")]
    public async Task An_invalid_recipient_is_rejected_before_lookup()
    {
        using var f = new NotificationFixture();
        await Reject(f, Guid.Empty, f.Own.Id, "validation_error");
        Assert.Empty(f.Store.Calls);
    }

    [Fact, Trait("CaseId", "NOTIFY-READ-07"), Trait("Classification", "A")]
    public async Task Another_recipients_notification_is_not_found_and_remains_unread()
    {
        using var f = new NotificationFixture();
        await Reject(f, NotificationFixture.User, f.OtherRow.Id, "not_found");
        Assert.Equal(["find"], f.Store.Calls);
        Assert.False(f.OtherRow.IsRead);
        Assert.Equal(NotificationFixture.User, f.Store.User);
        Assert.Equal(f.OtherRow.Id, f.Store.NotificationId);
    }

    [Fact, Trait("CaseId", "NOTIFY-READ-08"), Trait("Classification", "A")]
    public async Task A_lookup_failure_propagates_without_marking_or_saving()
    {
        using var f = new NotificationFixture();
        await f.AssertFailure("find", () => f.Service.MarkReadAsync(NotificationFixture.User, f.Own.Id, f.Token));
        Assert.Equal(0, f.Store.Saves);
    }

    [Fact, Trait("CaseId", "NOTIFY-READ-09"), Trait("Classification", "A")]
    public async Task A_save_failure_propagates_without_reporting_success()
    {
        using var f = new NotificationFixture();
        f.Store.FailureOn = "save";
        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => f.Service.MarkReadAsync(NotificationFixture.User, f.Own.Id, f.Token));
        Assert.Same(f.Store.Failure, error);
        Assert.Equal(1, f.Store.Saves);
        Assert.Equal(["find", "save"], f.Store.Calls);
    }

    [Fact, Trait("CaseId", "NOTIFY-READ-10"), Trait("Classification", "B")]
    public async Task An_empty_notification_identifier_is_rejected_before_lookup()
    {
        using var f = new NotificationFixture();
        await Reject(f, NotificationFixture.User, Guid.Empty, "validation_error");
        Assert.Empty(f.Store.Calls);
    }

    private static async Task Reject(NotificationFixture f, Guid user, Guid id, string code)
    {
        var before = f.Snapshot();
        var error = await Assert.ThrowsAsync<NotificationOperationException>(() => f.Service.MarkReadAsync(user, id, f.Token));
        Assert.Equal(code, error.Code);
        Assert.Equal(before, f.Snapshot());
        Assert.Equal(0, f.Store.Saves);
    }
}

[Trait("ProductionMethod", "NotificationService.GetBadgesAsync(Guid userId, CancellationToken cancellationToken)")]
public sealed class NotificationBadgeTests
{
    // Recipient/state combinations and provider count boundaries are independent runner cases.
    [Fact, Trait("CaseId", "NOTIFY-BADGE-01"), Trait("Classification", "N")]
    public async Task The_badge_counts_only_the_authenticated_recipients_unread_notifications()
    {
        using var f = new NotificationFixture();
        var result = await f.Service.GetBadgesAsync(NotificationFixture.User, f.Token);
        Assert.Equal(new NotificationBadgeResult(1, true), result);
        f.AssertRecipient("badge");
        Assert.Equal(0, f.Store.Saves);
    }

    [Fact, Trait("CaseId", "NOTIFY-BADGE-02"), Trait("Classification", "B")]
    public async Task Zero_unread_notifications_hide_the_badge()
    {
        using var f = new NotificationFixture();
        f.Own.IsRead = true;
        Assert.Equal(new NotificationBadgeResult(0, false), await f.Service.GetBadgesAsync(NotificationFixture.User, f.Token));
        f.AssertRecipient("badge");
    }

    [Fact, Trait("CaseId", "NOTIFY-BADGE-03"), Trait("Classification", "A")]
    public async Task An_invalid_recipient_is_rejected_before_counting()
    {
        using var f = new NotificationFixture();
        var error = await Assert.ThrowsAsync<NotificationOperationException>(() => f.Service.GetBadgesAsync(Guid.Empty, f.Token));
        Assert.Equal("validation_error", error.Code);
        Assert.Empty(f.Store.Calls);
    }

    [Fact, Trait("CaseId", "NOTIFY-BADGE-04"), Trait("Classification", "A")]
    public async Task A_count_failure_propagates_without_mutation()
    {
        using var f = new NotificationFixture();
        await f.AssertFailure("badge", () => f.Service.GetBadgesAsync(NotificationFixture.User, f.Token));
    }

    [Fact, Trait("CaseId", "NOTIFY-BADGE-05"), Trait("Classification", "N")]
    public async Task Multiple_unread_owned_notifications_preserve_the_exact_count()
    {
        using var f = new NotificationFixture();
        f.AlreadyRead.IsRead = false;
        Assert.Equal(new NotificationBadgeResult(2, true), await f.Service.GetBadgesAsync(NotificationFixture.User, f.Token));
        f.AssertRecipient("badge");
    }

    [Fact, Trait("CaseId", "NOTIFY-BADGE-06"), Trait("Classification", "N")]
    public async Task Repeated_badge_reads_do_not_mark_notifications_read()
    {
        using var f = new NotificationFixture();
        var before = f.Snapshot();
        var first = await f.Service.GetBadgesAsync(NotificationFixture.User, f.Token);
        var second = await f.Service.GetBadgesAsync(NotificationFixture.User, f.Token);
        Assert.Equal(new NotificationBadgeResult(1, true), first);
        Assert.Equal(first, second);
        Assert.Equal(before, f.Snapshot());
        Assert.Equal(["badge", "badge"], f.Store.Calls);
    }

    [Fact, Trait("CaseId", "NOTIFY-BADGE-07"), Trait("Classification", "N")]
    public async Task Counts_from_the_store_are_returned_without_a_client_badge_cap()
    {
        using var f = new NotificationFixture();
        f.Store.CountOverride = 257;
        Assert.Equal(new NotificationBadgeResult(257, true), await f.Service.GetBadgesAsync(NotificationFixture.User, f.Token));
        Assert.Equal(0, f.Store.Saves);
    }

    [Fact, Trait("CaseId", "NOTIFY-BADGE-08"), Trait("Classification", "A")]
    public async Task Cancellation_from_the_count_dependency_is_propagated()
    {
        using var f = new NotificationFixture();
        f.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => f.Service.GetBadgesAsync(NotificationFixture.User, f.Token));
        f.AssertRecipient("badge");
        Assert.Equal(0, f.Store.Saves);
    }

    [Theory, Trait("Classification", "B")]
    [InlineData("NOTIFY-BADGE-09", 1)]
    [InlineData("NOTIFY-BADGE-10", int.MaxValue)]
    public async Task The_smallest_positive_and_largest_representable_counts_show_the_badge(string caseId, int count)
    {
        Assert.StartsWith("NOTIFY-BADGE-", caseId);
        using var f = new NotificationFixture();
        f.Store.CountOverride = count;
        Assert.Equal(new NotificationBadgeResult(count, true), await f.Service.GetBadgesAsync(NotificationFixture.User, f.Token));
        f.AssertRecipient("badge");
    }
}

[Trait("ProductionMethod", "NotificationService.MarkAllReadAsync(Guid userId, CancellationToken cancellationToken)")]
public sealed class NotificationMarkAllReadTests
{
    // Ten scenarios cover recipient/state combinations, replay, failure and returned-count limits.
    [Fact, Trait("CaseId", "NOTIFY-ALL-01"), Trait("Classification", "N")]
    public async Task Mark_all_updates_only_unread_owned_rows_at_the_controlled_time()
    {
        using var f = new NotificationFixture();
        var result = await f.Service.MarkAllReadAsync(NotificationFixture.User, f.Token);
        Assert.Equal(new MarkAllNotificationsReadResult(1, NotificationFixture.Now), result);
        Assert.True(f.Own.IsRead);
        Assert.Equal(NotificationFixture.Now, f.Own.ReadAt);
        Assert.False(f.OtherRow.IsRead);
        Assert.Null(f.OtherRow.ReadAt);
        Assert.Equal(NotificationFixture.Created, f.AlreadyRead.ReadAt);
        f.AssertRecipient("all");
        Assert.Equal(NotificationFixture.Now, f.Store.ReadAt);
        Assert.Equal(0, f.Store.Saves);
    }

    [Fact, Trait("CaseId", "NOTIFY-ALL-02"), Trait("Classification", "B")]
    public async Task Mark_all_with_no_unread_owned_rows_reports_zero_changes()
    {
        using var f = new NotificationFixture();
        f.Own.IsRead = true;
        f.Own.ReadAt = NotificationFixture.Created;
        var before = f.Snapshot();
        Assert.Equal(new MarkAllNotificationsReadResult(0, NotificationFixture.Now),
            await f.Service.MarkAllReadAsync(NotificationFixture.User, f.Token));
        Assert.Equal(before, f.Snapshot());
    }

    [Fact, Trait("CaseId", "NOTIFY-ALL-03"), Trait("Classification", "A")]
    public async Task An_invalid_recipient_is_rejected_before_bulk_update()
    {
        using var f = new NotificationFixture();
        var error = await Assert.ThrowsAsync<NotificationOperationException>(() => f.Service.MarkAllReadAsync(Guid.Empty, f.Token));
        Assert.Equal("validation_error", error.Code);
        Assert.Empty(f.Store.Calls);
    }

    [Fact, Trait("CaseId", "NOTIFY-ALL-04"), Trait("Classification", "A")]
    public async Task Bulk_update_failure_propagates_without_mutating_the_fake_store()
    {
        using var f = new NotificationFixture();
        await f.AssertFailure("all", () => f.Service.MarkAllReadAsync(NotificationFixture.User, f.Token));
    }

    [Fact, Trait("CaseId", "NOTIFY-ALL-05"), Trait("Classification", "N")]
    public async Task A_bulk_update_returns_the_total_for_multiple_owned_unread_rows()
    {
        using var f = new NotificationFixture();
        f.AlreadyRead.IsRead = false;
        f.OtherRow.UserAccountId = NotificationFixture.User;
        var result = await f.Service.MarkAllReadAsync(NotificationFixture.User, f.Token);
        Assert.Equal(new MarkAllNotificationsReadResult(3, NotificationFixture.Now), result);
        Assert.All(f.Store.Rows, n => { Assert.True(n.IsRead); Assert.Equal(NotificationFixture.Now, n.ReadAt); });
        f.AssertRecipient("all");
    }

    [Fact, Trait("CaseId", "NOTIFY-ALL-06"), Trait("Classification", "N")]
    public async Task Already_read_owned_rows_do_not_get_a_new_read_timestamp()
    {
        using var f = new NotificationFixture();
        f.Own.IsRead = true;
        f.Own.ReadAt = NotificationFixture.Created;
        f.OtherRow.IsRead = true;
        f.OtherRow.ReadAt = NotificationFixture.Created;
        var before = f.Snapshot();
        Assert.Equal(new MarkAllNotificationsReadResult(0, NotificationFixture.Now), await f.Service.MarkAllReadAsync(NotificationFixture.User, f.Token));
        Assert.Equal(before, f.Snapshot());
    }

    [Fact, Trait("CaseId", "NOTIFY-ALL-07"), Trait("Classification", "N")]
    public async Task Replaying_mark_all_reports_no_additional_changes()
    {
        using var f = new NotificationFixture();
        var first = await f.Service.MarkAllReadAsync(NotificationFixture.User, f.Token);
        var before = f.Snapshot();
        var second = await f.Service.MarkAllReadAsync(NotificationFixture.User, f.Token);
        Assert.Equal(new MarkAllNotificationsReadResult(1, NotificationFixture.Now), first);
        Assert.Equal(new MarkAllNotificationsReadResult(0, NotificationFixture.Now), second);
        Assert.Equal(before, f.Snapshot());
        Assert.Equal(["all", "all"], f.Store.Calls);
    }

    [Fact, Trait("CaseId", "NOTIFY-ALL-08"), Trait("Classification", "N")]
    public async Task The_provider_update_total_is_forwarded_without_a_page_size_cap()
    {
        using var f = new NotificationFixture();
        f.Store.MarkAllCountOverride = 257;
        Assert.Equal(new MarkAllNotificationsReadResult(257, NotificationFixture.Now), await f.Service.MarkAllReadAsync(NotificationFixture.User, f.Token));
        f.AssertRecipient("all");
        Assert.Equal(0, f.Store.Saves);
    }

    [Fact, Trait("CaseId", "NOTIFY-ALL-09"), Trait("Classification", "A")]
    public async Task Cancellation_from_bulk_update_is_propagated_before_rows_change()
    {
        using var f = new NotificationFixture();
        var before = f.Snapshot();
        f.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => f.Service.MarkAllReadAsync(NotificationFixture.User, f.Token));
        Assert.Equal(before, f.Snapshot());
        f.AssertRecipient("all");
    }

    [Fact, Trait("CaseId", "NOTIFY-ALL-10"), Trait("Classification", "B")]
    public async Task The_largest_representable_bulk_update_total_is_preserved()
    {
        using var f = new NotificationFixture();
        f.Store.MarkAllCountOverride = int.MaxValue;
        Assert.Equal(new MarkAllNotificationsReadResult(int.MaxValue, NotificationFixture.Now), await f.Service.MarkAllReadAsync(NotificationFixture.User, f.Token));
        f.AssertRecipient("all");
    }
}

internal sealed class NotificationFixture : IDisposable
{
    internal static readonly Guid User = Guid.Parse("11111111-1111-1111-1111-111111111111");
    internal static readonly Guid Other = Guid.Parse("22222222-2222-2222-2222-222222222222");
    internal static readonly Guid Related = Guid.Parse("33333333-3333-3333-3333-333333333333");
    internal static readonly DateTimeOffset Now = new(2026, 12, 20, 8, 0, 0, TimeSpan.Zero);
    internal static readonly DateTimeOffset Created = Now.AddDays(-1);
    private readonly CancellationTokenSource cancellation = new();
    internal CancellationToken Token => cancellation.Token;
    internal Notification Own { get; } = New("44444444-4444-4444-4444-444444444444", User, false);
    internal Notification OtherRow { get; } = New("55555555-5555-5555-5555-555555555555", Other, false);
    internal Notification AlreadyRead { get; } = New("66666666-6666-6666-6666-666666666666", User, true);
    internal NotificationTestStore Store { get; }
    internal NotificationClock Clock { get; } = new();
    internal NotificationService Service { get; }
    internal NotificationFixture()
    {
        Store = new([Own, AlreadyRead, OtherRow]);
        Service = new(Store, Clock);
    }
    internal string Snapshot() => JsonSerializer.Serialize(Store.Rows);
    internal void AssertRecipient(string call)
    {
        Assert.Contains(call, Store.Calls);
        Assert.Equal(User, Store.User);
        Assert.Equal(Token, Store.Token);
    }
    internal async Task AssertFailure<T>(string operation, Func<Task<T>> action)
    {
        Store.FailureOn = operation;
        var before = Snapshot();
        var error = await Assert.ThrowsAsync<InvalidOperationException>(action);
        Assert.Same(Store.Failure, error);
        Assert.Equal(before, Snapshot());
        AssertRecipient(operation);
    }
    private static Notification New(string id, Guid user, bool read) => new()
    {
        Id = Guid.Parse(id), UserAccountId = user, Type = "OrderReviewed", Title = "Title", Message = "Message",
        IsRead = read, CreatedAt = Created, ReadAt = read ? Created : null
    };
    public void Dispose() => cancellation.Dispose();
    internal void Cancel() => cancellation.Cancel();
}

internal sealed class NotificationClock : TimeProvider
{
    internal DateTimeOffset Now { get; set; } = NotificationFixture.Now;
    public override DateTimeOffset GetUtcNow() => Now;
}

internal sealed class NotificationTestStore(Notification[] rows) : INotificationStore
{
    internal Notification[] Rows { get; } = rows;
    internal List<string> Calls { get; } = [];
    internal Guid User { get; private set; }
    internal Guid NotificationId { get; private set; }
    internal CancellationToken Token { get; private set; }
    internal NotificationFilter? Filter { get; private set; }
    internal int? CountOverride { get; set; }
    internal int? MarkAllCountOverride { get; set; }
    internal DateTimeOffset ReadAt { get; private set; }
    internal int Saves { get; private set; }
    internal string? FailureOn { get; set; }
    internal InvalidOperationException Failure { get; } = new("notification-store-unavailable");
    internal (IReadOnlyCollection<Notification> Items, int TotalCount) ListResponse { get; set; } = (Array.Empty<Notification>(), 0);
    private void Record(string operation, Guid user, CancellationToken token)
    {
        Calls.Add(operation); User = user; Token = token;
        token.ThrowIfCancellationRequested();
        if (FailureOn == operation) throw Failure;
    }
    public Task<(IReadOnlyCollection<Notification> Items, int TotalCount)> ListAsync(Guid user, NotificationFilter filter, CancellationToken ct)
    {
        Record("list", user, ct); Filter = filter;
        return Task.FromResult(ListResponse);
    }
    public Task<int> CountUnreadAsync(Guid user, CancellationToken ct)
    {
        Record("badge", user, ct);
        return Task.FromResult(CountOverride ?? Rows.Count(n => n.UserAccountId == user && !n.IsRead));
    }
    public Task<Notification?> FindOwnedAsync(Guid user, Guid id, CancellationToken ct)
    {
        Record("find", user, ct); NotificationId = id;
        return Task.FromResult(Rows.SingleOrDefault(n => n.UserAccountId == user && n.Id == id));
    }
    public Task<int> MarkAllReadAsync(Guid user, DateTimeOffset at, CancellationToken ct)
    {
        Record("all", user, ct); ReadAt = at;
        if (MarkAllCountOverride.HasValue) return Task.FromResult(MarkAllCountOverride.Value);
        var changed = Rows.Where(n => n.UserAccountId == user && !n.IsRead).ToArray();
        foreach (var n in changed) { n.IsRead = true; n.ReadAt = at; }
        return Task.FromResult(changed.Length);
    }
    public Task SaveChangesAsync(CancellationToken ct)
    {
        Saves++;
        Record("save", User, ct);
        return Task.CompletedTask;
    }
}
