namespace FSCM.API.GraphQL;

public sealed record TransferDispatchGoodsResult(string DocumentCode, Guid WarehouseId,
    TransferDispatchGoodsLine[] Lines, TransferDispatchGoodsCarton[] Cartons);

public sealed record TransferDispatchGoodsLine(Guid Id, Guid ProductId, string Sku, string ProductName, decimal Quantity);

public sealed record TransferDispatchGoodsCarton(Guid Id, Guid LineId, string CartonId, DateTimeOffset? ScannedAt);
