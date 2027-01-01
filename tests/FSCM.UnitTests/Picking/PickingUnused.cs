using FSCM.Application.Features.Picking;
using FSCM.Domain.Entities;
namespace FSCM.UnitTests.Picking;
internal sealed partial class PickingCaseStore : IPickingStore
{
    public Task<string> NextQrCodeAsync(CancellationToken cancellationToken) => throw new InvalidOperationException("Unexpected picking dependency: NextQrCodeAsync.");
    public void AddList(PickingList list) => throw new InvalidOperationException("Unexpected picking dependency: AddList.");
    public void AddItem(PickingItem item) => throw new InvalidOperationException("Unexpected picking dependency: AddItem.");
    public void AddLabel(BatchQrLabel label) => throw new InvalidOperationException("Unexpected picking dependency: AddLabel.");
}
