using FSCM.Application.Features.AllocationRuns;
using FSCM.Domain.Entities;
namespace FSCM.UnitTests.AllocationRuns;
internal sealed partial class AllocationPlanStore
{
    internal AllocationPlanVersion? ApprovedPlan;
    internal List<PickableAllocation> Pickable = [];
    internal List<RunPickingList> PickingLists = [];
    internal List<RunPickingGather> PickingGathers = [];
    internal List<RunPickingSplit> PickingSplits = [];
    public Task<AllocationPlanVersion?> FindApprovedPlanVersionAsync(Guid runId, CancellationToken ct)
    { Assert.Equal(AllocationRunReadFixture.Id, runId); Read(nameof(FindApprovedPlanVersionAsync), ct); return Task.FromResult(ApprovedPlan); }
    public Task<IReadOnlyCollection<PickableAllocation>> ListPickableAsync(Guid versionId, CancellationToken ct)
    { Assert.Equal(ApprovedPlan!.Id, versionId); Read(nameof(ListPickableAsync), ct); return Task.FromResult<IReadOnlyCollection<PickableAllocation>>(Pickable); }
    public Task<IReadOnlyCollection<RunPickingListView>> ListRunPickingListsAsync(Guid runId, CancellationToken ct)
    {
        Assert.Equal(AllocationRunReadFixture.Id, runId); Read(nameof(ListRunPickingListsAsync), ct);
        return Task.FromResult<IReadOnlyCollection<RunPickingListView>>(PickingLists.Where(x => x.AllocationRunId == runId).Select(row =>
            new RunPickingListView(row, PickingGathers.Where(g => g.RunPickingListId == row.Id).ToArray(),
                PickingSplits.Where(s => PickingGathers.Any(g => g.Id == s.RunPickingGatherId && g.RunPickingListId == row.Id)).ToArray())).ToArray());
    }
    public void AddRunPickingLists(IEnumerable<RunPickingList> rows) { Calls.Add(nameof(AddRunPickingLists)); PickingLists.AddRange(rows); }
    public void AddRunPickingGathers(IEnumerable<RunPickingGather> rows) { Calls.Add(nameof(AddRunPickingGathers)); PickingGathers.AddRange(rows); }
    public void AddRunPickingSplits(IEnumerable<RunPickingSplit> rows) { Calls.Add(nameof(AddRunPickingSplits)); PickingSplits.AddRange(rows); }
}
