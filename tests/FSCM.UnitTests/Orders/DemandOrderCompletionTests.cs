using FSCM.Application.Features.DeliveryWaves;
namespace FSCM.UnitTests.Orders;

[Trait("ProductionMethod", "DemandOrderCompletion.Status(IReadOnlyCollection<DemandReceipt> demand, IReadOnlyCollection<string> executionStatuses, bool settlementBlocked)")]
public sealed class DemandOrderCompletionTests
{
    private static readonly Guid Product = Guid.Parse("cc100000-0000-0000-0000-000000000001");
    [Fact, Trait("CaseId", "DEMAND-COMPLETION-01"), Trait("Classification", "N")]
    public void Fully_received_demand_with_completed_executions_and_settlement_becomes_completed()
        => Assert.Equal("Completed", DemandOrderCompletion.Status([new(Product, 5, 5, 0)], ["Completed"], false));
    [Fact, Trait("CaseId", "DEMAND-COMPLETION-02"), Trait("Classification", "N")]
    public void Delivered_execution_keeps_the_parent_delivered_until_all_executions_complete()
        => Assert.Equal("Delivered", DemandOrderCompletion.Status([new(Product, 5, 5, 0)], ["Completed", "Delivered"], false));
    [Fact, Trait("CaseId", "DEMAND-COMPLETION-03"), Trait("Classification", "N")]
    public void Fully_cancelled_demand_with_no_executions_completes_when_settlement_is_unblocked()
        => Assert.Equal("Completed", DemandOrderCompletion.Status([new(Product, 5, 0, 5)], [], false));
    [Fact, Trait("CaseId", "DEMAND-COMPLETION-04"), Trait("Classification", "A")]
    public void Unreceived_uncancelled_remainder_prevents_a_completion_status()
        => Assert.Null(DemandOrderCompletion.Status([new(Product, 5, 4, 0)], ["Completed"], false));
    [Fact, Trait("CaseId", "DEMAND-COMPLETION-05"), Trait("Classification", "A")]
    public void Negative_receipt_is_rejected_even_if_cancellation_makes_the_total_sufficient()
        => Assert.Null(DemandOrderCompletion.Status([new(Product, 5, -1, 6)], ["Completed"], false));
    [Fact, Trait("CaseId", "DEMAND-COMPLETION-06"), Trait("Classification", "A")]
    public void Unfinished_execution_prevents_a_completion_status_despite_sufficient_receipts()
        => Assert.Null(DemandOrderCompletion.Status([new(Product, 5, 5, 0)], ["Picking"], false));
    [Fact, Trait("CaseId", "DEMAND-COMPLETION-07"), Trait("Classification", "B")]
    public void Empty_demand_has_no_derived_completion_status()
        => Assert.Null(DemandOrderCompletion.Status([], [], false));
    [Fact, Trait("CaseId", "DEMAND-COMPLETION-08"), Trait("Classification", "B")]
    public void Zero_ordered_quantity_has_no_completion_status()
        => Assert.Null(DemandOrderCompletion.Status([new(Product, 0, 0, 0)], ["Completed"], false));
    [Fact, Trait("CaseId", "DEMAND-COMPLETION-09"), Trait("Classification", "B")]
    public void Receipt_without_any_execution_does_not_invent_a_delivery_event()
        => Assert.Null(DemandOrderCompletion.Status([new(Product, 5, 5, 0)], [], false));
    [Fact, Trait("CaseId", "DEMAND-COMPLETION-10"), Trait("Classification", "B")]
    public void Settlement_block_at_the_completion_gate_leaves_the_parent_delivered()
        => Assert.Equal("Delivered", DemandOrderCompletion.Status([new(Product, 5, 5, 0)], ["Completed"], true));
}
