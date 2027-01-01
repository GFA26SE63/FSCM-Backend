using System.Text.Json;
using FSCM.Application.Features.WarehouseConfiguration;

namespace FSCM.UnitTests.WarehouseConfiguration;

[Trait("ProductionMethod", "ReceivingReasonSettings.ReturnOptionsAsync(CancellationToken ct)")]
public sealed class ReceivingReturnOptionsTests
{
    [Fact, Trait("CaseId", "RECEIVING-RETURN-01"), Trait("Classification", "N")]
    public async Task Missing_configuration_uses_the_separate_factory_and_return_defaults()
    {
        using var cancellation = new CancellationTokenSource();
        var store = new ConfigurationReadStore();
        ReceivingReaderFixture.Equal(ReceivingReaderFixture.Defaults(true), await Read(store, cancellation.Token));
        ReasonReaderFixture.Calls(store, cancellation.Token, ReceivingReaderFixture.Keys.Take(4).ToArray());
    }

    [Fact, Trait("CaseId", "RECEIVING-RETURN-02"), Trait("Classification", "N")]
    public async Task Configured_lists_preserve_the_correct_flags_or_selectable_values()
    {
        using var cancellation = new CancellationTokenSource();
        var store = new ConfigurationReadStore();
        ReceivingReaderFixture.Configure(store);
        ReceivingReaderFixture.Equal(ReceivingReaderFixture.Configured("return"), await Read(store, cancellation.Token));
        ReasonReaderFixture.Calls(store, cancellation.Token, ReceivingReaderFixture.Keys.Take(4).ToArray());
    }

    [Fact, Trait("CaseId", "RECEIVING-RETURN-03"), Trait("Classification", "N")]
    public async Task Configuration_changes_are_visible_on_the_next_read()
    {
        using var cancellation = new CancellationTokenSource();
        var store = new ConfigurationReadStore();
        var reader = new ReceivingReasonSettings(store);
        ReceivingReaderFixture.Equal(ReceivingReaderFixture.Defaults(true), await reader.ReturnOptionsAsync(cancellation.Token));
        store.Values[ReceivingReaderFixture.Keys[3]] = """["Changed"]""";
        var expected = ReceivingReaderFixture.Defaults(true) with { DiscrepancyReasons = ReceivingReaderFixture.Rows("Changed"), ReturnDiscrepancyReasons = ReceivingReaderFixture.Rows("Changed") };
        ReceivingReaderFixture.Equal(expected, await reader.ReturnOptionsAsync(cancellation.Token));
        ReasonReaderFixture.Calls(store, cancellation.Token, ReceivingReaderFixture.Keys.Concat(ReceivingReaderFixture.Keys).ToArray());
    }

    [Fact, Trait("CaseId", "RECEIVING-RETURN-04"), Trait("Classification", "A")]
    public async Task Invalid_factory_settings_are_reported_even_when_the_return_view_uses_other_labels()
    {
        using var cancellation = new CancellationTokenSource();
        var store = new ConfigurationReadStore();
        store.Values[ReceivingReaderFixture.Keys[2]] = """["Duplicate"," duplicate "]""";
        await Invalid(store, cancellation.Token);
        ReasonReaderFixture.Calls(store, cancellation.Token, ReceivingReaderFixture.Keys.Take(3).ToArray());
    }

    [Fact, Trait("CaseId", "RECEIVING-RETURN-05"), Trait("Classification", "A")]
    public async Task A_return_reason_with_a_text_enabled_flag_is_rejected()
    {
        using var cancellation = new CancellationTokenSource();
        var store = new ConfigurationReadStore();
        store.Values[ReceivingReaderFixture.Keys[3]] = """[{"label":"Reason","enabled":"true"}]""";
        await Invalid(store, cancellation.Token);
        ReasonReaderFixture.Calls(store, cancellation.Token, ReceivingReaderFixture.Keys.Take(4).ToArray());
    }

    [Fact, Trait("CaseId", "RECEIVING-RETURN-06"), Trait("Classification", "A")]
    public async Task A_store_failure_stops_further_category_reads()
    {
        using var cancellation = new CancellationTokenSource();
        var store = new ConfigurationReadStore();
        var failure = new InvalidOperationException("Configuration unavailable");
        store = new ConfigurationReadStore { Failure = failure, FailAtCall = 4 };
        var thrown = await Assert.ThrowsAsync<InvalidOperationException>(() => Read(store, cancellation.Token));
        Assert.Same(failure, thrown);
        ReasonReaderFixture.Calls(store, cancellation.Token, ReceivingReaderFixture.Keys.Take(4).ToArray());
    }

    [Fact, Trait("CaseId", "RECEIVING-RETURN-07"), Trait("Classification", "B")]
    public async Task An_explicit_empty_return_list_does_not_reintroduce_factory_reasons()
    {
        using var cancellation = new CancellationTokenSource();
        var store = new ConfigurationReadStore();
        store.Values[ReceivingReaderFixture.Keys[2]] = """["Factory only"]""";
        store.Values[ReceivingReaderFixture.Keys[3]] = "[]";
        var expected = ReceivingReaderFixture.Defaults(true) with { DiscrepancyReasons = [], ReturnDiscrepancyReasons = [] };
        ReceivingReaderFixture.Equal(expected, await Read(store, cancellation.Token));
        ReasonReaderFixture.Calls(store, cancellation.Token, ReceivingReaderFixture.Keys.Take(4).ToArray());
    }

    [Fact, Trait("CaseId", "RECEIVING-RETURN-08"), Trait("Classification", "B")]
    public async Task All_disabled_return_reasons_produce_no_return_discrepancies()
    {
        using var cancellation = new CancellationTokenSource();
        var store = new ConfigurationReadStore();
        store.Values[ReceivingReaderFixture.Keys[2]] = """["Factory only"]""";
        store.Values[ReceivingReaderFixture.Keys[3]] = """[{"label":"Hidden","enabled":false}]""";
        var expected = ReceivingReaderFixture.Defaults(true) with { DiscrepancyReasons = [], ReturnDiscrepancyReasons = [] };
        ReceivingReaderFixture.Equal(expected, await Read(store, cancellation.Token));
        ReasonReaderFixture.Calls(store, cancellation.Token, ReceivingReaderFixture.Keys.Take(4).ToArray());
    }

    [Fact, Trait("CaseId", "RECEIVING-RETURN-09"), Trait("Classification", "B")]
    public async Task One_enabled_item_among_fifty_entries_remains_selectable()
    {
        using var cancellation = new CancellationTokenSource();
        var store = new ConfigurationReadStore();
        var labels = ReasonReaderFixture.MaximumLabels(50);
        store.Values[ReceivingReaderFixture.Keys[3]] = JsonSerializer.Serialize(labels.Select((label, i) => new { label, enabled = i == 49 }));
        var expected = ReceivingReaderFixture.Defaults(true) with { DiscrepancyReasons = ReceivingReaderFixture.Rows(labels[49]), ReturnDiscrepancyReasons = ReceivingReaderFixture.Rows(labels[49]) };
        ReceivingReaderFixture.Equal(expected, await Read(store, cancellation.Token));
        ReasonReaderFixture.Calls(store, cancellation.Token, ReceivingReaderFixture.Keys.Take(4).ToArray());
    }

    [Fact, Trait("CaseId", "RECEIVING-RETURN-10"), Trait("Classification", "B")]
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
        new ReceivingReasonSettings(store).ReturnOptionsAsync(ct);

    private static async Task Invalid(ConfigurationReadStore store, CancellationToken ct)
    {
        var before = store.Values.OrderBy(x => x.Key).ToArray();
        var error = await Assert.ThrowsAsync<WarehouseConfigurationOperationException>(() => Read(store, ct));
        Assert.Equal("validation_error", error.Code);
        Assert.Equal("Nhập tối đa 50 mục khác nhau (1–100 ký tự).", error.Message);
        Assert.Equal(before, store.Values.OrderBy(x => x.Key).ToArray());
    }
}
