using FSCM.Application.Features.DeliveryEta;
using FSCM.UnitTests.TransitTables;
namespace FSCM.UnitTests.DeliveryEta;
[Trait("ProductionMethod", "DeliveryEtaService.EstimateAsync(EtaRequest request, CancellationToken cancellationToken)")]
public sealed class EtaEstimateSuccessTests
{
    private static void Result(EtaCaseFixture f, TransitFixture transit, EtaResult result)
    {
        Assert.Equal(EtaCaseFixture.Warehouse, result.WarehouseId); Assert.Equal(EtaCaseFixture.Retailer, result.RetailerId);
        Assert.Equal(1000, result.DistanceMeters); Assert.True(result.IsWithinServingDistance); Assert.Equal(200m, result.EstimatedCostAmount);
        Assert.Equal(7, result.ScheduleVersion); Assert.Equal(3, result.TransitTableVersion); Assert.Equal(4, result.DistanceVersion);
        Assert.Equal(EtaCaseFixture.Now, result.Breakdown.ReferenceAt); Assert.Equal(EtaCaseFixture.Now, result.Breakdown.AllocationRunAt);
        Assert.Equal(EtaCaseFixture.Now, result.Breakdown.PlanApprovedAt); Assert.Equal(0, result.Breakdown.WaitForRunMinutes);
        Assert.Equal(0, result.Breakdown.ApprovalMinutes); Assert.Equal(40, result.Breakdown.TransitMinutes); Assert.Equal(60, result.Breakdown.BufferMinutes);
        Assert.Equal(["Schedule", "Distance", "warehouse", "retailer"], f.Store.Calls); f.Tokens();
        var read = Assert.Single(transit.Store.Calls); Assert.Equal("FindEffectiveAtAsync", read.Method);
        Assert.Equal(EtaCaseFixture.Now, read.Argument); Assert.Equal(f.Token, read.Token);
        Assert.Equal(0, transit.Store.Saves); Assert.Empty(transit.Store.Added); Assert.Empty(transit.Store.Audits);
    }
    [Fact, Trait("CaseId", "ETA-ESTIMATE-09"), Trait("Classification", "N")]
    public async Task Scheduled_estimate_combines_preparation_handling_next_slot_transit_and_buffer()
    {
        using var f = new EtaCaseFixture(); using var transit = new TransitFixture(); transit.Seed(); f.Transit = transit.Store;
        var result = await f.Service.EstimateAsync(f.Request, f.Token); Result(f, transit, result);
        Assert.Equal(new DateTimeOffset(2027, 1, 31, 22, 0, 0, TimeSpan.Zero), result.Breakdown.PickingDoneAt);
        Assert.Equal(new DateTimeOffset(2027, 1, 31, 22, 15, 0, TimeSpan.Zero), result.Breakdown.ReadyToLoadAt);
        Assert.Equal(new DateTimeOffset(2027, 1, 31, 23, 0, 0, TimeSpan.Zero), result.Breakdown.DepartureAt);
        Assert.Equal(new DateTimeOffset(2027, 2, 1, 0, 40, 0, TimeSpan.Zero), result.EstimatedArrivalAt);
        Assert.Equal(240, result.Breakdown.PreparationMinutes); Assert.Equal(15, result.Breakdown.HandlingMinutes); Assert.Equal(45, result.Breakdown.WaitForDispatchSlotMinutes);
    }
    [Fact, Trait("CaseId", "ETA-ESTIMATE-10"), Trait("Classification", "N")]
    public async Task Departing_now_bypasses_preparation_handling_and_dispatch_slot_wait()
    {
        using var f = new EtaCaseFixture(); using var transit = new TransitFixture(); transit.Seed(); f.Transit = transit.Store;
        var result = await f.Service.EstimateAsync(f.Request with { DepartingNow = true }, f.Token); Result(f, transit, result);
        Assert.Equal(EtaCaseFixture.Now, result.Breakdown.PickingDoneAt); Assert.Equal(EtaCaseFixture.Now, result.Breakdown.ReadyToLoadAt);
        Assert.Equal(EtaCaseFixture.Now, result.Breakdown.DepartureAt);
        Assert.Equal(new DateTimeOffset(2027, 1, 31, 19, 40, 0, TimeSpan.Zero), result.EstimatedArrivalAt);
        Assert.Equal(0, result.Breakdown.PreparationMinutes); Assert.Equal(0, result.Breakdown.HandlingMinutes); Assert.Equal(0, result.Breakdown.WaitForDispatchSlotMinutes);
    }
}
