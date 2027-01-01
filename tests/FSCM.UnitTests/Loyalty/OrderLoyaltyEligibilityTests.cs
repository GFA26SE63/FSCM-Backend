using System.Collections;
using System.Text.Json;
using FSCM.Application.Features.Loyalty;
using FSCM.Domain.Entities;

namespace FSCM.UnitTests.Loyalty;

// Replaces the old three multi-scenario facts, including their duplicated accrual tail.
// Selection rules belong to LoyaltyProgramSelection; BestForAmount here only adapts
// captured fields to that policy and has no separate business rule/quota.
internal static class EligibilityFixture
{
    internal static readonly Guid Retailer = Guid.Parse("11000000-0000-0000-0000-000000000001");
    internal static readonly Guid First = Guid.Parse("22000000-0000-0000-0000-000000000001");
    internal static readonly Guid Second = Guid.Parse("22000000-0000-0000-0000-000000000002");
    internal static readonly DateTimeOffset Received = new(2027, 1, 10, 10, 0, 0, TimeSpan.FromHours(7));
    internal static LoyaltyProgram Program(Guid id, string code, decimal rate) => new()
        { Id = id, Code = code, SpendAmountPerPoint = rate, Name = "Current configuration" };
    internal static OrderLoyaltyEligibility Snapshot() => new(1, Retailer, Received,
        [new(First, "LP-001", 100.25m), new(Second, "LP-002", 50m)]);
    internal static string Audit(OrderLoyaltyEligibility value) => JsonSerializer.Serialize(
        new { LoyaltyEligibility = value }, new JsonSerializerOptions(JsonSerializerDefaults.Web));
    internal static void Invalid(string json, Guid? retailer = null)
    {
        var error = Assert.Throws<LoyaltyOperationException>(() =>
            OrderLoyaltyEligibility.Read(json, retailer ?? Retailer, Received));
        Assert.Equal("conflict", error.Code);
        Assert.Equal("Snapshot quyền tích điểm của đơn không hợp lệ; cần đối soát trước khi cộng điểm.", error.Message);
    }
}

[Trait("ProductionMethod", "OrderLoyaltyEligibility.Capture(Guid retailerId, DateTimeOffset at, IEnumerable<LoyaltyProgram> programs)")]
[Trait("ReviewStatus", "Partial: eight distinct scenarios; no additional independent rule or real boundary identified")]
public sealed class LoyaltyEligibilityCaptureTests
{
    [Fact, Trait("CaseId", "ELIG-CAPTURE-01"), Trait("Classification", "N")]
    public void Capture_freezes_version_owner_time_and_exact_conversion_fields()
    {
        var input = EligibilityFixture.Program(EligibilityFixture.First, "LP-001", 100.25m);
        var result = Capture([input]);
        Assert.Equal(1, result.Version);
        Assert.Equal(EligibilityFixture.Retailer, result.RetailerId);
        Assert.Equal(EligibilityFixture.Received, result.CapturedAt);
        Assert.Equal(new CapturedLoyaltyProgram(EligibilityFixture.First, "LP-001", 100.25m), Assert.Single(result.Programs));
    }

    [Fact, Trait("CaseId", "ELIG-CAPTURE-02"), Trait("Classification", "N")]
    public void Codes_use_ordinal_order_without_reordering_the_callers_collection()
    {
        var lower = EligibilityFixture.Program(EligibilityFixture.Second, "a", 50m);
        var upper = EligibilityFixture.Program(EligibilityFixture.First, "Z", 100m);
        var input = new[] { lower, upper };
        var result = Capture(input);
        Assert.Equal(new[] { "Z", "a" }, result.Programs.Select(p => p.Code));
        Assert.Same(lower, input[0]);
        Assert.Same(upper, input[1]);
    }

    [Fact, Trait("CaseId", "ELIG-CAPTURE-03"), Trait("Classification", "N")]
    public void Subsequent_program_edits_do_not_change_captured_identity_code_or_rate()
    {
        var input = EligibilityFixture.Program(EligibilityFixture.First, "LP-001", 100m);
        var result = Capture([input]);
        input.Id = EligibilityFixture.Second;
        input.Code = "REPLACED";
        input.SpendAmountPerPoint = 1m;
        Assert.Equal(new CapturedLoyaltyProgram(EligibilityFixture.First, "LP-001", 100m), Assert.Single(result.Programs));
    }

    [Fact, Trait("CaseId", "ELIG-CAPTURE-04"), Trait("Classification", "N")]
    public void Clearing_the_source_collection_does_not_remove_frozen_programs()
    {
        var input = new List<LoyaltyProgram> { EligibilityFixture.Program(EligibilityFixture.First, "LP-001", 100m) };
        var result = Capture(input);
        input.Clear();
        Assert.Equal(new CapturedLoyaltyProgram(EligibilityFixture.First, "LP-001", 100m), Assert.Single(result.Programs));
    }

    [Fact, Trait("CaseId", "ELIG-CAPTURE-05"), Trait("Classification", "A")]
    public void An_absent_source_sequence_is_rejected_before_a_snapshot_can_be_returned()
    {
        var error = Assert.Throws<ArgumentNullException>(() => Capture(null!));
        Assert.Equal("source", error.ParamName);
    }

    [Fact, Trait("CaseId", "ELIG-CAPTURE-06"), Trait("Classification", "A")]
    public void A_source_enumeration_failure_is_propagated_instead_of_returning_partial_eligibility()
    {
        var failure = new InvalidOperationException("eligibility source unavailable");
        IEnumerable<LoyaltyProgram> Source()
        {
            yield return EligibilityFixture.Program(EligibilityFixture.First, "LP-001", 100m);
            throw failure;
        }
        var error = Assert.Throws<InvalidOperationException>(() => Capture(Source()));
        Assert.Same(failure, error);
    }

    [Fact, Trait("CaseId", "ELIG-CAPTURE-07"), Trait("Classification", "B")]
    public void No_eligible_programs_still_produces_an_explicit_versioned_snapshot()
    {
        var result = Capture([]);
        Assert.Equal(1, result.Version);
        Assert.Equal(EligibilityFixture.Retailer, result.RetailerId);
        Assert.Equal(EligibilityFixture.Received, result.CapturedAt);
        Assert.Empty(result.Programs);
    }

    [Fact, Trait("CaseId", "ELIG-CAPTURE-08"), Trait("Classification", "N")]
    public void A_single_use_source_is_materialized_once_and_result_reads_do_not_requery_it()
    {
        var source = new SingleUsePrograms();
        var result = Capture(source);
        Assert.Equal(EligibilityFixture.First, Assert.Single(result.Programs).Id);
        Assert.Equal("LP-001", Assert.Single(result.Programs).Code);
        Assert.Equal(1, source.Enumerations);
    }

    private static OrderLoyaltyEligibility Capture(IEnumerable<LoyaltyProgram> programs) =>
        OrderLoyaltyEligibility.Capture(EligibilityFixture.Retailer, EligibilityFixture.Received, programs);

    private sealed class SingleUsePrograms : IEnumerable<LoyaltyProgram>
    {
        public int Enumerations { get; private set; }
        public IEnumerator<LoyaltyProgram> GetEnumerator()
        {
            if (++Enumerations != 1) throw new InvalidOperationException("Source enumerated twice.");
            return ((IEnumerable<LoyaltyProgram>)[EligibilityFixture.Program(EligibilityFixture.First, "LP-001", 100m)]).GetEnumerator();
        }
        IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
    }
}

[Trait("ProductionMethod", "OrderLoyaltyEligibility.Read(string? orderAuditJson, Guid retailerId, DateTimeOffset receivedAt)")]
public sealed class LoyaltyEligibilityReadTests
{
    [Fact, Trait("CaseId", "ELIG-READ-01"), Trait("Classification", "N")]
    public void A_valid_audit_restores_the_exact_frozen_fields_and_program_order()
    {
        var result = Read(EligibilityFixture.Audit(EligibilityFixture.Snapshot()))!;
        Assert.Equal(1, result.Version);
        Assert.Equal(EligibilityFixture.Retailer, result.RetailerId);
        Assert.Equal(EligibilityFixture.Received, result.CapturedAt);
        Assert.Equal(new[] { new CapturedLoyaltyProgram(EligibilityFixture.First, "LP-001", 100.25m),
            new CapturedLoyaltyProgram(EligibilityFixture.Second, "LP-002", 50m) }, result.Programs);
    }

    [Fact, Trait("CaseId", "ELIG-READ-02"), Trait("Classification", "N")]
    public void A_captured_empty_program_set_remains_an_explicit_snapshot()
    {
        var result = Read(EligibilityFixture.Audit(EligibilityFixture.Snapshot() with { Programs = [] }))!;
        Assert.Equal(1, result.Version);
        Assert.Equal(EligibilityFixture.Retailer, result.RetailerId);
        Assert.Empty(result.Programs);
    }

    [Fact, Trait("CaseId", "ELIG-READ-03"), Trait("Classification", "A")]
    public void Explicit_null_snapshot_does_not_fall_back_to_legacy_rules() =>
        EligibilityFixture.Invalid("{\"loyaltyEligibility\":null}");

    [Fact, Trait("CaseId", "ELIG-READ-04"), Trait("Classification", "A")]
    public void An_unsupported_snapshot_version_requires_reconciliation() =>
        EligibilityFixture.Invalid(EligibilityFixture.Audit(EligibilityFixture.Snapshot() with { Version = 2 }));

    [Fact, Trait("CaseId", "ELIG-READ-05"), Trait("Classification", "A")]
    public void A_snapshot_cannot_be_used_for_a_different_retailer() =>
        EligibilityFixture.Invalid(EligibilityFixture.Audit(EligibilityFixture.Snapshot()), EligibilityFixture.Second);

    [Fact, Trait("CaseId", "ELIG-READ-06"), Trait("Classification", "A")]
    public void A_zero_conversion_rate_is_an_invalid_snapshot_not_a_zero_point_program() =>
        EligibilityFixture.Invalid(EligibilityFixture.Audit(EligibilityFixture.Snapshot() with
            { Programs = [new(EligibilityFixture.First, "LP-001", 0m)] }));

    [Fact, Trait("CaseId", "ELIG-READ-07"), Trait("Classification", "A")]
    public void Malformed_json_requires_reconciliation_instead_of_falling_back() =>
        EligibilityFixture.Invalid("{\"loyaltyEligibility\":");

    [Fact, Trait("CaseId", "ELIG-READ-08"), Trait("Classification", "B")]
    public void An_absent_audit_is_a_legacy_order() => Assert.Null(Read(null));

    [Fact, Trait("CaseId", "ELIG-READ-09"), Trait("Classification", "B")]
    public void An_audit_without_the_eligibility_property_is_a_legacy_order() => Assert.Null(Read("{}"));

    [Fact, Trait("CaseId", "ELIG-READ-10"), Trait("Classification", "B")]
    public void Exactly_one_millisecond_of_timestamp_precision_loss_is_accepted()
    {
        var timestamp = EligibilityFixture.Received.AddMilliseconds(1);
        var result = Read(EligibilityFixture.Audit(EligibilityFixture.Snapshot() with { CapturedAt = timestamp }))!;
        Assert.Equal(timestamp, result.CapturedAt);
        Assert.Equal(EligibilityFixture.First, result.Programs.First().Id);
        Assert.Equal(2, result.Programs.Count);
    }

    private static OrderLoyaltyEligibility? Read(string? json) =>
        OrderLoyaltyEligibility.Read(json, EligibilityFixture.Retailer, EligibilityFixture.Received);
}
