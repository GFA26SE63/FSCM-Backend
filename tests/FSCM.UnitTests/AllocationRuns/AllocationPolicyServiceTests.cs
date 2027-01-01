using System.Text.Json;
using FSCM.Application.Features.AllocationRuns;
using FSCM.Application.Features.Orders;
using FSCM.Domain.Allocation;

namespace FSCM.UnitTests.AllocationRuns;

// Retires the legacy ETA/transit/maps/provider workflow tests and their system clock.
// Route fallback/coordinate refresh cases require a replaceable ETA command boundary
// or integration coverage. CandidatesAsync/EstimateDispatchAsync/CacheRoutes remain
// in scope; they are not declared complete or excluded to satisfy a numeric quota.
[Trait("ProductionMethod", "AllocationPolicyService.WeightsAsync(CancellationToken ct)")]
public sealed class AllocationPolicyWeightsTests
{
    [Fact, Trait("CaseId", "POLICY-WEIGHTS-01"), Trait("Classification", "N")]
    public async Task Missing_configuration_uses_the_published_defaults()
    {
        using var f = new WeightsFixture();
        Assert.Equal(new AllocationWeights(0.5m, 0.3m, 0.2m, 20000m), await f.Subject.WeightsAsync(f.Token));
        f.ReadBoth();
    }

    [Fact, Trait("CaseId", "POLICY-WEIGHTS-02"), Trait("Classification", "N")]
    public async Task Both_overrides_are_combined_without_changing_the_published_JSON()
    {
        using var f = new WeightsFixture();
        const string weights = "{\"expiry\":0.6,\"distance\":0.1,\"coverage\":0.3}";
        f.Store.Values["allocation.weights"] = weights; f.Store.Values["allocation.service_radius_meters"] = "5000";
        Assert.Equal(new AllocationWeights(0.6m, 0.1m, 0.3m, 5000m), await f.Subject.WeightsAsync(f.Token));
        Assert.Equal(weights, f.Store.Values["allocation.weights"]); f.ReadBoth();
    }

    [Fact, Trait("CaseId", "POLICY-WEIGHTS-03"), Trait("Classification", "N")]
    public async Task Weight_only_configuration_preserves_the_default_radius()
    {
        using var f = new WeightsFixture(); f.Store.Values["allocation.weights"] = "{\"expiry\":0.6,\"distance\":0.1,\"coverage\":0.3}";
        Assert.Equal(new AllocationWeights(0.6m, 0.1m, 0.3m, 20000m), await f.Subject.WeightsAsync(f.Token)); f.ReadBoth();
    }

    [Fact, Trait("CaseId", "POLICY-WEIGHTS-04"), Trait("Classification", "N")]
    public async Task Radius_only_configuration_preserves_the_default_score_weights()
    {
        using var f = new WeightsFixture(); f.Store.Values["allocation.service_radius_meters"] = "5000";
        Assert.Equal(new AllocationWeights(0.5m, 0.3m, 0.2m, 5000m), await f.Subject.WeightsAsync(f.Token)); f.ReadBoth();
    }

    [Fact, Trait("CaseId", "POLICY-WEIGHTS-05"), Trait("Classification", "A")]
    public async Task Missing_expiry_weight_in_a_saved_object_is_not_replaced_with_defaults()
    {
        using var f = new WeightsFixture(); f.Store.Values["allocation.weights"] = "{\"distance\":0.3,\"coverage\":0.2}";
        await Assert.ThrowsAsync<KeyNotFoundException>(() => f.Subject.WeightsAsync(f.Token));
        Assert.Equal(("allocation.weights", f.Token), Assert.Single(f.Store.Calls));
    }

    [Fact, Trait("CaseId", "POLICY-WEIGHTS-06"), Trait("Classification", "A")]
    public async Task A_published_sum_other_than_one_cannot_be_used()
    {
        using var f = new WeightsFixture(); f.Store.Values["allocation.weights"] = "{\"expiry\":0.6,\"distance\":0.3,\"coverage\":0.2}";
        var error = await Assert.ThrowsAsync<ArgumentException>(() => f.Subject.WeightsAsync(f.Token));
        Assert.Equal("weights", error.ParamName); Assert.StartsWith("Allocation weights must sum to one.", error.Message); f.ReadBoth();
    }

    [Fact, Trait("CaseId", "POLICY-WEIGHTS-07"), Trait("Classification", "A")]
    public async Task A_negative_component_is_invalid_even_if_the_sum_is_one()
    {
        using var f = new WeightsFixture(); f.Store.Values["allocation.weights"] = "{\"expiry\":-0.1,\"distance\":0.6,\"coverage\":0.5}";
        var error = await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => f.Subject.WeightsAsync(f.Token));
        Assert.Equal("weights", error.ParamName); Assert.StartsWith("Allocation weights cannot be negative.", error.Message); f.ReadBoth();
    }

    [Fact, Trait("CaseId", "POLICY-WEIGHTS-08"), Trait("Classification", "B")]
    public async Task Zero_radius_is_rejected_before_returning_an_allocation_policy()
    {
        using var f = new WeightsFixture(); f.Store.Values["allocation.service_radius_meters"] = "0";
        var error = await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => f.Subject.WeightsAsync(f.Token));
        Assert.Equal("weights", error.ParamName); Assert.StartsWith("Maximum distance must be greater than zero.", error.Message); f.ReadBoth();
    }

    [Fact, Trait("CaseId", "POLICY-WEIGHTS-09"), Trait("Classification", "B")]
    public async Task One_score_component_can_own_all_weight_with_others_zero()
    {
        using var f = new WeightsFixture(); f.Store.Values["allocation.weights"] = "{\"expiry\":1,\"distance\":0,\"coverage\":0}";
        Assert.Equal(new AllocationWeights(1m, 0m, 0m, 20000m), await f.Subject.WeightsAsync(f.Token)); f.ReadBoth();
    }

    [Fact, Trait("CaseId", "POLICY-WEIGHTS-10"), Trait("Classification", "B")]
    public async Task The_minimum_positive_integer_radius_is_accepted()
    {
        // WarehouseConfigurationService publishes this setting as a positive Int32,
        // so fractional decimal radii are not valid normal/boundary input here.
        using var f = new WeightsFixture(); f.Store.Values["allocation.service_radius_meters"] = "1";
        Assert.Equal(new AllocationWeights(0.5m, 0.3m, 0.2m, 1m), await f.Subject.WeightsAsync(f.Token)); f.ReadBoth();
    }
}

[Trait("ProductionMethod", "AllocationPolicyService.CandidatesAsync(Guid retailerId, IReadOnlyCollection<RealTimeInventoryCandidate> positions, DateTimeOffset at, CancellationToken ct)")]
public sealed class AllocationPolicyCandidateIsolationTests
{
    [Fact, Trait("CaseId", "POLICY-CANDIDATES-01"), Trait("Classification", "B")]
    public async Task No_positions_produces_no_candidates_without_any_route_or_configuration_read()
    {
        using var f = new WeightsFixture();
        var result = await f.Subject.CandidatesAsync(Guid.NewGuid(), [],
            new(2027, 1, 10, 3, 0, 0, TimeSpan.Zero), f.Token);
        Assert.Empty(result); Assert.Empty(f.Store.Calls);
    }
}

internal sealed class WeightsFixture : IDisposable
{
    internal AllocationPolicyReadStore Store { get; } = new();
    private readonly CancellationTokenSource cancellation = new();
    internal CancellationToken Token => cancellation.Token;
    // These paths never invoke ETA. Supplying no concrete service here makes an
    // accidental route call fail instead of silently executing a second service.
    internal AllocationPolicyService Subject => new(Store, null!);
    internal void ReadBoth() => Assert.Equal(new[] { ("allocation.weights", Token),
        ("allocation.service_radius_meters", Token) }, Store.Calls);
    public void Dispose() => cancellation.Dispose();
}
internal sealed partial class AllocationPolicyReadStore : IOrderStore
{
    internal Dictionary<string, string> Values { get; } = [];
    internal List<(string, CancellationToken)> Calls { get; } = [];
    public Task<string?> FindConfigurationAsync(string key, CancellationToken cancellationToken)
    { Calls.Add((key, cancellationToken)); return Task.FromResult(Values.GetValueOrDefault(key)); }
}
