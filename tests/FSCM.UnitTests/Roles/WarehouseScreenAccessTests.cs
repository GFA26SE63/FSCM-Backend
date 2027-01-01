using FSCM.Domain.Authorization;

namespace FSCM.UnitTests.Roles;

[Trait("ProductionMethod", "WarehouseScreenAccess.Allows(IReadOnlyCollection<string> grants, string kind, string reason, string status, bool readOnly)")]
public sealed class WarehouseScreenAccessTests
{
    [Theory, Trait("Classification", "N")]
    [InlineData("WH-SCREEN-01", SystemScreenKeys.MobileWkOperations, "Issue", "Other", "Open")]
    [InlineData("WH-SCREEN-02", SystemScreenKeys.WarehouseOutbound, "Issue", "Order", "Open")]
    [InlineData("WH-SCREEN-03", SystemScreenKeys.MobileWkPicking, "Issue", "Order", "Open")]
    [InlineData("WH-SCREEN-04", SystemScreenKeys.WarehouseTransfers, "Issue", "Transfer", "Open")]
    [InlineData("WH-SCREEN-05", SystemScreenKeys.WarehouseFactoryRequests, "Request", "Factory", "Open")]
    [InlineData("WH-SCREEN-06", SystemScreenKeys.WarehouseInbound, "Receipt", "Factory", "Open")]
    public void Operational_grants_allow_their_corresponding_document_workflow(
        string caseId, string grant, string kind, string reason, string status) =>
        Check(caseId, [grant], kind, reason, status, readOnly: false, expected: true);

    [Fact, Trait("CaseId", "WH-SCREEN-07"), Trait("Classification", "A")]
    public void A_shipped_history_grant_does_not_authorize_writing_a_posted_document() =>
        Check("WH-SCREEN-07", [SystemScreenKeys.MobileWkShipped], "Issue", "Order", "Posted", readOnly: false, expected: false);

    [Fact, Trait("CaseId", "WH-SCREEN-08"), Trait("Classification", "A")]
    public void A_shipped_history_grant_does_not_expose_an_open_order_document() =>
        Check("WH-SCREEN-08", [SystemScreenKeys.MobileWkShipped], "Issue", "Order", "Open", readOnly: true, expected: false);

    [Fact, Trait("CaseId", "WH-SCREEN-09"), Trait("Classification", "B")]
    public void Zero_grants_cannot_authorize_a_document_read() =>
        Check("WH-SCREEN-09", [], "Issue", "Order", "Posted", readOnly: true, expected: false);

    [Fact, Trait("CaseId", "WH-SCREEN-10"), Trait("Classification", "B")]
    public void Posting_opens_read_only_history_access_for_the_shipped_screen() =>
        Check("WH-SCREEN-10", [SystemScreenKeys.MobileWkShipped], "Issue", "Order", "Posted", readOnly: true, expected: true);

    private static void Check(string caseId, string[] grants, string kind, string reason, string status, bool readOnly, bool expected)
    {
        Assert.StartsWith("WH-SCREEN-", caseId);
        var before = grants.ToArray();
        var result = WarehouseScreenAccess.Allows(grants, kind, reason, status, readOnly);
        Assert.Equal(expected, result); Assert.Equal(before, grants);
    }
}
