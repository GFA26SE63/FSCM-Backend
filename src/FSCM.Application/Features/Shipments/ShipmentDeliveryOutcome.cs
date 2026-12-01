using System.Security.Cryptography;
using System.Text.Json;
using FSCM.Application.Features.QrLabels;
using FSCM.Domain.Authorization;
using FSCM.Domain.Entities;

namespace FSCM.Application.Features.Shipments;

public sealed partial class ShipmentService
{
    private const string Accepted = "Accepted";
    private const string OnVehicle = "OnVehicle";
    private const string Missing = "Missing";

    private sealed record OutcomeCarton(Guid LabelId, Guid OrderLineId, Guid BatchId, string QrCode, decimal Quantity, string Disposition);
    private sealed record RecordedDeliveryOutcome(
        DeliveryOutcomeSummary Summary, DateTimeOffset? StartedAt, DateTimeOffset? PlannedAt,
        Guid ActorId, string ActorRole, string? Evidence, string RequestHash, OutcomeCarton[] Cartons);
    private sealed record DeliveryOutcomeLog(RecordedDeliveryOutcome[] Attempts, DateTimeOffset? ScheduledRetryAt = null);

    private static DeliveryOutcomeLog ReadDeliveryOutcome(Shipment shipment) =>
        shipment.DeliveryOutcomeJson is { } json
            ? JsonSerializer.Deserialize<DeliveryOutcomeLog>(json)!
            : new([]);

    public async Task<ShipmentResult> RecordDeliveryOutcomeAsync(
        Guid id, RecordDeliveryOutcomeData data, Guid actorId, string actorRole, CancellationToken cancellationToken)
    {
        if (actorRole is not (SystemRoles.Admin or SystemRoles.Operator or SystemRoles.WarehouseKeeper or SystemRoles.Retailer))
            throw ShipmentOperationException.Forbidden("You cannot record this delivery outcome.");
        if (data.AttemptId == Guid.Empty || string.IsNullOrWhiteSpace(data.Reason))
            throw ShipmentOperationException.Validation("A delivery attempt identifier and reason are required.");
        var reason = NormalizeReason(data.Reason);
        var evidence = data.Evidence?.Trim();
        if (evidence?.Length > 2000 || (actorRole != SystemRoles.Retailer && string.IsNullOrEmpty(evidence)))
            throw ShipmentOperationException.Validation("Dispatch staff must provide evidence of the delivery outcome (max 2000 characters).");
        var accepted = OutcomeCodes(data.AcceptedQrCodes);
        var onVehicle = OutcomeCodes(data.OnVehicleQrCodes);
        var missing = OutcomeCodes(data.MissingQrCodes);
        var supplied = accepted.Concat(onVehicle).Concat(missing).ToArray();
        if (supplied.Distinct(StringComparer.Ordinal).Count() != supplied.Length ||
            (data.RemainingOnVehicle && onVehicle.Length != 0))
            throw ShipmentOperationException.Validation("Specify each carton in exactly one disposition.");
        var hash = Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(
            new { reason, evidence, accepted, onVehicle, missing, data.RemainingOnVehicle })));

        await store.ExecuteInTransactionAsync(async token =>
        {
            var view = await store.FindByIdAsync(id, true, token)
                ?? throw ShipmentOperationException.NotFound("Shipment was not found.");
            var allowed = actorRole == SystemRoles.Retailer
                ? await store.CanViewOrderAsync(view.Order.Id, actorId, actorRole, token)
                : await store.CanAccessWarehouseAsync(actorId, actorRole, view.Shipment.WarehouseId, token);
            if (!allowed) throw ShipmentOperationException.Forbidden("You cannot record this delivery outcome.");
            var outcomeLog = ReadDeliveryOutcome(view.Shipment);
            var prior = outcomeLog.Attempts.SingleOrDefault(item => item.Summary.AttemptId == data.AttemptId);
            if (prior is not null)
            {
                if (prior.RequestHash != hash || prior.ActorId != actorId)
                    throw ShipmentOperationException.Conflict("The delivery attempt was already recorded with different details.");
                return;
            }
            if (view.Shipment.Status != ShipmentStatuses.Delivering || view.Receipt is not null)
                throw ShipmentOperationException.Conflict("Only an active shipment without an outcome can be recorded.");
            if (view.Shipment.Version != data.ExpectedVersion)
                throw ShipmentOperationException.Conflict("Shipment changed. Refresh and retry.");

            var labels = await store.ListLabelsAsync(id, true, token);
            var priorDelivered = DeliveredInEarlierAttempts(outcomeLog);
            if (labels.Count == 0 || labels.Any(item => item.Label.Status !=
                    (priorDelivered.Contains(item.Label.Id) ? QrLabelStatuses.Delivered : QrLabelStatuses.InTransit)))
                throw ShipmentOperationException.Conflict("The shipment must still hold its dispatched QR labels.");
            var outstanding = labels.Where(item => !priorDelivered.Contains(item.Label.Id)).ToArray();
            var labelCodes = outstanding.Select(item => item.Label.QrCode.Trim().ToUpperInvariant()).ToHashSet(StringComparer.Ordinal);
            if (supplied.Any(code => !labelCodes.Contains(code)) || (!data.RemainingOnVehicle && supplied.Length != outstanding.Length))
                throw ShipmentOperationException.Validation("The outcome must account for every dispatched carton.");

            var linesByBatch = view.Lines.GroupBy(line => line.BatchId).ToDictionary(group => group.Key, group => group.ToArray());
            if (labels.GroupBy(item => item.BatchId).Any(group => !linesByBatch.TryGetValue(group.Key, out var lines) ||
                lines.Select(line => line.OrderLineId).Distinct().Count() != 1 || lines.Sum(line => line.Quantity) != group.Sum(item => item.Label.Quantity)) ||
                labels.Sum(item => item.Label.Quantity) != view.Shipment.TotalQuantity)
                throw ShipmentOperationException.Conflict("The dispatched cartons do not match the shipment lines and batches.");

            var acceptedSet = accepted.ToHashSet(StringComparer.Ordinal);
            var missingSet = missing.ToHashSet(StringComparer.Ordinal);
            var cartons = outstanding.Select(item =>
            {
                var code = item.Label.QrCode.Trim().ToUpperInvariant();
                var disposition = acceptedSet.Contains(code) ? Accepted : missingSet.Contains(code) ? Missing : OnVehicle;
                return new OutcomeCarton(item.Label.Id, linesByBatch[item.BatchId][0].OrderLineId, item.BatchId,
                    code, item.Label.Quantity, disposition);
            }).OrderBy(item => item.QrCode, StringComparer.Ordinal).ToArray();
            if (cartons.All(item => item.Disposition == Accepted))
                throw ShipmentOperationException.Validation("Confirm a complete delivery using the standard receipt.");

            var now = timeProvider.GetUtcNow();
            var result = new DeliveryOutcomeSummary(data.AttemptId, now, reason,
                cartons.Where(item => item.Disposition == OnVehicle).Sum(item => item.Quantity),
                cartons.Where(item => item.Disposition == Missing).Sum(item => item.Quantity));
            var attempt = new RecordedDeliveryOutcome(result, view.Shipment.DispatchedAt, outcomeLog.ScheduledRetryAt,
                actorId, actorRole, evidence, hash, cartons);
            view.Shipment.DeliveryOutcomeJson = JsonSerializer.Serialize(new DeliveryOutcomeLog([.. outcomeLog.Attempts, attempt]));
            view.Shipment.ReceivedQuantity = labels.Where(item => priorDelivered.Contains(item.Label.Id)).Sum(item => item.Label.Quantity)
                + cartons.Where(item => item.Disposition == Accepted).Sum(item => item.Quantity);
            view.Shipment.Status = ShipmentStatuses.Exception;
            view.Shipment.ExceptionReason = reason;
            view.Shipment.Version++;
            view.Shipment.UpdatedAt = now;
            var labelsById = labels.ToDictionary(item => item.Label.Id, item => item.Label);
            foreach (var carton in cartons.Where(item => item.Disposition != OnVehicle))
            {
                var label = labelsById[carton.LabelId];
                var fromStatus = label.Status;
                label.Status = carton.Disposition == Accepted ? QrLabelStatuses.Delivered : QrLabelStatuses.Missing;
                label.Version++;
                label.UpdatedAt = now;
                var operationKey = $"outcome:{data.AttemptId:N}:{label.Id:N}";
                var log = NewLabelEvent(label, actorId, operationKey, fromStatus, view.Order.OrderCode, now);
                log.Note = $"Kết quả giao hàng {view.Shipment.ShipmentCode}";
                if (carton.Disposition == Missing)
                {
                    log.EventType = QrLabelEventTypes.Missing;
                    log.ToStatus = QrLabelStatuses.Missing;
                }
                store.AddLabelEvent(log);
            }
            await store.SaveChangesAsync(token);
        }, cancellationToken);
        store.ClearTracking();
        return ToResult(await store.FindByIdAsync(id, false, cancellationToken)
            ?? throw ShipmentOperationException.Conflict("Delivery outcome could not be reloaded."));
    }

    private static string[] OutcomeCodes(IReadOnlyCollection<string>? values) =>
        values is { Count: > 0 } ? NormalizeQrCodes(values) : [];

    private static HashSet<Guid> DeliveredInEarlierAttempts(DeliveryOutcomeLog log) =>
        log.Attempts.SelectMany(item => item.Cartons)
            .Where(item => item.Disposition == Accepted).Select(item => item.LabelId).ToHashSet();

    public Task<ShipmentResult> ScheduleDeliveryRetryAsync(Guid id, ScheduleDeliveryRetryData data,
        Guid actorId, string actorRole, CancellationToken cancellationToken) =>
        ChangeDeliveryRetryAsync(id, data.ExpectedVersion, data.ScheduledAt, actorId, actorRole, cancellationToken);

    public Task<ShipmentResult> StartDeliveryRetryAsync(Guid id, int expectedVersion, Guid actorId, string actorRole,
        CancellationToken cancellationToken) =>
        ChangeDeliveryRetryAsync(id, expectedVersion, null, actorId, actorRole, cancellationToken);

    private async Task<ShipmentResult> ChangeDeliveryRetryAsync(Guid id, int version, DateTimeOffset? scheduledAt,
        Guid actorId, string actorRole, CancellationToken cancellationToken)
    {
        await store.ExecuteInTransactionAsync(async token =>
        {
            var view = await store.FindByIdAsync(id, true, token)
                ?? throw ShipmentOperationException.NotFound("Shipment was not found.");
            if (!await store.CanAccessWarehouseAsync(actorId, actorRole, view.Shipment.WarehouseId, token))
                throw ShipmentOperationException.Forbidden("You cannot retry delivery from this warehouse.");
            var shipment = view.Shipment;
            var log = ReadDeliveryOutcome(shipment);
            var last = log.Attempts.LastOrDefault();
            if (shipment.Status != ShipmentStatuses.Exception || last is null ||
                last.Summary.OnVehicleQuantity <= 0 || last.Summary.OnVehicleQuantity != shipment.TotalQuantity - shipment.ReceivedQuantity)
                throw ShipmentOperationException.Conflict("This retry requires every outstanding carton to still be on the original vehicle.");
            if (shipment.Version != version)
                throw ShipmentOperationException.Conflict("Shipment changed. Refresh and retry.");
            if (await store.HasWarehouseReturnAsync(shipment.Id, token))
                throw ShipmentOperationException.Conflict("Đã lập phiếu hàng về kho cho chuyến này.");
            var now = timeProvider.GetUtcNow();
            if (scheduledAt is { } planned)
            {
                if (planned < now)
                    throw ShipmentOperationException.Validation("The scheduled retry time must be in the future.");
                shipment.DeliveryOutcomeJson = JsonSerializer.Serialize(log with { ScheduledRetryAt = planned.ToUniversalTime() });
            }
            else
            {
                if (log.ScheduledRetryAt is not { } plan || plan > now)
                    throw ShipmentOperationException.Conflict("Schedule the retry and wait for the scheduled time before starting.");
                if (shipment.DriverId is not { } driver || shipment.VehicleId is not { } vehicle ||
                    await store.IsTransportResourceBusyAsync(driver, vehicle, id, token))
                    throw ShipmentOperationException.Conflict("The original transport is not available for retry.");
                var driverRecord = await store.FindDriverAsync(driver, token);
                var vehicleRecord = await store.FindVehicleAsync(vehicle, token);
                if (driverRecord is not { IsActive: true } || vehicleRecord is not { IsActive: true } ||
                    driverRecord.WarehouseId != shipment.WarehouseId || vehicleRecord.WarehouseId != shipment.WarehouseId ||
                    vehicleRecord.Capacity < last.Summary.OnVehicleQuantity)
                    throw ShipmentOperationException.Conflict("The original transport is no longer eligible for retry.");
                var labels = await store.ListLabelsAsync(id, false, token);
                var priorDelivered = DeliveredInEarlierAttempts(log);
                var onVehicle = last.Cartons.Where(item => item.Disposition == OnVehicle).Select(item => item.LabelId).ToHashSet();
                if (!onVehicle.SetEquals(labels.Where(item => item.Label.Status == QrLabelStatuses.InTransit).Select(item => item.Label.Id)) ||
                    !priorDelivered.SetEquals(labels.Where(item => item.Label.Status == QrLabelStatuses.Delivered).Select(item => item.Label.Id)))
                    throw ShipmentOperationException.Conflict("The cartons are no longer on the original vehicle.");
                if (deliveryGuard is not null)
                {
                    var quantities = last.Cartons.Where(item => item.Disposition == OnVehicle)
                        .ToLookup(item => (item.OrderLineId, item.BatchId));
                    var remaining = view.Lines.GroupBy(line => (line.OrderLineId, line.BatchId))
                        .Where(group => quantities.Contains(group.Key))
                        .Select(group => group.First() with { Quantity = quantities[group.Key].Sum(item => item.Quantity) }).ToArray();
                    if (remaining.Sum(line => line.Quantity) != last.Summary.OnVehicleQuantity)
                        throw ShipmentOperationException.Conflict("Tem còn trên xe không khớp lô của phần giao lại.");
                    await deliveryGuard.ValidateDispatchAsync(view with { Lines = remaining }, now, token, useOriginalDeadline: false);
                }
                shipment.Status = ShipmentStatuses.Delivering;
                shipment.DispatchedAt = now;
                shipment.ExceptionReason = null;
            }
            var reason = scheduledAt is { } value
                ? $"Hẹn giao lại lúc {value.ToOffset(VietnamOffset):dd/MM/yyyy HH:mm}"
                : "Bắt đầu giao lại trên xe đang giữ hàng";
            store.AddOrderHistory(new OrderStatusHistory
            {
                Id = Guid.NewGuid(), SalesOrderId = view.Order.Id, ChangedByUserId = actorId,
                FromStatus = view.Order.Status, ToStatus = view.Order.Status, ChangedAt = now,
                Reason = $"{shipment.ShipmentCode}: {reason}"
            });
            shipment.Version++;
            shipment.UpdatedAt = now;
            await store.SaveChangesAsync(token);
        }, cancellationToken);
        store.ClearTracking();
        return ToResult(await store.FindByIdAsync(id, false, cancellationToken)
            ?? throw ShipmentOperationException.Conflict("Delivery retry could not be reloaded."));
    }
}
