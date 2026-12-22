using System.Data;
using System.Text.Json;
using FSCM.Persistence.WarehouseWork;
using FSCM.Application.Features.InternalTransfers;
using FSCM.Application.Features.Inventory;
using FSCM.Application.Features.Picking;
using FSCM.Application.Features.QrLabels;
using FSCM.Application.Features.Shipments;
using FSCM.Domain.Authorization;
using FSCM.Domain.Entities;
using FSCM.Persistence.DbContexts;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace FSCM.Persistence.Shipments;

public sealed partial class ShipmentStore(AppDbContext dbContext) : IShipmentStore
{
    public async Task<BusyTransportResult> ListBusyTransportAsync(CancellationToken ct, Guid actorId, string scopeProfile)
    {
        var shipments = await TransportOccupancy.Shipments(dbContext).AsNoTracking()
            .Where(item => scopeProfile == SystemRoles.Admin || scopeProfile == SystemRoles.Operator ||
                 ReportingScopeQueries.ManagedWarehouses(dbContext, actorId).Any(w => w.Id == item.WarehouseId))
            .Select(item => new { item.DriverId, item.VehicleId }).ToArrayAsync(ct);
        var transfers = await dbContext.WarehouseTransferRecords.AsNoTracking()
            .Where(item => item.Status == InternalTransferStatuses.InTransit &&
                (scopeProfile == SystemRoles.Admin || scopeProfile == SystemRoles.Operator ||
                 ReportingScopeQueries.ManagedWarehouses(dbContext, actorId).Any(w => w.Id == item.SourceWarehouseId)))
            .Select(item => new { item.DriverId, item.VehicleId }).ToArrayAsync(ct);
        var active = shipments.Concat(transfers).ToArray();
        return new BusyTransportResult(
            active.Where(item => item.DriverId.HasValue).Select(item => item.DriverId!.Value).Distinct().ToArray(),
            active.Where(item => item.VehicleId.HasValue).Select(item => item.VehicleId!.Value).Distinct().ToArray());
    }

    public Task<bool> IsDocumentControlledPickingAsync(Guid pickingListId, CancellationToken ct) =>
        dbContext.WarehouseDocumentLines.AnyAsync(l => l.PickingListId == pickingListId &&
            dbContext.WarehouseDocuments.Any(d => d.Id == l.DocumentId && d.Reason == "Order" &&
                (d.Kind == "Request" && d.Status != "Cancelled" || d.Kind == "Issue" || d.Kind == "Picking")), ct);
    public Task<bool> HasWarehouseReturnAsync(Guid shipmentId, CancellationToken ct) =>
        dbContext.Set<WarehouseReturnReceipt>().AnyAsync(row => (row.SourceKind == "Delivery" || row.SourceKind == "DeliveryLoss") && row.SourceId == shipmentId, ct);
    public Task<DeliveryWarehouseReturnSummary[]> ListWarehouseReturnsAsync(Guid[] shipmentIds, CancellationToken ct) =>
        dbContext.Set<WarehouseReturnReceipt>().AsNoTracking().Where(row => (row.SourceKind == "Delivery" || row.SourceKind == "DeliveryLoss") && shipmentIds.Contains(row.ShipmentId))
            .Select(row => new DeliveryWarehouseReturnSummary(row.Id, row.ShipmentId, row.Code, row.Status, row.ReceivedQuantity,
                row.Version, row.PostedAt, row.SettlementAt, row.DebtOffsetAmount, row.RefundAmount, row.RefundId, row.SourceKind, row.ExpectedQuantity)).ToArrayAsync(ct);
    public async Task<DeliveryLossReport?> GetLossReportAsync(Guid documentId, CancellationToken ct)
    {
        var report = await (from receipt in dbContext.Set<WarehouseReturnReceipt>().AsNoTracking()
                            join audit in dbContext.AuditLogRecords.AsNoTracking() on receipt.Id equals audit.EntityId
                            where receipt.Id == documentId && receipt.SourceKind == "DeliveryLoss" &&
                                audit.EntityName == nameof(WarehouseReturnReceipt) && audit.Action == "DeliveryLossReported"
                            select new { receipt.CartonsJson, audit.Reason, audit.NewValues }).SingleOrDefaultAsync(ct);
        if (report is null) return null;
        using var values = JsonDocument.Parse(report.NewValues ?? "{}");
        var evidence = values.RootElement.TryGetProperty("Evidence", out var item) ? item.GetString() : null;
        var cartons = JsonSerializer.Deserialize<WarehouseReturnCarton[]>(report.CartonsJson) ?? [];
        return new DeliveryLossReport(report.Reason, evidence, cartons.Select(carton => carton.QrCode).ToArray());
    }

    public Task<bool> CanAccessWarehouseAsync(Guid userId, string role, Guid warehouseId, CancellationToken cancellationToken) =>
        role is SystemRoles.Admin or SystemRoles.Operator
            ? Task.FromResult(true)
            : ReportingScopeQueries.ManagedWarehouses(dbContext, userId).AnyAsync(item => item.Id == warehouseId, cancellationToken);

    public Task<bool> CanViewOrderAsync(Guid orderId, Guid userId, string role, CancellationToken cancellationToken) =>
        role is SystemRoles.Admin or SystemRoles.Operator
            ? Task.FromResult(true)
            : ReportingScopeQueries.ShipmentOrders(dbContext, userId, role)
                .AnyAsync(order => order.Id == orderId, cancellationToken);
    public async Task<IReadOnlyCollection<ShipmentView>> ListAsync(
        Guid userId, string role, Guid? orderId, Guid? warehouseId, string? status, CancellationToken cancellationToken)
    {
        var query = dbContext.ShipmentRecords.AsNoTracking().AsQueryable();
        if (orderId.HasValue) query = query.Where(item => item.SalesOrderId == orderId.Value);
        if (warehouseId.HasValue) query = query.Where(item => item.WarehouseId == warehouseId.Value);
        if (!string.IsNullOrWhiteSpace(status)) query = query.Where(item => item.Status == status);
        query = ApplyRoleScope(query, userId, role);
        var shipments = await query.OrderByDescending(item => item.CreatedAt).ToArrayAsync(cancellationToken);
        var results = new List<ShipmentView>(shipments.Length);
        foreach (var shipment in shipments)
        {
            var view = await LoadAsync(shipment, cancellationToken);
            if (view is not null) results.Add(view);
        }
        return results;
    }

    public async Task<ShipmentView?> FindByIdAsync(Guid id, bool forUpdate, CancellationToken cancellationToken)
    {
        var query = dbContext.ShipmentRecords.Where(item => item.Id == id);
        if (!forUpdate) query = query.AsNoTracking();
        var shipment = await query.SingleOrDefaultAsync(cancellationToken);
        return shipment is null ? null : await LoadAsync(shipment, cancellationToken);
    }

    public async Task<ShipmentView?> FindByReceiptOperationKeyAsync(
        string operationKey, CancellationToken cancellationToken)
    {
        var shipmentId = await dbContext.ReceiptConfirmationRecords.AsNoTracking()
            .Where(item => item.OperationKey == operationKey && item.ShipmentId != null)
            .Select(item => item.ShipmentId).SingleOrDefaultAsync(cancellationToken);
        return shipmentId.HasValue
            ? await FindByIdAsync(shipmentId.Value, false, cancellationToken)
            : null;
    }

    public Task<SalesOrder?> FindOrderForUpdateAsync(Guid orderId, CancellationToken cancellationToken) =>
        dbContext.SalesOrderRecords.SingleOrDefaultAsync(item => item.Id == orderId, cancellationToken);

    public async Task<IReadOnlyCollection<ShipmentLabelView>> ListLabelsAsync(
        Guid shipmentId, bool forUpdate, CancellationToken cancellationToken)
    {
        var replacement = await dbContext.ShipmentRecords.AsNoTracking().Where(row => row.Id == shipmentId && (row.ReplacementCaseId != null || row.RetryOfShipmentId != null))
            .Select(row => row.ShipmentCode).SingleOrDefaultAsync(cancellationToken);
        if (replacement is not null)
        {
            var labelIds = dbContext.QrLabelEventRecords.Where(row => row.EventType == QrLabelEventTypes.Issued && row.ReferenceCode == replacement)
                .Select(row => row.BatchQrLabelId);
            var replacementLabels = dbContext.BatchQrLabelRecords.Where(row => labelIds.Contains(row.Id));
            if (!forUpdate) replacementLabels = replacementLabels.AsNoTracking();
            return await replacementLabels.OrderBy(row => row.QrCode).Select(row => new ShipmentLabelView(row, row.BatchId))
                .ToArrayAsync(cancellationToken);
        }
        var shipmentInfo = await (
            from shipment in dbContext.ShipmentRecords.AsNoTracking()
            join list in dbContext.PickingListRecords.AsNoTracking()
                on shipment.PickingListId equals list.Id
            join order in dbContext.SalesOrderRecords.AsNoTracking()
                on shipment.SalesOrderId equals order.Id
            where shipment.Id == shipmentId
            select new { list.PickingCode, PickingListId = list.Id, order.OrderCode, shipment.WarehouseId })
            .SingleOrDefaultAsync(cancellationToken);
        if (shipmentInfo is null) return [];

        if (await IsDocumentControlledPickingAsync(shipmentInfo.PickingListId, cancellationToken))
        {
            var activeIds = from c in dbContext.WarehouseDocumentCartons
                            join l in dbContext.WarehouseDocumentLines on c.LineId equals l.Id
                            join d in dbContext.WarehouseDocuments on c.DocumentId equals d.Id
                            where l.PickingListId == shipmentInfo.PickingListId && c.ScannedAt != null &&
                                (d.Kind == "Picking" || d.Kind == "Issue") && d.Status != "Cancelled"
                            select c.LabelId;
            var activeLabels = dbContext.BatchQrLabelRecords.Where(l => activeIds.Contains(l.Id));
            if (!forUpdate) activeLabels = activeLabels.AsNoTracking();
            return (await activeLabels.OrderBy(l => l.QrCode).ToArrayAsync(cancellationToken))
                .Select(l => new ShipmentLabelView(l, l.BatchId)).ToArray();
        }
        var ids = await (
            from labelEvent in dbContext.QrLabelEventRecords.AsNoTracking()
            join label in dbContext.BatchQrLabelRecords.AsNoTracking()
                on labelEvent.BatchQrLabelId equals label.Id
            where ((labelEvent.EventType == QrLabelEventTypes.Picked &&
                    labelEvent.ReferenceCode == shipmentInfo.PickingCode) ||
                   (labelEvent.EventType == QrLabelEventTypes.Dispatched &&
                    labelEvent.ReferenceCode == shipmentInfo.OrderCode)) &&
                  label.CurrentWarehouseId == shipmentInfo.WarehouseId
            select labelEvent.BatchQrLabelId).Distinct().ToArrayAsync(cancellationToken);
        var query = dbContext.BatchQrLabelRecords.Where(item => ids.Contains(item.Id));
        if (!forUpdate) query = query.AsNoTracking();
        return (await query.OrderBy(item => item.QrCode).ToArrayAsync(cancellationToken))
            .Select(item => new ShipmentLabelView(item, item.BatchId)).ToArray();
    }

    public async Task<IReadOnlyCollection<ExpectedWarehousePart>> ListExpectedWarehousesAsync(
        Guid orderId, CancellationToken cancellationToken)
    {
        var rows = await (
                from list in dbContext.PickingListRecords.AsNoTracking()
                join po in dbContext.PurchaseOrderRecords.AsNoTracking()
                    on list.PurchaseOrderId equals po.Id
                join warehouse in dbContext.WarehouseRecords.AsNoTracking()
                    on list.WarehouseId equals warehouse.Id
                where (list.ExecutionOrderId ?? po.SalesOrderId) == orderId && dbContext.PickingItemRecords.Any(item =>
                    item.PickingListId == list.Id && item.Status != "Cancelled")
                select new
                {
                    list.WarehouseId,
                    WarehouseCode = warehouse.Code,
                    list.PickingCode,
                    list.Status
                })
            .Distinct()
            .ToArrayAsync(cancellationToken);

        return rows
            .Select(row => new ExpectedWarehousePart(
                row.WarehouseId, row.WarehouseCode, row.PickingCode, row.Status))
            .ToArray();
    }

    public async Task<IReadOnlyCollection<PendingShipmentSource>> ListPendingSourcesAsync(
        Guid? orderId, CancellationToken cancellationToken)
    {
        var query =
            from list in dbContext.PickingListRecords.AsNoTracking()
            where list.Status == PickingListStatuses.Completed
            join po in dbContext.PurchaseOrderRecords.AsNoTracking() on list.PurchaseOrderId equals po.Id
            join item in dbContext.PickingItemRecords.AsNoTracking() on list.Id equals item.PickingListId
            select new { list.Id, list.WarehouseId, SalesOrderId = list.ExecutionOrderId ?? po.SalesOrderId, item.PickedQuantity };
        if (orderId.HasValue) query = query.Where(row => row.SalesOrderId == orderId.Value);

        var rows = await query.ToArrayAsync(cancellationToken);
        var grouped = rows
            .GroupBy(row => new { RunPickingListId = row.Id, row.WarehouseId, row.SalesOrderId })
            .Select(group => new PendingShipmentSource(
                group.Key.RunPickingListId, group.Key.SalesOrderId, group.Key.WarehouseId,
                group.Sum(row => row.PickedQuantity)))
            .ToArray();

        var results = new List<PendingShipmentSource>(grouped.Length);
        foreach (var source in grouped)
        {
            var exists = await dbContext.ShipmentRecords.AsNoTracking().AnyAsync(shipment =>
                shipment.SalesOrderId == source.SalesOrderId &&
                shipment.WarehouseId == source.WarehouseId && shipment.ReplacementCaseId == null && shipment.RetryOfShipmentId == null, cancellationToken);
            if (!exists) results.Add(source);
        }
        return results;
    }

    public async Task<string> NextShipmentCodeAsync(CancellationToken cancellationToken)
    {
        var connection = dbContext.Database.GetDbConnection();
        var openedHere = connection.State != ConnectionState.Open;
        if (openedHere) await connection.OpenAsync(cancellationToken);
        try
        {
            await using var command = connection.CreateCommand();
            command.CommandText = "SELECT nextval('\"ShipmentCodeSequence\"');";
            var number = Convert.ToInt64(await command.ExecuteScalarAsync(cancellationToken));
            return $"SHIP-{number:000000}";
        }
        finally
        {
            if (openedHere) await connection.CloseAsync();
        }
    }

    public async Task<IReadOnlyCollection<Shipment>> ListByOrderAsync(Guid orderId, CancellationToken cancellationToken) =>
        await dbContext.ShipmentRecords.AsNoTracking()
            .Where(item => item.SalesOrderId == orderId && item.ReplacementCaseId == null && item.RetryOfShipmentId == null)
            .OrderBy(item => item.ShipmentCode).ToArrayAsync(cancellationToken);

    public Task<Shipment[]> ListRedeliveriesAsync(Guid shipmentId, CancellationToken ct) =>
        dbContext.ShipmentRecords.AsNoTracking().Where(row => row.RetryOfShipmentId == shipmentId).ToArrayAsync(ct);

    public async Task<bool> CompleteRedeliveryAsync(Shipment retry, DateTimeOffset now, CancellationToken ct)
    {
        var root = await dbContext.ShipmentRecords.SingleAsync(row => row.Id == retry.RetryOfShipmentId, ct);
        if (root.Status != ShipmentStatuses.Exception)
            throw ShipmentOperationException.Conflict("Phần giao gốc đã được chốt.");
        var earlier = await dbContext.ShipmentRecords.AsNoTracking()
            .Where(row => row.RetryOfShipmentId == root.Id && row.Id != retry.Id).SumAsync(row => row.ReceivedQuantity, ct);
        var received = root.ReceivedQuantity + earlier + retry.ReceivedQuantity;
        root.Version++;
        root.UpdatedAt = now;
        if (received != root.TotalQuantity) return false;
        root.ReceivedQuantity = received;
        root.ReceivedAt = now;
        root.Status = ShipmentStatuses.Received;
        root.ExceptionReason = null;
        return true;
    }

    public Task<Driver?> FindDriverAsync(Guid id, CancellationToken cancellationToken) =>
        dbContext.DriverRecords.AsNoTracking().SingleOrDefaultAsync(item => item.Id == id, cancellationToken);

    public async Task UpdateReplacementAsync(Guid replacementId, bool received, DateTimeOffset now, CancellationToken ct)
    {
        var replacement = await dbContext.Set<ReplacementCase>().SingleAsync(row => row.Id == replacementId, ct);
        replacement.UpdatedAt = now;
        replacement.Version++;
        if (!received)
        {
            replacement.Status = "Shipped";
            replacement.ShippedAt = now;
            return;
        }
        var claim = await dbContext.ReceiptDiscrepancyRecords.SingleAsync(row => row.Id == replacement.ReceiptDiscrepancyId, ct);
        var target = claim.ZeroCollectionWaived ? claim.ApprovedQuantity ?? 0
            : claim.HandledQuantity ?? claim.ApprovedQuantity ?? 0;
        var shipments = await dbContext.ShipmentRecords.Where(row => row.ReplacementCaseId == replacementId).ToArrayAsync(ct);
        if (shipments.Sum(row => row.ReceivedQuantity) < target)
        {
            replacement.Status = "Approved";
            return;
        }
        replacement.Status = "Received";
        replacement.ReceivedAt = now;
        claim.Status = "Resolved";
        claim.ResolvedAt = now;
        claim.Version++;
    }

    public Task<Vehicle?> FindVehicleAsync(Guid id, CancellationToken cancellationToken) =>
        dbContext.VehicleRecords.AsNoTracking().SingleOrDefaultAsync(item => item.Id == id, cancellationToken);

    public Task<bool> IsTransportResourceBusyAsync(Guid driverId, Guid vehicleId, Guid? excludedShipmentId, CancellationToken cancellationToken) =>
        TransportOccupancy.IsBusyAsync(dbContext, driverId, vehicleId, excludedShipmentId, null, cancellationToken);

    /// <summary>
    /// What one shipment takes out of stock, traced back from the picking split to the hold that
    /// paid for it: split -> plan price -> run allocation -> reservation.
    ///
    /// The chain matters. Deducting a reserved total by batch would happily consume a hold placed
    /// for a different order that happens to share the batch; following the allocation row means
    /// the quantity that leaves is the quantity this order was granted.
    ///
    /// Balances and holds are tracked, because the caller is about to change them.
    /// </summary>
    public async Task<IReadOnlyCollection<ShipmentIssueRow>> ListIssuableAsync(
        Guid shipmentId, CancellationToken cancellationToken)
    {
        var shipment = await dbContext.ShipmentRecords.AsNoTracking()
            .SingleOrDefaultAsync(item => item.Id == shipmentId, cancellationToken);
        if (shipment is null) return [];

        if (!shipment.PickingListId.HasValue) return [];
        var parts = await (
            from item in dbContext.PickingItemRecords.AsNoTracking()
            where item.PickingListId == shipment.PickingListId.Value
            join allocation in dbContext.AllocationRecords.AsNoTracking()
                on item.AllocationId equals allocation.Id
            select new { BatchId = item.SourceBatchId, item.PickedQuantity, AllocationId = allocation.Id })
            .ToArrayAsync(cancellationToken);
        if (parts.Length == 0) return [];

        var batchIds = parts.Select(item => item.BatchId).Distinct().ToArray();
        var allocationIds = parts.Select(item => item.AllocationId).Distinct().ToArray();

        var batches = await dbContext.BatchRecords.AsTracking()
            .Where(item => batchIds.Contains(item.Id))
            .ToDictionaryAsync(item => item.Id, cancellationToken);
        var balances = await dbContext.InventoryBalanceRecords
            .Where(item => batchIds.Contains(item.BatchId))
            .ToDictionaryAsync(item => item.BatchId, cancellationToken);
        var holds = await dbContext.ReservationRecords
            .Where(item => item.AllocationId != null
                           && allocationIds.Contains(item.AllocationId!.Value)
                           && item.Status == ReservationStatuses.Active)
            .ToArrayAsync(cancellationToken);

        return parts
            .GroupBy(item => item.BatchId)
            .Where(group => batches.ContainsKey(group.Key) && balances.ContainsKey(group.Key))
            .Select(group => new ShipmentIssueRow(
                group.Key,
                group.Sum(item => item.PickedQuantity),
                batches[group.Key],
                balances[group.Key],
                holds.Where(hold => hold.AllocationId.HasValue && group.Select(item => item.AllocationId)
                    .Contains(hold.AllocationId.Value)).ToArray()))
            .ToArray();
    }

    public void AddInventoryTransaction(InventoryTransaction transaction) =>
        dbContext.InventoryTransactionRecords.Add(transaction);

    public void AddShipment(Shipment shipment) => dbContext.ShipmentRecords.Add(shipment);
    public void AddReceipt(ReceiptConfirmation receipt) => dbContext.ReceiptConfirmationRecords.Add(receipt);
    public Task SyncDeliveryStatusAsync(Guid root, DateTimeOffset now, CancellationToken ct) =>
        DeliveryWaves.DeliveryBillingReader.SyncPurchaseAsync(dbContext, root, now, ct);

    public async Task SettleReceiptAsync(Guid orderId, Guid actor, DateTimeOffset now, CancellationToken ct)
    {
        await DeliveryInvoiceWriter.SettleAsync(dbContext, orderId, actor, now, ct);
        var root = await dbContext.SalesOrderRecords.Where(o => o.Id == orderId)
            .Select(o => o.ParentSalesOrderId).SingleAsync(ct);
        if (root.HasValue)
            await Orders.DemandOrderLifecycle.ReconcileAsync(dbContext, root.Value, actor, now, ct);
    }

    public void AddReceiptLine(ReceiptConfirmationItem line) => dbContext.ReceiptConfirmationItemRecords.Add(line);
    public void AddReceiptQrLabel(ReceiptConfirmationQrLabel qrLabel) =>
        dbContext.ReceiptConfirmationQrLabelRecords.Add(qrLabel);
    public void AddLabelEvent(QrLabelEvent labelEvent) => dbContext.QrLabelEventRecords.Add(labelEvent);
    public void AddOrderHistory(OrderStatusHistory history) => dbContext.OrderStatusHistoryRecords.Add(history);

    public async Task SaveChangesAsync(CancellationToken cancellationToken)
    {
        try
        {
            await dbContext.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateConcurrencyException)
        {
            throw ShipmentOperationException.Conflict("Shipment changed concurrently. Refresh and retry.");
        }
        catch (DbUpdateException exception) when (
            exception.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation })
        {
            throw ShipmentOperationException.Conflict("A shipment already exists for this order and warehouse.");
        }
    }

    public async Task ExecuteInTransactionAsync(
        Func<CancellationToken, Task> operation, CancellationToken cancellationToken)
    {
        if (dbContext.Database.CurrentTransaction is not null)
        {
            await operation(cancellationToken);
            return;
        }
        var strategy = dbContext.Database.CreateExecutionStrategy();
        await strategy.ExecuteAsync(async () =>
        {
            dbContext.ChangeTracker.Clear();
            await using var transaction = await dbContext.Database.BeginTransactionAsync(cancellationToken);
            try
            {
                await operation(cancellationToken);
                await transaction.CommitAsync(cancellationToken);
            }
            catch
            {
                await transaction.RollbackAsync(cancellationToken);
                throw;
            }
        });
    }

    public void ClearTracking() => dbContext.ChangeTracker.Clear();

    private IQueryable<Shipment> ApplyRoleScope(IQueryable<Shipment> query, Guid userId, string role) => role switch
    {
        SystemRoles.Admin or SystemRoles.Operator => query,
        SystemRoles.Sales => query.Where(item => dbContext.SalesOrderRecords.Any(order =>
            order.Id == item.SalesOrderId && order.CreatedByUserId == userId)),
        SystemRoles.SalesManager => query.Where(item => dbContext.SalesOrderRecords.Any(order =>
            order.Id == item.SalesOrderId && ReportingScopeQueries.ManagedGroups(dbContext, userId).Select(g => g.Id).Contains(order.SalesGroupId))),
        SystemRoles.WarehouseKeeper => query.Where(item => ReportingScopeQueries.ManagedWarehouses(dbContext, userId).Select(w => w.Id).Contains(item.WarehouseId)),
        SystemRoles.Retailer => query.Where(item => dbContext.SalesOrderRecords.Any(order =>
            order.Id == item.SalesOrderId && dbContext.RetailerRecords.Any(retailer =>
                retailer.Id == order.RetailerId && retailer.UserAccountId == userId))),
        _ => query.Where(_ => false)
    };

    private async Task<ShipmentView?> LoadAsync(Shipment shipment, CancellationToken cancellationToken)
    {
        var order = await dbContext.SalesOrderRecords.AsNoTracking()
            .SingleOrDefaultAsync(item => item.Id == shipment.SalesOrderId, cancellationToken);
        if (order is null) return null;
        var warehouse = await dbContext.WarehouseRecords.AsNoTracking()
            .SingleOrDefaultAsync(item => item.Id == shipment.WarehouseId, cancellationToken);
        if (warehouse is null) return null;
        var pickingCode = await dbContext.PickingListRecords.AsNoTracking()
            .Where(item => shipment.PickingListId.HasValue && item.Id == shipment.PickingListId.Value)
            .Select(item => item.PickingCode)
            .SingleOrDefaultAsync(cancellationToken) ?? string.Empty;

        var lines = await (
            from item in dbContext.PickingItemRecords.AsNoTracking()
            where shipment.PickingListId.HasValue && item.PickingListId == shipment.PickingListId.Value
            join allocation in dbContext.AllocationRecords.AsNoTracking()
                on item.AllocationId equals allocation.Id
            join line in dbContext.SalesOrderLineRecords.AsNoTracking()
                on allocation.SalesOrderLineId equals line.Id
            join batch in dbContext.BatchRecords.AsNoTracking()
                on item.SourceBatchId equals batch.Id
            orderby line.LineNumber, batch.BatchCode
            select new ShipmentLineView(
                line.Id, line.LineNumber, line.ProductId, line.SkuSnapshot, line.ProductNameSnapshot,
                batch.Id, batch.BatchCode, item.PickedQuantity,
                allocation.AllocatedQuantity == 0 ? 0 : allocation.NetAmount / allocation.AllocatedQuantity,
                allocation.AllocatedQuantity == 0 ? 0 : allocation.NetAmount / allocation.AllocatedQuantity * item.PickedQuantity))
            .ToArrayAsync(cancellationToken);

        if (shipment.ReplacementCaseId is { } replacementId)
        {
            var original = await (from replacement in dbContext.Set<ReplacementCase>().AsNoTracking()
                                  join item in dbContext.ReceiptDiscrepancyItemRecords on replacement.ReceiptDiscrepancyId equals item.ReceiptDiscrepancyId
                                  join allocation in dbContext.AllocationRecords on item.AllocationId equals allocation.Id
                                  join line in dbContext.SalesOrderLineRecords on allocation.SalesOrderLineId equals line.Id
                                  where replacement.Id == replacementId select line).SingleAsync(cancellationToken);
            var labels = await ListLabelsAsync(shipment.Id, false, cancellationToken);
            var batchIds = labels.Select(row => row.BatchId).Distinct().ToArray();
            var codes = await dbContext.BatchRecords.Where(row => batchIds.Contains(row.Id))
                .ToDictionaryAsync(row => row.Id, row => row.BatchCode, cancellationToken);
            lines = labels.GroupBy(row => row.BatchId).Select(group => new ShipmentLineView(original.Id, original.LineNumber, original.ProductId,
                original.SkuSnapshot, original.ProductNameSnapshot, group.Key, codes[group.Key], group.Sum(row => row.Label.Quantity), 0, 0)).ToArray();
        }
        else if (shipment.RetryOfShipmentId.HasValue)
        {
            var labels = await ListLabelsAsync(shipment.Id, false, cancellationToken);
            var batchIds = labels.Select(row => row.BatchId).Distinct().ToArray();
            var batches = await dbContext.BatchRecords.Where(row => batchIds.Contains(row.Id)).ToDictionaryAsync(row => row.Id, cancellationToken);
            var orderLines = await dbContext.SalesOrderLineRecords.Where(row => row.SalesOrderId == order.Id).ToArrayAsync(cancellationToken);
            lines = labels.GroupBy(row => row.BatchId).Select(group =>
            {
                var batch = batches[group.Key];
                var line = orderLines.Single(row => row.ProductId == batch.ProductId);
                return new ShipmentLineView(line.Id, line.LineNumber, line.ProductId, line.SkuSnapshot, line.ProductNameSnapshot,
                    batch.Id, batch.BatchCode, group.Sum(row => row.Label.Quantity), 0, 0);
            }).ToArray();
        }
        var receipt = await dbContext.ReceiptConfirmationRecords.AsNoTracking()
            .SingleOrDefaultAsync(item => item.ShipmentId == shipment.Id, cancellationToken);
        ShipmentReceiptView? receiptView = null;
        if (receipt is not null)
        {
            var receiptLines = await dbContext.ReceiptConfirmationItemRecords.AsNoTracking()
                .Where(item => item.ReceiptConfirmationId == receipt.Id)
                .OrderBy(item => item.Id).ToArrayAsync(cancellationToken);
            var qrCodes = await (
                from link in dbContext.ReceiptConfirmationQrLabelRecords.AsNoTracking()
                where link.ReceiptConfirmationId == receipt.Id
                join label in dbContext.BatchQrLabelRecords.AsNoTracking()
                    on link.BatchQrLabelId equals label.Id
                orderby label.QrCode
                select label.QrCode).ToArrayAsync(cancellationToken);
            receiptView = new ShipmentReceiptView(receipt, receiptLines, qrCodes);
            var actualByLine = receiptLines.Where(item => item.SalesOrderLineId.HasValue)
                .ToDictionary(item => (item.SalesOrderLineId!.Value, item.BatchId));
            lines = lines.Select(line => actualByLine.TryGetValue((line.OrderLineId, line.BatchId), out var actual)
                ? line with
                {
                    ReceivedQuantity = actual.ReceivedQuantity,
                    DamagedQuantity = actual.DamagedQuantity,
                    MissingQuantity = actual.MissingQuantity
                }
                : line).ToArray();
        }

        return new ShipmentView(shipment, order, warehouse, pickingCode, lines, receiptView);
    }
}
