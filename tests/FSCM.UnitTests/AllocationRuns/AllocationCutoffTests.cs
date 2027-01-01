using FSCM.Application.Features.AllocationRuns;

namespace FSCM.UnitTests.AllocationRuns;

[Trait("ProductionMethod", "PurchaseOrderCutoffs.For(DateTimeOffset submittedAt, IReadOnlyList<string>? slots = null)")]
public sealed class AllocationCutoffTests
{
    [Theory, Trait("Classification", "B")]
    [InlineData("CUT-FOR-01", "2026-12-31T08:29:59+07:00", "2026-12-31T01:30:00Z")]
    [InlineData("CUT-FOR-02", "2026-12-31T08:30:00+07:00", "2026-12-31T01:30:00Z")]
    [InlineData("CUT-FOR-03", "2026-12-31T08:30:01+07:00", "2026-12-31T05:15:00Z")]
    public void The_first_slot_is_inclusive_and_one_second_later_uses_the_next_slot(string caseId, string submitted, string expected) =>
        AssertPublishedCutoff(caseId, submitted, expected);

    [Theory, Trait("Classification", "N")]
    [InlineData("CUT-FOR-04", "2026-12-31T12:15:01+07:00", "2026-12-31T11:45:00Z")]
    [InlineData("CUT-FOR-06", "2026-12-31T17:00:00Z", "2027-01-01T01:30:00Z")]
    public void Later_slots_and_UTC_submissions_use_the_Vietnam_business_day(string caseId, string submitted, string expected) =>
        AssertPublishedCutoff(caseId, submitted, expected);

    [Theory, Trait("Classification", "B")]
    [InlineData("CUT-FOR-05", "2026-12-31T18:45:01+07:00", "2027-01-01T01:30:00Z")]
    [InlineData("CUT-FOR-10", "2028-02-28T18:45:01+07:00", "2028-02-29T01:30:00Z")]
    public void Passing_the_last_slot_rolls_across_year_and_leap_day_boundaries(string caseId, string submitted, string expected) =>
        AssertPublishedCutoff(caseId, submitted, expected);

    [Fact, Trait("CaseId", "CUT-FOR-07"), Trait("Classification", "N")]
    public void Omitted_slots_use_the_published_defaults()
    {
        var actual = PurchaseOrderCutoffs.For(DateTimeOffset.Parse("2026-12-31T10:00:00+07:00"));
        Assert.Equal(DateTimeOffset.Parse("2026-12-31T06:00:00Z"), actual);
        Assert.Equal(TimeSpan.Zero, actual.Offset);
    }

    [Fact, Trait("CaseId", "CUT-FOR-08"), Trait("Classification", "A")]
    public void An_unparseable_slot_propagates_the_format_error() =>
        Assert.Throws<FormatException>(() => PurchaseOrderCutoffs.For(DateTimeOffset.Parse("2026-12-31T00:00:00Z"), ["bad-time"]));

    [Fact, Trait("CaseId", "CUT-FOR-09"), Trait("Classification", "A")]
    public void An_empty_published_slot_array_cannot_choose_the_next_day()
    {
        IReadOnlyList<string> empty = new List<string>();
        Assert.Throws<ArgumentOutOfRangeException>(() => PurchaseOrderCutoffs.For(DateTimeOffset.Parse("2026-12-31T00:00:00Z"), empty));
    }

    private static void AssertPublishedCutoff(string caseId, string submitted, string expected)
    {
        Assert.StartsWith("CUT-FOR-", caseId);
        string[] slots = ["08:30", "12:15", "18:45"];
        var actual = PurchaseOrderCutoffs.For(DateTimeOffset.Parse(submitted), slots);
        Assert.Equal(DateTimeOffset.Parse(expected), actual);
        Assert.Equal(TimeSpan.Zero, actual.Offset);
        Assert.Equal(["08:30", "12:15", "18:45"], slots);
    }
}
