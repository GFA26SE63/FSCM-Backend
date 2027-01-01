using System.Text.Json;
using FSCM.Application.Features.WarehouseConfiguration;

namespace FSCM.UnitTests.WarehouseConfiguration;

[Trait("ProductionMethod", "InventoryReasonSettings.DisposalReasonSettingsAsync(CancellationToken ct)")]
public sealed class DisposalReasonSettingsTests
{
    private const string Key = InventoryReasonSettings.DisposalKey;
    private const string InvalidMessage = "Nhập tối đa 50 lý do hủy khác nhau (1–100 ký tự). Mục Khác đã có sẵn.";

    [Fact, Trait("CaseId", "DISPOSAL-SETTINGS-01"), Trait("Classification", "N")]
    public async Task Missing_configuration_uses_the_explicit_server_defaults()
    {
        using var cancellation = new CancellationTokenSource();
        var store = new ConfigurationReadStore();
        string[] expected = ["Hết hạn", "Hư hỏng", "Không đạt chất lượng", "Thu hồi"];
        Assert.Equal(expected.Select(label => new ReasonSetting(label, true)), await new InventoryReasonSettings(store).DisposalReasonSettingsAsync(cancellation.Token));
        ReasonReaderFixture.Calls(store, cancellation.Token, Key);
    }

    [Fact, Trait("CaseId", "DISPOSAL-SETTINGS-02"), Trait("Classification", "N")]
    public async Task Legacy_labels_and_enabled_flags_are_normalized_in_input_order()
    {
        using var cancellation = new CancellationTokenSource();
        var store = new ConfigurationReadStore();
        store.Values[Key] = """[" Legacy ",{"label":" Disabled ","enabled":false},{"label":" Active ","enabled":true}]""";
        Assert.Equal(new[] { new ReasonSetting("Legacy", true), new ReasonSetting("Disabled", false), new ReasonSetting("Active", true) }, await new InventoryReasonSettings(store).DisposalReasonSettingsAsync(cancellation.Token));
        ReasonReaderFixture.Calls(store, cancellation.Token, Key);
    }

    [Fact, Trait("CaseId", "DISPOSAL-SETTINGS-03"), Trait("Classification", "A")]
    public async Task The_reserved_other_label_cannot_be_added_as_a_configured_reason()
    {
        using var cancellation = new CancellationTokenSource();
        var store = new ConfigurationReadStore();
        store.Values[Key] = """[" OTHER "]""";
        await Invalid(store, cancellation.Token);
        ReasonReaderFixture.Calls(store, cancellation.Token, Key);
    }

    [Fact, Trait("CaseId", "DISPOSAL-SETTINGS-04"), Trait("Classification", "A")]
    public async Task Labels_that_collide_after_trimming_and_case_folding_are_rejected()
    {
        using var cancellation = new CancellationTokenSource();
        var store = new ConfigurationReadStore();
        store.Values[Key] = """["Reason"," reason "]""";
        await Invalid(store, cancellation.Token);
        ReasonReaderFixture.Calls(store, cancellation.Token, Key);
    }

    [Fact, Trait("CaseId", "DISPOSAL-SETTINGS-05"), Trait("Classification", "A")]
    public async Task Caller_cancellation_is_propagated_without_loading_default_reasons()
    {
        using var cancellation = new CancellationTokenSource();
        var store = new ConfigurationReadStore();
        cancellation.Cancel();
        var error = await Assert.ThrowsAnyAsync<OperationCanceledException>(() => new InventoryReasonSettings(store).DisposalReasonSettingsAsync(cancellation.Token));
        Assert.Equal(cancellation.Token, error.CancellationToken);
        ReasonReaderFixture.Calls(store, cancellation.Token, Key);
    }

    [Fact, Trait("CaseId", "DISPOSAL-SETTINGS-06"), Trait("Classification", "A")]
    public async Task An_enabled_flag_encoded_as_text_is_rejected()
    {
        using var cancellation = new CancellationTokenSource();
        var store = new ConfigurationReadStore();
        store.Values[Key] = """[{"label":"Reason","enabled":"true"}]""";
        await Invalid(store, cancellation.Token);
        ReasonReaderFixture.Calls(store, cancellation.Token, Key);
    }

    [Fact, Trait("CaseId", "DISPOSAL-SETTINGS-07"), Trait("Classification", "A")]
    public async Task A_store_failure_is_propagated_without_falling_back_to_defaults()
    {
        using var cancellation = new CancellationTokenSource();
        var store = new ConfigurationReadStore();
        var failure = new InvalidOperationException("Configuration lookup unavailable");
        store = new ConfigurationReadStore { Failure = failure };
        var thrown = await Assert.ThrowsAsync<InvalidOperationException>(() => new InventoryReasonSettings(store).DisposalReasonSettingsAsync(cancellation.Token));
        Assert.Same(failure, thrown);
        ReasonReaderFixture.Calls(store, cancellation.Token, Key);
    }

    [Fact, Trait("CaseId", "DISPOSAL-SETTINGS-08"), Trait("Classification", "B")]
    public async Task An_explicit_empty_list_stays_empty_instead_of_restoring_defaults()
    {
        using var cancellation = new CancellationTokenSource();
        var store = new ConfigurationReadStore();
        store.Values[Key] = "[]";
        Assert.Empty(await new InventoryReasonSettings(store).DisposalReasonSettingsAsync(cancellation.Token));
        ReasonReaderFixture.Calls(store, cancellation.Token, Key);
    }

    [Fact, Trait("CaseId", "DISPOSAL-SETTINGS-09"), Trait("Classification", "B")]
    public async Task Fifty_distinct_hundred_character_labels_are_accepted()
    {
        using var cancellation = new CancellationTokenSource();
        var store = new ConfigurationReadStore();
        var labels = ReasonReaderFixture.MaximumLabels(50);
        store.Values[Key] = JsonSerializer.Serialize(labels);
        Assert.Equal(labels.Select(label => new ReasonSetting(label, true)), await new InventoryReasonSettings(store).DisposalReasonSettingsAsync(cancellation.Token));
        ReasonReaderFixture.Calls(store, cancellation.Token, Key);
    }

    [Fact, Trait("CaseId", "DISPOSAL-SETTINGS-10"), Trait("Classification", "B")]
    public async Task The_fifty_first_reason_rejects_the_entire_list()
    {
        using var cancellation = new CancellationTokenSource();
        var store = new ConfigurationReadStore();
        store.Values[Key] = JsonSerializer.Serialize(ReasonReaderFixture.MaximumLabels(51));
        await Invalid(store, cancellation.Token);
        ReasonReaderFixture.Calls(store, cancellation.Token, Key);
    }

    private static async Task Invalid(ConfigurationReadStore store, CancellationToken ct)
    {
        var before = store.Values[Key];
        var error = await Assert.ThrowsAsync<WarehouseConfigurationOperationException>(() => new InventoryReasonSettings(store).DisposalReasonSettingsAsync(ct));
        Assert.Equal("validation_error", error.Code);
        Assert.Equal(InvalidMessage, error.Message);
        Assert.Equal(before, store.Values[Key]);
    }
}
