using System.Text.Json;
using FSCM.Application.Features.Orders;
using FSCM.Application.Features.Reports;
using FSCM.Domain.Authorization;
using FSCM.Domain.Entities;
using FSCM.Persistence.DbContexts;
using Microsoft.EntityFrameworkCore;

namespace FSCM.Persistence.Reports;

public sealed record MonthlySalesKpiRow(Guid SalesUserId, string SalesName, Guid SalesGroupId, string GroupName,
    decimal Revenue, decimal? RevenueTarget, decimal? RevenueAttainment, int ApprovedRetailers,
    int? ApprovedRetailerTarget, decimal? ReferralAttainment, int SubmittedRetailers, bool CanEdit);

public sealed record MonthlySalesGoal(Guid SalesUserId, Guid SalesGroupId, decimal RevenueTarget, int ApprovedRetailerTarget);
public sealed record RetailerSalesOwner(Guid? SalesUserId, IReadOnlyCollection<RetailerSalesOption> Candidates, string? SalesName);
public sealed record RetailerSalesOption(Guid Id, string Name);
public sealed record SetRetailerSalesOwner(Guid SalesUserId, Guid? ExpectedSalesUserId);

public sealed class MonthlySalesKpiStore(AppDbContext db, TimeProvider clock)
{
    private IQueryable<SalesGroupMember> ActiveSales() =>
        from member in db.SalesGroupMemberRecords
        join user in db.UserAccountRecords on member.UserAccountId equals user.Id
        join groupRow in db.SalesGroupRecords on member.SalesGroupId equals groupRow.Id
        where groupRow.IsActive && member.IsActive && user.IsActive && user.Role == SystemRoles.Sales
        select member;

    public async Task<IReadOnlyCollection<MonthlySalesKpiRow>> ListAsync(
        DateOnly month, Guid actor, string role, CancellationToken ct)
    {
        var (start, end) = MonthlySalesKpiPeriod.Bounds(month);
        var global = role is SystemRoles.Admin or SystemRoles.Operator;
        var own = role == SystemRoles.Sales;
        var groups = ReportingScopeQueries.ManagedGroups(db, actor).Select(group => group.Id);
        var targets = await db.Set<MonthlySalesTarget>().AsNoTracking()
            .Where(x => x.Month == month && (global || (own ? x.SalesUserId == actor : groups.Contains(x.SalesGroupId))))
            .ToDictionaryAsync(x => (x.SalesUserId, x.SalesGroupId), ct);

        var members = await ActiveSales().AsNoTracking()
            .Where(x => global || (own ? x.UserAccountId == actor : groups.Contains(x.SalesGroupId)))
            .Select(x => new { UserId = x.UserAccountId, GroupId = x.SalesGroupId })
            .ToListAsync(ct);
        var active = members.Select(x => (x.UserId, x.GroupId)).ToHashSet();

        var completion = db.OrderStatusHistoryRecords.AsNoTracking()
            .Where(x => x.ToStatus == OrderStatuses.Completed)
            .GroupBy(x => x.SalesOrderId)
            .Select(g => new { OrderId = g.Key, At = (DateTimeOffset?)g.Max(x => x.ChangedAt) });
        var endDay = month.AddMonths(1);
        var revenue = await (
            from order in db.SalesOrderRecords.AsNoTracking()
            join creator in db.UserAccountRecords.AsNoTracking() on order.CreatedByUserId equals creator.Id
            join done in completion on order.Id equals done.OrderId into completionRows
            from done in completionRows.DefaultIfEmpty()
            join payment in db.PaymentRecords.AsNoTracking() on order.Id equals payment.SalesOrderId into payments
            from payment in payments.DefaultIfEmpty()
            let salesId = order.ResponsibleSalesUserIdAtOrder ??
                (creator.Role == SystemRoles.Sales ? (Guid?)creator.Id : null)
            let creditedGroupId = order.ResponsibleSalesGroupIdAtOrder ?? order.SalesGroupId
            where order.Status == OrderStatuses.Completed && salesId != null &&
                  (global || (own ? salesId == actor : groups.Contains(creditedGroupId))) &&
                  (done.At != null ? done.At >= start && done.At < end :
                   payment != null && payment.DeliveredDate != null
                       ? payment.DeliveredDate >= month && payment.DeliveredDate < endDay
                       : order.ServerReceivedAt >= start && order.ServerReceivedAt < end)
            group (payment != null ? payment.AdjustedAmount : order.FinalAmount)
                by new { SalesId = salesId.Value, GroupId = creditedGroupId } into sales
            select new { sales.Key.SalesId, sales.Key.GroupId, Total = sales.Sum() })
            .ToDictionaryAsync(x => (x.SalesId, x.GroupId), x => x.Total, ct);

        var referralMilestones = db.AuditLogRecords.AsNoTracking()
            .Where(x => x.EntityName == nameof(Retailer) &&
                (x.Action == "RetailerDeclarationApproved" || x.Action == "RetailerDeclarationSubmitted" ||
                 ((x.Action == "RetailerDeclarationSaved" || x.Action == "RetailerDeclarationUpdated") &&
                  x.NewValues != null && EF.Functions.JsonContains(x.NewValues, """{"Status":"PendingApproval"}"""))))
            .GroupBy(x => new { x.EntityId, Approved = x.Action == "RetailerDeclarationApproved" })
            .Select(g => new { RetailerId = g.Key.EntityId, g.Key.Approved, At = g.Min(x => x.CreatedAt) });

        // Credit belongs to the introducer, using the Sales group at the time of each milestone.
        var referrals = await (
            from milestone in referralMilestones
            join retailer in db.RetailerRecords.AsNoTracking() on milestone.RetailerId equals retailer.Id
            join sales in db.UserAccountRecords.AsNoTracking() on retailer.DeclaredByUserId equals sales.Id
            where milestone.At >= start && milestone.At < end && sales.Role == SystemRoles.Sales
            let groupId = db.SalesGroupMemberRecords.AsNoTracking()
                .Where(member => member.UserAccountId == sales.Id && member.AssignedAt <= milestone.At &&
                    (member.UnassignedAt == null || member.UnassignedAt > milestone.At))
                .OrderByDescending(member => member.AssignedAt).ThenBy(member => member.Id)
                .Select(member => (Guid?)member.SalesGroupId).FirstOrDefault()
                ?? db.RetailerSalesAssignmentRecords.AsNoTracking().Where(x => x.RetailerId == retailer.Id)
                    .OrderBy(x => x.AssignedAt).ThenBy(x => x.Id)
                    .Select(x => (Guid?)x.SalesGroupId).FirstOrDefault()
            where groupId != null && (global || (own ? sales.Id == actor : groups.Contains(groupId.Value)))
            group milestone.Approved by new { SalesId = sales.Id, GroupId = groupId.Value } into milestones
            select new
            {
                milestones.Key.SalesId, milestones.Key.GroupId,
                Approved = milestones.Count(approved => approved),
                Submitted = milestones.Count(approved => !approved)
            })
            .ToDictionaryAsync(x => (x.SalesId, x.GroupId), x => (x.Approved, x.Submitted), ct);

        var keys = active.Union(targets.Keys).Union(revenue.Keys).Union(referrals.Keys).ToArray();
        var userIds = keys.Select(x => x.Item1).Distinct().ToArray();
        var groupIds = keys.Select(x => x.Item2).Distinct().ToArray();
        var names = await db.UserAccountRecords.AsNoTracking().Where(x => userIds.Contains(x.Id))
            .ToDictionaryAsync(x => x.Id, x => x.FullName, ct);
        var groupNames = await db.SalesGroupRecords.AsNoTracking().Where(x => groupIds.Contains(x.Id))
            .ToDictionaryAsync(x => x.Id, x => x.Name, ct);

        return keys.Select(key =>
        {
            var goal = targets.GetValueOrDefault(key);
            var actual = revenue.GetValueOrDefault(key);
            var (approved, submitted) = referrals.GetValueOrDefault(key);
            return new MonthlySalesKpiRow(key.Item1, names[key.Item1], key.Item2, groupNames[key.Item2],
                actual, goal?.RevenueTarget, MonthlySalesKpiPeriod.Attainment(actual, goal?.RevenueTarget),
                approved, goal?.ApprovedRetailerTarget, MonthlySalesKpiPeriod.Attainment(approved, goal?.ApprovedRetailerTarget),
                submitted,
                (role is SystemRoles.Admin or SystemRoles.SalesManager) && active.Contains(key));
        }).OrderBy(x => x.GroupName).ThenBy(x => x.SalesName).ToArray();
    }

    public async Task SetGoalAsync(DateOnly month, MonthlySalesGoal goal, Guid actor, string role, CancellationToken ct)
    {
        MonthlySalesKpiPeriod.Bounds(month);
        if (goal.RevenueTarget is <= 0 or >= 10_000_000_000_000_000m ||
            decimal.Round(goal.RevenueTarget, 2) != goal.RevenueTarget || goal.ApprovedRetailerTarget <= 0)
            throw ReportOperationException.Validation("Chỉ tiêu doanh số và số Retailer phải lớn hơn 0.");

        await EnsureCanManageAsync(actor, role, goal.SalesGroupId, ct);
        if (!await ActiveSales().AnyAsync(x => x.UserAccountId == goal.SalesUserId && x.SalesGroupId == goal.SalesGroupId, ct))
            throw ReportOperationException.Validation("Nhân viên phải là Sales đang hoạt động trong nhóm.");

        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO "MONTHLY_SALES_TARGET" ("Month", "SalesGroupId", "SalesUserId", "RevenueTarget", "ApprovedRetailerTarget")
            VALUES ({month}, {goal.SalesGroupId}, {goal.SalesUserId}, {goal.RevenueTarget}, {goal.ApprovedRetailerTarget})
            ON CONFLICT ("Month", "SalesGroupId", "SalesUserId") DO UPDATE SET
                "RevenueTarget" = EXCLUDED."RevenueTarget",
                "ApprovedRetailerTarget" = EXCLUDED."ApprovedRetailerTarget"
            """, ct);
    }

    public async Task<RetailerSalesOwner> GetOwnerAsync(Guid retailerId, Guid actor, string role, CancellationToken ct)
    {
        var assignment = await FindAssignmentAsync(retailerId, ct);
        await EnsureCanManageAsync(actor, role, assignment.SalesGroupId, ct);
        var candidates = await (
            from member in ActiveSales().AsNoTracking()
            join user in db.UserAccountRecords.AsNoTracking() on member.UserAccountId equals user.Id
            where member.SalesGroupId == assignment.SalesGroupId
            orderby user.FullName, user.Id
            select new RetailerSalesOption(user.Id, user.FullName)).ToArrayAsync(ct);

        var salesName = assignment.ResponsibleSalesUserId is { } salesId
            ? await db.UserAccountRecords.AsNoTracking().Where(user => user.Id == salesId)
                .Select(user => user.FullName).FirstOrDefaultAsync(ct)
            : null;
        return new(assignment.ResponsibleSalesUserId, candidates, salesName);
    }

    public async Task SetOwnerAsync(Guid retailerId, SetRetailerSalesOwner request, Guid actor, string role, CancellationToken ct)
    {
        var assignment = await FindAssignmentAsync(retailerId, ct);
        await EnsureCanManageAsync(actor, role, assignment.SalesGroupId, ct);
        if (assignment.ResponsibleSalesUserId == request.SalesUserId)
            return;
        if (assignment.ResponsibleSalesUserId != request.ExpectedSalesUserId)
            throw ReportOperationException.Validation("Người phụ trách đã thay đổi. Hãy tải lại và thử lại.");
        if (!await ActiveSales().AnyAsync(x => x.UserAccountId == request.SalesUserId &&
                x.SalesGroupId == assignment.SalesGroupId, ct))
            throw ReportOperationException.Validation("Người phụ trách phải là Sales đang hoạt động trong nhóm của Retailer.");

        db.AuditLogRecords.Add(new AuditLog
        {
            Id = Guid.NewGuid(),
            UserAccountId = actor,
            EntityName = nameof(Retailer),
            EntityId = retailerId,
            Action = "RetailerSalesOwnerChanged",
            OldValues = JsonSerializer.Serialize(new { salesUserId = assignment.ResponsibleSalesUserId }),
            NewValues = JsonSerializer.Serialize(new { salesUserId = request.SalesUserId }),
            CreatedAt = clock.GetUtcNow()
        });
        assignment.ResponsibleSalesUserId = request.SalesUserId;

        try { await db.SaveChangesAsync(ct); }
        catch (DbUpdateConcurrencyException)
        {
            throw ReportOperationException.Validation("Phân công đã thay đổi. Hãy tải lại và thử lại.");
        }
    }

    private async Task<RetailerSalesAssignment> FindAssignmentAsync(Guid retailerId, CancellationToken ct) =>
        await db.RetailerSalesAssignmentRecords.SingleOrDefaultAsync(x => x.RetailerId == retailerId && x.IsActive, ct)
        ?? throw ReportOperationException.Validation("Retailer chưa có nhóm Sales đang phụ trách.");

    private async Task EnsureCanManageAsync(Guid actor, string role, Guid groupId, CancellationToken ct)
    {
        if (role == SystemRoles.Admin) return;
        if (role != SystemRoles.SalesManager ||
            !await ReportingScopeQueries.ManagedGroups(db, actor).AnyAsync(x => x.Id == groupId, ct))
            throw ReportOperationException.Forbidden("Bạn chỉ có thể quản lý Sales trong nhóm được phân công.");
    }
}
