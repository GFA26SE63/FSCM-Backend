using System.Text.Json;
using FSCM.Application.Features.DeliveryWaves;
using FSCM.Application.Features.Orders;
using FSCM.Domain.Entities;
using Microsoft.EntityFrameworkCore;

namespace FSCM.Persistence.DeliveryWaves;

public sealed partial class DeliveryPlanningStore
{
    private void ValidatePreparationOperations(DeliveryPlan plan, DeliveryWave wave, bool existingExecution)
    {
        var accepted = AcceptedTerms(plan);
        if (DeliveryOperationsRules.DeadlinePassed(accepted.LatestArrivalDate, clock.GetUtcNow()) ||
            (accepted.LatestArrivalDate.HasValue && wave.DeliveryDate > accepted.LatestArrivalDate))
            throw OrderOperationException.Conflict("Đã quá hạn nhận hàng được chấp nhận; cần gia hạn trước khi chuẩn bị/đổi phân bổ DO.");
        if (!existingExecution && !HoldCurrent(plan, clock.GetUtcNow()))
            throw OrderOperationException.Conflict("Nguồn giữ đã hết hạn hoặc đã nhả; giữ lại nguồn trước khi chuẩn bị DO.");
        if (accepted.BookingRequired && (wave.BookingStatus != "Confirmed" ||
            !DeliveryOperationsRules.ValidBooking(wave.DeliveryDate, wave.BookingReference, wave.SlotStart, wave.SlotEnd) || wave.SlotEnd <= clock.GetUtcNow()))
            throw OrderOperationException.Conflict("Cần booking đã xác nhận với mã đặt lịch và slot hợp lệ trước khi chuẩn bị DO.");
    }

    public async Task<DeliveryPlanResult> RenewHoldAsync(Guid rootId, int version, Guid actor, string role, CancellationToken ct)
    {
        DeliveryWaveRules.RequireStaff(role);
        var plan = await GetAsync(rootId, actor, role, ct);
        if (plan.Version != version) throw OrderOperationException.Conflict("Phương án đã thay đổi; tải lại trước khi giữ nguồn.");
        if (DeliveryOperationsRules.DeadlinePassed(plan.Terms.LatestArrivalDate, clock.GetUtcNow()))
            throw OrderOperationException.Conflict("Cần đề xuất gia hạn hoặc xử lý phần thiếu trước khi giữ lại nguồn.");
        var edits = plan.Waves.Where(w => !w.ExecutionOrderId.HasValue && w.Status != "Cancelled")
            .Select(w => new DeliveryWaveEdit(w.Id, w.WarehouseId, w.DeliveryDate, w.Lines) { Booking = w.Booking }).ToArray();
        var result = await SaveDraftAsync(rootId, new(version, "Giữ lại nguồn theo yêu cầu nhân viên.", edits) { ResolveSources = true }, actor, role, ct);
        return result;
    }

    public async Task<DeliveryPlanResult> ReleaseHoldAsync(Guid rootId, int version, string? reason, Guid actor, string role, CancellationToken ct)
    {
        DeliveryWaveRules.RequireStaff(role); await Accessible(rootId, actor, role, ct);
        if (string.IsNullOrWhiteSpace(reason) || reason.Length > 1000)
            throw OrderOperationException.Validation("Cần lý do nhả nguồn, tối đa 1.000 ký tự.");
        await Atomic(async token => {
            var (_, plan) = await LoadPlan(rootId, token); DeliveryWaveRules.RequireVersion(plan, version);
            if (plan.Status == "Queued") throw OrderOperationException.Conflict("SO chưa có nguồn giữ.");
            plan.HoldStatus = "Released"; plan.HoldExpiresAt = clock.GetUtcNow();
            ResetReview(plan, plan.Note); plan.ImpactReason = $"Nhân viên nhả nguồn chưa lập DO: {reason.Trim()}";
            AddOperationAudit(plan, actor, "SoftHoldReleased", new { reason });
            await db.SaveChangesAsync(token);
        }, ct);
        return await GetAsync(rootId, actor, role, ct);
    }

    private async Task ApplyProposedCancellations(DeliveryPlan plan, SalesOrder order, Guid actor, CancellationToken ct)
    {
        var proposed = ProposedCancellations(plan);
        if (proposed.Length == 0) return;
        var outstanding = await RemainingDemand(order.Id, ct, includeProposed: false);
        if (proposed.Any(c => c.Quantity > outstanding.Where(d => d.ProductId == c.ProductId).Sum(d => d.Quantity)))
            throw OrderOperationException.Conflict("Phần còn thiếu đã thay đổi; tải lại trước khi xác nhận hủy.");
        foreach (var item in proposed) db.Set<DeliveryDemandCancellation>().Add(new() {
            Id = Guid.NewGuid(), DeliveryPlanId = plan.Id, ProductId = item.ProductId, Quantity = item.Quantity,
            Reason = plan.ShortageReason ?? "Retailer đồng ý hủy phần thiếu.", Source = "CustomerConfirmed", ActorUserId = actor, CreatedAt = clock.GetUtcNow() });
        plan.ProposedCancellationsJson = null; plan.ShortageState = "ShortClosed";
        AddOperationAudit(plan, actor, "ShortageCancellationConfirmed", proposed);
        await db.SaveChangesAsync(ct);
        await CompleteClosedDemand(plan, order, actor, ct);
    }

    private async Task CompleteClosedDemand(DeliveryPlan plan, SalesOrder order, Guid? actor, CancellationToken ct)
    {
        if ((await RemainingDemand(order.Id, ct, includeProposed: false)).Any(d => d.Quantity > 0)) return;
        var children = await db.SalesOrderRecords.Where(o => o.ParentSalesOrderId == order.Id && !Cancelled.Contains(o.Status)).ToArrayAsync(ct);
        if (await db.Set<DeliveryBillingAgreement>().AnyAsync(a => a.SalesOrderId == order.Id, ct))
            children = children.Where(o => o.Status != OrderStatuses.DeliveryRejected).ToArray();
        await DeliveryBillingReader.SyncPurchaseAsync(db, order.Id, clock.GetUtcNow(), ct);
        if (children.Any(o => o.Status != OrderStatuses.Completed) ||
            await DeliveryBillingReader.HasOutstandingRefundAsync(db, order.Id, ct)) return;
        var previous = order.Status;
        order.Status = OrderStatuses.Completed; order.Version++; order.UpdatedAt = clock.GetUtcNow();
        plan.Status = "Completed"; plan.HoldStatus = "Released"; plan.HoldExpiresAt = null;
        db.OrderStatusHistoryRecords.Add(new() { Id = Guid.NewGuid(), SalesOrderId = order.Id, FromStatus = previous,
            ToStatus = order.Status, ChangedByUserId = actor, Reason = "Nhu cầu đã được xử lý hết, bao gồm phần hủy có ghi nhận; các DO còn hiệu lực đã hoàn tất.", ChangedAt = clock.GetUtcNow() });
    }

    private async Task SweepOperations(CancellationToken ct)
    {
        var rows = await (from p in db.DeliveryPlans join o in db.SalesOrderRecords on p.SalesOrderId equals o.Id
            where o.IsDemandOrder && o.Status != OrderStatuses.Withdrawn && o.Status != OrderStatuses.Completed
            select new { Plan = p, Order = o }).ToArrayAsync(ct);
        foreach (var row in rows)
        {
            var p = row.Plan;
            var accepted = AcceptedTerms(p);
            if (DeliveryOperationsRules.DeadlinePassed(accepted.LatestArrivalDate, clock.GetUtcNow()))
            {
                var outstanding = (await RemainingDemand(row.Order.Id, ct, includeProposed: false)).Where(d => d.Quantity > 0).ToArray();
                if (accepted.ExpiryAction == "AutoCancel" && outstanding.Length > 0)
                {
                    foreach (var d in outstanding) db.Set<DeliveryDemandCancellation>().Add(new() {
                        Id = Guid.NewGuid(), DeliveryPlanId = p.Id, ProductId = d.ProductId, Quantity = d.Quantity,
                        Reason = "Quá hạn nhận hàng; hủy phần chưa lập DO theo chính sách đã thỏa thuận.", Source = "DeadlineExpired", CreatedAt = clock.GetUtcNow() });
                    foreach (var w in await db.DeliveryWaves.Where(w => w.DeliveryPlanId == p.Id && w.ExecutionOrderId == null && w.Status != "Cancelled").ToArrayAsync(ct))
                        CancelWave(w, "Đóng phần thiếu khi quá hạn theo thỏa thuận.");
                    p.ProposedCancellationsJson = null; p.ShortageState = "ShortClosed"; p.HoldStatus = "Released"; p.HoldExpiresAt = null;
                    p.Version++; p.UpdatedAt = clock.GetUtcNow();
                    AddOperationAudit(p, null, "DeadlineShortClosed", outstanding.Select(d => new { d.ProductId, d.Quantity }));
                    await db.SaveChangesAsync(ct);
                    await CompleteClosedDemand(p, row.Order, null, ct);
                    await LifecycleNotice(p, row.Order, "Phần thiếu đã đóng do quá hạn", "Phần chưa lập DO đã được hủy theo chính sách hết hạn đã thỏa thuận. Các DO đang thực hiện được giữ nguyên.", true, ct);
                    continue;
                }
                var pendingExtension = p.ShortageDisposition == "RequestExtension" && p.LatestArrivalDate > accepted.LatestArrivalDate &&
                    !DeliveryOperationsRules.DeadlinePassed(p.LatestArrivalDate, clock.GetUtcNow());
                if (!pendingExtension && p.ShortageState != "ExpiredNeedsDecision" && outstanding.Length > 0)
                {
                    p.ShortageState = "ExpiredNeedsDecision"; p.HoldStatus = "Expired"; p.HoldExpiresAt = clock.GetUtcNow();
                    p.ImpactReason = "Đã quá hạn nhận hàng; nhân viên cần đề xuất gia hạn hoặc hủy phần thiếu theo thỏa thuận.";
                    ResetReview(p, p.Note); AddOperationAudit(p, null, "ShortageDeadlineNeedsDecision", new { accepted.LatestArrivalDate });
                    await LifecycleNotice(p, row.Order, "Cần xử lý phần thiếu quá hạn", p.ImpactReason, true, ct);
                }
            }
            // Grace period for existing unconfirmed plans; no legacy hold is dropped on migration.
            if (p.Status is "AwaitingApproval" or "Approved" && p.HoldExpiresAt is null && p.HoldStatus is "Active" or "None")
                p.HoldExpiresAt = clock.GetUtcNow().AddHours(p.HoldHours);
            if (p.HoldExpiresAt <= clock.GetUtcNow() && p.HoldStatus is "Active" or "None")
            {
                p.HoldStatus = "Expired"; p.Version++; p.UpdatedAt = clock.GetUtcNow();
                p.ImpactReason = "Đã hết thời hạn giữ/phản hồi; nguồn được nhả và cần kiểm tra lại trước khi tiếp tục.";
                AddOperationAudit(p, null, "SoftHoldExpired", new { p.HoldExpiresAt });
                await LifecycleNotice(p, row.Order, "Phương án hết thời hạn giữ/phản hồi", p.ImpactReason, p.Status == "Approved", ct);
            }
            if (p.HoldStatus is "Active" or "None" && await db.DeliveryWaves.AnyAsync(w => w.DeliveryPlanId == p.Id &&
                w.ExecutionOrderId == null && w.Status != "Cancelled" && w.BookingStatus == "Confirmed" && w.SlotEnd <= clock.GetUtcNow(), ct))
            {
                p.HoldStatus = "Expired"; p.HoldExpiresAt = clock.GetUtcNow();
                ResetReview(p, p.Note); p.ImpactReason = "Slot nhận hàng đã qua; cần bố trí booking và giữ lại nguồn.";
                AddOperationAudit(p, null, "BookingWindowExpired", new { p.HoldExpiresAt });
                await LifecycleNotice(p, row.Order, "Slot nhận hàng đã qua", p.ImpactReason, false, ct);
            }
        }
        await db.SaveChangesAsync(ct);
    }

    private async Task LifecycleNotice(DeliveryPlan plan, SalesOrder order, string title, string? message, bool retailerToo, CancellationToken ct)
    {
        var recipients = await db.UserAccountRecords.Where(u => u.IsActive && (u.Role == "Admin" || u.Role == "Operator")).Select(u => u.Id).ToListAsync(ct);
        var retailerUser = retailerToo ? await db.RetailerRecords.Where(r => r.Id == order.RetailerId).Select(r => r.UserAccountId).SingleAsync(ct) : null;
        if (retailerUser.HasValue) recipients.Add(retailerUser.Value);
        foreach (var user in recipients.Distinct()) db.NotificationRecords.Add(new() {
            Id = Guid.NewGuid(), UserAccountId = user, SalesOrderId = order.Id, RelatedEntityType = "DeliveryPlan", RelatedEntityId = plan.Id,
            Type = $"DeliveryLifecycleV{plan.Version}", Title = title, Message = message ?? title, CreatedAt = clock.GetUtcNow(),
            DeepLink = user == retailerUser ? $"/retailer/orders/{order.Id}" : $"/admin/orders/{order.Id}" });
    }
}
