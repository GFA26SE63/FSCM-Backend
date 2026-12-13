using FSCM.Application.Features.Picking;

namespace FSCM.Persistence.WarehouseWork;

public sealed record WarehousePalletSummary(Guid Id, Guid WarehouseId, string Code, int Version, int CartonCount);
public sealed record WarehousePalletCarton(string Code, Guid BatchId, string BatchCode, string Sku, string Status, DateOnly ExpirationDate);
public sealed record WarehousePalletDetail(Guid Id, Guid WarehouseId, string Code, int Version, string ContentToken, WarehousePalletCarton[] Cartons);
public sealed record CreateWarehousePalletRequest(Guid OperationId, Guid WarehouseId);
public sealed record MoveWarehousePalletRequest(Guid OperationId, Guid WarehouseId, string? SourceCode, string DestinationCode,
    string? SourceToken, string DestinationToken, string[]? CartonCodes, bool MoveAll);

public sealed partial class WarehouseWorkService
{
    public Task<WarehousePalletSummary[]> WarehousePalletsAsync(Guid warehouseId, Guid actor, string role, CancellationToken ct)
        => throw PickingOperationException.NotFound("Warehouse pallet operations have been retired. Scan each carton directly.");

    public Task<WarehousePalletDetail> WarehousePalletDetailAsync(Guid warehouseId, string code, Guid actor, string role, CancellationToken ct)
        => throw PickingOperationException.NotFound("Warehouse pallet operations have been retired. Scan each carton directly.");

    public Task<WarehousePalletDetail> WarehousePalletByIdAsync(Guid id, Guid actor, string role, CancellationToken ct)
        => throw PickingOperationException.NotFound("Warehouse pallet operations have been retired. Scan each carton directly.");

    public Task<WarehousePalletDetail> CreateWarehousePalletAsync(CreateWarehousePalletRequest request, Guid actor, string role, CancellationToken ct)
        => throw PickingOperationException.NotFound("Warehouse pallet operations have been retired. Scan each carton directly.");

    public Task<WarehousePalletDetail> MoveWarehousePalletAsync(MoveWarehousePalletRequest request, Guid actor, string role, CancellationToken ct)
        => throw PickingOperationException.NotFound("Warehouse pallet operations have been retired. Scan each carton directly.");

}
