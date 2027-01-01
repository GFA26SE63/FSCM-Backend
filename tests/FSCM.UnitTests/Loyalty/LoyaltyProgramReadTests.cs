using FSCM.Application.Features.Loyalty;
using FSCM.Domain.Entities;

namespace FSCM.UnitTests.Loyalty;

[Trait("ProductionMethod", "LoyaltyService.ListAsync(bool includeInactive, CancellationToken cancellationToken)")]
public sealed class LoyaltyProgramListTests
{
    [Fact, Trait("CaseId", "PROGRAM-LIST-01"), Trait("Classification", "N")]
    public async Task Each_program_retains_its_own_audience_and_store_order()
    {
        using var f = new ProgramFixture();
        var secondId = Guid.Parse("61000000-0000-0000-0000-000000000002");
        f.Store.Programs[secondId] = new() { Id = secondId, Code = "LP-SECOND", Name = "Chương trình hai",
            SpendAmountPerPoint = 200m, MinimumRedeemPoints = 20, IsActive = true,
            StartAt = ProgramFixture.Now.AddDays(1), EndAt = ProgramFixture.Now.AddDays(90),
            CreatedByUserId = ProgramFixture.Actor, CreatedAt = ProgramFixture.Now, UpdatedAt = ProgramFixture.Now };
        f.Store.Audiences[secondId] = [ProgramFixture.OtherRetailer];
        var rows = (await f.Service.ListAsync(false, f.Token)).ToArray();
        Assert.Equal(2, rows.Length); ProgramReadAssertions.Existing(rows[0], [ProgramFixture.Retailer]);
        Assert.Equal(secondId, rows[1].Id); Assert.Equal("LP-SECOND", rows[1].Code);
        Assert.Equal("Chương trình hai", rows[1].Name); Assert.Equal(200m, rows[1].SpendAmountPerPoint);
        Assert.Equal(20, rows[1].MinimumRedeemPoints); Assert.Equal(ProgramFixture.Now.AddDays(1), rows[1].StartAt);
        Assert.Equal(ProgramFixture.Now.AddDays(90), rows[1].EndAt);
        Assert.Equal(new[] { ProgramFixture.OtherRetailer }, rows[1].RetailerIds);
        Assert.Equal(new[] { ProgramFixture.Id, secondId }, f.Store.AudienceQueries);
        f.NoWrites(); f.Tokens();
    }

    [Fact, Trait("CaseId", "PROGRAM-LIST-02"), Trait("Classification", "N")]
    public async Task An_audience_query_finishes_before_the_next_query_starts()
    {
        using var f = new ProgramFixture();
        var second = Guid.Parse("61000000-0000-0000-0000-000000000002");
        f.Store.Programs[second] = new() { Id = second, Code = "LP-SECOND", IsActive = true };
        var gate = new TaskCompletionSource<IReadOnlyCollection<Guid>>(TaskCreationOptions.RunContinuationsAsynchronously);
        f.Store.AudienceReader = id => id == ProgramFixture.Id ? gate.Task : Task.FromResult<IReadOnlyCollection<Guid>>([ProgramFixture.OtherRetailer]);
        var listing = f.Service.ListAsync(true, f.Token);
        var pendingQueries = f.Store.AudienceQueries.ToArray();
        var wasPending = !listing.IsCompleted;
        gate.SetResult([ProgramFixture.Retailer]);
        var result = (await listing).ToArray();
        Assert.True(wasPending); Assert.Equal(new[] { ProgramFixture.Id }, pendingQueries);
        Assert.Equal(new[] { ProgramFixture.Id, second }, f.Store.AudienceQueries);
        Assert.Equal(new[] { ProgramFixture.Retailer }, result[0].RetailerIds);
        Assert.Equal(new[] { ProgramFixture.OtherRetailer }, result[1].RetailerIds);
        f.NoWrites(); f.Tokens();
    }

    [Fact, Trait("CaseId", "PROGRAM-LIST-03"), Trait("Classification", "N")]
    public async Task Including_inactive_programs_is_forwarded_to_the_store()
    {
        using var f = new ProgramFixture(); f.Existing.IsActive = false;
        var result = Assert.Single(await f.Service.ListAsync(true, f.Token));
        Assert.Equal(ProgramFixture.Id, result.Id); Assert.False(result.IsActive);
        Assert.True(Assert.Single(f.Store.Lists)); Assert.Equal(ProgramFixture.Id, Assert.Single(f.Store.AudienceQueries));
        f.NoWrites(); f.Tokens();
    }

    [Fact, Trait("CaseId", "PROGRAM-LIST-04"), Trait("Classification", "N")]
    public async Task Active_only_queries_do_not_request_audiences_for_excluded_programs()
    {
        using var f = new ProgramFixture(); f.Existing.IsActive = false;
        Assert.Empty(await f.Service.ListAsync(false, f.Token));
        Assert.False(Assert.Single(f.Store.Lists)); Assert.Empty(f.Store.AudienceQueries);
        f.NoWrites(); f.Tokens();
    }

    [Fact, Trait("CaseId", "PROGRAM-LIST-05"), Trait("Classification", "A")]
    public async Task A_program_list_failure_prevents_audience_queries()
    {
        using var f = new ProgramFixture(); var failure = new InvalidOperationException("list unavailable");
        f.Store.ListFailure = failure;
        Assert.Same(failure, await Assert.ThrowsAsync<InvalidOperationException>(() => f.Service.ListAsync(true, f.Token)));
        Assert.True(Assert.Single(f.Store.Lists)); Assert.Empty(f.Store.AudienceQueries); f.NoWrites(); f.Tokens();
    }

    [Fact, Trait("CaseId", "PROGRAM-LIST-06"), Trait("Classification", "A")]
    public async Task An_audience_failure_stops_before_reading_another_program()
    {
        using var f = new ProgramFixture(); var second = Guid.NewGuid();
        f.Store.Programs[second] = new() { Id = second, Code = "LP-SECOND", IsActive = true };
        var failure = new InvalidOperationException("audience unavailable");
        f.Store.AudienceReader = _ => throw failure;
        Assert.Same(failure, await Assert.ThrowsAsync<InvalidOperationException>(() => f.Service.ListAsync(true, f.Token)));
        Assert.Equal(ProgramFixture.Id, Assert.Single(f.Store.AudienceQueries)); f.NoWrites(); f.Tokens();
    }

    [Fact, Trait("CaseId", "PROGRAM-LIST-07"), Trait("Classification", "A")]
    public async Task Cancellation_from_the_scoped_store_is_propagated()
    {
        using var f = new ProgramFixture(); f.Cancel();
        var error = await Assert.ThrowsAnyAsync<OperationCanceledException>(() => f.Service.ListAsync(false, f.Token));
        Assert.Equal(f.Token, error.CancellationToken);
        Assert.Empty(f.Store.AudienceQueries); f.NoWrites(); f.Tokens();
    }

    [Fact, Trait("CaseId", "PROGRAM-LIST-08"), Trait("Classification", "B")]
    public async Task No_programs_produces_an_empty_list_without_audience_queries()
    {
        using var f = new ProgramFixture(); f.Store.Programs.Clear();
        Assert.Empty(await f.Service.ListAsync(true, f.Token));
        Assert.True(Assert.Single(f.Store.Lists)); Assert.Empty(f.Store.AudienceQueries); f.NoWrites(); f.Tokens();
    }

    [Fact, Trait("CaseId", "PROGRAM-LIST-09"), Trait("Classification", "B")]
    public async Task A_single_program_with_no_audience_is_returned_without_fabricated_retailers()
    {
        using var f = new ProgramFixture(); f.Store.Audiences[ProgramFixture.Id] = [];
        var result = Assert.Single(await f.Service.ListAsync(true, f.Token));
        ProgramReadAssertions.Existing(result, []);
        Assert.Equal(ProgramFixture.Id, Assert.Single(f.Store.AudienceQueries)); f.NoWrites(); f.Tokens();
    }

    [Fact, Trait("CaseId", "PROGRAM-LIST-10"), Trait("Classification", "A")]
    public async Task A_later_audience_failure_discards_earlier_results_and_skips_remaining_programs()
    {
        using var f = new ProgramFixture();
        var second = Guid.Parse("61000000-0000-0000-0000-000000000002");
        var third = Guid.Parse("61000000-0000-0000-0000-000000000003");
        f.Store.Programs[second] = new() { Id = second, Code = "LP-SECOND", Name = "Second", IsActive = true,
            SpendAmountPerPoint = 200m, StartAt = ProgramFixture.Now, EndAt = ProgramFixture.Now.AddDays(30) };
        f.Store.Programs[third] = new() { Id = third, Code = "LP-THIRD", Name = "Third", IsActive = true,
            SpendAmountPerPoint = 300m, StartAt = ProgramFixture.Now, EndAt = ProgramFixture.Now.AddDays(30) };
        var failure = new IOException("second audience unavailable");
        f.Store.AudienceReader = id => id == second
            ? Task.FromException<IReadOnlyCollection<Guid>>(failure)
            : Task.FromResult<IReadOnlyCollection<Guid>>([ProgramFixture.Retailer]);
        Assert.Same(failure, await Assert.ThrowsAsync<IOException>(() => f.Service.ListAsync(true, f.Token)));
        Assert.Equal(new[] { ProgramFixture.Id, second }, f.Store.AudienceQueries);
        Assert.DoesNotContain(third, f.Store.AudienceQueries);
        f.NoWrites(); f.Tokens();
    }
}

[Trait("ProductionMethod", "LoyaltyService.GetAsync(Guid id, CancellationToken cancellationToken)")]
[Trait("ReviewStatus", "Partial: five meaningful read/error/cardinality cases; no ten distinct scenarios identified")]
public sealed class LoyaltyProgramGetTests
{
    [Fact, Trait("CaseId", "PROGRAM-GET-01"), Trait("Classification", "N")]
    public async Task The_requested_program_and_audience_are_projected_without_writes()
    {
        using var f = new ProgramFixture();
        var result = await f.Service.GetAsync(ProgramFixture.Id, f.Token);
        ProgramReadAssertions.Existing(result, [ProgramFixture.Retailer]);
        Assert.Equal(ProgramFixture.Id, Assert.Single(f.Store.Finds));
        Assert.Equal(ProgramFixture.Id, Assert.Single(f.Store.AudienceQueries)); Assert.Empty(f.Store.Lists);
        f.NoWrites(); f.Tokens();
    }

    [Fact, Trait("CaseId", "PROGRAM-GET-02"), Trait("Classification", "A")]
    public async Task A_missing_program_returns_not_found_before_reading_an_audience()
    {
        using var f = new ProgramFixture(); f.Store.Programs.Clear();
        await f.Error(() => f.Service.GetAsync(ProgramFixture.Id, f.Token), "not_found", "Loyalty program was not found.");
        Assert.Equal(ProgramFixture.Id, Assert.Single(f.Store.Finds)); Assert.Empty(f.Store.AudienceQueries); f.Tokens();
    }

    [Fact, Trait("CaseId", "PROGRAM-GET-03"), Trait("Classification", "A")]
    public async Task A_program_lookup_failure_is_propagated_without_audience_reads()
    {
        using var f = new ProgramFixture(); var failure = new InvalidOperationException("find unavailable"); f.Store.FindFailure = failure;
        Assert.Same(failure, await Assert.ThrowsAsync<InvalidOperationException>(() => f.Service.GetAsync(ProgramFixture.Id, f.Token)));
        Assert.Equal(ProgramFixture.Id, Assert.Single(f.Store.Finds)); Assert.Empty(f.Store.AudienceQueries); f.NoWrites(); f.Tokens();
    }

    [Fact, Trait("CaseId", "PROGRAM-GET-04"), Trait("Classification", "A")]
    public async Task An_audience_lookup_failure_cannot_return_a_partially_populated_result()
    {
        using var f = new ProgramFixture(); var failure = new InvalidOperationException("audience unavailable");
        f.Store.AudienceReader = _ => throw failure;
        Assert.Same(failure, await Assert.ThrowsAsync<InvalidOperationException>(() => f.Service.GetAsync(ProgramFixture.Id, f.Token)));
        Assert.Equal(ProgramFixture.Id, Assert.Single(f.Store.AudienceQueries)); f.NoWrites(); f.Tokens();
    }

    [Fact, Trait("CaseId", "PROGRAM-GET-05"), Trait("Classification", "B")]
    public async Task An_empty_audience_is_preserved_for_an_existing_program()
    {
        using var f = new ProgramFixture(); f.Store.Audiences[ProgramFixture.Id] = [];
        var result = await f.Service.GetAsync(ProgramFixture.Id, f.Token);
        ProgramReadAssertions.Existing(result, []); Assert.Equal(ProgramFixture.Id, Assert.Single(f.Store.AudienceQueries));
        f.NoWrites(); f.Tokens();
    }
}

internal static class ProgramReadAssertions
{
    internal static void Existing(LoyaltyProgramResult result, Guid[] audience)
    {
        Assert.Equal(ProgramFixture.Id, result.Id); Assert.Equal("LP-EXISTING", result.Code);
        Assert.Equal("Chương trình cũ", result.Name); Assert.Equal("Cũ", result.Description);
        Assert.Equal(100m, result.SpendAmountPerPoint); Assert.Equal(5, result.MinimumRedeemPoints);
        Assert.Equal(ProgramFixture.Now.AddDays(-5), result.StartAt); Assert.Equal(ProgramFixture.Now.AddDays(30), result.EndAt);
        Assert.Null(result.PointsExpireAt); Assert.True(result.IsActive);
        Assert.Equal(ProgramFixture.Actor, result.CreatedByUserId); Assert.Equal(ProgramFixture.Now.AddDays(-10), result.CreatedAt);
        Assert.Equal(ProgramFixture.Now.AddDays(-2), result.UpdatedAt); Assert.Equal(audience, result.RetailerIds);
    }
}
