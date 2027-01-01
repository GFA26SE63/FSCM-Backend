using System.Text.Json;
using FSCM.Application.Features.AllocationRuns;
using FSCM.Application.Features.WarehouseConfiguration;
using FSCM.UnitTests.WarehouseConfiguration;
namespace FSCM.UnitTests.AllocationRuns;

[Trait("ProductionMethod", "PurchaseOrderCutoffs.ReadAsync(IWarehouseConfigurationStore configurations, CancellationToken ct)")]
public sealed class PurchaseOrderCutoffReaderTests
{
    private const string Key = "allocation.cutoff_times";
    private static void Calls(ConfigurationReadStore store, CancellationToken token, int count = 1)
    { Assert.Equal(count, store.Calls.Count); Assert.All(store.Calls, c => { Assert.Equal(Key, c.Key); Assert.Equal(token, c.Token); }); }
    private static async Task Invalid(string raw)
    {
        using var token = new CancellationTokenSource(); var store = new ConfigurationReadStore(); store.Values[Key] = raw;
        var error = await Assert.ThrowsAsync<WarehouseConfigurationOperationException>(() => PurchaseOrderCutoffs.ReadAsync(store, token.Token)); Assert.Equal("validation_error", error.Code); Assert.Equal("Cần từ 1 đến 24 giờ chốt HH:mm, không trùng nhau và tăng dần theo giờ Việt Nam.", error.Message); Calls(store, token.Token);
    }
    [Fact, Trait("CaseId", "PO-CUTOFF-READ-01"), Trait("Classification", "N")]
    public async Task Missing_configuration_uses_the_three_current_literal_slots()
    { using var token = new CancellationTokenSource(); var store = new ConfigurationReadStore(); Assert.Equal(new[] { "09:00", "13:00", "17:00" }, await PurchaseOrderCutoffs.ReadAsync(store, token.Token)); Calls(store, token.Token); }
    [Fact, Trait("CaseId", "PO-CUTOFF-READ-02"), Trait("Classification", "N")]
    public async Task Published_custom_slots_are_returned_in_their_configured_order()
    { using var token = new CancellationTokenSource(); var store = new ConfigurationReadStore(); store.Values[Key] = "[\"08:30\",\"12:30\",\"18:00\"]"; Assert.Equal(new[] { "08:30", "12:30", "18:00" }, await PurchaseOrderCutoffs.ReadAsync(store, token.Token)); Calls(store, token.Token); }
    [Fact, Trait("CaseId", "PO-CUTOFF-READ-03"), Trait("Classification", "N")]
    public async Task Mutating_a_returned_default_array_does_not_change_subsequent_defaults()
    { using var token = new CancellationTokenSource(); var store = new ConfigurationReadStore(); var first = await PurchaseOrderCutoffs.ReadAsync(store, token.Token); first[0] = "00:00"; Assert.Equal(new[] { "09:00", "13:00", "17:00" }, await PurchaseOrderCutoffs.ReadAsync(store, token.Token)); Assert.Equal("00:00", first[0]); Calls(store, token.Token, 2); }
    [Fact, Trait("CaseId", "PO-CUTOFF-READ-04"), Trait("Classification", "A")]
    public async Task Provider_failure_is_propagated_instead_of_using_defaults()
    { using var token = new CancellationTokenSource(); var error = new IOException("cutoff configuration unavailable"); var store = new ConfigurationReadStore { Failure = error }; Assert.Same(error, await Assert.ThrowsAsync<IOException>(() => PurchaseOrderCutoffs.ReadAsync(store, token.Token))); Calls(store, token.Token); }
    [Fact, Trait("CaseId", "PO-CUTOFF-READ-05"), Trait("Classification", "A")]
    public async Task Caller_cancellation_is_propagated_without_returning_default_slots()
    { using var token = new CancellationTokenSource(); token.Cancel(); var store = new ConfigurationReadStore(); var error = await Assert.ThrowsAnyAsync<OperationCanceledException>(() => PurchaseOrderCutoffs.ReadAsync(store, token.Token)); Assert.Equal(token.Token, error.CancellationToken); Calls(store, token.Token); }
    [Fact, Trait("CaseId", "PO-CUTOFF-READ-06"), Trait("Classification", "A")]
    public Task Unsorted_saved_slots_are_rejected_instead_of_reordered() => Invalid("[\"13:00\",\"09:00\"]");
    [Fact, Trait("CaseId", "PO-CUTOFF-READ-07"), Trait("Classification", "A")]
    public Task Duplicate_saved_slot_is_rejected() => Invalid("[\"09:00\",\"09:00\"]");
    [Fact, Trait("CaseId", "PO-CUTOFF-READ-08"), Trait("Classification", "B")]
    public async Task Minimum_one_slot_is_accepted()
    { using var token = new CancellationTokenSource(); var store = new ConfigurationReadStore(); store.Values[Key] = "[\"00:00\"]"; Assert.Equal("00:00", Assert.Single(await PurchaseOrderCutoffs.ReadAsync(store, token.Token))); Calls(store, token.Token); }
    [Fact, Trait("CaseId", "PO-CUTOFF-READ-09"), Trait("Classification", "B")]
    public async Task Exactly_24_distinct_valid_slots_are_preserved()
    { using var token = new CancellationTokenSource(); var store = new ConfigurationReadStore(); var slots = Enumerable.Range(0, 24).Select(i => $"{i:00}:00").ToArray(); store.Values[Key] = JsonSerializer.Serialize(slots); Assert.Equal(slots, await PurchaseOrderCutoffs.ReadAsync(store, token.Token)); Calls(store, token.Token); }
    [Fact, Trait("CaseId", "PO-CUTOFF-READ-10"), Trait("Classification", "B")]
    public Task A_25th_valid_half_hour_slot_is_rejected()
        => Invalid(JsonSerializer.Serialize(Enumerable.Range(0, 25).Select(i => $"{i / 2:00}:{i % 2 * 30:00}")));
}

// The fixed three-time membership predicate has no abnormal input contract; retain seven useful rows.
[Trait("ProductionMethod", "PurchaseOrderCutoffs.IsCutoff(DateTimeOffset cutoff)")]
public sealed class PurchaseOrderCutoffRecognitionTests
{
    [Theory, InlineData("PO-CUTOFF-IS-01", 9), InlineData("PO-CUTOFF-IS-02", 13), InlineData("PO-CUTOFF-IS-03", 17), Trait("Classification", "N")]
    public void Each_default_Vietnam_slot_is_recognized(string caseId, int hour)
        => Assert.True(PurchaseOrderCutoffs.IsCutoff(new(2027, 1, 11, hour, 0, 0, TimeSpan.FromHours(7))));
    [Theory, InlineData("PO-CUTOFF-IS-04", 9, -1), InlineData("PO-CUTOFF-IS-05", 9, 1), InlineData("PO-CUTOFF-IS-06", 17, -1), InlineData("PO-CUTOFF-IS-07", 17, 1), Trait("Classification", "B")]
    public void Tick_before_or_after_a_default_slot_is_not_an_exact_cutoff(string caseId, int hour, int ticks)
        => Assert.False(PurchaseOrderCutoffs.IsCutoff(new DateTimeOffset(2027, 1, 11, hour, 0, 0, TimeSpan.FromHours(7)).AddTicks(ticks)));
}
