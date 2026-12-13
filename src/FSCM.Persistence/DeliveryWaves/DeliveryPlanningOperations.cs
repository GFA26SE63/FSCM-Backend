using System.Text.Json;
using FSCM.Application.Features.DeliveryWaves;
using FSCM.Application.Features.Orders;
using FSCM.Domain.Authorization;
using FSCM.Domain.Entities;
using Microsoft.EntityFrameworkCore;

namespace FSCM.Persistence.DeliveryWaves;

public sealed partial class DeliveryPlanningStore
{
    private static DeliveryPlanTerms TermsFor(DeliveryPlan p) => new() {
        LatestArrivalDate = p.LatestArrivalDate, MinimumDeliveryCartons = p.MinimumDeliveryCartons,
        MaximumDeliveries = p.MaximumDeliveries, BookingRequired = p.BookingRequired,
        CustomerPickup = p.CustomerPickup, HoldHours = p.HoldHours, ExpiryAction = p.ExpiryAction };

    private static void ApplyTerms(DeliveryPlan p, DeliveryPlanTerms terms)
    {
        DeliveryOperationsRules.ValidateTerms(terms);
        p.LatestArrivalDate = terms.LatestArrivalDate; p.MinimumDeliveryCartons = terms.MinimumDeliveryCartons;
        p.MaximumDeliveries = terms.MaximumDeliveries; p.BookingRequired = terms.BookingRequired;
        p.CustomerPickup = terms.CustomerPickup; p.HoldHours = terms.HoldHours; p.ExpiryAction = terms.ExpiryAction;
    }

    private static DeliveryPlanTerms AcceptedTerms(DeliveryPlan p) => p.AcceptedTermsJson is { } json
        ? JsonSerializer.Deserialize<DeliveryPlanTerms>(json) ?? new()
        : TermsFor(p) with { ExpiryAction = "AwaitDecision" };

    private static DeliveryCancellationInput[] ProposedCancellations(DeliveryPlan p) =>
        p.ProposedCancellationsJson is { } json ? JsonSerializer.Deserialize<DeliveryCancellationInput[]>(json) ?? [] : [];

    private Task<DeliveryWave[]> CustomerWaves(Guid planId, CancellationToken ct) => db.DeliveryWaves
        .Where(w => w.DeliveryPlanId == planId && w.Status != "Cancelled" &&
            (w.ExecutionOrderId == null || !db.SalesOrderRecords.Any(o => o.Id == w.ExecutionOrderId && Cancelled.Contains(o.Status))))
        .OrderBy(w => w.Sequence).ToArrayAsync(ct);

    private async Task<string> CustomerKey(DeliveryPlan plan, CancellationToken ct)
    {
        var waves = await CustomerWaves(plan.Id, ct);
        var ids = waves.Select(w => w.Id).ToArray();
        var lines = await db.DeliveryWaveLines.Where(l => ids.Contains(l.DeliveryWaveId)).ToArrayAsync(ct);
        var cancellations = await db.Set<DeliveryDemandCancellation>().Where(c => c.DeliveryPlanId == plan.Id)
            .Select(c => new DeliveryCancellationInput(c.ProductId, c.Quantity)).ToArrayAsync(ct);
        var terms = TermsFor(plan);
        return DeliveryOperationsRules.Hash(JsonSerializer.Serialize(new {
            terms.LatestArrivalDate, terms.BookingRequired, terms.CustomerPickup, terms.MaximumDeliveries, terms.ExpiryAction,
            deliveries = DeliveryOperationsRules.CustomerSignature(waves.Select(w => new DeliveryCustomerWave(w.WarehouseId,
                w.DeliveryDate, lines.Where(l => l.DeliveryWaveId == w.Id).Select(l => new DeliveryDemand(l.ProductId, l.Quantity)).ToArray(),
                w.SlotStart, w.SlotEnd)).ToArray(), plan.CustomerPickup),
            cancelled = cancellations.Concat(ProposedCancellations(plan)).GroupBy(c => c.ProductId).OrderBy(g => g.Key)
                .Select(g => new { product = g.Key, quantity = g.Sum(c => c.Quantity).ToString("G29", System.Globalization.CultureInfo.InvariantCulture) })
        }));
    }

    private async Task EnsureCustomerSnapshot(DeliveryPlan plan, CancellationToken ct)
    {
        if (!plan.ConfirmedAt.HasValue || plan.ConfirmedCustomerKey is not null) return;
        plan.ConfirmedCustomerKey = await CustomerKey(plan, ct);
        plan.AcceptedTermsJson ??= JsonSerializer.Serialize(TermsFor(plan));
    }

    private async Task UpdateCustomerImpact(DeliveryPlan plan, CancellationToken ct)
    {
        plan.RequiresReconfirmation = plan.ConfirmedAt.HasValue &&
            plan.ConfirmedCustomerKey != await CustomerKey(plan, ct);
    }

    private static bool HoldCurrent(DeliveryPlan plan, DateTimeOffset now) =>
        plan.HoldStatus is "Active" or "None" && (!plan.HoldExpiresAt.HasValue || plan.HoldExpiresAt > now);

    private void StartHold(DeliveryPlan plan, bool hasSources, bool restart = false)
    {
        plan.HoldStatus = hasSources ? "Active" : "None";
        if (restart || !plan.HoldExpiresAt.HasValue)
            plan.HoldExpiresAt = clock.GetUtcNow().AddHours(plan.HoldHours);
    }

    private void CancelWave(DeliveryWave wave, string reason)
    {
        wave.Status = "Cancelled"; wave.CancelledAt = clock.GetUtcNow(); wave.CancellationReason = reason;
        wave.BookingKey = null;
        if (wave.BookingStatus == "Confirmed") wave.BookingStatus = "Cancelled";
        wave.Version++;
    }

    private void ApplyBooking(DeliveryPlan plan, SalesOrder order, DeliveryWave wave, DeliveryWaveBooking? input)
    {
        var booking = input ?? new(wave.BookingStatus, wave.BookingReference, wave.SlotStart, wave.SlotEnd);
        if (booking.Status is not ("NotRequired" or "Pending" or "Confirmed" or "Cancelled"))
            throw OrderOperationException.Validation("Trạng thái booking không hợp lệ.");
        if (booking.Status == "NotRequired" && plan.BookingRequired) booking = booking with { Status = "Pending" };
        if (booking.Reference?.Length > 100 || (booking.SlotStart.HasValue != booking.SlotEnd.HasValue) ||
            (booking.SlotStart.HasValue && (booking.SlotStart >= booking.SlotEnd || booking.SlotEnd - booking.SlotStart > TimeSpan.FromHours(24) ||
                !wave.DeliveryDate.HasValue || DateOnly.FromDateTime(booking.SlotStart.Value.ToOffset(TimeSpan.FromHours(7)).DateTime) != wave.DeliveryDate)))
            throw OrderOperationException.Validation("Slot phải có giờ bắt đầu/kết thúc hợp lệ trong ngày giao, dài tối đa 24 giờ.");
        if (booking.Status == "Confirmed" && !DeliveryOperationsRules.ValidBooking(wave.DeliveryDate, booking.Reference, booking.SlotStart, booking.SlotEnd))
            throw OrderOperationException.Validation("Booking đã xác nhận cần mã đặt lịch và khoảng giờ hợp lệ.");
        if (booking.Status == "Confirmed" && booking.SlotEnd <= clock.GetUtcNow())
            throw OrderOperationException.Conflict("Slot đã qua; cập nhật booking nhận hàng mới.");
        if (plan.LatestArrivalDate.HasValue && booking.SlotEnd.HasValue &&
            DateOnly.FromDateTime(booking.SlotEnd.Value.ToOffset(TimeSpan.FromHours(7)).DateTime) > plan.LatestArrivalDate)
            throw OrderOperationException.Conflict("Slot nhận hàng vượt hạn nhận cuối cùng.");
        wave.BookingStatus = booking.Status; wave.BookingReference = booking.Reference?.Trim();
        wave.SlotStart = booking.SlotStart; wave.SlotEnd = booking.SlotEnd;
        var place = plan.CustomerPickup ? wave.WarehouseId?.ToString() : order.DeliveryAddress.Trim().ToUpperInvariant();
        wave.BookingKey = booking.Status == "Confirmed"
            ? $"{order.RetailerId:N}:{DeliveryOperationsRules.Hash(place ?? "")[..16]}:{wave.BookingReference!.ToUpperInvariant()}" : null;
    }

    private async Task<DeliveryOperationIssue[]> OperationIssues(DeliveryPlan plan, CancellationToken ct)
    {
        var waves = await CustomerWaves(plan.Id, ct);
        var ids = waves.Select(w => w.Id).ToArray();
        var lines = await db.DeliveryWaveLines.Where(l => ids.Contains(l.DeliveryWaveId)).ToArrayAsync(ct);
        var dated = waves.Where(w => w.WarehouseId.HasValue && w.DeliveryDate.HasValue).ToArray();
        var issues = DeliveryOperationsRules.CheckQuantities(dated.Where(w => w.ExecutionOrderId == null).Select(w => lines.Where(l => l.DeliveryWaveId == w.Id).Sum(l => l.Quantity)).ToArray(),
            plan.MinimumDeliveryCartons, 100).Where(i => i.Code != "maximum_deliveries").ToList();
        if (dated.Length > plan.MaximumDeliveries)
            issues.Add(new("maximum_deliveries", $"Có {dated.Length} đợt giao, vượt mức tối đa {plan.MaximumDeliveries}.", true));
        if (lines.Any(l => l.SourceKind == "Unscheduled") && !plan.LatestArrivalDate.HasValue)
            issues.Add(new("shortage_deadline", "Phần chưa có lịch cần hạn nhận hàng cuối cùng hoặc đề xuất hủy phần thiếu trước khi gửi retailer.", true));
        if (waves.Any(w => w.ExecutionOrderId == null) && DeliveryOperationsRules.DeadlinePassed(plan.LatestArrivalDate, clock.GetUtcNow()))
            issues.Add(new("deadline_passed", "Đã quá hạn nhận hàng; cần xử lý phần thiếu hoặc đề xuất gia hạn.", true));
        if (!HoldCurrent(plan, clock.GetUtcNow()))
            issues.Add(new("hold_expired", "Phương án đã hết thời hạn giữ/phản hồi. Giữ lại nguồn trước khi duyệt hoặc xác nhận.", true));
        foreach (var wave in dated.Where(w => w.ExecutionOrderId == null && plan.BookingRequired && w.BookingStatus != "Confirmed"))
            issues.Add(new("booking_pending", $"Đợt {wave.Sequence} cần booking được xác nhận trước khi chuẩn bị DO.", false, wave.Id));
        foreach (var wave in dated.Where(w => w.ExecutionOrderId == null && w.BookingStatus == "Confirmed" && w.SlotEnd <= clock.GetUtcNow()))
            issues.Add(new("booking_expired", $"Slot đợt {wave.Sequence} đã qua; cần bố trí lại booking.", true, wave.Id));
        return issues.ToArray();
    }

    private async Task ValidateApprovalOperations(DeliveryPlan plan, string? overrideReason, CancellationToken ct)
    {
        var issues = await OperationIssues(plan, ct);
        var blocked = issues.FirstOrDefault(i => i.BlocksWithoutCorrection);
        if (blocked is not null) throw OrderOperationException.Conflict(blocked.Message);
        if (issues.Any(i => i.Code == "minimum_delivery"))
        {
            if (string.IsNullOrWhiteSpace(overrideReason) || overrideReason.Trim().Length > 1000)
                throw OrderOperationException.Validation("Cần lý do duyệt ngoại lệ mức giao tối thiểu (tối đa 1.000 ký tự).");
            plan.MinimumDeliveryOverrideReason = overrideReason.Trim();
        }
    }

    private static bool RequiresTermsAcknowledgement(DeliveryPlan plan) => plan.LatestArrivalDate.HasValue ||
        plan.BookingRequired || plan.CustomerPickup || plan.MaximumDeliveries < 100 ||
        plan.ExpiryAction == "AutoCancel" || ProposedCancellations(plan).Length > 0;

    private async Task<string?> AcknowledgementToken(DeliveryPlan plan, CancellationToken ct) =>
        plan.Status == "Approved" && RequiresTermsAcknowledgement(plan)
            ? DeliveryOperationsRules.Hash($"{plan.Id}:{plan.Version}:{await CustomerKey(plan, ct)}") : null;

    private async Task InitializePolicy(DeliveryPlan plan, SalesOrder order, CancellationToken ct)
    {
        plan.HoldStatus = "None";
        var policy = await db.Set<DeliveryRetailerPolicy>().AsNoTracking().SingleOrDefaultAsync(p => p.RetailerId == order.RetailerId, ct);
        if (policy is null) return;
        var terms = JsonSerializer.Deserialize<DeliveryPlanTerms>(policy.TermsJson) ?? new();
        if (policy.MaximumBackorderDays.HasValue)
            terms = terms with { LatestArrivalDate = DateOnly.FromDateTime(order.ServerReceivedAt.ToOffset(TimeSpan.FromHours(7)).DateTime).AddDays(policy.MaximumBackorderDays.Value) };
        ApplyTerms(plan, terms); plan.RetailerPolicyVersion = policy.Version;
        plan.AcceptedTermsJson = JsonSerializer.Serialize(terms);
    }

    public async Task<DeliveryRetailerPolicyResult> GetRetailerPolicyAsync(Guid retailerId, string role, CancellationToken ct)
    {
        DeliveryWaveRules.RequireStaff(role);
        if (!await db.RetailerRecords.AnyAsync(r => r.Id == retailerId, ct)) throw OrderOperationException.NotFound("Không tìm thấy retailer.");
        var p = await db.Set<DeliveryRetailerPolicy>().AsNoTracking().SingleOrDefaultAsync(p => p.RetailerId == retailerId, ct);
        return new(retailerId, p?.Version ?? 0, p is null ? new() : JsonSerializer.Deserialize<DeliveryPlanTerms>(p.TermsJson) ?? new(),
            p?.MaximumBackorderDays, p?.AgreementReference);
    }

    public async Task<DeliveryRetailerPolicyResult> UpdateRetailerPolicyAsync(Guid retailerId, UpdateDeliveryRetailerPolicy request,
        Guid actor, string role, CancellationToken ct)
    {
        if (role != SystemRoles.Admin) throw OrderOperationException.Forbidden("Chỉ Admin được sửa chính sách giao mặc định.");
        await GetRetailerPolicyAsync(retailerId, role, ct);
        if (request.Terms is null || request.MaximumBackorderDays is < 1 or > 365 || request.AgreementReference?.Length > 1000 || request.Terms.LatestArrivalDate.HasValue)
            throw OrderOperationException.Validation("Mặc định dùng 1–365 ngày chờ; hạn cụ thể đặt tại SO. Tham chiếu thỏa thuận tối đa 1.000 ký tự.");
        if (request.Terms.ExpiryAction == "AutoCancel" && (request.MaximumBackorderDays is null || string.IsNullOrWhiteSpace(request.AgreementReference)))
            throw OrderOperationException.Validation("Tự hủy phần thiếu cần số ngày chờ và tham chiếu thỏa thuận khách hàng.");
        DeliveryOperationsRules.ValidateTerms(request.Terms with { LatestArrivalDate = request.MaximumBackorderDays.HasValue ? Today.AddDays(request.MaximumBackorderDays.Value) : null });
        await Atomic(async token => {
            var p = await db.Set<DeliveryRetailerPolicy>().SingleOrDefaultAsync(p => p.RetailerId == retailerId, token);
            if ((p?.Version ?? 0) != request.ExpectedVersion) throw OrderOperationException.Conflict("Chính sách đã thay đổi, hãy tải lại.");
            if (p is null) { p = new() { RetailerId = retailerId, Version = 0 }; db.Add(p); }
            p.TermsJson = JsonSerializer.Serialize(request.Terms); p.MaximumBackorderDays = request.MaximumBackorderDays;
            p.AgreementReference = request.AgreementReference?.Trim(); p.UpdatedByUserId = actor; p.UpdatedAt = clock.GetUtcNow(); p.Version++;
            db.AuditLogRecords.Add(new() { Id = Guid.NewGuid(), EntityName = "DeliveryRetailerPolicy", EntityId = retailerId,
                UserAccountId = actor, Action = "Updated", NewValues = JsonSerializer.Serialize(request), CreatedAt = clock.GetUtcNow() });
            await db.SaveChangesAsync(token);
        }, ct);
        return await GetRetailerPolicyAsync(retailerId, role, ct);
    }
}
