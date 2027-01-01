using System.Text.Json;
using FSCM.Application.Features.DeliveryWaves;
using FSCM.Application.Features.Orders;
using FSCM.Domain.Entities;

namespace FSCM.UnitTests.Orders;

[Trait("ProductionMethod", "DeliveryWaveRules.RequireStaff(string role)")]
public sealed class DeliveryStaffRuleTests
{
    [Theory, Trait("Classification", "N")]
    [InlineData("WAVE-STAFF-01", "Admin")]
    [InlineData("WAVE-STAFF-02", "Operator")]
    public void Authorized_staff_roles_can_coordinate(string caseId, string role) => Check(caseId, role, null);

    [Theory, Trait("Classification", "A")]
    [InlineData("WAVE-STAFF-03", "Retailer")]
    [InlineData("WAVE-STAFF-04", "Sales")]
    [InlineData("WAVE-STAFF-05", "SalesManager")]
    [InlineData("WAVE-STAFF-06", "WarehouseKeeper")]
    [InlineData("WAVE-STAFF-07", "CUSTOM_ROLE")]
    [InlineData("WAVE-STAFF-08", "admin")]
    public void Other_roles_cannot_coordinate_deliveries(string caseId, string role) => Check(caseId, role, "forbidden");

    [Theory, Trait("Classification", "B")]
    [InlineData("WAVE-STAFF-09", null)]
    [InlineData("WAVE-STAFF-10", "")]
    public void Missing_roles_cannot_coordinate_deliveries(string caseId, string? role) => Check(caseId, role!, "forbidden");

    private static void Check(string caseId, string role, string? error)
    {
        Assert.StartsWith("WAVE-STAFF-", caseId);
        WaveRuleAssertions.Check(() => DeliveryWaveRules.RequireStaff(role), error);
    }
}

[Trait("ProductionMethod", "DeliveryWaveRules.RequireVersion(DeliveryPlan plan, int expected)")]
public sealed class DeliveryVersionRuleTests
{
    [Theory, Trait("Classification", "N")]
    [InlineData("WAVE-VERSION-01", 1, 1)]
    [InlineData("WAVE-VERSION-02", 7, 7)]
    [InlineData("WAVE-VERSION-03", 100, 100)]
    public void Matching_versions_are_accepted(string caseId, int current, int expected) => Check(caseId, current, expected, null);

    [Theory, Trait("Classification", "A")]
    [InlineData("WAVE-VERSION-04", 7, 6)]
    [InlineData("WAVE-VERSION-05", 7, 8)]
    [InlineData("WAVE-VERSION-06", 1, -1)]
    public void Stale_future_and_negative_expected_versions_are_rejected(string caseId, int current, int expected) => Check(caseId, current, expected, "conflict");

    [Theory, Trait("Classification", "B")]
    [InlineData("WAVE-VERSION-07", 0, 0, null)]
    [InlineData("WAVE-VERSION-08", int.MaxValue, int.MaxValue, null)]
    [InlineData("WAVE-VERSION-09", 0, 1, "conflict")]
    [InlineData("WAVE-VERSION-10", int.MaxValue, int.MaxValue - 1, "conflict")]
    public void Initial_and_largest_versions_still_require_exact_equality(string caseId, int current, int expected, string? error) => Check(caseId, current, expected, error);

    private static void Check(string caseId, int current, int expected, string? error)
    {
        Assert.StartsWith("WAVE-VERSION-", caseId);
        var plan = new DeliveryPlan { Version = current };
        var before = JsonSerializer.Serialize(plan);
        WaveRuleAssertions.Check(() => DeliveryWaveRules.RequireVersion(plan, expected), error);
        Assert.Equal(before, JsonSerializer.Serialize(plan));
    }
}

[Trait("ReviewStatus", "Partial: six distinct plan states; changing ignored version/reconfirmation fields does not add a scenario")]
[Trait("ProductionMethod", "DeliveryWaveRules.RequireCoordination(DeliveryPlan plan)")]
public sealed class DeliveryCoordinationRuleTests
{
    [Theory, Trait("Classification", "N")]
    [InlineData("WAVE-COORD-01", "AwaitingApproval", false, 1)]
    [InlineData("WAVE-COORD-02", "Approved", false, 1)]
    [InlineData("WAVE-COORD-03", "Confirmed", true, 2)]
    public void Open_plans_remain_coordinatable_while_approval_or_reconfirmation_is_pending(string caseId, string status, bool reconfirm, int version) =>
        Check(caseId, status, reconfirm, version, null);

    [Theory, Trait("Classification", "A")]
    [InlineData("WAVE-COORD-05", "Withdrawn")]
    [InlineData("WAVE-COORD-06", "Cancelled")]
    public void Withdrawn_and_cancelled_plans_cannot_be_coordinated(string caseId, string status) => Check(caseId, status, false, 1, "conflict");

    [Theory, Trait("Classification", "B")]
    [InlineData("WAVE-COORD-09", "Completed", false, "conflict")]
    public void Completion_closes_coordination_even_when_reconfirmation_is_set(string caseId, string status, bool reconfirm, string? error) => Check(caseId, status, reconfirm, 1, error);

    private static void Check(string caseId, string status, bool reconfirm, int version, string? error)
    {
        Assert.StartsWith("WAVE-COORD-", caseId);
        var plan = new DeliveryPlan { Status = status, RequiresReconfirmation = reconfirm, Version = version };
        var before = JsonSerializer.Serialize(plan);
        WaveRuleAssertions.Check(() => DeliveryWaveRules.RequireCoordination(plan), error);
        Assert.Equal(before, JsonSerializer.Serialize(plan));
    }
}

[Trait("ProductionMethod", "DeliveryWaveRules.RequireApproval(DeliveryPlan plan, int expected, string role)")]
public sealed class DeliveryApprovalRuleTests
{
    [Theory, Trait("Classification", "N")]
    [InlineData("WAVE-APPROVE-01", "Admin")]
    [InlineData("WAVE-APPROVE-02", "Operator")]
    public void Staff_can_approve_an_unchanged_pending_plan(string caseId, string role) => Check(caseId, "AwaitingApproval", 4, 4, role, null);

    [Theory, Trait("Classification", "A")]
    [InlineData("WAVE-APPROVE-03", "AwaitingApproval", 4, 4, "Retailer", "forbidden")]
    [InlineData("WAVE-APPROVE-04", "AwaitingApproval", 4, 3, "Admin", "conflict")]
    [InlineData("WAVE-APPROVE-05", "Confirmed", 4, 4, "Admin", "conflict")]
    [InlineData("WAVE-APPROVE-06", "Cancelled", 4, 4, "Operator", "conflict")]
    [InlineData("WAVE-APPROVE-07", "Completed", 4, 4, "Admin", "conflict")]
    public void Unauthorized_stale_and_nonpending_approval_requests_are_rejected(string caseId, string status, int version, int expected, string role, string error) =>
        Check(caseId, status, version, expected, role, error);

    [Theory, Trait("Classification", "B")]
    [InlineData("WAVE-APPROVE-08", "AwaitingApproval", 0, 0, "Admin", null)]
    [InlineData("WAVE-APPROVE-09", "AwaitingApproval", 4, 5, "Operator", "conflict")]
    [InlineData("WAVE-APPROVE-10", "AwaitingApproval", 4, 4, "", "forbidden")]
    public void Initial_matching_future_and_missing_role_inputs_obey_the_same_approval_gate(string caseId, string status, int version, int expected, string role, string? error) =>
        Check(caseId, status, version, expected, role, error);

    private static void Check(string caseId, string status, int version, int expected, string role, string? error)
    {
        Assert.StartsWith("WAVE-APPROVE-", caseId);
        var plan = new DeliveryPlan { Version = version, Status = status };
        var before = JsonSerializer.Serialize(plan);
        WaveRuleAssertions.Check(() => DeliveryWaveRules.RequireApproval(plan, expected, role), error);
        Assert.Equal(before, JsonSerializer.Serialize(plan));
    }
}

[Trait("ProductionMethod", "DeliveryWaveRules.RequirePreparation(DeliveryPlan plan, DeliveryWave wave)")]
public sealed class DeliveryPreparationRuleTests
{
    [Theory, Trait("Classification", "N")]
    [InlineData("WAVE-PREP-01", 2026, 12, 12, 1)]
    [InlineData("WAVE-PREP-02", 2026, 12, 31, 4)]
    [InlineData("WAVE-PREP-03", 2027, 1, 1, 9)]
    public void Confirmed_dated_warehouse_waves_can_be_prepared(string caseId, int year, int month, int day, int version) =>
        Check(caseId, "Confirmed", false, true, new(year, month, day), version, null);

    [Theory, Trait("Classification", "A")]
    [InlineData("WAVE-PREP-04", "AwaitingApproval", false)]
    [InlineData("WAVE-PREP-05", "Approved", false)]
    [InlineData("WAVE-PREP-06", "Completed", false)]
    [InlineData("WAVE-PREP-07", "Confirmed", true)]
    public void Unconfirmed_closed_or_reconfirming_plans_cannot_prepare_an_execution(string caseId, string status, bool reconfirm) =>
        Check(caseId, status, reconfirm, true, new(2026, 12, 12), 1, "conflict");

    [Theory, Trait("Classification", "B")]
    [InlineData("WAVE-PREP-08", false, true)]
    [InlineData("WAVE-PREP-09", true, false)]
    [InlineData("WAVE-PREP-10", false, false)]
    public void Missing_warehouse_date_or_both_prevent_preparation(string caseId, bool warehouse, bool date) =>
        Check(caseId, "Confirmed", false, warehouse, date ? new(2026, 12, 12) : null, 1, "conflict");

    private static void Check(string caseId, string status, bool reconfirm, bool warehouse, DateOnly? date, int version, string? error)
    {
        Assert.StartsWith("WAVE-PREP-", caseId);
        var plan = new DeliveryPlan { Status = status, RequiresReconfirmation = reconfirm, Version = version };
        var wave = new DeliveryWave { WarehouseId = warehouse ? Guid.Parse("11111111-1111-1111-1111-111111111111") : null, DeliveryDate = date };
        var before = JsonSerializer.Serialize(new { plan, wave });
        WaveRuleAssertions.Check(() => DeliveryWaveRules.RequirePreparation(plan, wave), error);
        Assert.Equal(before, JsonSerializer.Serialize(new { plan, wave }));
    }
}

[Trait("ReviewStatus", "Partial: four parent/review presence combinations; changing unrelated order status does not create another scenario")]
[Trait("ProductionMethod", "DeliveryWaveRules.IsQuoteVisible(SalesOrder order)")]
public sealed class DeliveryQuoteVisibilityTests
{
    [Theory, Trait("Classification", "N")]
    [InlineData("WAVE-VISIBLE-02", false, true)]
    [InlineData("WAVE-VISIBLE-03", true, true)]
    public void Reviewed_orders_are_visible_with_or_without_a_parent(string caseId, bool parent, bool reviewed) =>
        Check(caseId, parent, reviewed, true);

    [Theory, Trait("Classification", "A")]
    [InlineData("WAVE-VISIBLE-07", true, false)]
    public void Execution_order_without_staff_review_is_hidden(string caseId, bool parent, bool reviewed) =>
        Check(caseId, parent, reviewed, false);

    [Fact, Trait("CaseId", "WAVE-VISIBLE-01"), Trait("Classification", "B")]
    public void Missing_parent_and_review_preserve_visibility_of_a_legacy_order() =>
        Check("WAVE-VISIBLE-01", false, false, true);

    private static void Check(string caseId, bool parent, bool reviewed, bool expected)
    {
        Assert.StartsWith("WAVE-VISIBLE-", caseId);
        var order = new SalesOrder { ParentSalesOrderId = parent ? Guid.Parse("11111111-1111-1111-1111-111111111111") : null,
            ReviewedAt = reviewed ? new DateTimeOffset(2026, 12, 12, 3, 0, 0, TimeSpan.Zero) : null };
        var before = JsonSerializer.Serialize(order);
        Assert.Equal(expected, DeliveryWaveRules.IsQuoteVisible(order));
        Assert.Equal(before, JsonSerializer.Serialize(order));
    }
}

internal static class WaveRuleAssertions
{
    internal static void Check(Action action, string? expectedCode)
    {
        var error = Record.Exception(action);
        if (expectedCode is null) Assert.Null(error);
        else Assert.Equal(expectedCode, Assert.IsType<OrderOperationException>(error).Code);
    }
}
