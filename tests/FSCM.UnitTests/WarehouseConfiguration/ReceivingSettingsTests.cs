using System.Text.Json;
using FSCM.Application.Features.WarehouseConfiguration;

namespace FSCM.UnitTests.WarehouseConfiguration;

[Trait("ProductionMethod", "ReceivingReasonSettings.SettingsAsync(CancellationToken ct)")]
public sealed class ReceivingSettingsTests
{
    [Fact, Trait("CaseId", "RECEIVING-SETTINGS-01"), Trait("Classification", "N")]
    public async Task Missing_configuration_uses_the_separate_factory_and_return_defaults()
    {
        using var cancellation = new CancellationTokenSource();
        var store = new ConfigurationReadStore();
        ReceivingReaderFixture.Equal(ReceivingReaderFixture.Defaults(false), await Read(store, cancellation.Token));
        ReasonReaderFixture.Calls(store, cancellation.Token, ReceivingReaderFixture.Keys.Take(4).ToArray());
    }

    [Fact, Trait("CaseId", "RECEIVING-SETTINGS-02"), Trait("Classification", "N")]
    public async Task Configured_lists_preserve_the_correct_flags_or_selectable_values()
    {
        using var cancellation = new CancellationTokenSource();
        var store = new ConfigurationReadStore();
        ReceivingReaderFixture.Configure(store);
        ReceivingReaderFixture.Equal(ReceivingReaderFixture.Configured("settings"), await Read(store, cancellation.Token));
        ReasonReaderFixture.Calls(store, cancellation.Token, ReceivingReaderFixture.Keys.Take(4).ToArray());
    }

    [Fact, Trait("CaseId", "RECEIVING-SETTINGS-03"), Trait("Classification", "N")]
    public async Task A_custom_factory_list_does_not_replace_other_default_categories()
    {
        using var cancellation = new CancellationTokenSource();
        var store = new ConfigurationReadStore();
        store.Values[ReceivingReaderFixture.Keys[2]] = """["Factory custom"]""";
        var expected = ReceivingReaderFixture.Defaults() with { DiscrepancyReasons = ReceivingReaderFixture.Rows("Factory custom") };
        ReceivingReaderFixture.Equal(expected, await Read(store, cancellation.Token));
        ReasonReaderFixture.Calls(store, cancellation.Token, ReceivingReaderFixture.Keys.Take(4).ToArray());
    }

    [Fact, Trait("CaseId", "RECEIVING-SETTINGS-04"), Trait("Classification", "A")]
    public async Task Return_labels_that_collide_after_trimming_and_case_folding_are_rejected()
    {
        using var cancellation = new CancellationTokenSource();
        var store = new ConfigurationReadStore();
        store.Values[ReceivingReaderFixture.Keys[3]] = """["Duplicate"," duplicate "]""";
        await Invalid(store, cancellation.Token);
        ReasonReaderFixture.Calls(store, cancellation.Token, ReceivingReaderFixture.Keys.Take(4).ToArray());
    }

    [Fact, Trait("CaseId", "RECEIVING-SETTINGS-05"), Trait("Classification", "A")]
    public async Task A_quarantine_enabled_flag_must_be_boolean()
    {
        using var cancellation = new CancellationTokenSource();
        var store = new ConfigurationReadStore();
        store.Values[ReceivingReaderFixture.Keys[0]] = """[{"label":"Reason","enabled":"true"}]""";
        await Invalid(store, cancellation.Token);
        ReasonReaderFixture.Calls(store, cancellation.Token, ReceivingReaderFixture.Keys.Take(1).ToArray());
    }

    [Fact, Trait("CaseId", "RECEIVING-SETTINGS-06"), Trait("Classification", "A")]
    public async Task Caller_cancellation_stops_before_reading_later_receiving_categories()
    {
        using var cancellation = new CancellationTokenSource();
        var store = new ConfigurationReadStore();
        cancellation.Cancel();
        var error = await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Read(store, cancellation.Token));
        Assert.Equal(cancellation.Token, error.CancellationToken);
        ReasonReaderFixture.Calls(store, cancellation.Token, ReceivingReaderFixture.Keys.Take(1).ToArray());
    }

    [Fact, Trait("CaseId", "RECEIVING-SETTINGS-07"), Trait("Classification", "A")]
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

    [Fact, Trait("CaseId", "RECEIVING-SETTINGS-08"), Trait("Classification", "B")]
    public async Task Explicit_empty_categories_stay_empty_instead_of_restoring_defaults()
    {
        using var cancellation = new CancellationTokenSource();
        var store = new ConfigurationReadStore();
        foreach (var key in ReceivingReaderFixture.Keys) store.Values[key] = "[]";
        ReceivingReaderFixture.Equal(new([], [], [], []), await Read(store, cancellation.Token));
        ReasonReaderFixture.Calls(store, cancellation.Token, ReceivingReaderFixture.Keys.Take(4).ToArray());
    }

    [Fact, Trait("CaseId", "RECEIVING-SETTINGS-09"), Trait("Classification", "B")]
    public async Task Fifty_hundred_character_labels_are_accepted_in_one_category()
    {
        using var cancellation = new CancellationTokenSource();
        var store = new ConfigurationReadStore();
        var labels = ReasonReaderFixture.MaximumLabels(50);
        store.Values[ReceivingReaderFixture.Keys[0]] = JsonSerializer.Serialize(labels);
        var expected = ReceivingReaderFixture.Defaults() with { QuarantineReasons = ReceivingReaderFixture.Rows(labels) };
        ReceivingReaderFixture.Equal(expected, await Read(store, cancellation.Token));
        ReasonReaderFixture.Calls(store, cancellation.Token, ReceivingReaderFixture.Keys.Take(4).ToArray());
    }

    [Fact, Trait("CaseId", "RECEIVING-SETTINGS-10"), Trait("Classification", "B")]
    public async Task A_fifty_first_item_rejects_the_category_and_stops_later_reads()
    {
        using var cancellation = new CancellationTokenSource();
        var store = new ConfigurationReadStore();
        store.Values[ReceivingReaderFixture.Keys[2]] = JsonSerializer.Serialize(ReasonReaderFixture.MaximumLabels(51));
        await Invalid(store, cancellation.Token);
        ReasonReaderFixture.Calls(store, cancellation.Token, ReceivingReaderFixture.Keys.Take(3).ToArray());
    }

    private static Task<ReceivingReasonLists> Read(ConfigurationReadStore store, CancellationToken ct) =>
        new ReceivingReasonSettings(store).SettingsAsync(ct);

    private static async Task Invalid(ConfigurationReadStore store, CancellationToken ct)
    {
        var before = store.Values.OrderBy(x => x.Key).ToArray();
        var error = await Assert.ThrowsAsync<WarehouseConfigurationOperationException>(() => Read(store, ct));
        Assert.Equal("validation_error", error.Code);
        Assert.Equal("Nhập tối đa 50 mục khác nhau (1–100 ký tự).", error.Message);
        Assert.Equal(before, store.Values.OrderBy(x => x.Key).ToArray());
    }
}
