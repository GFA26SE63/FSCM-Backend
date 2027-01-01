using System.Text.Json;
using FSCM.Application.Features.WarehouseConfiguration;

namespace FSCM.UnitTests.WarehouseConfiguration;

[Trait("ProductionMethod", "InventoryReasonSettings.DisposalReasonsAsync(CancellationToken ct)")]
public sealed class DisposalSelectableReasonTests
{
    private const string Key = InventoryReasonSettings.DisposalKey;
    private const string InvalidMessage = "Nhập tối đa 50 lý do hủy khác nhau (1–100 ký tự). Mục Khác đã có sẵn.";

    [Fact, Trait("CaseId", "DISPOSAL-OPTIONS-01"), Trait("Classification", "N")]
    public async Task Missing_configuration_uses_the_explicit_server_defaults()
    {
        using var cancellation = new CancellationTokenSource();
        var store = new ConfigurationReadStore();
        string[] expected = ["Hết hạn", "Hư hỏng", "Không đạt chất lượng", "Thu hồi"];
        Assert.Equal(expected, await new InventoryReasonSettings(store).DisposalReasonsAsync(cancellation.Token));
        ReasonReaderFixture.Calls(store, cancellation.Token, Key);
    }

    [Fact, Trait("CaseId", "DISPOSAL-OPTIONS-02"), Trait("Classification", "N")]
    public async Task Legacy_labels_and_enabled_flags_are_normalized_in_input_order()
    {
        using var cancellation = new CancellationTokenSource();
        var store = new ConfigurationReadStore();
        store.Values[Key] = """[" Legacy ",{"label":" Disabled ","enabled":false},{"label":" Active ","enabled":true}]""";
        Assert.Equal(new[] { "Legacy", "Active" }, await new InventoryReasonSettings(store).DisposalReasonsAsync(cancellation.Token));
        ReasonReaderFixture.Calls(store, cancellation.Token, Key);
    }

    [Fact, Trait("CaseId", "DISPOSAL-OPTIONS-03"), Trait("Classification", "N")]
    public async Task A_new_configuration_is_read_instead_of_returning_cached_labels()
    {
        using var cancellation = new CancellationTokenSource();
        var store = new ConfigurationReadStore();
        var reader = new InventoryReasonSettings(store);
        store.Values[Key] = """["Before"]""";
        Assert.Equal(new[] { "Before" }, await reader.DisposalReasonsAsync(cancellation.Token));
        store.Values[Key] = """["After"]""";
        Assert.Equal(new[] { "After" }, await reader.DisposalReasonsAsync(cancellation.Token));
        ReasonReaderFixture.Calls(store, cancellation.Token, Key, Key);
    }

    [Fact, Trait("CaseId", "DISPOSAL-OPTIONS-04"), Trait("Classification", "A")]
    public async Task The_reserved_other_label_cannot_be_added_as_a_configured_reason()
    {
        using var cancellation = new CancellationTokenSource();
        var store = new ConfigurationReadStore();
        store.Values[Key] = """[" OTHER "]""";
        await Invalid(store, cancellation.Token);
        ReasonReaderFixture.Calls(store, cancellation.Token, Key);
    }

    [Fact, Trait("CaseId", "DISPOSAL-OPTIONS-05"), Trait("Classification", "A")]
    public async Task Labels_that_collide_after_trimming_and_case_folding_are_rejected()
    {
        using var cancellation = new CancellationTokenSource();
        var store = new ConfigurationReadStore();
        store.Values[Key] = """["Reason"," reason "]""";
        await Invalid(store, cancellation.Token);
        ReasonReaderFixture.Calls(store, cancellation.Token, Key);
    }

    [Fact, Trait("CaseId", "DISPOSAL-OPTIONS-06"), Trait("Classification", "A")]
    public async Task A_store_failure_is_propagated_without_falling_back_to_defaults()
    {
        using var cancellation = new CancellationTokenSource();
        var store = new ConfigurationReadStore();
        var failure = new InvalidOperationException("Configuration lookup unavailable");
        store = new ConfigurationReadStore { Failure = failure };
        var thrown = await Assert.ThrowsAsync<InvalidOperationException>(() => new InventoryReasonSettings(store).DisposalReasonsAsync(cancellation.Token));
        Assert.Same(failure, thrown);
        ReasonReaderFixture.Calls(store, cancellation.Token, Key);
    }

    [Fact, Trait("CaseId", "DISPOSAL-OPTIONS-07"), Trait("Classification", "B")]
    public async Task An_explicit_empty_list_stays_empty_instead_of_restoring_defaults()
    {
        using var cancellation = new CancellationTokenSource();
        var store = new ConfigurationReadStore();
        store.Values[Key] = "[]";
        Assert.Empty(await new InventoryReasonSettings(store).DisposalReasonsAsync(cancellation.Token));
        ReasonReaderFixture.Calls(store, cancellation.Token, Key);
    }

    [Fact, Trait("CaseId", "DISPOSAL-OPTIONS-08"), Trait("Classification", "B")]
    public async Task All_disabled_reasons_produce_no_selectable_labels()
    {
        using var cancellation = new CancellationTokenSource();
        var store = new ConfigurationReadStore();
        store.Values[Key] = """[{"label":"Hidden","enabled":false}]""";
        Assert.Empty(await new InventoryReasonSettings(store).DisposalReasonsAsync(cancellation.Token));
        ReasonReaderFixture.Calls(store, cancellation.Token, Key);
    }

    [Fact, Trait("CaseId", "DISPOSAL-OPTIONS-09"), Trait("Classification", "B")]
    public async Task Fifty_distinct_hundred_character_labels_are_accepted()
    {
        using var cancellation = new CancellationTokenSource();
        var store = new ConfigurationReadStore();
        var labels = ReasonReaderFixture.MaximumLabels(50);
        store.Values[Key] = JsonSerializer.Serialize(labels);
        Assert.Equal(labels, await new InventoryReasonSettings(store).DisposalReasonsAsync(cancellation.Token));
        ReasonReaderFixture.Calls(store, cancellation.Token, Key);
    }

    [Fact, Trait("CaseId", "DISPOSAL-OPTIONS-10"), Trait("Classification", "B")]
    public async Task An_already_cancelled_token_is_forwarded_to_the_store()
    {
        using var cancellation = new CancellationTokenSource();
        var store = new ConfigurationReadStore();
        cancellation.Cancel();
        var error = await Assert.ThrowsAnyAsync<OperationCanceledException>(() => new InventoryReasonSettings(store).DisposalReasonsAsync(cancellation.Token));
        Assert.Equal(cancellation.Token, error.CancellationToken);
        ReasonReaderFixture.Calls(store, cancellation.Token, Key);
    }

    private static async Task Invalid(ConfigurationReadStore store, CancellationToken ct)
    {
        var before = store.Values[Key];
        var error = await Assert.ThrowsAsync<WarehouseConfigurationOperationException>(() => new InventoryReasonSettings(store).DisposalReasonsAsync(ct));
        Assert.Equal("validation_error", error.Code);
        Assert.Equal(InvalidMessage, error.Message);
        Assert.Equal(before, store.Values[Key]);
    }
}
