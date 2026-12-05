using System.Data;
using FSCM.Application.Features.QrLabels;
using FSCM.Domain.Authorization;
using FSCM.Domain.Entities;
using FSCM.Persistence.DbContexts;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace FSCM.Persistence.QrLabels;

public sealed class QrLabelStore(AppDbContext dbContext) : IQrLabelStore
{
    public Task<bool> CanAccessWarehouseAsync(Guid userId, string role, Guid warehouseId, CancellationToken cancellationToken) =>
        role is SystemRoles.Admin or SystemRoles.Operator
            ? Task.FromResult(true)
            : ReportingScopeQueries.ManagedWarehouses(dbContext, userId).AnyAsync(item => item.Id == warehouseId, cancellationToken);

    public Task<QrLabelView?> FindByCodeAsync(string qrCode, CancellationToken cancellationToken) =>
        CreateViewQuery(dbContext.BatchQrLabelRecords.AsNoTracking().Where(item => item.QrCode == qrCode))
            .SingleOrDefaultAsync(cancellationToken);

    public Task<BatchQrLabel?> FindForUpdateAsync(string qrCode, CancellationToken cancellationToken) =>
        dbContext.BatchQrLabelRecords.SingleOrDefaultAsync(item => item.QrCode == qrCode, cancellationToken);

    public Task<QrLabelView?> FindByIdAsync(Guid id, CancellationToken cancellationToken) =>
        CreateViewQuery(dbContext.BatchQrLabelRecords.AsNoTracking().Where(item => item.Id == id))
            .SingleOrDefaultAsync(cancellationToken);

    public async Task<IReadOnlyCollection<QrLabelView>> ListAsync(
        Guid userId, string role, Guid? warehouseId, Guid? batchId, CancellationToken cancellationToken)
    {
        var labels = dbContext.BatchQrLabelRecords.AsNoTracking().AsQueryable();
        if (warehouseId.HasValue) labels = labels.Where(item => item.CurrentWarehouseId == warehouseId.Value);
        if (batchId.HasValue) labels = labels.Where(item => item.BatchId == batchId.Value);
        if (role is not (SystemRoles.Admin or SystemRoles.Operator))
            labels = labels.Where(item => ReportingScopeQueries.ManagedWarehouses(dbContext, userId).Select(w => w.Id).Contains(item.CurrentWarehouseId));
        return await CreateViewQuery(labels.OrderBy(item => item.QrCode)).ToArrayAsync(cancellationToken);
    }

    public async Task<IReadOnlyCollection<QrLabelView>> ListLineageAsync(Guid rootLabelId, CancellationToken cancellationToken) =>
        await CreateViewQuery(dbContext.BatchQrLabelRecords.AsNoTracking()
            .Where(item => item.Id == rootLabelId || item.RootLabelId == rootLabelId)
            .OrderBy(item => item.GeneratedAt).ThenBy(item => item.QrCode)).ToArrayAsync(cancellationToken);

    public async Task<IReadOnlyCollection<QrLabelEventView>> ListEventsAsync(Guid rootLabelId, CancellationToken cancellationToken) =>
        await (from labelEvent in dbContext.QrLabelEventRecords.AsNoTracking()
               join label in dbContext.BatchQrLabelRecords.AsNoTracking() on labelEvent.BatchQrLabelId equals label.Id
               join warehouse in dbContext.WarehouseRecords.AsNoTracking() on labelEvent.WarehouseId equals warehouse.Id
               where label.Id == rootLabelId || label.RootLabelId == rootLabelId
               orderby labelEvent.OccurredAt descending
               select new QrLabelEventView(labelEvent, warehouse.Code)).ToArrayAsync(cancellationToken);

    public Task<QrLabelEvent?> FindEventAsync(string operationKey, CancellationToken cancellationToken) =>
        dbContext.QrLabelEventRecords.AsNoTracking().SingleOrDefaultAsync(item => item.OperationKey == operationKey, cancellationToken);

    public Task<QrLabelEvent?> FindLatestEventAsync(Guid labelId, CancellationToken cancellationToken) =>
        dbContext.QrLabelEventRecords.AsNoTracking().Where(item => item.BatchQrLabelId == labelId)
            .OrderByDescending(item => item.OccurredAt).FirstOrDefaultAsync(cancellationToken);

    public Task<Batch?> FindBatchAsync(Guid batchId, CancellationToken cancellationToken) =>
        dbContext.BatchRecords.AsNoTracking().SingleOrDefaultAsync(item => item.Id == batchId, cancellationToken);

    public Task<Guid?> FindGoodsReceiptIdForBatchAsync(Guid batchId, CancellationToken cancellationToken) =>
        (from batch in dbContext.BatchRecords.AsNoTracking()
         where batch.Id == batchId && batch.GoodsReceiptLineId != null
         join line in dbContext.GoodsReceiptLineRecords.AsNoTracking() on batch.GoodsReceiptLineId equals line.Id
         select (Guid?)line.GoodsReceiptId).SingleOrDefaultAsync(cancellationToken);

    public Task<InventoryBalance?> FindBalanceAsync(Guid batchId, CancellationToken cancellationToken) =>
        dbContext.InventoryBalanceRecords.AsTracking().SingleOrDefaultAsync(item => item.BatchId == batchId, cancellationToken);

    public Task<decimal> SumActiveQuantityAsync(Guid batchId, CancellationToken cancellationToken)
    {
        // ConfirmIssue deducts physical stock before Dispatch changes Picked to InTransit.
        // Those labels belong to the issued shipment, not to the stock still in the warehouse.
        var issuedLabels =
            from picked in dbContext.QrLabelEventRecords
            join list in dbContext.PickingListRecords on picked.ReferenceCode equals list.PickingCode
            join shipment in dbContext.ShipmentRecords on list.Id equals shipment.PickingListId
            where picked.EventType == QrLabelEventTypes.Picked && shipment.IssuedAt != null &&
                  picked.WarehouseId == shipment.WarehouseId
            select picked.BatchQrLabelId;

        return dbContext.BatchQrLabelRecords.AsNoTracking()
            .Where(item => item.BatchId == batchId &&
                           (item.Status == QrLabelStatuses.Available ||
                            item.Status == QrLabelStatuses.Picked && !issuedLabels.Contains(item.Id)))
            .SumAsync(item => item.Quantity, cancellationToken);
    }

    public async Task<string> NextQrCodeAsync(CancellationToken cancellationToken)
    {
        var connection = dbContext.Database.GetDbConnection();
        var openedHere = connection.State != ConnectionState.Open;
        if (openedHere) await connection.OpenAsync(cancellationToken);
        try
        {
            await using var command = connection.CreateCommand();
            command.CommandText = "SELECT nextval('\"QrLabelCodeSequence\"');";
            var number = Convert.ToInt64(await command.ExecuteScalarAsync(cancellationToken));
            return $"TEM-{number:000000}";
        }
        finally
        {
            if (openedHere) await connection.CloseAsync();
        }
    }

    public void AddLabel(BatchQrLabel label) => dbContext.BatchQrLabelRecords.Add(label);
    public void AddEvent(QrLabelEvent labelEvent) => dbContext.QrLabelEventRecords.Add(labelEvent);

    public async Task SaveChangesAsync(CancellationToken cancellationToken)
    {
        try
        {
            // New root labels consume the unlabelled capacity read by GenerateAsync.
            // Tie that capacity snapshot to the insert so stocktakes/issues cannot race it.
            foreach (var batchId in dbContext.ChangeTracker.Entries<BatchQrLabel>()
                .Where(e => e.State == EntityState.Added && e.Entity.ParentLabelId == null)
                .Select(e => e.Entity.BatchId).Distinct())
            {
                var balance = dbContext.ChangeTracker.Entries<InventoryBalance>()
                    .SingleOrDefault(e => e.Entity.BatchId == batchId)?.Entity
                    ?? throw QrLabelOperationException.Conflict("Reload the inventory snapshot before generating QR labels.");
                balance.Version++;
            }
            await dbContext.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateConcurrencyException)
        {
            throw QrLabelOperationException.Conflict("QR label was changed by another operation. Refresh and retry.");
        }
        catch (DbUpdateException exception) when (exception.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation })
        {
            throw QrLabelOperationException.Conflict("A QR label operation with the same identifier already exists.");
        }
    }

    private IQueryable<QrLabelView> CreateViewQuery(IQueryable<BatchQrLabel> labels) =>
        from label in labels
        join batch in dbContext.BatchRecords.AsNoTracking() on label.BatchId equals batch.Id
        join warehouse in dbContext.WarehouseRecords.AsNoTracking() on label.CurrentWarehouseId equals warehouse.Id
        join product in dbContext.ProductRecords.AsNoTracking() on batch.ProductId equals product.Id
        join parent in dbContext.BatchQrLabelRecords.AsNoTracking() on label.ParentLabelId equals parent.Id into parents
        from parent in parents.DefaultIfEmpty()
        join root in dbContext.BatchQrLabelRecords.AsNoTracking() on label.RootLabelId equals root.Id into roots
        from root in roots.DefaultIfEmpty()
        join receipt in dbContext.GoodsReceiptRecords.AsNoTracking() on label.GoodsReceiptId equals receipt.Id into receipts
        from receipt in receipts.DefaultIfEmpty()
        join currentPallet in dbContext.Set<WarehousePallet>().AsNoTracking()
            on new { Id = label.CurrentPalletId, WarehouseId = label.CurrentWarehouseId }
            equals new { Id = (Guid?)currentPallet.Id, currentPallet.WarehouseId } into currentPallets
        from currentPallet in currentPallets.DefaultIfEmpty()
        join factoryCarton in dbContext.Set<FactoryCarton>().AsNoTracking()
            on (root == null ? label.QrCode : root.QrCode) equals factoryCarton.Code into factoryCartons
        from factoryCarton in factoryCartons.DefaultIfEmpty()
        join originalPallet in dbContext.Set<FactoryPallet>().AsNoTracking()
            on factoryCarton.PalletId equals originalPallet.Id into originalPallets
        from originalPallet in originalPallets.DefaultIfEmpty()
        select new QrLabelView(label, batch, warehouse, product,
            parent == null ? null : parent.QrCode, root == null ? label.QrCode : root.QrCode,
            receipt == null ? null : receipt.ReceiptCode,
            currentPallet == null ? null : currentPallet.Code, originalPallet == null ? null : originalPallet.Code);
}
