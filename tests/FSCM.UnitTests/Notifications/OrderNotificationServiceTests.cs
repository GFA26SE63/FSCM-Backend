using FSCM.Application.Features.Notifications;
using FSCM.Domain.Entities;
namespace FSCM.UnitTests.Notifications;

[Trait("ProductionMethod", "OrderNotificationService.PublishRetailerAsync(Guid salesOrderId, string type, string title, string message, Guid? relatedEntityId, string? deepLink, CancellationToken cancellationToken)")]
public sealed class OrderNotificationServiceTests
{
    private static readonly Guid Order = Guid.Parse("c0000000-0000-0000-0000-000000000001");
    private static readonly Guid User = Guid.Parse("c0000000-0000-0000-0000-000000000002");
    private static readonly Guid Event = Guid.Parse("c0000000-0000-0000-0000-000000000003");
    private static readonly DateTimeOffset At = new(2027, 1, 11, 3, 0, 0, TimeSpan.Zero);
    private sealed class Clock : TimeProvider { public override DateTimeOffset GetUtcNow() => At; }
    private sealed class Store : IOrderNotificationStore
    {
        internal Guid? Owner = User;
        internal bool Existing;
        internal Exception? SaveFailure;
        internal readonly List<string> Calls = [];
        internal readonly List<CancellationToken> Tokens = [];
        internal readonly List<Notification> Added = [];
        internal (Guid User, string Type, Guid Order, Guid? Related)? Lookup;
        public Task<Guid?> FindRetailerUserIdAsync(Guid id, CancellationToken ct)
        { Assert.Equal(Order, id); Calls.Add("Owner"); Tokens.Add(ct); return Task.FromResult(Owner); }
        public Task<bool> ExistsAsync(Guid user, string type, Guid order, Guid? related, CancellationToken ct)
        { Lookup = (user, type, order, related); Calls.Add("Exists"); Tokens.Add(ct); return Task.FromResult(Existing); }
        public void Add(Notification value) { Calls.Add("Add"); Added.Add(value); }
        public Task SaveChangesAsync(CancellationToken ct)
        { Calls.Add("Save"); Tokens.Add(ct); if (SaveFailure is not null) throw SaveFailure; return Task.CompletedTask; }
    }
    private static Task Publish(Store store, CancellationToken ct, string type = "OrderChanged", string title = "Order updated", string message = "Status updated", Guid? related = null, string? link = null)
        => new OrderNotificationService(store, new Clock()).PublishRetailerAsync(Order, type, title, message, related, link, ct);
    private static void Added(Store store, CancellationToken ct, string type = "OrderChanged", string title = "Order updated", string message = "Status updated", Guid? related = null, string? link = null, string? rawType = null)
    {
        var row = Assert.Single(store.Added); Assert.NotEqual(Guid.Empty, row.Id); Assert.Equal(User, row.UserAccountId); Assert.Equal(Order, row.SalesOrderId);
        Assert.Equal(related.HasValue ? "SalesOrderEvent" : "SalesOrder", row.RelatedEntityType); Assert.Equal(related ?? Order, row.RelatedEntityId);
        Assert.Equal(link ?? "/retailer/orders/c0000000-0000-0000-0000-000000000001", row.DeepLink);
        Assert.Equal(type, row.Type); Assert.Equal(title, row.Title); Assert.Equal(message, row.Message); Assert.Equal(At, row.CreatedAt);
        Assert.False(row.IsRead); Assert.Null(row.ReadAt); Assert.Null(row.OutboxMessageId);
        Assert.Equal((User, rawType ?? type, Order, related), store.Lookup!.Value);
        Assert.Equal(new[] { "Owner", "Exists", "Add", "Save" }, store.Calls); Assert.Equal(new[] { ct, ct, ct }, store.Tokens);
    }
    [Fact, Trait("CaseId", "ORDER-NOTIFY-01"), Trait("Classification", "N")]
    public async Task Event_notification_trims_text_and_keeps_the_explicit_deep_link()
    { using var ct = new CancellationTokenSource(); var store = new Store(); await Publish(store, ct.Token, " OrderChanged ", " Order updated ", " Status updated ", Event, "/orders/event"); Added(store, ct.Token, related: Event, link: "/orders/event", rawType: " OrderChanged "); }
    [Fact, Trait("CaseId", "ORDER-NOTIFY-02"), Trait("Classification", "N")]
    public async Task Order_notification_defaults_related_identity_and_retailer_link()
    { using var ct = new CancellationTokenSource(); var store = new Store(); await Publish(store, ct.Token); Added(store, ct.Token); }
    [Fact, Trait("CaseId", "ORDER-NOTIFY-03"), Trait("Classification", "N")]
    public async Task Whitespace_message_falls_back_to_trimmed_original_title()
    { using var ct = new CancellationTokenSource(); var store = new Store(); await Publish(store, ct.Token, title: " Order updated ", message: " \r\n "); Added(store, ct.Token, message: "Order updated"); }
    [Fact, Trait("CaseId", "ORDER-NOTIFY-04"), Trait("Classification", "A")]
    public async Task Empty_type_is_rejected_after_the_idempotency_lookup_without_adding()
    {
        using var ct = new CancellationTokenSource(); var store = new Store(); var error = await Assert.ThrowsAsync<ArgumentException>(() => Publish(store, ct.Token, type: " "));
        Assert.Equal("value", error.ParamName); Assert.StartsWith("Notification value is required.", error.Message); Assert.Empty(store.Added);
        Assert.Equal((User, " ", Order, (Guid?)null), store.Lookup!.Value); Assert.Equal(new[] { "Owner", "Exists" }, store.Calls); Assert.Equal(new[] { ct.Token, ct.Token }, store.Tokens);
    }
    [Fact, Trait("CaseId", "ORDER-NOTIFY-05"), Trait("Classification", "A")]
    public async Task Empty_title_is_rejected_without_adding_or_saving()
    {
        using var ct = new CancellationTokenSource(); var store = new Store(); var error = await Assert.ThrowsAsync<ArgumentException>(() => Publish(store, ct.Token, title: " "));
        Assert.Equal("value", error.ParamName); Assert.StartsWith("Notification value is required.", error.Message); Assert.Empty(store.Added); Assert.Equal(new[] { "Owner", "Exists" }, store.Calls); Assert.Equal(new[] { ct.Token, ct.Token }, store.Tokens);
    }
    [Fact, Trait("CaseId", "ORDER-NOTIFY-06"), Trait("Classification", "A")]
    public async Task Save_failure_is_propagated_with_the_notification_still_staged()
    {
        using var ct = new CancellationTokenSource(); var error = new IOException("notification write unavailable"); var store = new Store { SaveFailure = error };
        Assert.Same(error, await Assert.ThrowsAsync<IOException>(() => Publish(store, ct.Token))); Added(store, ct.Token);
    }
    [Fact, Trait("CaseId", "ORDER-NOTIFY-07"), Trait("Classification", "B")]
    public async Task Existing_event_short_circuits_before_any_add_or_save()
    {
        using var ct = new CancellationTokenSource(); var store = new Store { Existing = true }; await Publish(store, ct.Token, related: Event);
        Assert.Empty(store.Added); Assert.Equal((User, "OrderChanged", Order, (Guid?)Event), store.Lookup!.Value); Assert.Equal(new[] { "Owner", "Exists" }, store.Calls); Assert.Equal(new[] { ct.Token, ct.Token }, store.Tokens);
    }
    [Fact, Trait("CaseId", "ORDER-NOTIFY-08"), Trait("Classification", "B")]
    public async Task Missing_retailer_account_short_circuits_before_duplicate_lookup()
    {
        using var ct = new CancellationTokenSource(); var store = new Store { Owner = null }; await Publish(store, ct.Token);
        Assert.Empty(store.Added); Assert.Null(store.Lookup); Assert.Equal("Owner", Assert.Single(store.Calls)); Assert.Equal(ct.Token, Assert.Single(store.Tokens));
    }
    [Fact, Trait("CaseId", "ORDER-NOTIFY-09"), Trait("Classification", "B")]
    public async Task Type_one_character_over_50_is_truncated_after_the_raw_lookup()
    { using var ct = new CancellationTokenSource(); var store = new Store(); await Publish(store, ct.Token, type: new string('t', 51)); Added(store, ct.Token, type: new string('t', 50), rawType: new string('t', 51)); }
    [Fact, Trait("CaseId", "ORDER-NOTIFY-10"), Trait("Classification", "B")]
    public async Task Title_one_character_over_200_is_truncated()
    { using var ct = new CancellationTokenSource(); var store = new Store(); await Publish(store, ct.Token, title: new string('h', 201)); Added(store, ct.Token, title: new string('h', 200)); }
}
