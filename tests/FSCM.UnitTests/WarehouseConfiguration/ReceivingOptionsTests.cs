using System.Text.Json;
using FSCM.Application.Features.WarehouseConfiguration;

namespace FSCM.UnitTests.WarehouseConfiguration;

[Trait("ProductionMethod", "ReceivingReasonSettings.OptionsAsync(CancellationToken ct)")]
public sealed class ReceivingOptionsTests
{
    [Fact, Trait("CaseId", "RECEIVING-OPTIONS-01"), Trait("Classification", "N")]
    public async Task Missing_configuration_uses_the_separate_factory_and_return_defaults()
    {
        using var cancellation = new CancellationTokenSource();
        var store = new ConfigurationReadStore();
        ReceivingReaderFixture.Equal(ReceivingReaderFixture.Defaults(false), await Read(store, cancellation.Token));
        ReasonReaderFixture.Calls(store, cancellation.Token, ReceivingReaderFixture.Keys.Take(4).ToArray());
    }

    [Fact, Trait("CaseId", "RECEIVING-OPTIONS-02"), Trait("Classification", "N")]
    public async Task Configured_lists_preserve_the_correct_flags_or_selectable_values()
    {
        using var cancellation = new CancellationTokenSource();
        var store = new ConfigurationReadStore();
        ReceivingReaderFixture.Configure(store);
        ReceivingReaderFixture.Equal(ReceivingReaderFixture.Configured("options"), await Read(store, cancellation.Token));
        ReasonReaderFixture.Calls(store, cancellation.Token, ReceivingReaderFixture.Keys.Take(4).ToArray());
    }

    [Fact, Trait("CaseId", "RECEIVING-OPTIONS-03"), Trait("Classification", "N")]
    public async Task Configuration_changes_are_visible_on_the_next_read()
    {
        using var cancellation = new CancellationTokenSource();
        var store = new ConfigurationReadStore();
        var reader = new ReceivingReasonSettings(store);
        ReceivingReaderFixture.Equal(ReceivingReaderFixture.Defaults(false), await reader.OptionsAsync(cancellation.Token));
        store.Values[ReceivingReaderFixture.Keys[2]] = """["Changed"]""";
        var expected = ReceivingReaderFixture.Defaults(false) with { DiscrepancyReasons = ReceivingReaderFixture.Rows("Changed") };
        ReceivingReaderFixture.Equal(expected, await reader.OptionsAsync(cancellation.Token));
        ReasonReaderFixture.Calls(store, cancellation.Token, ReceivingReaderFixture.Keys.Concat(ReceivingReaderFixture.Keys).ToArray());
    }

    [Fact, Trait("CaseId", "RECEIVING-OPTIONS-04"), Trait("Classification", "A")]
    public async Task Return_labels_that_collide_after_trimming_and_case_folding_are_rejected()
    {
        using var cancellation = new CancellationTokenSource();
        var store = new ConfigurationReadStore();
        store.Values[ReceivingReaderFixture.Keys[3]] = """["Duplicate"," duplicate "]""";
        await Invalid(store, cancellation.Token);
        ReasonReaderFixture.Calls(store, cancellation.Token, ReceivingReaderFixture.Keys.Take(4).ToArray());
    }

    [Fact, Trait("CaseId", "RECEIVING-OPTIONS-05"), Trait("Classification", "A")]
    public async Task Caller_cancellation_stops_before_reading_later_receiving_categories()
    {
        using var cancellation = new CancellationTokenSource();
        var store = new ConfigurationReadStore();
        cancellation.Cancel();
        var error = await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Read(store, cancellation.Token));
        Assert.Equal(cancellation.Token, error.CancellationToken);
        ReasonReaderFixture.Calls(store, cancellation.Token, ReceivingReaderFixture.Keys.Take(1).ToArray());
    }

    [Fact, Trait("CaseId", "RECEIVING-OPTIONS-06"), Trait("Classification", "A")]
    public async Task A_store_failure_stops_further_category_reads()
    {
        using var cancellation = new CancellationTokenSource();
        var store = new ConfigurationReadStore();
        var failure = new InvalidOperationException("Configuration unavailable");
        store = new ConfigurationReadStore { Failure = failure, FailAtCall = 2 };
        var thrown = await Assert.ThrowsAsync<InvalidOperationException>(() => Read(store, cancellation.Token));
        Assert.Same(failure, thrown);
        ReasonReaderFixture.Calls(store, cancellation.Token, ReceivingReaderFixture.Keys.Take(2).ToArray());
    }

    [Fact, Trait("CaseId", "RECEIVING-OPTIONS-07"), Trait("Classification", "B")]
    public async Task Explicit_empty_categories_stay_empty_instead_of_restoring_defaults()
    {
        using var cancellation = new CancellationTokenSource();
        var store = new ConfigurationReadStore();
        foreach (var key in ReceivingReaderFixture.Keys) store.Values[key] = "[]";
        ReceivingReaderFixture.Equal(new([], [], [], []), await Read(store, cancellation.Token));
        ReasonReaderFixture.Calls(store, cancellation.Token, ReceivingReaderFixture.Keys.Take(4).ToArray());
    }

    [Fact, Trait("CaseId", "RECEIVING-OPTIONS-08"), Trait("Classification", "B")]
    public async Task All_disabled_categories_produce_no_selectable_items()
    {
        using var cancellation = new CancellationTokenSource();
        var store = new ConfigurationReadStore();
        foreach (var key in ReceivingReaderFixture.Keys) store.Values[key] = """[{"label":"Hidden","enabled":false}]""";
        ReceivingReaderFixture.Equal(new([], [], [], []), await Read(store, cancellation.Token));
        ReasonReaderFixture.Calls(store, cancellation.Token, ReceivingReaderFixture.Keys.Take(4).ToArray());
    }

    [Fact, Trait("CaseId", "RECEIVING-OPTIONS-09"), Trait("Classification", "B")]
    public async Task One_enabled_item_among_fifty_entries_remains_selectable()
    {
        using var cancellation = new CancellationTokenSource();
        var store = new ConfigurationReadStore();
        var labels = ReasonReaderFixture.MaximumLabels(50);
        store.Values[ReceivingReaderFixture.Keys[0]] = JsonSerializer.Serialize(labels.Select((label, i) => new { label, enabled = i == 49 }));
        var expected = ReceivingReaderFixture.Defaults(false) with { QuarantineReasons = ReceivingReaderFixture.Rows(labels[49]) };
        ReceivingReaderFixture.Equal(expected, await Read(store, cancellation.Token));
        ReasonReaderFixture.Calls(store, cancellation.Token, ReceivingReaderFixture.Keys.Take(4).ToArray());
    }

    [Fact, Trait("CaseId", "RECEIVING-OPTIONS-10"), Trait("Classification", "B")]
    public async Task An_already_cancelled_token_is_forwarded_before_reading_other_categories()
    {
        using var cancellation = new CancellationTokenSource();
        var store = new ConfigurationReadStore();
        cancellation.Cancel();
        var error = await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Read(store, cancellation.Token));
        Assert.Equal(cancellation.Token, error.CancellationToken);
        ReasonReaderFixture.Calls(store, cancellation.Token, ReceivingReaderFixture.Keys.Take(1).ToArray());
    }

    private static Task<ReceivingReasonLists> Read(ConfigurationReadStore store, CancellationToken ct) =>
        new ReceivingReasonSettings(store).OptionsAsync(ct);

    private static async Task Invalid(ConfigurationReadStore store, CancellationToken ct)
    {
        var before = store.Values.OrderBy(x => x.Key).ToArray();
        var error = await Assert.ThrowsAsync<WarehouseConfigurationOperationException>(() => Read(store, ct));
        Assert.Equal("validation_error", error.Code);
        Assert.Equal("Nhập tối đa 50 mục khác nhau (1–100 ký tự).", error.Message);
        Assert.Equal(before, store.Values.OrderBy(x => x.Key).ToArray());
    }
}
