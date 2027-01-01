using FSCM.Application.Features.InternalTransfers;
using FSCM.Domain.Entities;
namespace FSCM.UnitTests.InternalTransfers;
internal sealed partial class TransferCaseStore : IInternalTransferStore
{
    public Task<IReadOnlyCollection<TransferView>> ListTransfersAsync(Guid userId, string role, Guid? warehouseId, string? status, CancellationToken cancellationToken) => throw new InvalidOperationException("Unexpected transfer dependency: ListTransfersAsync.");
}
