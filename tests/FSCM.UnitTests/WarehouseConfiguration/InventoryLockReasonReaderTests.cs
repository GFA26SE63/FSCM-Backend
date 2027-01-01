using System.Text.Json;
using FSCM.Application.Features.WarehouseConfiguration;

namespace FSCM.UnitTests.WarehouseConfiguration;

[Trait("ProductionMethod", "InventoryReasonSettings.LockReasonsAsync(CancellationToken ct)")]
public sealed class InventoryLockReasonReaderTests
{
    private const string Key = InventoryReasonSettings.LockKey;

    [Fact, Trait("CaseId", "LOCK-REASONS-01"), Trait("Classification", "N")]
    public async Task Missing_configuration_returns_the_five_builtin_reasons()
    {
        using var cancellation = new CancellationTokenSource();
        var store = new ConfigurationReadStore();
        Assert.Equal(BuiltIns(), await new InventoryReasonSettings(store).LockReasonsAsync(cancellation.Token));
        ReasonReaderFixture.Calls(store, cancellation.Token, Key);
    }

    [Fact, Trait("CaseId", "LOCK-REASONS-02"), Trait("Classification", "N")]
    public async Task Archived_and_explicitly_disabled_reasons_are_returned_disabled()
    {
        using var cancellation = new CancellationTokenSource();
        var store = new ConfigurationReadStore();
        var rows = BuiltIns();
        rows[0] = rows[0] with { Archived = true };
        var custom = new StockLockReasonOption("Custom-Test1", "Custom disabled", false);
        var input = rows.Append(custom).ToArray();
        var json = JsonSerializer.Serialize(input, JsonSerializerOptions.Web);
        store.Values[Key] = json;
        var result = await new InventoryReasonSettings(store).LockReasonsAsync(cancellation.Token);
        Assert.Equal(new[] { rows[0] with { Enabled = false }, rows[1], rows[2], rows[3], BuiltIns()[4], custom }, result);
        Assert.Equal(json, store.Values[Key]);
        ReasonReaderFixture.Calls(store, cancellation.Token, Key);
    }

    [Fact, Trait("CaseId", "LOCK-REASONS-03"), Trait("Classification", "A")]
    public async Task Duplicate_reason_codes_are_rejected()
    {
        using var cancellation = new CancellationTokenSource();
        var store = new ConfigurationReadStore();
        var rows = BuiltIns();
        rows[1] = rows[1] with { Code = "Expired" };
        store.Values[Key] = JsonSerializer.Serialize(rows, JsonSerializerOptions.Web);
        await Invalid(store, cancellation.Token);
        ReasonReaderFixture.Calls(store, cancellation.Token, Key);
    }

    [Fact, Trait("CaseId", "LOCK-REASONS-11"), Trait("Classification", "A")]
    public async Task The_builtin_Other_reason_cannot_be_archived()
    {
        using var cancellation = new CancellationTokenSource();
        var store = new ConfigurationReadStore();
        var rows = BuiltIns();
        rows[4] = rows[4] with { Archived = true };
        store.Values[Key] = JsonSerializer.Serialize(rows, JsonSerializerOptions.Web);
        await Invalid(store, cancellation.Token);
        ReasonReaderFixture.Calls(store, cancellation.Token, Key);
    }

    [Fact, Trait("CaseId", "LOCK-REASONS-05"), Trait("Classification", "A")]
    public async Task Caller_cancellation_is_propagated_without_loading_default_reasons()
    {
        using var cancellation = new CancellationTokenSource();
        var store = new ConfigurationReadStore();
        cancellation.Cancel();
        var error = await Assert.ThrowsAnyAsync<OperationCanceledException>(() => new InventoryReasonSettings(store).LockReasonsAsync(cancellation.Token));
        Assert.Equal(cancellation.Token, error.CancellationToken);
        ReasonReaderFixture.Calls(store, cancellation.Token, Key);
    }

    [Fact, Trait("CaseId", "LOCK-REASONS-06"), Trait("Classification", "A")]
    public async Task A_custom_reason_does_not_replace_a_required_builtin_code()
    {
        using var cancellation = new CancellationTokenSource();
        var store = new ConfigurationReadStore();
        var rows = BuiltIns();
        rows[3] = new("Custom-Test1", "Custom reason", true);
        store.Values[Key] = JsonSerializer.Serialize(rows, JsonSerializerOptions.Web);
        await Invalid(store, cancellation.Token);
        ReasonReaderFixture.Calls(store, cancellation.Token, Key);
    }

    [Fact, Trait("CaseId", "LOCK-REASONS-07"), Trait("Classification", "A")]
    public async Task A_store_failure_is_propagated_without_a_default_fallback()
    {
        using var cancellation = new CancellationTokenSource();
        var failure = new InvalidOperationException("Configuration unavailable");
        var store = new ConfigurationReadStore { Failure = failure };
        var error = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            new InventoryReasonSettings(store).LockReasonsAsync(cancellation.Token));
        Assert.Same(failure, error);
        ReasonReaderFixture.Calls(store, cancellation.Token, Key);
    }

    [Fact, Trait("CaseId", "LOCK-REASONS-08"), Trait("Classification", "B")]
    public async Task Exactly_fifty_reasons_with_all_builtins_are_accepted()
    {
        using var cancellation = new CancellationTokenSource();
        var store = new ConfigurationReadStore();
        var rows = Many(50);
        store.Values[Key] = JsonSerializer.Serialize(rows, JsonSerializerOptions.Web);
        Assert.Equal(rows, await new InventoryReasonSettings(store).LockReasonsAsync(cancellation.Token));
        ReasonReaderFixture.Calls(store, cancellation.Token, Key);
    }

    [Fact, Trait("CaseId", "LOCK-REASONS-09"), Trait("Classification", "B")]
    public async Task The_fifty_first_reason_rejects_the_entire_configuration()
    {
        using var cancellation = new CancellationTokenSource();
        var store = new ConfigurationReadStore();
        store.Values[Key] = JsonSerializer.Serialize(Many(51), JsonSerializerOptions.Web);
        await Invalid(store, cancellation.Token);
        ReasonReaderFixture.Calls(store, cancellation.Token, Key);
    }

    [Fact, Trait("CaseId", "LOCK-REASONS-12"), Trait("Classification", "N")]
    public async Task Distinct_input_labels_can_become_duplicates_after_Other_is_canonicalized()
    {
        using var cancellation = new CancellationTokenSource();
        var store = new ConfigurationReadStore();
        var rows = BuiltIns();
        rows[4] = rows[4] with { Label = "Attempt rename", Enabled = false };
        var custom = new StockLockReasonOption("Custom-Test1", "Khác", true);
        var json = JsonSerializer.Serialize(rows.Append(custom).ToArray(), JsonSerializerOptions.Web);
        store.Values[Key] = json;
        var result = await new InventoryReasonSettings(store).LockReasonsAsync(cancellation.Token);
        Assert.Equal(new[] { rows[0], rows[1], rows[2], rows[3], new StockLockReasonOption("Other", "Khác", true), custom }, result);
        Assert.Equal(2, result.Count(option => option.Label == "Khác"));
        Assert.Equal(json, store.Values[Key]);
        ReasonReaderFixture.Calls(store, cancellation.Token, Key);
    }

    private static StockLockReasonOption[] BuiltIns() =>
    [
        new("Expired", "Hết hạn sử dụng", true), new("Damaged", "Hàng bị hư hỏng", true),
        new("QualityHold", "Chờ kiểm tra chất lượng", true), new("Recall", "Thu hồi hàng", true), new("Other", "Khác", true)
    ];

    private static StockLockReasonOption[] Many(int count) => BuiltIns().Concat(Enumerable.Range(0, count - 5)
        .Select(i => new StockLockReasonOption($"Custom-{i:D4}", $"Custom label {i:D4}", true))).ToArray();

    private static async Task Invalid(ConfigurationReadStore store, CancellationToken ct)
    {
        var before = store.Values[Key];
        var error = await Assert.ThrowsAsync<WarehouseConfigurationOperationException>(() =>
            new InventoryReasonSettings(store).LockReasonsAsync(ct));
        Assert.Equal("validation_error", error.Code);
        Assert.Equal("Giữ đủ các lý do mặc định, tối đa 50 lý do, mã lý do mới dạng Custom-xxxx và tên khác nhau (1–100 ký tự).", error.Message);
        Assert.Equal(before, store.Values[Key]);
    }
}
