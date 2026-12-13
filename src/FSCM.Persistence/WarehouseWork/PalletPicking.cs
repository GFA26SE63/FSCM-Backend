using FSCM.Application.Features.Picking;

namespace FSCM.Persistence.WarehouseWork;

public sealed record PickWarehousePalletRequest(Guid OperationId, string PalletCode, string ContentToken,
    string Mode, int Quantity, string[]? ExcludedCartonCodes, int ExpectedVersion);

public sealed partial class WarehouseWorkService
{
    public Task<WarehousePalletDetail> PickingPalletAsync(Guid documentId, string code, Guid actor, string role, CancellationToken ct)
        => throw PickingOperationException.NotFound("Pallet picking has been retired. Scan each carton directly.");

    public Task<Guid> PickWarehousePalletAsync(Guid documentId, PickWarehousePalletRequest request, Guid actor, string role, CancellationToken ct)
        => throw PickingOperationException.NotFound("Pallet picking has been retired. Scan each carton directly.");
}
