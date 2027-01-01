using FSCM.Domain.Authorization;

namespace FSCM.UnitTests.Roles;

[Trait("ProductionMethod", "SystemRoles.IsValid(string role)")]
public sealed class SystemRoleValidationTests
{
    [Theory, Trait("Classification", "N")]
    [InlineData("ROLE-VALID-01", "Admin")]
    [InlineData("ROLE-VALID-02", "Operator")]
    [InlineData("ROLE-VALID-03", "WarehouseKeeper")]
    [InlineData("ROLE-VALID-04", "Sales")]
    [InlineData("ROLE-VALID-05", "SalesManager")]
    [InlineData("ROLE-VALID-06", "Retailer")]
    public void Every_builtin_role_is_valid(string caseId, string role) => AssertValidity(caseId, role, true);

    [Theory, Trait("Classification", "A")]
    [InlineData("ROLE-VALID-07", "CUSTOM_ROLE")]
    [InlineData("ROLE-VALID-08", "admin")]
    public void Unknown_or_wrong_case_roles_are_invalid(string caseId, string role) => AssertValidity(caseId, role, false);

    [Theory, Trait("Classification", "B")]
    [InlineData("ROLE-VALID-09", null)]
    [InlineData("ROLE-VALID-10", "")]
    public void Missing_roles_are_invalid(string caseId, string? role) => AssertValidity(caseId, role!, false);

    private static void AssertValidity(string caseId, string role, bool expected)
    {
        Assert.StartsWith("ROLE-VALID-", caseId);
        Assert.Equal(expected, SystemRoles.IsValid(role));
    }
}

[Trait("ProductionMethod", "SystemRoles.CanBeAssignedThroughApi(string role)")]
public sealed class SystemRoleAssignmentTests
{
    [Theory, Trait("Classification", "N")]
    [InlineData("ROLE-ASSIGN-01", "Operator")]
    [InlineData("ROLE-ASSIGN-02", "WarehouseKeeper")]
    [InlineData("ROLE-ASSIGN-03", "Sales")]
    [InlineData("ROLE-ASSIGN-04", "SalesManager")]
    [InlineData("ROLE-ASSIGN-05", "Retailer")]
    public void Operational_roles_can_be_assigned_through_the_API(string caseId, string role) => AssertAssignment(caseId, role, true);

    [Theory, Trait("Classification", "A")]
    [InlineData("ROLE-ASSIGN-06", "Admin")]
    [InlineData("ROLE-ASSIGN-07", "CUSTOM_ROLE")]
    [InlineData("ROLE-ASSIGN-08", "operator")]
    public void Administrator_unknown_and_noncanonical_roles_cannot_be_assigned(string caseId, string role) => AssertAssignment(caseId, role, false);

    [Theory, Trait("Classification", "B")]
    [InlineData("ROLE-ASSIGN-09", null)]
    [InlineData("ROLE-ASSIGN-10", "")]
    public void Missing_roles_cannot_be_assigned(string caseId, string? role) => AssertAssignment(caseId, role!, false);

    private static void AssertAssignment(string caseId, string role, bool expected)
    {
        Assert.StartsWith("ROLE-ASSIGN-", caseId);
        Assert.Equal(expected, SystemRoles.CanBeAssignedThroughApi(role));
    }
}
