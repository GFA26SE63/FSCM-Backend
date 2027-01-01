using FSCM.Application.Features.Reports;
using FSCM.Domain.Authorization;
namespace FSCM.UnitTests.Reports;
[Trait("ProductionMethod", "BusinessReportService.InventoryRisk(InventoryRiskReportQuery query, Guid actorId, string actorRole, CancellationToken ct)")]
public sealed class InventoryRiskBusinessReportTests
{
    private static InventoryRiskReportQuery Query() => new(new(2027, 1, 1), new(2027, 1, 31), RegionId: BusinessReportStoreSpy.Region);
    private static async Task Read(InventoryRiskReportQuery query)
    {
        using var token = new CancellationTokenSource(); var store = new BusinessReportStoreSpy();
        var result = await new BusinessReportService(store).InventoryRisk(query, BusinessReportStoreSpy.Actor, SystemRoles.Operator, token.Token);
        Assert.Equal(("InventoryRisk", (object)query, BusinessReportStoreSpy.Actor, SystemRoles.Operator, token.Token), Assert.Single(store.Calls));
        Assert.Equal("Provider scope", result.Scope); Assert.Equal("Provider note", Assert.Single(result.Notes)); Assert.Equal(0m, result.Summary.EstimatedExpiryRiskValue);
        Assert.Equal(query.FromDate, result.FromDate); Assert.Equal(query.ToDate, result.ToDate);
        Assert.Equal(query.Tab, result.Tab);
        Assert.Empty(result.Expiry.Items); Assert.Equal(0, result.Expiry.TotalCount); Assert.Equal(query.Page, result.Expiry.Page); Assert.Equal(query.PageSize, result.Expiry.PageSize);
        Assert.Empty(result.Locks.Items); Assert.Equal(0, result.Locks.TotalCount); Assert.Equal(query.Page, result.Locks.Page); Assert.Equal(query.PageSize, result.Locks.PageSize);
        Assert.Empty(result.Disposals.Items); Assert.Equal(0, result.Disposals.TotalCount); Assert.Equal(query.Page, result.Disposals.Page); Assert.Equal(query.PageSize, result.Disposals.PageSize);
    }
    private static async Task Invalid(InventoryRiskReportQuery query, string message)
    {
        using var token = new CancellationTokenSource(); var store = new BusinessReportStoreSpy();
        var error = await Assert.ThrowsAsync<ReportOperationException>(async () => await new BusinessReportService(store).InventoryRisk(query, BusinessReportStoreSpy.Actor, SystemRoles.Operator, token.Token));
        Assert.Equal("validation_error", error.Code); Assert.Equal(message, error.Message); Assert.Empty(store.Calls);
    }
    [Fact, Trait("CaseId", "BUSINESS-INVENTORYRISK-01"), Trait("Classification", "N")]
    public async Task Valid_query_and_scope_are_forwarded_with_the_concrete_provider_result()
    { await Read(Query()); }
    [Fact, Trait("CaseId", "BUSINESS-INVENTORYRISK-02"), Trait("Classification", "A")]
    public async Task Provider_failure_is_propagated_with_the_original_query()
    { using var token = new CancellationTokenSource(); var error = new IOException("report unavailable"); var store = new BusinessReportStoreSpy { Failure = error }; var query = Query();
        Assert.Same(error, await Assert.ThrowsAsync<IOException>(async () => await new BusinessReportService(store).InventoryRisk(query, BusinessReportStoreSpy.Actor, SystemRoles.Operator, token.Token)));
        Assert.Equal(("InventoryRisk", (object)query, BusinessReportStoreSpy.Actor, SystemRoles.Operator, token.Token), Assert.Single(store.Calls)); }
    [Fact, Trait("CaseId", "BUSINESS-INVENTORYRISK-03"), Trait("Classification", "A")]
    public async Task Reversed_period_is_rejected_before_provider_access()
    { await Invalid(Query() with { FromDate = new(2027, 1, 31), ToDate = new(2027, 1, 1) }, "Select a valid reporting period of at most 367 days."); }
    [Fact, Trait("CaseId", "BUSINESS-INVENTORYRISK-04"), Trait("Classification", "A")]
    public async Task Default_start_date_is_rejected()
    { await Invalid(Query() with { FromDate = default }, "Select a valid reporting period of at most 367 days."); }
    [Fact, Trait("CaseId", "BUSINESS-INVENTORYRISK-05"), Trait("Classification", "A")]
    public async Task Unsupported_report_branch_is_rejected()
    { await Invalid(Query() with { Tab = "unsupported" }, "Tab must be expiry, locks, or disposals."); }
    [Fact, Trait("CaseId", "BUSINESS-INVENTORYRISK-06"), Trait("Classification", "B")]
    public async Task Maximum_367_day_inclusive_period_is_accepted()
    { await Read(Query() with { FromDate = new(2026, 1, 1), ToDate = new(2027, 1, 2) }); }
    [Fact, Trait("CaseId", "BUSINESS-INVENTORYRISK-07"), Trait("Classification", "B")]
    public async Task One_day_beyond_the_period_limit_is_rejected()
    { await Invalid(Query() with { FromDate = new(2026, 1, 1), ToDate = new(2027, 1, 3) }, "Select a valid reporting period of at most 367 days."); }
    [Fact, Trait("CaseId", "BUSINESS-INVENTORYRISK-08"), Trait("Classification", "B")]
    public async Task Maximum_page_size_200_is_forwarded()
    { await Read(Query() with { Page = 7, PageSize = 200 }); }
    [Fact, Trait("CaseId", "BUSINESS-INVENTORYRISK-09"), Trait("Classification", "B")]
    public async Task Page_zero_is_rejected()
    { await Invalid(Query() with { Page = 0 }, "Page must be positive; page size must be between 1 and 200."); }
    [Fact, Trait("CaseId", "BUSINESS-INVENTORYRISK-10"), Trait("Classification", "B")]
    public async Task Maximum_page_number_is_forwarded_without_clamping()
    { await Read(Query() with { Page = 1_000_000 }); }
}
