using FSCM.Application.Features.Reports;
using FSCM.Domain.Authorization;
namespace FSCM.UnitTests.Reports;

[Trait("ProductionMethod", "ReportService.GetSalesRankingAsync(SalesRankingQuery query, Guid actorUserId, string actorRole, CancellationToken cancellationToken)")]
public sealed class SalesRankingTests
{
    private static SalesRevenueRow Row(Guid id, string name, decimal revenue, Guid? group = null) => new(id, name, group ?? ReportCaseFixture.Group, "SG01", "South team", ReportCaseFixture.Region, 2, revenue);
    private static void Ranked(ReportCaseFixture f, SalesRankingResult result, string scope, params SalesRevenueRow[] expected)
    {
        Assert.Equal(ReportCaseFixture.From, result.FromDate); Assert.Equal(ReportCaseFixture.To, result.ToDate); Assert.Equal(scope, result.Scope);
        Assert.Equal(expected.Length, result.Entries.Count); var actual = result.Entries.ToArray();
        for (var i = 0; i < expected.Length; i++)
        { var row = expected[i]; Assert.Equal(new SalesRankingEntryResult(i + 1, row.SalesUserId, row.SalesUserName, row.SalesGroupId, row.SalesGroupCode, row.SalesGroupName, row.RegionId, row.OrderCount, row.RecognizedRevenue), actual[i]); }
        f.Tokens();
    }
    [Fact, Trait("CaseId", "SALES-RANKING-01"), Trait("Classification", "N")]
    public async Task Admin_ranks_by_recognized_revenue_descending_across_groups()
    {
        using var f = new ReportCaseFixture(); var low = Row(ReportCaseFixture.Actor, "An", 100); var high = Row(ReportCaseFixture.Other, "Binh", 300); f.Store.Sales.AddRange([low, high]);
        Ranked(f, await f.Sales(), "All", high, low); Assert.Null(f.Store.RequestedGroups); Assert.Equal("Sales", Assert.Single(f.Store.Calls));
    }
    [Fact, Trait("CaseId", "SALES-RANKING-02"), Trait("Classification", "N")]
    public async Task Revenue_tie_uses_case_insensitive_sales_name_order()
    { using var f = new ReportCaseFixture(); var b = Row(ReportCaseFixture.Actor, "Binh", 100); var a = Row(ReportCaseFixture.Other, "an", 100); f.Store.Sales.AddRange([b, a]); Ranked(f, await f.Sales(), "All", a, b); }
    [Fact, Trait("CaseId", "SALES-RANKING-03"), Trait("Classification", "N")]
    public async Task Equal_revenue_and_name_use_sales_user_id_as_final_tie_breaker()
    { using var f = new ReportCaseFixture(); var b = Row(ReportCaseFixture.Other, "AN", 100); var a = Row(ReportCaseFixture.Actor, "an", 100); f.Store.Sales.AddRange([b, a]); Ranked(f, await f.Sales(), "All", a, b); }
    [Fact, Trait("CaseId", "SALES-RANKING-04"), Trait("Classification", "N")]
    public async Task Sales_manager_query_is_limited_to_active_member_groups()
    {
        using var f = new ReportCaseFixture(); var owned = Row(ReportCaseFixture.Actor, "An", 100); f.Store.Sales.AddRange([Row(ReportCaseFixture.Other, "Other", 900, ReportCaseFixture.Other), owned]);
        Ranked(f, await f.Sales(SystemRoles.SalesManager), "Group", owned); Assert.Equal(new[] { ReportCaseFixture.Group }, f.Store.RequestedGroups); Assert.Equal(new[] { "Groups", "Sales" }, f.Store.Calls);
    }
    [Fact, Trait("CaseId", "SALES-RANKING-05"), Trait("Classification", "A")]
    public async Task Requesting_a_nonmember_group_is_forbidden_before_aggregation()
    { using var f = new ReportCaseFixture(); await f.Error(() => f.Sales(SystemRoles.Sales, ReportCaseFixture.Other), "forbidden", "You cannot view the ranking for this sales group."); Assert.Equal("Groups", Assert.Single(f.Store.Calls)); }
    [Fact, Trait("CaseId", "SALES-RANKING-06"), Trait("Classification", "A")]
    public async Task User_without_active_groups_cannot_read_ranking()
    { using var f = new ReportCaseFixture(); f.Store.Memberships = []; await f.Error(() => f.Sales(SystemRoles.Sales), "forbidden", "You are not an active member of any sales group."); Assert.Equal("Groups", Assert.Single(f.Store.Calls)); }
    [Fact, Trait("CaseId", "SALES-RANKING-07"), Trait("Classification", "A")]
    public async Task Reversed_dates_are_rejected_before_scope_lookup()
    { using var f = new ReportCaseFixture(); await f.Error(() => f.Sales(from: ReportCaseFixture.To, to: ReportCaseFixture.From), "validation_error", "The end date cannot be before the start date."); Assert.Empty(f.Store.Calls); }
    [Fact, Trait("CaseId", "SALES-RANKING-08"), Trait("Classification", "A")]
    public async Task Future_start_date_is_rejected_before_aggregation()
    { using var f = new ReportCaseFixture(); await f.Error(() => f.Sales(from: new(2027, 2, 2), to: new(2027, 2, 3)), "validation_error", "The period cannot start in the future."); Assert.Empty(f.Store.Calls); }
    [Fact, Trait("CaseId", "SALES-RANKING-09"), Trait("Classification", "B")]
    public async Task Empty_aggregate_returns_no_artificial_rank_entries()
    { using var f = new ReportCaseFixture(); Ranked(f, await f.Sales(), "All"); Assert.Equal("Sales", Assert.Single(f.Store.Calls)); }
    [Fact, Trait("CaseId", "SALES-RANKING-10"), Trait("Classification", "B")]
    public async Task Single_zero_revenue_representative_still_receives_rank_one()
    { using var f = new ReportCaseFixture(); var row = Row(ReportCaseFixture.Actor, "An", 0); f.Store.Sales.Add(row); Ranked(f, await f.Sales(), "All", row); }
}
