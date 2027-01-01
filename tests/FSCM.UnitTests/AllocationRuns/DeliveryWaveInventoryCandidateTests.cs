using FSCM.Application.Features.AllocationRuns;
using FSCM.Domain.Entities;

namespace FSCM.UnitTests.AllocationRuns;

[Trait("ProductionMethod", "RealTimeInventoryCandidate.get_IssuableQuantity()")]
public sealed class DeliveryWaveInventoryCandidateTests
{
    [Theory, Trait("Classification", "N")]
    [InlineData("WAVE-ISSUABLE-01", 80, 10, 40, null, 30)]
    [InlineData("WAVE-ISSUABLE-02", 80, 10, 20, 15, 15)]
    [InlineData("WAVE-ISSUABLE-03", 80, 10, 0, null, 70)]
    public void Planning_holds_and_own_wave_limits_restrict_the_pool_without_changing_stock(
        string id, int available, int locked, int held, int? limit, int expected) =>
        Check(id, available, locked, held, limit, expected);

    [Theory, Trait("Classification", "A")]
    [InlineData("WAVE-ISSUABLE-04", 80, 10, 90, 40, 0)]
    [InlineData("WAVE-ISSUABLE-05", 80, 90, 0, null, 0)]
    [InlineData("WAVE-ISSUABLE-11", 80, 0, 90, null, 0)]
    public void Overlapping_planning_or_inventory_holds_do_not_offer_negative_stock(
        string id, int available, int locked, int held, int? limit, int expected) =>
        Check(id, available, locked, held, limit, expected);

    // WAVE-ISSUABLE-06 only asserted an incidental null dereference. -11 instead checks
    // an oversubscribed planning hold independently of inventory locks and the wave cap.

    [Theory, Trait("Classification", "B")]
    [InlineData("WAVE-ISSUABLE-07", 80, 10, 20, 0, 0)]
    [InlineData("WAVE-ISSUABLE-08", 80, 10, 70, 20, 0)]
    [InlineData("WAVE-ISSUABLE-09", 0, 0, 0, null, 0)]
    [InlineData("WAVE-ISSUABLE-10", 1, 0, 0, 1, 1)]
    public void Zero_caps_exact_depletion_and_a_one_unit_limit_are_respected(
        string id, int available, int locked, int held, int? limit, int expected) =>
        Check(id, available, locked, held, limit, expected);

    private static void Check(string id, int available, int locked, int held, int? limit, int expected)
    {
        Assert.StartsWith("WAVE-ISSUABLE-", id);
        var balance = new InventoryBalance { PhysicalQuantity = 100, AvailableQuantity = available, ReservedQuantity = 100 - available };
        var candidate = new RealTimeInventoryCandidate(new Batch { ExpirationDate = new(2027, 1, 1) },
            balance, new Warehouse(), new Product(), null, null, locked, held, limit);

        Assert.Equal(expected, candidate.IssuableQuantity);
        Assert.Equal(available, balance.AvailableQuantity);
        Assert.Equal(100 - available, balance.ReservedQuantity);
        Assert.Equal(100m, balance.PhysicalQuantity);
        Assert.Equal(locked, candidate.ActiveLockedQuantity);
        Assert.Equal(held, candidate.PlanningHeldQuantity);
    }
}

[Trait("ProductionMethod", "RealTimeInventoryCandidate.IssuableQuantityAt(DateTimeOffset at)")]
public sealed class InventoryCandidateExpirationTests
{
    // HSD includes 2027-01-01 in Vietnam: the exclusive end is 2027-01-01 17:00 UTC.
    private static readonly DateTimeOffset ExclusiveEnd = new(2027, 1, 1, 17, 0, 0, TimeSpan.Zero);
    private static RealTimeInventoryCandidate Candidate(decimal? limit = null) =>
        new(new Batch { ExpirationDate = new(2027, 1, 1) },
            new InventoryBalance { PhysicalQuantity = 100, AvailableQuantity = 80, ReservedQuantity = 20 },
            new Warehouse(), new Product(), null, null, 10, 40, limit);

    [Fact, Trait("CaseId", "WAVE-EXPIRY-01"), Trait("Classification", "N")]
    public void Stock_remains_issuable_during_its_local_expiry_day() =>
        Check(Candidate(), new(2027, 1, 1, 12, 0, 0, TimeSpan.FromHours(7)), 30m);

    [Fact, Trait("CaseId", "WAVE-EXPIRY-02"), Trait("Classification", "N")]
    public void An_instant_recorded_with_another_offset_uses_the_same_expiry_rule() =>
        Check(Candidate(), new(2027, 1, 1, 9, 0, 0, TimeSpan.FromHours(-4)), 30m);

    [Fact, Trait("CaseId", "WAVE-EXPIRY-03"), Trait("Classification", "N")]
    public void Unexpired_stock_still_respects_the_wave_quantity_limit() =>
        Check(Candidate(15), ExclusiveEnd.AddHours(-1), 15m);

    [Fact, Trait("CaseId", "WAVE-EXPIRY-04"), Trait("Classification", "A")]
    public void Expired_stock_is_not_offered_even_when_its_balance_is_positive() =>
        Check(Candidate(), new(2027, 1, 2, 0, 0, 0, TimeSpan.Zero), 0m);

    [Fact, Trait("CaseId", "WAVE-EXPIRY-11"), Trait("Classification", "A")]
    public void Unexpired_stock_is_still_unavailable_when_planning_holds_consume_the_pool()
    {
        // Replaces WAVE-EXPIRY-05's null-Batch crash with a real allocation blocker.
        var subject = Candidate() with { PlanningHeldQuantity = 90m };
        Check(subject, ExclusiveEnd.AddHours(-1), 0m);
    }

    [Fact, Trait("CaseId", "WAVE-EXPIRY-06"), Trait("Classification", "B")]
    public void One_tick_before_the_exclusive_end_is_still_issuable() =>
        Check(Candidate(), ExclusiveEnd.AddTicks(-1), 30m);

    [Fact, Trait("CaseId", "WAVE-EXPIRY-07"), Trait("Classification", "B")]
    public void Exactly_at_the_exclusive_end_is_expired() => Check(Candidate(), ExclusiveEnd, 0m);

    [Fact, Trait("CaseId", "WAVE-EXPIRY-08"), Trait("Classification", "B")]
    public void One_tick_after_the_exclusive_end_is_expired() => Check(Candidate(), ExclusiveEnd.AddTicks(1), 0m);

    [Fact, Trait("CaseId", "WAVE-EXPIRY-09"), Trait("Classification", "B")]
    public void The_maximum_DateOnly_cannot_form_a_next_day_exclusive_end()
    {
        var subject = Candidate() with { Batch = new Batch { ExpirationDate = DateOnly.MaxValue } };
        Assert.Throws<ArgumentOutOfRangeException>(() => subject.IssuableQuantityAt(ExclusiveEnd));
    }

    [Fact, Trait("CaseId", "WAVE-EXPIRY-10"), Trait("Classification", "B")]
    public void The_minimum_expiry_day_has_a_representable_next_day_boundary() =>
        Check(Candidate() with { Batch = new Batch { ExpirationDate = DateOnly.MinValue } }, DateTimeOffset.MinValue, 30m);

    private static void Check(RealTimeInventoryCandidate candidate, DateTimeOffset at, decimal expected)
    {
        var before = (candidate.Balance.PhysicalQuantity, candidate.Balance.AvailableQuantity, candidate.Balance.ReservedQuantity);
        Assert.Equal(expected, candidate.IssuableQuantityAt(at));
        Assert.Equal(before, (candidate.Balance.PhysicalQuantity, candidate.Balance.AvailableQuantity, candidate.Balance.ReservedQuantity));
    }
}
