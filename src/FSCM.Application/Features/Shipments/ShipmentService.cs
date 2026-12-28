using System.Security.Cryptography;
using System.Text;
using System.Globalization;
using FSCM.Application.Features.Deliveries;
using FSCM.Application.Features.Orders;
using FSCM.Application.Features.Loyalty;
using FSCM.Application.Features.Inventory;
using FSCM.Application.Features.Payments;
using FSCM.Application.Features.Notifications;
using FSCM.Application.Features.Picking;
using FSCM.Application.Features.QrLabels;
using FSCM.Domain.Authorization;
using FSCM.Domain.Entities;
using FSCM.Application.Features.AllocationRuns;
using FSCM.Application.Features.WarehouseConfiguration;
using FSCM.Application.Features.Storage;

namespace FSCM.Application.Features.Shipments;

/// <summary>
/// F92: manages delivery parts (shipments) per (sales order, warehouse) pair. Shipments are
/// reconciled from the warehouse picking lists once issued, aggregate the picked quantity and
/// line/batch/price linkage, and carry the per-part lifecycle. Driver/vehicle assignment (F58)
/// and issue confirmation (F96) drive later transitions; partial receipt never auto-completes.
/// Also composes the F60 retailer delivery view (shipments + payment status).
/// </summary>
public sealed partial class ShipmentService(
    IShipmentStore store,
    IPaymentStore paymentStore,
    IPaymentPlanService paymentPlanService,
    OrderCompletionService completion,
    TimeProvider timeProvider,
    OrderNotificationService? notifications = null,
    AllocationDeliveryGuard? deliveryGuard = null,
    IWarehouseConfigurationStore? configurationStore = null,
    ImageUploadService? images = null)
{
    private static readonly TimeSpan VietnamOffset = TimeSpan.FromHours(7);

    private async Task<int> MaxEvidenceImagesAsync(CancellationToken ct)
    {
        var raw = configurationStore is null ? null
            : (await configurationStore.ListCurrentConfigurationsAsync(ct)).FirstOrDefault(item =>
                item.ConfigKey == BusinessConfigurationKeys.ComplaintMaxEvidenceImages && item.IsActive)?.ConfigValue;
        return int.TryParse(raw, out var max) && max > 0 ? max : BusinessConfigurationKeys.DefaultComplaintMaxEvidenceImages;
    }

    public Task<BusyTransportResult> GetBusyTransportAsync(string actorRole, CancellationToken ct, Guid actorId = default)
    {
        return store.ListBusyTransportAsync(ct, actorId, actorRole);
    }

    public async Task<IReadOnlyCollection<ShipmentResult>> ListAsync(
        Guid actorUserId, string actorRole, Guid? orderId, Guid? warehouseId, string? status,
        CancellationToken cancellationToken)
    {
        if (!string.IsNullOrWhiteSpace(status) && !ShipmentStatusSet.Contains(status))
            throw ShipmentOperationException.Validation("Shipment status filter is invalid.");
        var views = await store.ListAsync(actorUserId, actorRole, orderId, warehouseId, status, cancellationToken);
        return views.Select(ToResult).ToArray();
    }

    private static ShipmentResult WithReturnDocuments(ShipmentResult shipment, IEnumerable<DeliveryWarehouseReturnSummary> documents)
    {
        var loss = documents.SingleOrDefault(row => row.SourceKind == "DeliveryLoss");
        return shipment with
        {
            WarehouseReturn = documents.SingleOrDefault(row => row.SourceKind == "Delivery") ?? loss,
            LossDocument = loss
        };
    }

    public async Task<ShipmentResult> GetAsync(
        Guid id, Guid actorUserId, string actorRole, CancellationToken cancellationToken)
    {
        var view = await store.FindByIdAsync(id, false, cancellationToken)
            ?? throw ShipmentOperationException.NotFound("Shipment was not found.");
        if (!await store.CanViewOrderAsync(view.Order.Id, actorUserId, actorRole, cancellationToken))
            throw ShipmentOperationException.Forbidden("You cannot view this shipment.");
        var documents = await store.ListWarehouseReturnsAsync([id], cancellationToken);
        var result = WithReturnDocuments(ToResult(view), documents);
        if (result.LossDocument is { } loss && actorRole is SystemRoles.Admin or SystemRoles.Operator)
            result = result with { LossReport = await store.GetLossReportAsync(loss.Id, cancellationToken) };
        if (documents.Where(row => row.Status == "Posted" && row.SettlementAt == null).Sum(row => row.ExpectedQuantity) >=
                view.Shipment.TotalQuantity - view.Shipment.ReceivedQuantity &&
            view.Shipment.Status == ShipmentStatuses.Exception && view.Shipment.ReplacementCaseId is null && view.Shipment.RetryOfShipmentId is null)
        {
            var retries = await store.ListRedeliveriesAsync(id, cancellationToken);
            result = result with
            {
                RedeliveryRemainingQuantity = view.Shipment.TotalQuantity - view.Shipment.ReceivedQuantity - retries.Sum(row => row.ReceivedQuantity),
                RedeliveryActive = retries.Any(row => row.Status is not (ShipmentStatuses.Received or ShipmentStatuses.ClosedUndelivered))
            };
        }
        return result;
    }

    /// <summary>
    /// F60: returns the logged-in retailer's delivery view of one order — its per-warehouse
    /// shipments (with assigned driver/vehicle) and the payment status. Visibility is enforced via
    /// the order-scope check; locked per-batch prices are returned as stored (no recomputation).
    /// </summary>
    public async Task<RetailerOrderDeliveryResult> GetRetailerOrderDeliveryAsync(
        Guid orderId, Guid actorUserId, string actorRole, CancellationToken cancellationToken)
    {
        if (orderId == Guid.Empty)
            throw ShipmentOperationException.Validation("Order id is required.");
        if (!await store.CanViewOrderAsync(orderId, actorUserId, actorRole, cancellationToken))
            throw ShipmentOperationException.Forbidden("You cannot view this order's deliveries.");
        var views = await store.ListAsync(actorUserId, actorRole, orderId, null, null, cancellationToken);
        var returns = (await store.ListWarehouseReturnsAsync(views.Select(view => view.Shipment.Id).ToArray(), cancellationToken))
            .ToLookup(row => row.ShipmentId);
        var shipments = views.Select(view => WithReturnDocuments(ToResult(view), returns[view.Shipment.Id])).ToArray();
        if (await IsDemoFastScanEnabledAsync(cancellationToken))
            for (var i = 0; i < shipments.Length; i++)
                if (shipments[i].Status == ShipmentStatuses.Delivering)
                    shipments[i] = shipments[i] with
                    {
                        DemoQrCodes = (await store.ListLabelsAsync(shipments[i].Id, false, cancellationToken))
                            .Where(item => shipments[i].RetryQuantity is null || item.Label.Status == QrLabelStatuses.InTransit)
                            .Select(item => item.Label.QrCode).ToArray()
                    };
        var orderCode = shipments.FirstOrDefault()?.OrderCode ?? string.Empty;

        var payment = await paymentStore.FindByOrderAsync(orderId, false, cancellationToken);
        OrderPaymentStatusResult? paymentStatus = null;
        if (payment is not null)
        {
            if (string.IsNullOrEmpty(orderCode)) orderCode = payment.Order.OrderCode;
            var today = DateOnly.FromDateTime(timeProvider.GetUtcNow().ToOffset(VietnamOffset).DateTime);
            var overdue = payment.Payment.Status != PaymentStatuses.Paid &&
                          payment.Payment.DueDate.HasValue && today > payment.Payment.DueDate.Value;
            paymentStatus = new OrderPaymentStatusResult(
                payment.Payment.Method,
                overdue ? PaymentStatuses.Overdue : payment.Payment.Status,
                payment.Payment.Amount,
                payment.Payment.AdjustedAmount,
                payment.Payment.ConfirmedAmount,
                Math.Max(0, payment.Payment.AdjustedAmount - payment.Payment.ConfirmedAmount),
                payment.Payment.DueDate,
                overdue ? today.DayNumber - payment.Payment.DueDate!.Value.DayNumber : 0);
        }

        return new RetailerOrderDeliveryResult(orderId, orderCode, shipments, paymentStatus);
    }

    /// <summary>
    /// S3-92-3: creates any missing shipment parts for completed picking lists (idempotent). This
    /// is the only place reads used to write — <see cref="CurrentPickingService.CompleteAsync"/> now
    /// creates the part the moment a warehouse's sheet closes, so GET endpoints no longer mutate
    /// data. This stays as an explicit Operator-triggered repair for a part that failed to appear.
    /// </summary>
    public async Task<IReadOnlyCollection<ShipmentResult>> SyncOrderAsync(
        Guid orderId, string actorRole, CancellationToken cancellationToken, Guid actorUserId = default)
    {
        if (orderId == Guid.Empty)
            throw ShipmentOperationException.Validation("Order id is required.");
        if (!await store.CanViewOrderAsync(orderId, actorUserId, actorRole, cancellationToken))
            throw ShipmentOperationException.Forbidden("You cannot repair this order deliveries.");
        await ReconcileAsync(orderId, actorUserId, actorRole, cancellationToken);
        var views = await store.ListAsync(actorUserId, actorRole, orderId, null, null, cancellationToken);
        return views.Select(ToResult).ToArray();
    }

    public async Task<ShipmentResult> FlagExceptionAsync(
        Guid id, FlagShipmentExceptionData data, string actorRole, CancellationToken cancellationToken)
    {
        var reason = NormalizeReason(data.Reason);
        var view = await store.FindByIdAsync(id, true, cancellationToken)
            ?? throw ShipmentOperationException.NotFound("Shipment was not found.");
        if (view.Shipment.Version != data.ExpectedVersion)
            throw ShipmentOperationException.Conflict(
                $"Shipment version is {view.Shipment.Version}; refresh and retry.");
        if (view.Shipment.Status is ShipmentStatuses.Received or ShipmentStatuses.ClosedUndelivered || view.Shipment.DeliveryOutcomeJson is not null)
            throw ShipmentOperationException.Conflict("This shipment already has a recorded delivery outcome.");

        var now = timeProvider.GetUtcNow();
        view.Shipment.Status = ShipmentStatuses.Exception;
        view.Shipment.ExceptionReason = reason;
        view.Shipment.Version++;
        view.Shipment.UpdatedAt = now;
        await store.SaveChangesAsync(cancellationToken);
        return ToResult((await store.FindByIdAsync(id, false, cancellationToken))!);
    }

    /// <summary>
    /// F92 / F4 step 17: an exception that has been dealt with (damaged or missing goods settled
    /// through a claim, or an operator flag that no longer applies) leaves the Exception state.
    ///
    /// A part that was received (it has a receipt) becomes Received with its actual quantities
    /// untouched - the shortage itself is never rewritten as full. A part flagged before receipt
    /// returns to the stage it had reached. When this settles the last open part the order moves
    /// to Delivered and its payment ledger gets the delivered date, exactly as a clean receipt does.
    /// </summary>
    public async Task<ShipmentResult> ResolveExceptionAsync(
        Guid id, ResolveShipmentExceptionData data, Guid actorUserId, string actorRole,
        CancellationToken cancellationToken)
    {
        var reason = NormalizeReason(data.Reason);
        Guid? deliveredOrderId = null;
        await store.ExecuteInTransactionAsync(async token =>
        {
            var view = await store.FindByIdAsync(id, true, token)
                ?? throw ShipmentOperationException.NotFound("Shipment was not found.");
            if (view.Shipment.Status != ShipmentStatuses.Exception)
                throw ShipmentOperationException.Conflict("Only a shipment in Exception can be resolved.");
            if (view.Shipment.DeliveryOutcomeJson is not null)
                throw ShipmentOperationException.Conflict("This delivery outcome must be handled through the delivery or return workflow.");
            if (view.Shipment.Version != data.ExpectedVersion)
                throw ShipmentOperationException.Conflict(
                    $"Shipment version is {view.Shipment.Version}; refresh and retry.");

            var now = timeProvider.GetUtcNow();
            view.Shipment.Status = view.Receipt is not null ? ShipmentStatuses.Received
                : view.Shipment.DispatchedAt.HasValue ? ShipmentStatuses.Delivering
                : view.Shipment.IssuedAt.HasValue ? ShipmentStatuses.Issued
                : ShipmentStatuses.Ready;
            view.Shipment.ExceptionReason = null;
            view.Shipment.Version++;
            view.Shipment.UpdatedAt = now;

            var siblings = await store.ListByOrderAsync(view.Order.Id, token);
            var allReceived = siblings.All(item => item.Id == view.Shipment.Id
                ? view.Shipment.Status == ShipmentStatuses.Received
                : item.Status is ShipmentStatuses.Received or ShipmentStatuses.ClosedUndelivered);
            var order = await store.FindOrderForUpdateAsync(view.Order.Id, token)
                ?? throw ShipmentOperationException.NotFound("Order was not found.");
            if (allReceived && order.Status == OrderStatuses.Delivering &&
                await EveryWarehouseHasPartAsync(view.Order.Id, siblings, token))
            {
                var fromStatus = order.Status;
                order.Status = OrderStatuses.Delivered;
                order.Version++;
                order.UpdatedAt = now;
                await paymentPlanService.CreateForDeliveredOrderAsync(order, actorUserId, now, token);
                store.AddOrderHistory(new OrderStatusHistory
                {
                    Id = Guid.NewGuid(), SalesOrderId = order.Id, FromStatus = fromStatus,
                    ToStatus = OrderStatuses.Delivered, ChangedByUserId = actorUserId,
                    Reason = $"Ngoại lệ giao hàng đã xử lý: {reason}", ChangedAt = now
                });
                deliveredOrderId = order.Id;
            }
            await store.SaveChangesAsync(token);
            if (deliveredOrderId.HasValue && view.Shipment.ReplacementCaseId == null)
                await store.SettleReceiptAsync(deliveredOrderId.Value, actorUserId, now, token);
        }, cancellationToken);
        store.ClearTracking();
        if (deliveredOrderId is { } orderId)
            await completion.EvaluateAsync(orderId, actorUserId, cancellationToken);
        return ToResult((await store.FindByIdAsync(id, false, cancellationToken))!);
    }

    /// <summary>
    /// F93: whether an order may leave the warehouses at all, and what is holding it if not.
    ///
    /// The run already refuses to split an order across days; the door refuses to split it across
    /// warehouses. Every part must be picked and the payment condition met before any part moves,
    /// so one warehouse short or damaged stops the whole order rather than sending what happens to
    /// be ready and leaving the retailer to chase the rest.
    ///
    /// Parts that have already left are not re-checked. They are gone, and counting them as
    /// blockers would make a half-dispatched order permanently unready.
    /// </summary>
    public async Task<OrderShipmentReadinessResult> GetOrderReadinessAsync(
        Guid orderId, Guid actorUserId, string actorRole, CancellationToken cancellationToken)
    {
        if (!await store.CanViewOrderAsync(orderId, actorUserId, actorRole, cancellationToken))
            throw ShipmentOperationException.Forbidden("You cannot view this order deliveries.");
        var views = await store.ListAsync(actorUserId, actorRole, orderId, null, null, cancellationToken);
        var order = views.FirstOrDefault()?.Order
            ?? await store.FindOrderForUpdateAsync(orderId, cancellationToken)
            ?? throw ShipmentOperationException.NotFound("Order was not found.");
        return await BuildReadinessAsync(order, views, cancellationToken, actorUserId, actorRole);
    }

    /// <summary>
    /// Whether a whole order may leave, and what is holding it.
    ///
    /// The set of shipment parts is not the set of warehouses the order is waiting on. A part is
    /// created only when its warehouse closes its picking sheet, so a warehouse still picking has
    /// no row here at all - and reading the verdict from the rows alone meant an order whose first
    /// warehouse had finished reported ready while the second had not started. The expected
    /// warehouses are therefore read from the sheets the approved plan produced, and a missing one
    /// is reported. This is the whole-order view; since 2026-11-27 it no longer gates issuing a
    /// single part (see <see cref="ConfirmIssueAsync"/>).
    /// </summary>
    private async Task<OrderShipmentReadinessResult> BuildReadinessAsync(
        SalesOrder order, IReadOnlyCollection<ShipmentView> views, CancellationToken cancellationToken,
        Guid? actorUserId = null, string? actorRole = null)
    {
        var existing = views.Where(item => item.Shipment.ReplacementCaseId == null && item.Shipment.RetryOfShipmentId == null)
            .Select(item => new ShipmentReadinessPartResult(
                item.Shipment.Id, item.Shipment.ShipmentCode, item.Warehouse.Id, item.Warehouse.Code,
                item.Shipment.Status, item.Shipment.ExceptionReason,
                item.Shipment.DispatchedAt.HasValue && !item.Shipment.ReceivedAt.HasValue,
                item.Shipment.PickingListId, item.Shipment.BackorderPart))
            .ToArray();

        var expected = await store.ListExpectedWarehousesAsync(order.Id, cancellationToken);
        if (actorRole == SystemRoles.WarehouseKeeper && actorUserId.HasValue)
        {
            var scoped = new List<ExpectedWarehousePart>();
            foreach (var warehouse in expected)
                if (await store.CanAccessWarehouseAsync(actorUserId.Value, actorRole, warehouse.WarehouseId, cancellationToken))
                    scoped.Add(warehouse);
            expected = scoped;
        }
        return ComposeReadiness(order, existing, expected, await IsPaymentSettledAsync(order, cancellationToken));
    }

    public static OrderShipmentReadinessResult ComposeReadiness(SalesOrder order,
        IReadOnlyCollection<ShipmentReadinessPartResult> existing,
        IReadOnlyCollection<ExpectedWarehousePart> expected, bool paymentSettled)
    {
        var covered = existing.Select(item => item.WarehouseId).ToHashSet();
        var pending = expected
            .Where(item => !covered.Contains(item.WarehouseId))
            .Select(item => new ShipmentReadinessPartResult(
                null,
                null,
                item.WarehouseId,
                item.WarehouseCode,
                // A sheet closed with an exception holds the order the same way a damaged part
                // does, so it is reported as one rather than as merely unfinished.
                item.PickingStatus == PickingListStatuses.Exception
                    ? ShipmentStatuses.Exception
                    : ShipmentStatuses.WaitingToPick,
                item.PickingStatus == PickingListStatuses.Exception
                    ? $"phieu soan {item.PickingCode} dang co ngoai le"
                    : null))
            .ToArray();

        var parts = existing
            .Concat(pending)
            .OrderBy(item => item.WarehouseCode, StringComparer.Ordinal)
            .ToArray();

        var reasons = new List<string>();
        foreach (var part in parts.Where(item => item.Status == ShipmentStatuses.Exception))
        {
            var detail = part.ExceptionReason ?? "chua ghi ly do";
            reasons.Add($"Kho {part.WarehouseCode} dang co ngoai le: {detail}.");
        }

        foreach (var part in parts.Where(item => item.Status == ShipmentStatuses.WaitingToPick))
        {
            reasons.Add($"Kho {part.WarehouseCode} chua soan xong phan hang cua don.");
        }

        if (!paymentSettled)
        {
            reasons.Add("Don tra truoc chua thanh toan du, chua du dieu kien xuat kho.");
        }

        return new OrderShipmentReadinessResult(
            order.Id,
            order.OrderCode,
            reasons.Count == 0,
            paymentSettled,
            parts.Any(item => item.Status == ShipmentStatuses.Exception),
            reasons,
            parts);
    }

    /// <summary>
    /// Parts now leave one warehouse at a time, so "every part" read from the shipment rows alone
    /// would miss a warehouse still picking (it has no row yet) and move the order on too early.
    /// </summary>
    private async Task<bool> EveryWarehouseHasPartAsync(
        Guid orderId, IEnumerable<Shipment> parts, CancellationToken cancellationToken)
    {
        var covered = parts.Select(item => item.WarehouseId).ToHashSet();
        var expected = await store.ListExpectedWarehousesAsync(orderId, cancellationToken);
        return expected.All(item => covered.Contains(item.WarehouseId));
    }

    /// <summary>
    /// Only a prepaid order has to be paid before it moves. Credit is settled on terms, so demanding
    /// payment from it would stop orders that are in order. COD is not a supported method (BR-51).
    /// </summary>
    private async Task<bool> IsPaymentSettledAsync(SalesOrder order, CancellationToken cancellationToken)
    {
        if (order.PaymentMethod != OrderPaymentMethods.Prepaid) return true;
        var payment = await paymentStore.FindByOrderAsync(order.Id, false, cancellationToken);
        return IsPaymentSettled(order, payment?.Payment.Status);
    }

    public static bool IsPaymentSettled(SalesOrder order, string? paymentStatus) =>
        order.PaymentMethod != OrderPaymentMethods.Prepaid || paymentStatus == PaymentStatuses.Paid;

    /// <summary>
    /// F96: the warehouse confirms this part physically left.
    ///
    /// This is the first and only moment the stock actually moves. Approval held it, which put
    /// Reserved up and left OnHand alone, and picking gathered it; issuing takes both down
    /// together, so the two numbers cannot drift apart.
    ///
    /// Calling it again returns the part as it stands instead of deducting a second time. A
    /// warehouse keeper whose connection dropped mid-confirmation will press the button again, and
    /// a duplicated deduction would stay invisible until someone counted the shelf.
    ///
    /// Each warehouse part leaves on its own (owner decision 2026-11-27, amends baseline 3.9): a
    /// warehouse still picking or in exception holds only its own part, never a sibling that is
    /// ready. Payment is still checked per order. The order only becomes Issued once every
    /// expected warehouse has a part and all of them have left.
    /// </summary>
    public async Task<ShipmentResult> ConfirmIssueAsync(
        Guid id, ConfirmShipmentIssueData data, Guid actorUserId, string actorRole,
        CancellationToken cancellationToken, bool documentWorkflow = false)
    {

        await store.ExecuteInTransactionAsync(async transactionCancellationToken =>
        {
            var view = await store.FindByIdAsync(id, true, transactionCancellationToken)
                ?? throw ShipmentOperationException.NotFound("Shipment was not found.");
            if (!await store.CanAccessWarehouseAsync(
                    actorUserId, actorRole, view.Shipment.WarehouseId, transactionCancellationToken))
            {
                throw ShipmentOperationException.Forbidden("You cannot issue this warehouse shipments.");
            }

            // Already gone: say so by returning it unchanged rather than deducting again.
            if (view.Shipment.Status is ShipmentStatuses.Issued or ShipmentStatuses.Delivering
                or ShipmentStatuses.Received)
            {
                return;
            }

            if (view.Shipment.Status != ShipmentStatuses.Ready)
            {
                throw ShipmentOperationException.Conflict(
                    $"Shipment is {view.Shipment.Status}; only a ready part can be issued.");
            }

            if (!documentWorkflow && view.Shipment.PickingListId.HasValue &&
                await store.IsDocumentControlledPickingAsync(view.Shipment.PickingListId.Value, transactionCancellationToken))
                throw ShipmentOperationException.Conflict("Xác nhận xuất trên phiếu xuất tổng thay vì từng đơn hàng.");

            if (view.Shipment.Version != data.ExpectedVersion)
            {
                throw ShipmentOperationException.Conflict(
                    $"Shipment version is {view.Shipment.Version}; refresh and retry.");
            }

            if (!await IsPaymentSettledAsync(view.Order, transactionCancellationToken))
            {
                throw ShipmentOperationException.Conflict(
                    "Don tra truoc chua thanh toan du, chua du dieu kien xuat kho.");
            }

            var siblings = await store.ListByOrderAsync(view.Order.Id, transactionCancellationToken);

            var now = timeProvider.GetUtcNow();
            var rows = await store.ListIssuableAsync(id, transactionCancellationToken);
            if (deliveryGuard is not null) await deliveryGuard.ValidateDispatchAsync(view, now, transactionCancellationToken);
            if (rows.Count == 0)
            {
                throw ShipmentOperationException.Conflict(
                    "This part has no held stock to issue; its reservation may already have been released.");
            }

            foreach (var row in rows)
            {
                if (row.Balance.PhysicalQuantity < row.Quantity || row.Balance.ReservedQuantity < row.Quantity)
                {
                    throw ShipmentOperationException.Conflict(
                        $"Batch {row.Batch.BatchCode} holds {row.Balance.ReservedQuantity:0.###} of " +
                        $"{row.Balance.PhysicalQuantity:0.###} on hand, which cannot cover {row.Quantity:0.###}.");
                }

                // Both sides fall together: the goods leave and the hold that paid for them ends.
                row.Balance.PhysicalQuantity -= row.Quantity;
                row.Balance.ReservedQuantity -= row.Quantity;
                row.Balance.AvailableQuantity = row.Balance.PhysicalQuantity - row.Balance.ReservedQuantity;
                row.Balance.Version++;
                row.Balance.UpdatedAt = now;
                row.Batch.Quantity = row.Balance.PhysicalQuantity;
                row.Batch.StockStatus = row.Batch.Quantity == 0 ? BatchStockStatuses.Depleted : BatchStockStatuses.InStock;
                row.Batch.Version++;
                row.Batch.UpdatedAt = now;

                foreach (var hold in row.Holds)
                {
                    hold.Status = ReservationStatuses.Consumed;
                    hold.ConsumedAt = now;
                }

                store.AddInventoryTransaction(new InventoryTransaction
                {
                    Id = Guid.NewGuid(),
                    BatchId = row.Batch.Id,
                    WarehouseId = row.Batch.WarehouseId,
                    ProductId = row.Batch.ProductId,
                    CreatedByUserId = actorUserId,
                    TransactionType = InventoryTransactionTypes.OrderIssue,
                    SourceType = InventoryTransactionSourceTypes.Allocation,
                    SourceId = view.Shipment.Id,
                    ReferenceCode = view.Shipment.ShipmentCode,
                    PhysicalQuantityDelta = -row.Quantity,
                    ReservedQuantityDelta = -row.Quantity,
                    PhysicalQuantityAfter = row.Balance.PhysicalQuantity,
                    ReservedQuantityAfter = row.Balance.ReservedQuantity,
                    AvailableQuantityAfter = row.Balance.AvailableQuantity,
                    OccurredAt = now
                });
            }

            view.Shipment.Status = ShipmentStatuses.Issued;
            view.Shipment.IssuedAt = now;
            view.Shipment.Version++;
            view.Shipment.UpdatedAt = now;

            var allIssued = siblings.All(item =>
                item.Id == view.Shipment.Id ||
                item.Status is ShipmentStatuses.Issued or ShipmentStatuses.Delivering
                    or ShipmentStatuses.Received or ShipmentStatuses.ClosedUndelivered ||
                item.Status == ShipmentStatuses.Exception && item.ReceivedAt.HasValue);
            if (allIssued && view.Order.Status is not (OrderStatuses.Delivering or OrderStatuses.Delivered or OrderStatuses.Completed
                    or OrderStatuses.DeliveryRejected) &&
                await EveryWarehouseHasPartAsync(view.Order.Id, siblings, transactionCancellationToken))
            {
                var order = await store.FindOrderForUpdateAsync(view.Order.Id, transactionCancellationToken)
                    ?? throw ShipmentOperationException.NotFound("Order was not found.");
                var fromStatus = order.Status;
                order.Status = OrderStatuses.Issued;
                order.Version++;
                order.UpdatedAt = now;
                store.AddOrderHistory(new OrderStatusHistory
                {
                    Id = Guid.NewGuid(),
                    SalesOrderId = order.Id,
                    FromStatus = fromStatus,
                    ToStatus = OrderStatuses.Issued,
                    ChangedByUserId = actorUserId,
                    Reason = "Moi phan giao theo kho da xuat",
                    ChangedAt = now
                });
            }

            await store.SaveChangesAsync(transactionCancellationToken);
        }, cancellationToken);

        store.ClearTracking();
        return ToResult(await store.FindByIdAsync(id, false, cancellationToken)
            ?? throw ShipmentOperationException.Conflict("Issue was committed but could not be reloaded."));
    }

    private async Task ReconcileAsync(Guid? orderId, Guid actorUserId, string actorRole, CancellationToken cancellationToken)
    {
        var sources = await store.ListPendingSourcesAsync(orderId, cancellationToken);
        if (sources.Count == 0) return;
        var now = timeProvider.GetUtcNow();
        foreach (var source in sources)
        {
            if (!await store.CanAccessWarehouseAsync(actorUserId, actorRole, source.WarehouseId, cancellationToken))
                continue;
            store.AddShipment(new Shipment
            {
                Id = Guid.NewGuid(),
                SalesOrderId = source.SalesOrderId,
                WarehouseId = source.WarehouseId,
                PickingListId = source.RunPickingListId,
                ShipmentCode = await store.NextShipmentCodeAsync(cancellationToken),
                Status = ShipmentStatuses.Ready,
                TotalQuantity = source.TotalQuantity,
                ReceivedQuantity = 0,
                ReadyAt = now,
                Version = 0,
                CreatedAt = now,
                UpdatedAt = now
            });
        }
        await store.SaveChangesAsync(cancellationToken);
    }

    public async Task<ShipmentResult> AssignAsync(
        Guid id, AssignShipmentData data, string actorRole, CancellationToken cancellationToken, Guid actorUserId = default)
    {
        await store.ExecuteInTransactionAsync(token => AssignCoreAsync(id, data, actorRole, actorUserId, token), cancellationToken);
        store.ClearTracking();
        return ToResult((await store.FindByIdAsync(id, false, cancellationToken))!);
    }

    private async Task AssignCoreAsync(
        Guid id, AssignShipmentData data, string actorRole, Guid actorUserId, CancellationToken cancellationToken)
    {
        if (data.DriverId.HasValue != data.VehicleId.HasValue || data.DriverId == Guid.Empty || data.VehicleId == Guid.Empty)
            throw ShipmentOperationException.Validation("Driver and vehicle must be supplied together.");
        var view = await store.FindByIdAsync(id, true, cancellationToken)
            ?? throw ShipmentOperationException.NotFound("Shipment was not found.");
        if (!await store.CanAccessWarehouseAsync(actorUserId, actorRole, view.Shipment.WarehouseId, cancellationToken))
            throw ShipmentOperationException.Forbidden("You cannot assign transport for this warehouse.");
        if (view.Shipment.Version != data.ExpectedVersion)
            throw ShipmentOperationException.Conflict(
                $"Shipment version is {view.Shipment.Version}; refresh and retry.");
        // F58: assignment is only valid on a part that is ready or already issued; it never
        // changes stock or forces "Delivering" — that follows the F96 issue confirmation.
        if (view.Shipment.Status is not (ShipmentStatuses.Ready or ShipmentStatuses.Issued))
            throw ShipmentOperationException.Conflict(
                "Only a ready or issued shipment can be assigned a driver and vehicle.");

        if (view.Shipment.DriverId == data.DriverId && view.Shipment.VehicleId == data.VehicleId) return;
        var now = timeProvider.GetUtcNow();
        var changing = view.Shipment.DriverId.HasValue || view.Shipment.VehicleId.HasValue;
        var reason = changing ? NormalizeReason(data.Reason ?? string.Empty) : null;
        Driver? driver = null;
        Vehicle? vehicle = null;
        if (data.DriverId is { } driverId && data.VehicleId is { } vehicleId)
        {
            driver = await store.FindDriverAsync(driverId, cancellationToken)
                ?? throw ShipmentOperationException.NotFound("Driver was not found.");
            vehicle = await store.FindVehicleAsync(vehicleId, cancellationToken)
                ?? throw ShipmentOperationException.NotFound("Vehicle was not found.");
            if (!driver.IsActive || !vehicle.IsActive)
                throw ShipmentOperationException.Conflict("Driver and vehicle must both be active.");
            if (driver.WarehouseId != view.Shipment.WarehouseId || vehicle.WarehouseId != view.Shipment.WarehouseId)
                throw ShipmentOperationException.Conflict("Driver and vehicle must belong to the shipment's warehouse.");
            if (vehicle.Capacity < view.Shipment.TotalQuantity)
                throw ShipmentOperationException.Conflict($"Vehicle capacity is {vehicle.Capacity:0.###} cartons but the part requires {view.Shipment.TotalQuantity:0.###}.");
            if (await store.IsTransportResourceBusyAsync(driver.Id, vehicle.Id, id, cancellationToken))
                throw ShipmentOperationException.Conflict("Driver or vehicle is already assigned to an active delivery or transfer.");
        }
        if (changing && actorUserId != Guid.Empty)
        {
            var next = vehicle is null ? "bỏ phân công" : $"đổi sang {driver?.Code}/{vehicle.PlateNumber}";
            store.AddOrderHistory(new OrderStatusHistory
            {
                Id = Guid.NewGuid(), SalesOrderId = view.Order.Id, ChangedByUserId = actorUserId,
                FromStatus = view.Order.Status, ToStatus = view.Order.Status, ChangedAt = now,
                Reason = $"{view.Shipment.ShipmentCode}: {view.Shipment.DriverCodeSnapshot}/{view.Shipment.PlateNumberSnapshot} → {next}. {reason}"
            });
        }
        view.Shipment.DriverId = driver?.Id;
        view.Shipment.VehicleId = vehicle?.Id;
        view.Shipment.DriverCodeSnapshot = driver?.Code;
        view.Shipment.DriverNameSnapshot = driver?.FullName;
        view.Shipment.DriverPhoneSnapshot = driver?.Phone;
        view.Shipment.DriverLicenseSnapshot = driver?.LicenseNumber;
        view.Shipment.PlateNumberSnapshot = vehicle?.PlateNumber;
        view.Shipment.VehicleTypeSnapshot = vehicle?.VehicleType;
        view.Shipment.AssignedAt = vehicle is null ? null : now;
        view.Shipment.Version++;
        view.Shipment.UpdatedAt = now;
        await store.SaveChangesAsync(cancellationToken);
    }

    /// <summary>
    /// Hands an issued warehouse part to its assigned transport. Inventory was already deducted
    /// by <see cref="ConfirmIssueAsync"/>; dispatch must never deduct it a second time.
    /// </summary>
    public async Task<ShipmentResult> DispatchAsync(
        Guid id, DispatchShipmentData data, Guid actorUserId, string actorRole,
        CancellationToken cancellationToken)
    {
        await store.ExecuteInTransactionAsync(async token =>
        {
            var view = await store.FindByIdAsync(id, true, token)
                ?? throw ShipmentOperationException.NotFound("Shipment was not found.");
            if (!await store.CanAccessWarehouseAsync(actorUserId, actorRole, view.Shipment.WarehouseId, token))
                throw ShipmentOperationException.Forbidden("You cannot dispatch this warehouse shipments.");
            if (view.Shipment.Status == ShipmentStatuses.Delivering) return;
            if (view.Shipment.Status != ShipmentStatuses.Issued)
                throw ShipmentOperationException.Conflict(
                    "Only an issued shipment can start delivery.");
            if (view.Shipment.Version != data.ExpectedVersion)
                throw ShipmentOperationException.Conflict(
                    $"Shipment version is {view.Shipment.Version}; refresh and retry.");
            if (!view.Shipment.DriverId.HasValue || !view.Shipment.VehicleId.HasValue)
                throw ShipmentOperationException.Conflict(
                    "Assign a driver and vehicle before dispatching the shipment.");

            var driver = await store.FindDriverAsync(view.Shipment.DriverId.Value, token);
            var vehicle = await store.FindVehicleAsync(view.Shipment.VehicleId.Value, token);
            if (driver is null || vehicle is null || !driver.IsActive || !vehicle.IsActive ||
                driver.WarehouseId != view.Shipment.WarehouseId || vehicle.WarehouseId != view.Shipment.WarehouseId ||
                vehicle.Capacity < view.Shipment.TotalQuantity)
                throw ShipmentOperationException.Conflict("Assigned transport is no longer eligible; refresh the assignment.");
            if (await store.IsTransportResourceBusyAsync(driver.Id, vehicle.Id, id, token))
                throw ShipmentOperationException.Conflict("Driver or vehicle is already assigned to an active delivery or transfer.");

            var labels = await store.ListLabelsAsync(id, true, token);
            if (labels.Count == 0 || labels.Any(item => item.Label.Status != QrLabelStatuses.Picked ||
                    item.Label.CurrentWarehouseId != view.Shipment.WarehouseId || item.Label.Quantity <= 0))
                throw ShipmentOperationException.Conflict(
                    "Every picked QR label must be ready before dispatch.");

            var expectedByBatch = view.Lines.GroupBy(line => line.BatchId)
                .ToDictionary(group => group.Key, group => group.Sum(line => line.Quantity));
            var actualByBatch = labels.GroupBy(item => item.BatchId)
                .ToDictionary(group => group.Key, group => group.Sum(item => item.Label.Quantity));
            if (expectedByBatch.Count != actualByBatch.Count ||
                expectedByBatch.Any(item => !actualByBatch.TryGetValue(item.Key, out var quantity) || quantity != item.Value))
                throw ShipmentOperationException.Conflict("QR labels do not match the batch quantities for this shipment.");

            var now = timeProvider.GetUtcNow();
            if (deliveryGuard is not null)
                await deliveryGuard.ValidateDispatchAsync(view, now, token);
            for (var index = 0; index < labels.Count; index++)
            {
                var label = labels.ElementAt(index).Label;
                var fromStatus = label.Status;
                label.Status = QrLabelStatuses.InTransit;
                label.Version++;
                label.UpdatedAt = now;
                store.AddLabelEvent(new QrLabelEvent
                {
                    Id = Guid.NewGuid(), BatchQrLabelId = label.Id,
                    WarehouseId = label.CurrentWarehouseId, PerformedByUserId = actorUserId,
                    OperationKey = $"shipment-dispatch:{id:N}:{index + 1}",
                    EventType = QrLabelEventTypes.Dispatched,
                    FromStatus = fromStatus, ToStatus = QrLabelStatuses.InTransit,
                    Quantity = label.Quantity, ReferenceCode = view.Shipment.ReplacementCaseId.HasValue || view.Shipment.RetryOfShipmentId.HasValue
                        ? view.Shipment.ShipmentCode : view.Order.OrderCode,
                    Note = $"Dispatched with {view.Shipment.ShipmentCode}", OccurredAt = now
                });
            }

            view.Shipment.Status = ShipmentStatuses.Delivering;
            view.Shipment.DispatchedAt = now;
            view.Shipment.Version++;
            view.Shipment.UpdatedAt = now;

            var siblings = await store.ListByOrderAsync(view.Order.Id, token);
            var allDispatched = siblings.All(item => item.Id == view.Shipment.Id || item.DispatchedAt.HasValue ||
                item.Status is ShipmentStatuses.Delivering or ShipmentStatuses.Received or ShipmentStatuses.ClosedUndelivered);
            if (view.Shipment.ReplacementCaseId is { } replacementId)
                await store.UpdateReplacementAsync(replacementId, false, now, token);
            else if (view.Shipment.RetryOfShipmentId is null && allDispatched && await EveryWarehouseHasPartAsync(view.Order.Id, siblings, token))
            {
                var order = await store.FindOrderForUpdateAsync(view.Order.Id, token)
                    ?? throw ShipmentOperationException.NotFound("Order was not found.");
                var fromStatus = order.Status;
                order.Status = OrderStatuses.Delivering;
                order.Version++;
                order.UpdatedAt = now;
                store.AddOrderHistory(new OrderStatusHistory
                {
                    Id = Guid.NewGuid(), SalesOrderId = order.Id,
                    FromStatus = fromStatus, ToStatus = OrderStatuses.Delivering,
                    ChangedByUserId = actorUserId,
                    Reason = "All warehouse shipments were handed to transport",
                    ChangedAt = now
                });
            }

            await store.SaveChangesAsync(token);
            if (view.Order.ParentSalesOrderId is Guid root && view.Shipment.ReplacementCaseId == null)
                await store.SyncDeliveryStatusAsync(root, now, token);
        }, cancellationToken);
        store.ClearTracking();
        var committed = await store.FindByIdAsync(id, false, cancellationToken)
            ?? throw ShipmentOperationException.Conflict(
                "Dispatch was committed but could not be reloaded.");
        if (notifications is not null)
        {
            await notifications.PublishRetailerAsync(committed.Order.Id, "ShipmentDispatched",
                "Đơn hàng đang được giao",
                $"Chuyến {committed.Shipment.ShipmentCode} từ kho {committed.Warehouse.Code} đã bắt đầu giao.",
                committed.Shipment.Id, $"/retailer/orders/{committed.Order.Id}", cancellationToken);
        }
        return ToResult(committed);
    }

    public async Task<ShipmentResult> ConfirmReceiptAsync(
        Guid id,
        ConfirmShipmentReceiptData data,
        string operationKey,
        Guid retailerUserId,
        string actorRole,
        CancellationToken cancellationToken,
        IReadOnlyCollection<ImageUpload>? photos = null)
    {
        operationKey = NormalizeOperationKey(operationKey);
        var note = NormalizeNote(data.Note);
        var qrCodes = data.Inspection is not null && data.QrCodes.Count == 0 ? [] : NormalizeQrCodes(data.QrCodes);
        // Set inside the transaction, read after it: this receipt may be the one that completes
        // the order, and that is when its points become possible.
        Guid? fullyReceivedOrderId = null;
        var lines = NormalizeReceiptLines(data.Lines);
        var inspection = data.Inspection;
        if (inspection is not null && (inspection.DamagedQrCodes is null || inspection.Reason is null ||
            inspection.DamagedQrCodes.Any(string.IsNullOrWhiteSpace)))
            throw ShipmentOperationException.Validation("Thông tin kiểm hàng POD chưa hợp lệ.");
        var photoUploads = photos?.ToArray() ?? [];
        if (inspection is null && photoUploads.Length > 0)
            throw ShipmentOperationException.Validation("Ảnh cần đi kèm kết quả kiểm hàng POD.");
        if (photoUploads.Any(p => p.SizeBytes <= 0 || p.SizeBytes > ImageValidation.MaxBytes || !p.Content.CanSeek))
            throw ShipmentOperationException.Validation("Mỗi ảnh phải hợp lệ và không quá 10 MB.");
        var photoDigests = new List<string>();
        foreach (var photo in photoUploads)
        {
            photo.Content.Position = 0;
            photoDigests.Add(Convert.ToHexString(await SHA256.HashDataAsync(photo.Content, cancellationToken)));
            photo.Content.Position = 0;
        }
        var inspectionText = inspection is null ? null : System.Text.Json.JsonSerializer.Serialize(new {
            Codes = inspection.DamagedQrCodes.Select(c => c.Trim().ToUpperInvariant()).Order(StringComparer.Ordinal),
            inspection.GoodsCustody, Reason = inspection.Reason.Trim(), Photos = photoDigests });
        var requestHash = HashReceipt(id, qrCodes, lines, inspectionText is null ? note : $"{note}|POD:{inspectionText}");

        var prior = await store.FindByReceiptOperationKeyAsync(operationKey, cancellationToken);
        if (prior is not null)
        {
            if (prior.Shipment.Id != id || prior.Receipt?.Receipt.RequestHash != requestHash)
                throw ShipmentOperationException.Conflict(
                    "Idempotency key was already used for a different shipment receipt.");
            if (!await store.CanViewOrderAsync(prior.Order.Id, retailerUserId, actorRole, cancellationToken))
                throw ShipmentOperationException.Forbidden("You cannot confirm this shipment receipt.");
            return ToResult(prior);
        }
        // Checked after the replay return so lowering the limit never breaks a retry.
        if (photoUploads.Length > 0)
        {
            var maxPhotos = await MaxEvidenceImagesAsync(cancellationToken);
            if (photoUploads.Length > maxPhotos)
                throw ShipmentOperationException.Validation($"Chọn tối đa {maxPhotos} ảnh.");
        }

        await store.ExecuteInTransactionAsync(async transactionCancellationToken =>
        {
            var view = await store.FindByIdAsync(id, true, transactionCancellationToken)
                ?? throw ShipmentOperationException.NotFound("Shipment was not found.");
            if (!await store.CanViewOrderAsync(view.Order.Id, retailerUserId, actorRole, transactionCancellationToken))
                throw ShipmentOperationException.Forbidden("You cannot confirm this shipment receipt.");
            // Another identical request may have committed while this request waited for the part lock.
            if (view.Receipt is { } existing && existing.Receipt.OperationKey == operationKey &&
                existing.Receipt.RequestHash == requestHash) return;
            if (view.Shipment.Status != ShipmentStatuses.Delivering)
                throw ShipmentOperationException.Conflict("Only a dispatched shipment can be received.");
            if (view.Receipt is not null)
                throw ShipmentOperationException.Conflict("Shipment receipt was already confirmed.");
            if (view.Shipment.Version != data.ExpectedVersion)
                throw ShipmentOperationException.Conflict(
                    $"Shipment version is {view.Shipment.Version}; refresh and retry.");

            var expected = view.Lines
                .GroupBy(line => (line.OrderLineId, line.BatchId))
                .ToDictionary(group => group.Key, group => group.Sum(line => line.Quantity));
            if (expected.Count != lines.Length || lines.Any(line => !expected.ContainsKey((line.OrderLineId, line.BatchId))))
                throw ShipmentOperationException.Validation(
                    "Receipt must contain every shipment line and batch exactly once.");
            foreach (var line in lines)
            {
                var issued = expected[(line.OrderLineId, line.BatchId)];
                if (line.ReceivedQuantity < 0 || line.ReceivedQuantity > issued ||
                    line.DamagedQuantity < 0 || line.DamagedQuantity > line.ReceivedQuantity)
                    throw ShipmentOperationException.Validation(
                        "Receipt quantities must satisfy 0 <= damaged <= received <= issued.");
            }

            var labels = await store.ListLabelsAsync(id, true, transactionCancellationToken);
            var expectedCodes = labels.Select(item => item.Label.QrCode.Trim().ToUpperInvariant())
                .Order(StringComparer.Ordinal).ToArray();
            var expectedSet = expectedCodes.ToHashSet(StringComparer.Ordinal);
            if (expectedCodes.Length == 0 || qrCodes.Any(code => !expectedSet.Contains(code)))
                throw ShipmentOperationException.Validation(
                    "Every scanned QR label must belong to this shipment.");
            var priorDelivered = DeliveredInEarlierAttempts(ReadDeliveryOutcome(view.Shipment));
            if (labels.Any(item => item.Label.Status !=
                    (priorDelivered.Contains(item.Label.Id) ? QrLabelStatuses.Delivered : QrLabelStatuses.InTransit)))
                throw ShipmentOperationException.Conflict("Every dispatched QR label must still be in transit.");
            var expectedByBatch = expected.GroupBy(item => item.Key.BatchId)
                .ToDictionary(group => group.Key, group => group.Sum(item => item.Value));
            var labelByBatch = labels.GroupBy(item => item.BatchId)
                .ToDictionary(group => group.Key, group => group.Sum(item => item.Label.Quantity));
            if (expectedByBatch.Any(item => !labelByBatch.TryGetValue(item.Key, out var quantity) || quantity != item.Value))
                throw ShipmentOperationException.Conflict(
                    "Dispatched QR quantities do not match the shipment line and batch quantities.");

            var scannedSet = qrCodes.ToHashSet(StringComparer.Ordinal);
            var receiptLines = lines;
            if (priorDelivered.Count != 0)
            {
                if (labels.Any(item => priorDelivered.Contains(item.Label.Id) ==
                    scannedSet.Contains(item.Label.QrCode.Trim().ToUpperInvariant())))
                    throw ShipmentOperationException.Validation("Scan only the remaining cartons, or report a new delivery outcome.");
                var newByBatch = labels.Where(item => !priorDelivered.Contains(item.Label.Id))
                    .GroupBy(item => item.BatchId).ToDictionary(group => group.Key, group => group.Sum(item => item.Label.Quantity));
                if (lines.GroupBy(line => line.BatchId).Any(group => group.Sum(line => line.DamagedQuantity) > newByBatch.GetValueOrDefault(group.Key)))
                    throw ShipmentOperationException.Validation("Damage on a retry cannot exceed the newly received quantity.");
                foreach (var item in labels.Where(item => priorDelivered.Contains(item.Label.Id)))
                    scannedSet.Add(item.Label.QrCode.Trim().ToUpperInvariant());
                receiptLines = lines.Select(line => line with { ReceivedQuantity = expected[(line.OrderLineId, line.BatchId)] }).ToArray();
            }
            var scannedLabels = labels
                .Where(item => scannedSet.Contains(item.Label.QrCode.Trim().ToUpperInvariant()))
                .ToArray();
            var missingLabels = labels
                .Where(item => !scannedSet.Contains(item.Label.QrCode.Trim().ToUpperInvariant()))
                .ToArray();
            var scannedByBatch = scannedLabels.GroupBy(item => item.BatchId)
                .ToDictionary(group => group.Key, group => group.Sum(item => item.Label.Quantity));
            var receivedByBatch = receiptLines.GroupBy(line => line.BatchId)
                .ToDictionary(group => group.Key, group => group.Sum(line => line.ReceivedQuantity));
            if (receivedByBatch.Any(item =>
                item.Value > scannedByBatch.GetValueOrDefault(item.Key)))
                throw ShipmentOperationException.Validation(
                    "Received quantity cannot exceed the scanned QR label quantity.");

            var now = timeProvider.GetUtcNow();
            var hasException = missingLabels.Length > 0 || receiptLines.Any(line =>
                line.ReceivedQuantity < expected[(line.OrderLineId, line.BatchId)] || line.DamagedQuantity > 0);
            var usesReceiptInvoice = await store.UsesReceiptInvoiceAsync(view.Order.Id, transactionCancellationToken);
            if (hasException && inspection is null && usesReceiptInvoice && !view.Shipment.ReplacementCaseId.HasValue &&
                !view.Shipment.RetryOfShipmentId.HasValue && string.IsNullOrEmpty(view.Shipment.DeliveryOutcomeJson))
                throw ShipmentOperationException.Validation("Ghi kết quả thiếu/hỏng trong phần Kiểm hàng POD trước khi xác nhận nhận hàng.");
            if (inspection is not null)
            {
                if (!usesReceiptInvoice)
                    throw ShipmentOperationException.Conflict("Màn kiểm hàng POD chỉ áp dụng cho đợt giao tính hóa đơn theo thực nhận.");
                PodInspectionRules.Validate(inspection, receiptLines, labels, scannedSet, hasException, photoUploads.Length);
            }
            if (hasException && (view.Shipment.ReplacementCaseId.HasValue || view.Shipment.RetryOfShipmentId.HasValue))
                throw ShipmentOperationException.Conflict("Hãy ghi kết quả giao không thành công cho chuyến đổi hoặc giao bù có chênh lệch.");
            var receipt = new ReceiptConfirmation
            {
                Id = Guid.NewGuid(),
                SalesOrderId = view.Order.Id,
                ShipmentId = view.Shipment.Id,
                ConfirmedByRetailerUserId = retailerUserId,
                OperationKey = operationKey,
                RequestHash = requestHash,
                Status = hasException ? ReceiptConfirmationStatuses.Exception : ReceiptConfirmationStatuses.Confirmed,
                ConfirmedAt = now,
                Note = note,
                CreatedAt = now
            };
            store.AddReceipt(receipt);
            foreach (var line in receiptLines)
            {
                var issued = expected[(line.OrderLineId, line.BatchId)];
                var representativeLabel = (scannedLabels.FirstOrDefault(item => item.BatchId == line.BatchId)
                    ?? labels.First(item => item.BatchId == line.BatchId)).Label;
                store.AddReceiptLine(new ReceiptConfirmationItem
                {
                    Id = Guid.NewGuid(), ReceiptConfirmationId = receipt.Id,
                    SalesOrderLineId = line.OrderLineId, BatchId = line.BatchId,
                    BatchQrLabelId = representativeLabel.Id, ExpectedQuantity = issued,
                    ReceivedQuantity = line.ReceivedQuantity, DamagedQuantity = line.DamagedQuantity,
                    MissingQuantity = issued - line.ReceivedQuantity, ScannedAt = now
                });
            }
            if (hasException && inspection is not null)
            {
                if (photoUploads.Length > 0 && images is null) throw ShipmentOperationException.Conflict("Dịch vụ lưu ảnh chưa sẵn sàng.");
                var storedPhotos = new List<StoredImage>();
                foreach (var photo in photoUploads)
                    storedPhotos.Add(await images!.ValidateAndUploadAsync(ImageCategory.ClaimEvidence, photo, transactionCancellationToken));
                await store.AddPodClaimsAsync(view, receipt, receiptLines, labels, inspection, storedPhotos,
                    retailerUserId, now, transactionCancellationToken);
            }
            for (var index = 0; index < scannedLabels.Length; index++)
            {
                var label = scannedLabels[index].Label;
                store.AddReceiptQrLabel(new ReceiptConfirmationQrLabel
                {
                    Id = Guid.NewGuid(), ReceiptConfirmationId = receipt.Id,
                    BatchQrLabelId = label.Id, ScannedAt = now
                });
                if (priorDelivered.Contains(label.Id)) continue;
                var fromStatus = label.Status;
                label.Status = QrLabelStatuses.Delivered;
                label.Version++;
                label.UpdatedAt = now;
                store.AddLabelEvent(NewLabelEvent(label, retailerUserId,
                    $"shipment-receipt:{operationKey}:{index + 1}", fromStatus, view.Order.OrderCode, now));
            }
            for (var index = 0; index < missingLabels.Length; index++)
            {
                var label = missingLabels[index].Label;
                var fromStatus = label.Status;
                label.Status = QrLabelStatuses.Missing;
                label.Version++;
                label.UpdatedAt = now;
                store.AddLabelEvent(new QrLabelEvent
                {
                    Id = Guid.NewGuid(), BatchQrLabelId = label.Id, WarehouseId = label.CurrentWarehouseId,
                    PerformedByUserId = retailerUserId,
                    OperationKey = $"shipment-receipt-missing:{operationKey}:{index + 1}",
                    EventType = QrLabelEventTypes.Missing, FromStatus = fromStatus,
                    ToStatus = QrLabelStatuses.Missing, Quantity = label.Quantity,
                    ReferenceCode = view.Order.OrderCode,
                    Note = $"Thiếu tem khi nhà bán lẻ nhận phần giao {view.Shipment.ShipmentCode}",
                    OccurredAt = now
                });
            }

            view.Shipment.ReceivedQuantity = receiptLines.Sum(line => line.ReceivedQuantity);
            view.Shipment.ReceivedAt = now;
            view.Shipment.Status = hasException ? ShipmentStatuses.Exception : ShipmentStatuses.Received;
            view.Shipment.ExceptionReason = hasException
                ? "Có số lượng thiếu hoặc hư hỏng khi nhà bán lẻ nhận hàng."
                : null;
            view.Shipment.Version++;
            view.Shipment.UpdatedAt = now;

            var siblings = await store.ListByOrderAsync(view.Order.Id, transactionCancellationToken);
            var retryCompletedRoot = view.Shipment.RetryOfShipmentId.HasValue && await store.CompleteRedeliveryAsync(
                view.Shipment, now, transactionCancellationToken);
            var allReceived = siblings.All(item =>
                item.Id == view.Shipment.Id || (retryCompletedRoot && item.Id == view.Shipment.RetryOfShipmentId) ||
                item.Status is ShipmentStatuses.Received or ShipmentStatuses.ClosedUndelivered ||
                (item.Status == ShipmentStatuses.Exception && item.ReceivedAt.HasValue));
            if (view.Shipment.ReplacementCaseId is { } replacementId)
            {
                await store.UpdateReplacementAsync(replacementId, true, now, transactionCancellationToken);
                fullyReceivedOrderId = view.Order.Id;
            }
            else if ((view.Shipment.RetryOfShipmentId is null || retryCompletedRoot) &&
                     allReceived && await EveryWarehouseHasPartAsync(view.Order.Id, siblings, transactionCancellationToken))
            {
                fullyReceivedOrderId = view.Order.Id;
                var order = await store.FindOrderForUpdateAsync(view.Order.Id, transactionCancellationToken)
                    ?? throw ShipmentOperationException.NotFound("Order was not found.");
                if (order.Status != OrderStatuses.Delivered && order.Status != OrderStatuses.Completed)
                {
                    var fromStatus = order.Status;
                    order.Status = OrderStatuses.Delivered;
                    order.Version++;
                    order.UpdatedAt = now;
                    await paymentPlanService.CreateForDeliveredOrderAsync(
                        order, retailerUserId, now, transactionCancellationToken);
                    store.AddOrderHistory(new OrderStatusHistory
                    {
                        Id = Guid.NewGuid(), SalesOrderId = order.Id, FromStatus = fromStatus,
                        ToStatus = OrderStatuses.Delivered, ChangedByUserId = retailerUserId,
                        Reason = "Nhà bán lẻ đã xác nhận nhận mọi phần giao theo kho", ChangedAt = now
                    });
                }
            }
            await store.SaveChangesAsync(transactionCancellationToken);
            if (fullyReceivedOrderId.HasValue && view.Shipment.ReplacementCaseId == null)
                await store.SettleReceiptAsync(view.Order.Id, retailerUserId, now, transactionCancellationToken);
        }, cancellationToken);

        store.ClearTracking();

        // Outside the transaction on purpose. The receipt is the fact; points are a consequence of
        // it, and a loyalty problem must not roll back a delivery the retailer has already taken.
        // Evaluating is idempotent, so the next payment or complaint settles it if this misses.
        if (fullyReceivedOrderId is { } earnedOrderId)
        {
            await completion.EvaluateAsync(earnedOrderId, retailerUserId, cancellationToken);
        }

        return ToResult(await store.FindByIdAsync(id, false, cancellationToken)
            ?? throw ShipmentOperationException.Conflict("Receipt was committed but could not be reloaded."));
    }

    /// <summary>Admin switch that reveals expected carton QR codes for demo fast scanning.</summary>
    private async Task<bool> IsDemoFastScanEnabledAsync(CancellationToken cancellationToken) =>
        configurationStore is not null &&
        (await configurationStore.ListCurrentConfigurationsAsync(cancellationToken)).Any(item =>
            item.ConfigKey == BusinessConfigurationKeys.DemoFastScanEnabled && item.IsActive &&
            item.ConfigValue.Trim() == "true");

    private static ShipmentResult ToResult(ShipmentView view)
    {
        var log = ReadDeliveryOutcome(view.Shipment);
        var outcome = view.Shipment.Status == ShipmentStatuses.Exception ? log.Attempts.LastOrDefault() : null;
        var acceptedByLine = outcome is not null || (view.Shipment.Status == ShipmentStatuses.ClosedUndelivered && log.Attempts.Length > 0)
            ? log.Attempts.SelectMany(item => item.Cartons).Where(item => item.Disposition == Accepted)
                .ToLookup(item => (item.OrderLineId, item.BatchId))
            : null;
        var missingByLine = outcome?.Cartons.Where(item => item.Disposition == Missing)
            .ToLookup(item => (item.OrderLineId, item.BatchId));
        return new ShipmentResult(
            view.Shipment.Id, view.Order.Id, view.Order.OrderCode,
            view.Warehouse.Id, view.Warehouse.Code, view.Warehouse.Name,
            view.Shipment.PickingListId ?? Guid.Empty, view.PickingCode,
            view.Shipment.ShipmentCode, view.Shipment.Status,
            view.Shipment.TotalQuantity, view.Shipment.ReceivedQuantity,
            view.Shipment.DriverId, view.Shipment.DriverCodeSnapshot, view.Shipment.DriverNameSnapshot,
            view.Shipment.DriverPhoneSnapshot, view.Shipment.DriverLicenseSnapshot,
            view.Shipment.VehicleId, view.Shipment.PlateNumberSnapshot, view.Shipment.VehicleTypeSnapshot,
            view.Shipment.AssignedAt,
            view.Shipment.ReadyAt, view.Shipment.IssuedAt, view.Shipment.DispatchedAt,
            view.Shipment.ReceivedAt, view.Shipment.ExceptionReason,
            view.Shipment.Version, view.Shipment.CreatedAt, view.Shipment.UpdatedAt,
            view.Lines.Select(line => new ShipmentLineResult(
                line.OrderLineId, line.LineNumber, line.ProductId, line.Sku, line.ProductName,
                line.BatchId, line.BatchCode, line.Quantity, line.UnitPrice, line.NetAmount,
                acceptedByLine?[(line.OrderLineId, line.BatchId)].Sum(item => item.Quantity) ?? line.ReceivedQuantity,
                line.DamagedQuantity,
                missingByLine?[(line.OrderLineId, line.BatchId)].Sum(item => item.Quantity) ?? line.MissingQuantity)).ToArray(),
            view.Receipt is null ? null : new ShipmentReceiptResult(
                view.Receipt.Receipt.Id, view.Receipt.Receipt.Status, view.Receipt.Receipt.ConfirmedAt,
                view.Receipt.Receipt.Note,
                view.Receipt.QrCodes,
                view.Receipt.Lines.Where(line => line.SalesOrderLineId.HasValue)
                    .Select(line => new ShipmentReceiptLineResult(
                        line.SalesOrderLineId!.Value, line.BatchId, line.ExpectedQuantity,
                        line.ReceivedQuantity, line.DamagedQuantity, line.MissingQuantity)).ToArray()))
        {
            DeliveryOutcome = outcome?.Summary is { } summary ? summary with { ScheduledRetryAt = log.ScheduledRetryAt } : null,
            ReplacementCaseId = view.Shipment.ReplacementCaseId,
            BackorderPart = view.Shipment.BackorderPart,
            RetryOfShipmentId = view.Shipment.RetryOfShipmentId,
            RetryQuantity = view.Shipment.Status == ShipmentStatuses.Delivering && log.Attempts.Length != 0
                ? view.Shipment.TotalQuantity - view.Shipment.ReceivedQuantity
                : null
        };
    }

    private static ConfirmShipmentReceiptLineData[] NormalizeReceiptLines(
        IReadOnlyCollection<ConfirmShipmentReceiptLineData> values)
    {
        if (values.Count == 0)
            throw ShipmentOperationException.Validation("At least one receipt line is required.");
        if (values.Any(line => line.OrderLineId == Guid.Empty || line.BatchId == Guid.Empty))
            throw ShipmentOperationException.Validation("Order line id and batch id are required.");
        var result = values.OrderBy(line => line.OrderLineId).ThenBy(line => line.BatchId).ToArray();
        if (result.Select(line => (line.OrderLineId, line.BatchId)).Distinct().Count() != result.Length)
            throw ShipmentOperationException.Validation("Receipt line and batch pairs cannot be repeated.");
        return result;
    }

    private static string[] NormalizeQrCodes(IReadOnlyCollection<string> values)
    {
        if (values.Count == 0)
            throw ShipmentOperationException.Validation("At least one QR code is required.");
        var result = values.Select(value => string.IsNullOrWhiteSpace(value)
                ? throw ShipmentOperationException.Validation("QR code cannot be empty.")
                : value.Trim().ToUpperInvariant())
            .Order(StringComparer.Ordinal).ToArray();
        if (result.Distinct(StringComparer.Ordinal).Count() != result.Length)
            throw ShipmentOperationException.Validation("QR codes cannot be repeated.");
        return result;
    }

    private static string NormalizeOperationKey(string value)
    {
        if (string.IsNullOrWhiteSpace(value))
            throw ShipmentOperationException.Validation("Idempotency-Key header is required.");
        value = value.Trim();
        if (value.Length > 80)
            throw ShipmentOperationException.Validation("Idempotency-Key cannot exceed 80 characters.");
        return value;
    }

    private static string? NormalizeNote(string? value)
    {
        if (value?.Trim().Length > 500)
            throw ShipmentOperationException.Validation("Note cannot exceed 500 characters.");
        return string.IsNullOrWhiteSpace(value) ? null : value.Trim();
    }

    private static string HashReceipt(
        Guid shipmentId, IEnumerable<string> qrCodes,
        IEnumerable<ConfirmShipmentReceiptLineData> lines, string? note)
    {
        var lineText = string.Join(';', lines.Select(line => string.Create(CultureInfo.InvariantCulture,
            $"{line.OrderLineId:N}:{line.BatchId:N}:{line.ReceivedQuantity}:{line.DamagedQuantity}")));
        var canonical = $"{shipmentId:N}|{string.Join(',', qrCodes)}|{lineText}|{note}";
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(canonical))).ToLowerInvariant();
    }

    private static QrLabelEvent NewLabelEvent(
        BatchQrLabel label, Guid actorUserId, string operationKey,
        string fromStatus, string orderCode, DateTimeOffset now) => new()
        {
            Id = Guid.NewGuid(), BatchQrLabelId = label.Id, WarehouseId = label.CurrentWarehouseId,
            PerformedByUserId = actorUserId, OperationKey = operationKey,
            EventType = QrLabelEventTypes.RetailerReceived, FromStatus = fromStatus,
            ToStatus = QrLabelStatuses.Delivered, Quantity = label.Quantity,
            ReferenceCode = orderCode, Note = "Nhà bán lẻ xác nhận tem theo phần giao", OccurredAt = now
        };

    private static string NormalizeReason(string reason)
    {
        if (string.IsNullOrWhiteSpace(reason))
            throw ShipmentOperationException.Validation("Exception reason is required.");
        reason = reason.Trim();
        if (reason.Length > 500)
            throw ShipmentOperationException.Validation("Exception reason cannot exceed 500 characters.");
        return reason;
    }

    private static readonly HashSet<string> ShipmentStatusSet =
    [
        ShipmentStatuses.WaitingToPick,
        ShipmentStatuses.Ready,
        ShipmentStatuses.Issued,
        ShipmentStatuses.Delivering,
        ShipmentStatuses.Received,
        ShipmentStatuses.Exception,
        ShipmentStatuses.ClosedUndelivered
    ];
}
