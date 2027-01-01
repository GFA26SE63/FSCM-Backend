using FSCM.Domain.Allocation;

namespace FSCM.UnitTests.Allocation;

[Trait("ProductionMethod", "AllocationEngine.ctor(AllocationWeights? weights = null)")]
public sealed class AllocationEngineConstructionTests
{
    [Fact, Trait("CaseId", "ALLOCATION-CTOR-01"), Trait("Classification", "N")]
    public void Omitted_weights_use_the_documented_defaults() => Observe(new AllocationEngine(), new(0.5m, 0.3m, 0.2m, 20_000m));

    [Fact, Trait("CaseId", "ALLOCATION-CTOR-02"), Trait("Classification", "N")]
    public void Custom_balanced_weights_are_retained()
    {
        var weights = new AllocationWeights(0.6m, 0.1m, 0.3m);
        Observe(new AllocationEngine(weights), weights);
    }

    [Fact, Trait("CaseId", "ALLOCATION-CTOR-03"), Trait("Classification", "N")]
    public void A_custom_service_radius_is_retained_independently_of_score_weights()
    {
        var weights = new AllocationWeights(MaximumDistanceMeters: 5000m);
        Observe(new AllocationEngine(weights), weights);
    }

    [Theory, Trait("Classification", "A")]
    [InlineData("ALLOCATION-CTOR-04", 0)]
    [InlineData("ALLOCATION-CTOR-05", 1)]
    [InlineData("ALLOCATION-CTOR-06", 2)]
    public void Each_negative_score_component_is_rejected_even_when_the_sum_is_one(string id, int component)
    {
        Assert.StartsWith("ALLOCATION-CTOR-", id);
        var weights = component switch
        {
            0 => new AllocationWeights(-0.1m, 0.6m, 0.5m),
            1 => new AllocationWeights(0.6m, -0.1m, 0.5m),
            _ => new AllocationWeights(0.6m, 0.5m, -0.1m)
        };
        var error = Assert.Throws<ArgumentOutOfRangeException>(() => new AllocationEngine(weights));
        Assert.Equal("weights", error.ParamName);
        Assert.StartsWith("Allocation weights cannot be negative.", error.Message);
    }

    [Fact, Trait("CaseId", "ALLOCATION-CTOR-07"), Trait("Classification", "A")]
    public void Positive_weights_that_do_not_sum_to_one_are_rejected()
    {
        var error = Assert.Throws<ArgumentException>(() => new AllocationEngine(new(0.5m, 0.3m, 0.3m)));
        Assert.Equal("weights", error.ParamName);
        Assert.StartsWith("Allocation weights must sum to one.", error.Message);
    }

    [Fact, Trait("CaseId", "ALLOCATION-CTOR-08"), Trait("Classification", "B")]
    public void A_zero_service_radius_is_rejected()
    {
        var error = Assert.Throws<ArgumentOutOfRangeException>(() => new AllocationEngine(new(MaximumDistanceMeters: 0m)));
        Assert.Equal("weights", error.ParamName);
        Assert.StartsWith("Maximum distance must be greater than zero.", error.Message);
    }

    [Fact, Trait("CaseId", "ALLOCATION-CTOR-09"), Trait("Classification", "B")]
    public void The_smallest_positive_decimal_service_radius_is_accepted()
    {
        var weights = new AllocationWeights(MaximumDistanceMeters: 0.0000000000000000000000000001m);
        Observe(new AllocationEngine(weights), weights);
    }

    [Fact, Trait("CaseId", "ALLOCATION-CTOR-10"), Trait("Classification", "B")]
    public void One_score_component_can_take_the_entire_weight_and_others_can_be_zero()
    {
        var weights = new AllocationWeights(1m, 0m, 0m);
        Observe(new AllocationEngine(weights), weights);
    }

    private static void Observe(AllocationEngine engine, AllocationWeights expected)
    {
        // Public result observes constructor state; no reflection into the private weights field.
        var result = engine.Allocate(new("SKU", 1m, 100, 0.5m, null), []);
        Assert.Equal(expected, result.Weights);
        Assert.Equal("SKU", result.Sku);
        Assert.False(result.IsFullyAllocated);
        Assert.Empty(result.Allocations);
        Assert.Equal(1m, result.ShortageQuantity);
    }
}
