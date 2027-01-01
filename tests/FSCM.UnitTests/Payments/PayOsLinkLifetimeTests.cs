using FSCM.Application.Features.Payments;
namespace FSCM.UnitTests.Payments;

// Six meaningful lifetime paths; the helper has no upper-limit validation to invent extra cases for.
[Trait("ProductionMethod", "PayOsLinkLifetime.ExpiredAtAsync(IPayOsLinkLifetimeSource? source, TimeProvider timeProvider, CancellationToken cancellationToken)")]
public sealed class PayOsLinkLifetimeTests
{
    private sealed class Clock : TimeProvider
    { internal int Calls; public override DateTimeOffset GetUtcNow() { Calls++; return new(2027, 1, 11, 3, 0, 0, TimeSpan.Zero); } }
    private sealed class Source(int minutes) : IPayOsLinkLifetimeSource
    {
        internal IOException? Failure;
        internal List<CancellationToken> Calls = [];
        public Task<int> GetMinutesAsync(CancellationToken ct)
        { Calls.Add(ct); if (Failure is not null) throw Failure; ct.ThrowIfCancellationRequested(); return Task.FromResult(minutes); }
    }
    [Fact, Trait("CaseId", "PAYOS-LIFETIME-01"), Trait("Classification", "N")]
    public async Task Configured_30_minutes_are_added_to_the_current_UTC_instant_as_Unix_seconds()
    {
        using var token = new CancellationTokenSource(); var clock = new Clock(); var source = new Source(30);
        Assert.Equal(1799638200L, await PayOsLinkLifetime.ExpiredAtAsync(source, clock, token.Token)); Assert.Equal(1, clock.Calls); Assert.Equal(token.Token, Assert.Single(source.Calls));
    }
    [Fact, Trait("CaseId", "PAYOS-LIFETIME-02"), Trait("Classification", "A")]
    public async Task Provider_failure_propagates_before_reading_the_clock()
    {
        using var token = new CancellationTokenSource(); var clock = new Clock(); var error = new IOException("lifetime unavailable"); var source = new Source(30) { Failure = error };
        Assert.Same(error, await Assert.ThrowsAsync<IOException>(() => PayOsLinkLifetime.ExpiredAtAsync(source, clock, token.Token))); Assert.Equal(0, clock.Calls); Assert.Equal(token.Token, Assert.Single(source.Calls));
    }
    [Fact, Trait("CaseId", "PAYOS-LIFETIME-03"), Trait("Classification", "A")]
    public async Task Provider_cancellation_propagates_without_an_expiry_or_clock_read()
    {
        using var token = new CancellationTokenSource(); token.Cancel(); var clock = new Clock(); var source = new Source(30);
        var error = await Assert.ThrowsAsync<OperationCanceledException>(() => PayOsLinkLifetime.ExpiredAtAsync(source, clock, token.Token)); Assert.Equal(token.Token, error.CancellationToken); Assert.Equal(0, clock.Calls); Assert.Equal(token.Token, Assert.Single(source.Calls));
    }
    [Fact, Trait("CaseId", "PAYOS-LIFETIME-04"), Trait("Classification", "B")]
    public async Task Absent_optional_source_returns_no_deadline_without_reading_time()
    { using var token = new CancellationTokenSource(); var clock = new Clock(); Assert.Null(await PayOsLinkLifetime.ExpiredAtAsync(null, clock, token.Token)); Assert.Equal(0, clock.Calls); }
    [Fact, Trait("CaseId", "PAYOS-LIFETIME-05"), Trait("Classification", "B")]
    public async Task Zero_configured_minutes_disable_the_FSCM_deadline()
    { using var token = new CancellationTokenSource(); var clock = new Clock(); var source = new Source(0); Assert.Null(await PayOsLinkLifetime.ExpiredAtAsync(source, clock, token.Token)); Assert.Equal(0, clock.Calls); Assert.Equal(token.Token, Assert.Single(source.Calls)); }
    [Fact, Trait("CaseId", "PAYOS-LIFETIME-06"), Trait("Classification", "B")]
    public async Task Minimum_positive_minute_produces_exactly_60_additional_seconds()
    { using var token = new CancellationTokenSource(); var clock = new Clock(); var source = new Source(1); Assert.Equal(1799636460L, await PayOsLinkLifetime.ExpiredAtAsync(source, clock, token.Token)); Assert.Equal(1, clock.Calls); Assert.Equal(token.Token, Assert.Single(source.Calls)); }
}
