using FSCM.Application.Features.Dashboard;
using FSCM.Application.Features.Reports;
using FSCM.Domain.Authorization;
namespace FSCM.UnitTests.Dashboard;

[Trait("ProductionMethod", "DashboardService.GetAsync(Guid actor, string role, DashboardQuery query, CancellationToken ct)")]
public sealed class DashboardServiceTests
{
    // The optional ReportService is absent here. Its sealed dependency prevents isolating KPI enrichment.
    private static readonly DateTimeOffset Now = new(2027, 1, 31, 18, 0, 0, TimeSpan.Zero);
    private static readonly Guid Actor = Guid.Parse("bf000000-0000-0000-0000-000000000001");
    private sealed class Clock : TimeProvider { public override DateTimeOffset GetUtcNow() => Now; }
    private sealed class Store : IDashboardStore
    {
        internal readonly List<(Guid Actor, string Role, DashboardQuery Query, DateTimeOffset At, CancellationToken Token)> Calls = [];
        internal IOException? Failure;
        internal DashboardResult? Result;
        public Task<DashboardResult> ReadAsync(Guid userId, string role, DashboardQuery query, DateTimeOffset now, CancellationToken ct)
        {
            Calls.Add((userId, role, query, now, ct)); if (Failure is not null) throw Failure;
            Result = new(role, now, query.FromDate!.Value, query.ToDate!.Value,
                new(true, true, "Global", [], [], []), [new("orders", "Orders", 12, "orders", "Current period")],
                [new("Completed", 12)], [], [], [], [], [], [], [], null, 75m, ["Provider note"]);
            return Task.FromResult(Result!);
        }
    }
    private static async Task Read(DashboardQuery query, DateOnly from, DateOnly to)
    {
        using var token = new CancellationTokenSource(); var store = new Store();
        var result = await new DashboardService(store, new Clock()).GetAsync(Actor, SystemRoles.Admin, query, token.Token);
        Assert.Equal((Actor, SystemRoles.Admin, query with { FromDate = from, ToDate = to }, Now, token.Token), Assert.Single(store.Calls));
        Assert.Same(store.Result, result); Assert.Equal(from, result.FromDate); Assert.Equal(to, result.ToDate); Assert.Equal(Now, result.AsOf);
        Assert.Equal(SystemRoles.Admin, result.Role); Assert.True(result.Scope.IsGlobal); Assert.True(result.Scope.HasAssignments);
        Assert.Equal(new DashboardCard("orders", "Orders", 12, "orders", "Current period"), Assert.Single(result.Cards));
        Assert.Equal(new DashboardStatus("Completed", 12), Assert.Single(result.OrdersByStatus)); Assert.Equal(75m, result.UnattributedRevenue);
        Assert.Equal("Provider note", Assert.Single(result.Notes));
    }
    private static async Task Invalid(DashboardQuery query)
    {
        using var token = new CancellationTokenSource(); var store = new Store();
        var error = await Assert.ThrowsAsync<ReportOperationException>(() => new DashboardService(store, new Clock()).GetAsync(Actor, SystemRoles.Admin, query, token.Token));
        Assert.Equal("validation_error", error.Code); Assert.Equal("Chọn kỳ báo cáo hợp lệ, tối đa 366 ngày và không vượt hôm nay.", error.Message); Assert.Empty(store.Calls);
    }
    [Fact, Trait("CaseId", "DASHBOARD-GET-01"), Trait("Classification", "N")]
    public Task Defaults_use_the_Vietnam_calendar_day_and_month_after_UTC_rollover()
        => Read(new(), new(2027, 2, 1), new(2027, 2, 1));
    [Fact, Trait("CaseId", "DASHBOARD-GET-02"), Trait("Classification", "N")]
    public Task Explicit_period_and_all_scope_filters_reach_the_provider_unchanged()
        => Read(new(new(2027, 1, 10), new(2027, 1, 20), Guid.Parse("bf000000-0000-0000-0000-000000000002"), Guid.Parse("bf000000-0000-0000-0000-000000000003"), Guid.Parse("bf000000-0000-0000-0000-000000000004")), new(2027, 1, 10), new(2027, 1, 20));
    [Fact, Trait("CaseId", "DASHBOARD-GET-03"), Trait("Classification", "N")]
    public Task Missing_end_date_defaults_to_today_while_retaining_explicit_start()
        => Read(new(FromDate: new(2027, 1, 15)), new(2027, 1, 15), new(2027, 2, 1));
    [Fact, Trait("CaseId", "DASHBOARD-GET-04"), Trait("Classification", "N")]
    public async Task Missing_start_date_uses_the_current_month_start()
    {
        var at = new DateTimeOffset(2027, 2, 15, 3, 0, 0, TimeSpan.Zero); using var token = new CancellationTokenSource(); var store = new Store();
        var query = new DashboardQuery(ToDate: new(2027, 2, 10));
        var result = await new DashboardService(store, new FixedClock(at)).GetAsync(Actor, SystemRoles.WarehouseKeeper, query, token.Token);
        Assert.Equal((Actor, SystemRoles.WarehouseKeeper, query with { FromDate = new(2027, 2, 1) }, at, token.Token), Assert.Single(store.Calls));
        Assert.Same(store.Result, result); Assert.Equal(new DateOnly(2027, 2, 1), result.FromDate); Assert.Equal(new DateOnly(2027, 2, 10), result.ToDate); Assert.Equal(12, Assert.Single(result.OrdersByStatus).Count);
    }
    [Fact, Trait("CaseId", "DASHBOARD-GET-05"), Trait("Classification", "A")]
    public Task Reversed_period_is_rejected_before_reading()
        => Invalid(new(new(2027, 1, 20), new(2027, 1, 19)));
    [Fact, Trait("CaseId", "DASHBOARD-GET-06"), Trait("Classification", "A")]
    public Task End_date_after_the_local_today_is_rejected()
        => Invalid(new(new(2027, 2, 1), new(2027, 2, 2)));
    [Fact, Trait("CaseId", "DASHBOARD-GET-07"), Trait("Classification", "A")]
    public async Task Provider_failure_is_propagated_after_normalizing_dates()
    {
        using var token = new CancellationTokenSource(); var error = new IOException("dashboard unavailable"); var store = new Store { Failure = error };
        Assert.Same(error, await Assert.ThrowsAsync<IOException>(() => new DashboardService(store, new Clock()).GetAsync(Actor, SystemRoles.Admin, new(), token.Token)));
        Assert.Equal((Actor, SystemRoles.Admin, new DashboardQuery(new(2027, 2, 1), new(2027, 2, 1)), Now, token.Token), Assert.Single(store.Calls)); Assert.Null(store.Result);
    }
    [Fact, Trait("CaseId", "DASHBOARD-GET-08"), Trait("Classification", "B")]
    public Task Exactly_366_inclusive_calendar_days_are_accepted()
        => Read(new(new(2026, 2, 1), new(2027, 2, 1)), new(2026, 2, 1), new(2027, 2, 1));
    [Fact, Trait("CaseId", "DASHBOARD-GET-09"), Trait("Classification", "B")]
    public Task One_day_over_the_inclusive_period_limit_is_rejected()
        => Invalid(new(new(2026, 1, 31), new(2027, 2, 1)));
    [Fact, Trait("CaseId", "DASHBOARD-GET-10"), Trait("Classification", "B")]
    public Task Explicit_single_day_in_the_past_is_accepted()
        => Read(new(new(2027, 1, 10), new(2027, 1, 10)), new(2027, 1, 10), new(2027, 1, 10));
    private sealed class FixedClock(DateTimeOffset at) : TimeProvider { public override DateTimeOffset GetUtcNow() => at; }
}
