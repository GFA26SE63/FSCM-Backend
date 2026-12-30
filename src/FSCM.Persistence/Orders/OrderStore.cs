using System.Data;
using System.Text.Json;
using FSCM.Application.Features.Orders;
using FSCM.Application.Features.AllocationRuns;
using FSCM.Application.Features.Catalog;
using FSCM.Application.Features.InventoryLocks;
using FSCM.Application.Features.WarehouseConfiguration;
using FSCM.Domain.Authorization;
using FSCM.Domain.Entities;
using FSCM.Persistence.DbContexts;
using FSCM.Persistence.InventoryLocks;
using FSCM.Persistence.Loyalty;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace FSCM.Persistence.Orders;

public sealed class OrderStore(AppDbContext dbContext) : IOrderStore
{
    public async Task<OrderLineView[]?> AcceptedBillingLinesAsync(Guid rootId, CancellationToken ct)
    {
        var agreement = await dbContext.Set<DeliveryBillingAgreement>().AsNoTracking()
            .SingleOrDefaultAsync(x => x.SalesOrderId == rootId, ct);
        if (agreement is null) return null;
        if (!agreement.AcceptedRevision.HasValue)
            throw OrderOperationException.Conflict("Chưa xác nhận báo giá cho đợt giao.");
        var rows = await (from line in dbContext.SalesOrderLineRecords.AsNoTracking()
            join promotion in dbContext.OrderPromotionRecords.AsNoTracking() on line.Id equals promotion.SalesOrderLineId into promo
            from promotion in promo.DefaultIfEmpty()
            where line.SalesOrderId == rootId
            select new { line, promotion }).ToArrayAsync(ct);
        return rows.Select(x => new OrderLineView(x.line, [], x.promotion)).ToArray();
    }

    public async Task<bool> DemandHasExecutionAsync(Guid orderId, CancellationToken ct) =>
        await dbContext.Set<DeliveryBillingAgreement>().AnyAsync(x => x.SalesOrderId == orderId && x.PurchaseOrderId != null, ct) ||
        await dbContext.SalesOrderRecords.AnyAsync(x => x.ParentSalesOrderId == orderId &&
            x.Status != OrderStatuses.Withdrawn && x.Status != OrderStatuses.QuoteRejected && x.Status != OrderStatuses.QuoteExpired, ct) ||
        await (from wave in dbContext.DeliveryWaves join plan in dbContext.DeliveryPlans on wave.DeliveryPlanId equals plan.Id
            where plan.SalesOrderId == orderId && wave.Status == "Preparing" select wave.Id).AnyAsync(ct);
    public async Task<IReadOnlyCollection<LoyaltyProgram>> ListEligibleLoyaltyProgramsAsync(
        Guid retailerId, DateTimeOffset at, CancellationToken cancellationToken) =>
        await EligibleLoyaltyPrograms.ForRetailer(dbContext, retailerId, at).AsNoTracking().ToArrayAsync(cancellationToken);

    public Task<SalesOrder?> FindByClientOrderKeyAsync(Guid clientOrderKey, CancellationToken cancellationToken) =>
        dbContext.SalesOrderRecords.AsNoTracking()
            .SingleOrDefaultAsync(item => item.ClientOrderKey == clientOrderKey, cancellationToken);

    public async Task<OrderRetailerContext?> FindRetailerContextAsync(
        Guid salesUserId, Guid retailerId, CancellationToken cancellationToken)
    {
        var match = await (
            from retailer in dbContext.RetailerRecords.AsNoTracking()
            join assignment in dbContext.RetailerSalesAssignmentRecords.AsNoTracking()
                on retailer.Id equals assignment.RetailerId
            join membership in dbContext.SalesGroupMemberRecords.AsNoTracking()
                on assignment.SalesGroupId equals membership.SalesGroupId
            where retailer.Id == retailerId && retailer.Status == "Active" && assignment.IsActive &&
                  membership.IsActive && membership.UserAccountId == salesUserId
            select new { Retailer = retailer, assignment.SalesGroupId })
            .SingleOrDefaultAsync(cancellationToken);
        return match is null ? null : new(match.Retailer, match.SalesGroupId);
    }

    public async Task<OrderRetailerContext?> FindLinkedRetailerContextAsync(
        Guid salesUserId, Guid retailerId, CancellationToken cancellationToken)
    {
        return await (
            from retailer in dbContext.RetailerRecords.AsNoTracking()
            join assignment in dbContext.RetailerSalesAssignmentRecords.AsNoTracking()
                on retailer.Id equals assignment.RetailerId
            where retailer.Id == retailerId && retailer.UserAccountId == salesUserId &&
                  retailer.Status == "Active" && assignment.IsActive
            let responsibleSalesUserId = dbContext.SalesGroupMemberRecords
                .Where(member => member.SalesGroupId == assignment.SalesGroupId && member.IsActive &&
                    member.UserAccountId == assignment.ResponsibleSalesUserId)
                .Where(member => dbContext.UserAccountRecords.Any(user => user.Id == member.UserAccountId &&
                    user.IsActive && user.Role == SystemRoles.Sales))
                .Select(member => (Guid?)member.UserAccountId)
                .FirstOrDefault()
            select new OrderRetailerContext(retailer, assignment.SalesGroupId, responsibleSalesUserId))
            .SingleOrDefaultAsync(cancellationToken);
    }

    public async Task<OrderRetailerContext?> FindAnyRetailerContextAsync(
        Guid retailerId, CancellationToken cancellationToken)
    {
        return await (
            from retailer in dbContext.RetailerRecords.AsNoTracking()
            join assignment in dbContext.RetailerSalesAssignmentRecords.AsNoTracking()
                on retailer.Id equals assignment.RetailerId
            where retailer.Id == retailerId && retailer.Status == "Active" && assignment.IsActive
            select new OrderRetailerContext(retailer, assignment.SalesGroupId))
            .SingleOrDefaultAsync(cancellationToken);
    }

    public Task<Product?> FindPublishedProductAsync(Guid productId, CancellationToken cancellationToken) =>
        dbContext.ProductRecords.AsNoTracking().SingleOrDefaultAsync(
            item => item.Id == productId && item.Status == ProductStatuses.Published, cancellationToken);

    public async Task<IReadOnlyCollection<OrderInventoryCandidate>> ListCandidatesAsync(
        Guid productId, CancellationToken cancellationToken) =>
        await (
            from batch in dbContext.BatchRecords.AsNoTracking()
            join balance in dbContext.InventoryBalanceRecords.AsNoTracking() on batch.Id equals balance.BatchId
            join warehouse in dbContext.WarehouseRecords.AsNoTracking() on batch.WarehouseId equals warehouse.Id
            join location in dbContext.MapLocationRecords.AsNoTracking().Where(item => item.WarehouseId.HasValue)
                on warehouse.Id equals location.WarehouseId into locations
            from location in locations.DefaultIfEmpty()
            where batch.ProductId == productId && warehouse.IsActive
            select new OrderInventoryCandidate(
                batch,
                balance,
                warehouse,
                location == null ? null : location.Latitude,
                location == null ? null : location.Longitude,
                dbContext.RecallHeldBatches.Any(held => held.Id == batch.Id) ? balance.PhysicalQuantity :
                    dbContext.InventoryLockRecords.Where(item => item.BatchId == batch.Id && item.Status == "Active")
                        .Sum(item => (decimal?)item.LockedQuantity) ?? 0m,
                dbContext.RecallHeldBatches.Any(held => held.Id == batch.Id)))
            .ToArrayAsync(cancellationToken);

    public Task<MapLocation?> FindRetailerLocationAsync(Guid retailerId, CancellationToken cancellationToken) =>
        dbContext.MapLocationRecords.AsNoTracking()
            .SingleOrDefaultAsync(item => item.RetailerId == retailerId, cancellationToken);

    public async Task<OrderMlorSnapshot?> ResolveMlorAsync(
        Guid retailerId, Guid productId, DateTimeOffset at, CancellationToken cancellationToken)
    {
        var product = await dbContext.ProductRecords.AsNoTracking()
            .SingleOrDefaultAsync(item => item.Id == productId, cancellationToken);
        if (product is null) return null;

        var active = await dbContext.RetailerProductMlorRecords.AsNoTracking()
            .Where(item => item.RetailerId == retailerId && item.IsActive &&
                           item.EffectiveFrom <= at &&
                           (!item.EffectiveTo.HasValue || item.EffectiveTo.Value > at))
            .ToArrayAsync(cancellationToken);
        var skuRule = active.Where(item => item.ProductId == productId)
            .OrderByDescending(item => item.Version).FirstOrDefault();
        if (skuRule is not null) return Snapshot("Sku", skuRule, null, at);

        var categories = await dbContext.ProductCategoryRecords.AsNoTracking()
            .ToDictionaryAsync(item => item.Id, cancellationToken);
        var categoryId = product.ProductCategoryId;
        var visited = new HashSet<Guid>();
        while (visited.Add(categoryId))
        {
            var categoryRule = active.Where(item => item.ProductCategoryId == categoryId)
                .OrderByDescending(item => item.Version).FirstOrDefault();
            if (categoryRule is not null) return Snapshot("Category", categoryRule, categoryId, at);
            if (!categories.TryGetValue(categoryId, out var category) || !category.ParentCategoryId.HasValue)
                break;
            categoryId = category.ParentCategoryId.Value;
        }

        // No retailer rule: use the category-level default before the system default.
        if (CategoryDefaultMlor.Resolve(product.ProductCategoryId, categories) is { } categoryDefault)
            return new(CategoryDefaultMlor.Scope, null, categoryDefault.DefaultMlorVersion,
                categoryDefault.Id, categoryDefault.DefaultMlorRatio!.Value, null, at);

        var configuration = await dbContext.SystemConfigurationRecords.AsNoTracking()
            .Where(item => item.ConfigKey == BusinessConfigurationKeys.DefaultMlorRatio &&
                           item.IsActive && item.EffectiveFrom <= at)
            .OrderByDescending(item => item.Version)
            .FirstOrDefaultAsync(cancellationToken);
        if (configuration is null) return null;
        using var document = JsonDocument.Parse(configuration.ConfigValue);
        if (!document.RootElement.TryGetDecimal(out var ratio) || ratio <= 0 || ratio >= 1)
            return null;
        return new("Default", null, configuration.Version, null, ratio, null, at);
    }

    private static OrderMlorSnapshot Snapshot(
        string scope, RetailerProductMlor rule, Guid? categoryId, DateTimeOffset at) =>
        new(scope, rule.Id, rule.Version, categoryId, rule.MinimumLifeRatio,
            rule.MinimumLifeHours, at);

    public Task<string?> FindConfigurationAsync(string key, CancellationToken cancellationToken) =>
        dbContext.SystemConfigurationRecords.AsNoTracking()
            .Where(item => item.ConfigKey == key && item.IsActive)
            .OrderByDescending(item => item.Version)
            .Select(item => item.ConfigValue)
            .FirstOrDefaultAsync(cancellationToken);

    public async Task<string> NextOrderCodeAsync(CancellationToken cancellationToken)
    {
        var connection = dbContext.Database.GetDbConnection();
        var openedHere = connection.State != ConnectionState.Open;
        if (openedHere) await connection.OpenAsync(cancellationToken);
        try
        {
            await using var command = connection.CreateCommand();
            command.CommandText = "SELECT nextval('\"SalesOrderCodeSequence\"');";
            var number = Convert.ToInt64(await command.ExecuteScalarAsync(cancellationToken));
            if (number > 9_999_999_999L) throw OrderOperationException.Conflict("Order code range is exhausted.");
            return $"DH-{number:0000000000}";
        }
        finally
        {
            if (openedHere) await connection.CloseAsync();
        }
    }

    public Task<OrderView?> FindAsync(Guid orderId, bool forUpdate, CancellationToken cancellationToken) =>
        LoadAsync(dbContext.SalesOrderRecords.Where(item => item.Id == orderId), forUpdate, cancellationToken);

    public Task<OrderView?> FindByCodeAsync(
        string orderCode, bool forUpdate, CancellationToken cancellationToken)
    {
        var salesCode = orderCode.StartsWith(OrderRequestCodes.Prefix, StringComparison.Ordinal)
            ? "SO-" + orderCode[3..]
            : null;
        return LoadAsync(dbContext.SalesOrderRecords.Where(item => item.OrderCode == orderCode ||
            (salesCode != null && item.OrderCode == salesCode) ||
            dbContext.PurchaseOrderRecords.Any(po => po.SalesOrderId == item.Id && po.PurchaseOrderCode == orderCode)), forUpdate, cancellationToken);
    }

    public async Task<(IReadOnlyCollection<OrderView> Items, int TotalCount)> ListAsync(
        Guid actorUserId,
        string actorRole,
        OrderListQuery filter,
        CancellationToken cancellationToken)
    {
        var query = dbContext.SalesOrderRecords.AsNoTracking().AsQueryable();
        query = query.Where(x => x.ParentSalesOrderId == null);
        if (!string.IsNullOrWhiteSpace(filter.Status))
            query = FSCM.Application.Features.DeliveryWaves.DeliveryFulfillmentStatuses.IsKnown(filter.Status) ||
                    filter.Status is OrderListGroups.Active or OrderListGroups.History
                ? DeliveryWaves.DeliveryBillingReader.Filter(dbContext, query, filter.Status)
                : query.Where(item => item.Status == filter.Status &&
                    !dbContext.Set<DeliveryBillingAgreement>().Any(x => x.SalesOrderId == item.Id));
        if (filter.RetailerId.HasValue) query = query.Where(item => item.RetailerId == filter.RetailerId);
        if (!string.IsNullOrWhiteSpace(filter.Search))
        {
            var search = filter.Search.Trim().ToUpper();
            var salesCode = search.StartsWith(OrderRequestCodes.Prefix, StringComparison.Ordinal)
                ? "SO-" + search[3..]
                : null;
            query = query.Where(item => item.OrderCode.ToUpper().Contains(search) ||
                (salesCode != null && item.OrderCode.StartsWith(salesCode)) ||
                dbContext.PurchaseOrderRecords.Any(po => po.SalesOrderId == item.Id && po.PurchaseOrderCode.ToUpper().Contains(search)) ||
                dbContext.Set<DeliveryInvoice>().Any(i => i.SalesOrderId == item.Id && i.InvoiceCode.ToUpper().Contains(search)) ||
                item.RetailerCodeSnapshot.ToUpper().Contains(search) ||
                item.RetailerNameSnapshot.ToUpper().Contains(search));
        }
        if (filter.CreatedByMe) query = query.Where(item => item.CreatedByUserId == actorUserId);
        query = actorRole switch
        {
            SystemRoles.Admin or SystemRoles.Operator => query,
            SystemRoles.Sales => query.Where(item => item.CreatedByUserId == actorUserId),
            SystemRoles.SalesManager => query.Where(item =>
                ReportingScopeQueries.ManagedGroups(dbContext, actorUserId).Select(g => g.Id).Contains(item.SalesGroupId)),
            SystemRoles.WarehouseKeeper => query.Where(item =>
                ReportingScopeQueries.WarehouseOrderIds(dbContext, actorUserId).Contains(item.Id)),
            SystemRoles.Retailer => query.Where(item =>
                dbContext.RetailerRecords.Any(retailer => retailer.Id == item.RetailerId &&
                    retailer.UserAccountId == actorUserId)),
            _ => query.Where(_ => false)
        };
        var totalCount = await query.CountAsync(cancellationToken);
        var ordered = filter.Sort == "asc"
            ? query.OrderBy(item => item.ServerReceivedAt).ThenBy(item => item.OrderCode)
            : query.OrderByDescending(item => item.ServerReceivedAt).ThenByDescending(item => item.OrderCode);
        var orders = await ordered
            .Skip((filter.Page - 1) * filter.PageSize)
            .Take(filter.PageSize)
            .ToArrayAsync(cancellationToken);
        if (orders.Length == 0) return ([], totalCount);

        // List cards need only summary data. Loading every order through
        // LoadAsync used to issue a full detail graph per row (lines,
        // allocations, history, shipments, payment and allocation context),
        // turning one ten-row GraphQL page into hundreds of serial queries.
        var orderIds = orders.Select(item => item.Id).ToArray();
        var lines = await dbContext.SalesOrderLineRecords.AsNoTracking()
            .Where(item => orderIds.Contains(item.SalesOrderId))
            .OrderBy(item => item.LineNumber)
            .ToArrayAsync(cancellationToken);
        var shipments = await dbContext.ShipmentRecords.AsNoTracking()
            .Where(item => orderIds.Contains(item.SalesOrderId))
            .Select(item => new { item.SalesOrderId, View = new OrderShipmentView(item.Id, item.Status, item.DispatchedAt, item.ReceivedAt) })
            .ToArrayAsync(cancellationToken);
        var runs = await dbContext.AllocationRunRecords.AsNoTracking()
            .Where(item => orderIds.Contains(item.SalesOrderId))
            .OrderByDescending(item => item.AttemptNumber)
            .ThenByDescending(item => item.StartedAt)
            .ToArrayAsync(cancellationToken);

        var billing = await DeliveryWaves.DeliveryBillingReader.ReadSummariesAsync(dbContext,
            orders.Where(x => x.IsDemandOrder && actorRole != SystemRoles.WarehouseKeeper).Select(x => x.Id).ToArray(),
            DateOnly.FromDateTime(DateTimeOffset.UtcNow.ToOffset(TimeSpan.FromHours(7)).DateTime), cancellationToken);
        var results = orders.Select(order =>
        {
            var run = runs.FirstOrDefault(item => item.SalesOrderId == order.Id);
            OrderAllocationReadContext? allocation = run is null ? null : new(
                run.Id, run.RunCode, run.Status, run.Status, run.FailureReason,
                Guid.Empty, run.AttemptNumber, AllocationPlanVersionStatuses.Approved,
                run.CompletedAt ?? run.StartedAt, [], []) { Audit = AllocationAudit.Read(run.AlgorithmSettings) };
            return new OrderView(
                order,
                lines.Where(item => item.SalesOrderId == order.Id)
                    .Select(item => new OrderLineView(item, [], null)).ToArray(),
                [],
                shipments.Where(item => item.SalesOrderId == order.Id).Select(item => item.View).ToArray(),
                new Dictionary<Guid, string>(), new Dictionary<Guid, string>(), new Dictionary<Guid, int>())
            { AllocationContext = allocation, FulfillmentStatus = billing.GetValueOrDefault(order.Id)?.FulfillmentStatus,
                PaymentStatus = billing.GetValueOrDefault(order.Id)?.PaymentStatus,
                DeliveryAmount = billing.GetValueOrDefault(order.Id)?.DeliveryAmount };
        }).ToArray();

        return (results, totalCount);
    }

    public Task<bool> CanViewAsync(
        OrderView order, Guid actorUserId, string actorRole, CancellationToken cancellationToken) =>
        actorRole switch
        {
            SystemRoles.Admin or SystemRoles.Operator => Task.FromResult(true),
            SystemRoles.Sales => Task.FromResult(order.Order.CreatedByUserId == actorUserId),
            SystemRoles.SalesManager => ReportingScopeQueries.ManagedGroups(dbContext, actorUserId).AnyAsync(item => item.Id == order.Order.SalesGroupId, cancellationToken),
            SystemRoles.WarehouseKeeper => ReportingScopeQueries.WarehouseOrderIds(dbContext, actorUserId)
                .AnyAsync(id => id == order.Order.Id, cancellationToken),
            SystemRoles.Retailer => dbContext.RetailerRecords.AsNoTracking().AnyAsync(item =>
                item.Id == order.Order.RetailerId && item.UserAccountId == actorUserId, cancellationToken),
            _ => Task.FromResult(false)
        };

    public void AddOrder(SalesOrder order) => dbContext.SalesOrderRecords.Add(order);
    public void AddLine(SalesOrderLine line) => dbContext.SalesOrderLineRecords.Add(line);
    public void AddAllocation(Allocation allocation) => dbContext.AllocationRecords.Add(allocation);
    public void AddPromotion(OrderPromotion promotion) => dbContext.OrderPromotionRecords.Add(promotion);
    public void AddHistory(OrderStatusHistory history) => dbContext.OrderStatusHistoryRecords.Add(history);
    public void AddAuditLog(AuditLog auditLog) => dbContext.AuditLogRecords.Add(auditLog);

    public async Task SaveChangesAsync(CancellationToken cancellationToken)
    {
        try
        {
            await dbContext.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateConcurrencyException)
        {
            throw OrderOperationException.Conflict("Order or inventory changed concurrently. Refresh and retry.");
        }
        catch (DbUpdateException exception) when (
            exception.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation })
        {
            throw OrderOperationException.Conflict("Order operation conflicts with an existing business record.");
        }
    }

    public async Task ExecuteInTransactionAsync(
        Func<CancellationToken, Task> operation,
        CancellationToken cancellationToken)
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

    public async Task LockOrderAsync(Guid orderId, CancellationToken ct) =>
        await dbContext.Database.ExecuteSqlInterpolatedAsync(
            $"SELECT 1 FROM \"SALES_ORDER\" WHERE \"Id\" = {orderId} FOR UPDATE", ct);

    public Task<AuditLog?> FindShortageRevisionAsync(Guid orderId, Guid revisionKey, CancellationToken ct) =>
        dbContext.AuditLogRecords.AsNoTracking().SingleOrDefaultAsync(x =>
            x.EntityId == orderId && x.Action == "OrderShortageRevised" &&
            x.Reason == "shortage:" + revisionKey.ToString("N"), ct);

    public async Task ReplaceUnallocatedLinesAsync(Guid orderId, CancellationToken ct)
    {
        var lines = await dbContext.SalesOrderLineRecords.Where(x => x.SalesOrderId == orderId).ToArrayAsync(ct);
        var ids = lines.Select(x => x.Id).ToArray();
        if (await dbContext.AllocationRecords.AnyAsync(x => ids.Contains(x.SalesOrderLineId), ct) ||
            await dbContext.Set<AllocationRunLine>().AnyAsync(x => ids.Contains(x.SalesOrderLineId), ct) ||
            await dbContext.Set<SalesOrderQuote>().AnyAsync(x => x.SalesOrderId == orderId, ct))
            throw OrderOperationException.Conflict("Đơn đã có dữ liệu phân bổ hoặc báo giá, không thể sửa như giỏ hàng.");
        var promotions = await dbContext.Set<OrderPromotion>().Where(x => ids.Contains(x.SalesOrderLineId)).ToArrayAsync(ct);
        dbContext.RemoveRange(promotions);
        await dbContext.SaveChangesAsync(ct);
        dbContext.RemoveRange(lines);
        await dbContext.SaveChangesAsync(ct);
    }

    private async Task<OrderView?> LoadAsync(
        IQueryable<SalesOrder> orderQuery,
        bool forUpdate,
        CancellationToken cancellationToken)
    {
        if (!forUpdate) orderQuery = orderQuery.AsNoTracking();
        var order = await orderQuery.SingleOrDefaultAsync(cancellationToken);
        if (order is null) return null;
        var lineQuery = dbContext.SalesOrderLineRecords.Where(item => item.SalesOrderId == order.Id);
        if (!forUpdate) lineQuery = lineQuery.AsNoTracking();
        var lines = await lineQuery.OrderBy(item => item.LineNumber).ToArrayAsync(cancellationToken);
        var lineIds = lines.Select(item => item.Id).ToArray();
        var allocationQuery = dbContext.AllocationRecords.Where(item => lineIds.Contains(item.SalesOrderLineId) && item.Status != "Released");
        if (!forUpdate) allocationQuery = allocationQuery.AsNoTracking();
        var allocations = await allocationQuery.OrderBy(item => item.AllocationSequence).ToArrayAsync(cancellationToken);
        var promotionSnapshots = await dbContext.OrderPromotionRecords.AsNoTracking()
            .Where(item => lineIds.Contains(item.SalesOrderLineId))
            .ToArrayAsync(cancellationToken);
        var batchIds = allocations.Select(item => item.BatchId).Distinct().ToArray();
        var warehouseIds = allocations.Select(item => item.WarehouseId).Distinct().ToArray();
        var batchCodes = await dbContext.BatchRecords.AsNoTracking().Where(item => batchIds.Contains(item.Id))
            .ToDictionaryAsync(item => item.Id, item => item.BatchCode, cancellationToken);
        var warehouseCodes = await dbContext.WarehouseRecords.AsNoTracking()
            .Where(item => warehouseIds.Contains(item.Id))
            .ToDictionaryAsync(item => item.Id, item => item.Code, cancellationToken);
        var inventoryVersions = await dbContext.InventoryBalanceRecords.AsNoTracking()
            .Where(item => batchIds.Contains(item.BatchId))
            .ToDictionaryAsync(item => item.BatchId, item => item.Version, cancellationToken);
        var history = await dbContext.OrderStatusHistoryRecords.AsNoTracking()
            .Where(item => item.SalesOrderId == order.Id)
            .OrderBy(item => item.ChangedAt)
            .ToArrayAsync(cancellationToken);
        var deliveries = await dbContext.ShipmentRecords.AsNoTracking()
            .Where(item => item.SalesOrderId == order.Id)
            .OrderBy(item => item.CreatedAt)
            .Select(item => new OrderShipmentView(item.Id, item.Status, item.DispatchedAt, item.ReceivedAt))
            .ToArrayAsync(cancellationToken);
        var lineViews = lines.Select(line => new OrderLineView(
            line,
            allocations.Where(item => item.SalesOrderLineId == line.Id).ToArray(),
            promotionSnapshots.Where(item => item.SalesOrderLineId == line.Id)
                .OrderByDescending(item => item.IsServerFinal)
                .ThenByDescending(item => item.AppliedAt)
                .ThenBy(item => item.Id)
                .FirstOrDefault())).ToArray();
        var allocationContext = await LoadAllocationContextAsync(order.Id, lineIds, cancellationToken);
        var paymentLedger = await dbContext.PaymentRecords.AsNoTracking()
            .SingleOrDefaultAsync(item => item.SalesOrderId == order.Id, cancellationToken);
        var recoveryLogs = await dbContext.AuditLogRecords.AsNoTracking()
            .Where(row => row.EntityName == nameof(SalesOrder) && row.EntityId == order.Id &&
                row.Action == InventoryAllocationRecovery.Recovered && row.NewValues != null)
            .Select(row => new { row.NewValues, row.UserAccountId }).ToArrayAsync(cancellationToken);
        var recoveries = recoveryLogs.Select(row => new
        {
            Report = JsonSerializer.Deserialize<AllocationRecoveryResult>(row.NewValues!)!,
            row.UserAccountId
        }).ToArray();
        var legacyLockIds = recoveries.Where(row => row.Report.Parts.Count == 0 && row.Report.AffectedSkus.Count == 0)
            .Select(row => row.Report.LockId).Distinct().ToArray();
        var lockedProducts = legacyLockIds.Length == 0 ? new Dictionary<Guid, Guid>() :
            await dbContext.InventoryLockRecords.AsNoTracking().Where(row => legacyLockIds.Contains(row.Id))
                .ToDictionaryAsync(row => row.Id, row => row.ProductId, cancellationToken);
        // The audit log is the source of truth for both recent and previously processed recoveries.
        var recoveryHistory = recoveries.Select(row =>
        {
            var report = row.Report;
            if (lockedProducts.TryGetValue(report.LockId, out var productId) && report.AffectedSkus.Count == 0)
                report = report with { AffectedSkus = lines.Where(line => line.ProductId == productId)
                    .Select(line => line.SkuSnapshot).Distinct().ToArray() };
            return new OrderStatusHistory
            {
                Id = report.Id,
                SalesOrderId = order.Id,
                ToStatus = InventoryAllocationRecovery.EventType(report.Outcome),
                Reason = InventoryAllocationRecovery.Describe(report),
                ChangedByUserId = row.UserAccountId,
                ChangedAt = report.OccurredAt
            };
        });
        return new OrderView(order, lineViews, history.Concat(recoveryHistory).ToArray(), deliveries, batchCodes, warehouseCodes, inventoryVersions)
        {
            AllocationContext = allocationContext,
            Payment = paymentLedger,
            AllocationRecoveryPriceReduction = recoveries.Select(row => row.Report)
                .Where(report => report.Outcome == "Replaced" && (report.AdjustsAcceptedPrice ??
                    (paymentLedger is not null && paymentLedger.CreatedAt <= report.OccurredAt)))
                .Sum(report => report.Parts.Sum(part => part.PreviousAmount - part.ChargedAmount)),
            CancelledByAllocationRecovery = order.Status == OrderStatuses.Withdrawn &&
                recoveries.Any(row => row.Report.Outcome == "Cancelled")
        };
    }

    private async Task<OrderAllocationReadContext?> LoadAllocationContextAsync(
        Guid orderId,
        IReadOnlyCollection<Guid> lineIds,
        CancellationToken cancellationToken)
    {
        var currentRun = await dbContext.AllocationRunRecords.AsNoTracking()
            .Where(item => item.SalesOrderId == orderId)
            .OrderByDescending(item => item.AttemptNumber)
            .ThenByDescending(item => item.StartedAt)
            .FirstOrDefaultAsync(cancellationToken);
        if (currentRun is not null)
        {
            var currentAllocations = await dbContext.AllocationRecords.AsNoTracking()
                .Where(item => lineIds.Contains(item.SalesOrderLineId) && item.Status != "Released")
                .OrderBy(item => item.AllocationSequence).ToArrayAsync(cancellationToken);
            var currentBatchIds = currentAllocations.Select(item => item.BatchId).Distinct().ToArray();
            var currentWarehouseIds = currentAllocations.Select(item => item.WarehouseId).Distinct().ToArray();
            var currentBatches = await dbContext.BatchRecords.AsNoTracking()
                .Where(item => currentBatchIds.Contains(item.Id))
                .ToDictionaryAsync(item => item.Id, cancellationToken);
            var currentWarehouses = await dbContext.WarehouseRecords.AsNoTracking()
                .Where(item => currentWarehouseIds.Contains(item.Id))
                .ToDictionaryAsync(item => item.Id, cancellationToken);
            var products = await (
                from line in dbContext.SalesOrderLineRecords.AsNoTracking()
                where lineIds.Contains(line.Id)
                join product in dbContext.ProductRecords.AsNoTracking() on line.ProductId equals product.Id
                select new { line.Id, Product = product })
                .ToDictionaryAsync(item => item.Id, item => item.Product, cancellationToken);
            var pricedAt = currentRun.CompletedAt ?? currentRun.StartedAt;
            var currentFragments = currentAllocations.Select(item =>
            {
                var batch = currentBatches[item.BatchId];
                var product = products[item.SalesOrderLineId];
                var remainingPercent = product.ShelfLifeHours <= 0 ? 0 : Math.Clamp(
                    decimal.Round((decimal)(batch.ExpirationDate.ToDateTime(TimeOnly.MinValue) -
                        pricedAt.UtcDateTime).TotalHours / product.ShelfLifeHours * 100m, 2), 0, 100);
                var finalUnitPrice = item.AllocatedQuantity == 0 ? 0 : item.NetAmount / item.AllocatedQuantity;
                // F60/F98: price breakdown comes from the snapshot locked when the quote was issued.
                // Allocations created before the snapshot existed fall back to the older derivation.
                var hasSnapshot = item.PricedAt.HasValue && item.PostPromotionUnitPrice.HasValue;
                var postPromotionUnit = hasSnapshot
                    ? item.PostPromotionUnitPrice!.Value
                    : (item.AllocatedQuantity == 0 ? 0 : (item.GrossAmount - item.DiscountAmount) / item.AllocatedQuantity);
                var shelfLifePerUnit = hasSnapshot
                    ? item.ShelfLifeDiscountPerUnit ?? 0m
                    : (item.AllocatedQuantity == 0 ? 0 : item.DiscountAmount / item.AllocatedQuantity);
                return new OrderAllocationFragmentView(
                    item.Id, Guid.Empty, item.SalesOrderLineId, item.BatchId, batch.BatchCode,
                    batch.ExpirationDate, item.WarehouseId, currentWarehouses[item.WarehouseId].Code,
                    item.AllocatedQuantity, item.AllocationSequence, item.WeightedScore,
                    item.DistanceMeters, item.EstimatedArrivalAt,
                    item.RemainingLifeHoursAtArrival, item.UnitPrice,
                    postPromotionUnit,
                    hasSnapshot ? item.RemainingShelfLifePercent ?? 0m : remainingPercent,
                    hasSnapshot ? item.ShelfLifeDiscountTierId : null,
                    item.DiscountSourceType, item.DiscountSourceCode,
                    hasSnapshot ? item.ShelfLifeDiscountTableVersion ?? 0 : 0,
                    hasSnapshot ? item.ShelfLifeDiscountType : null,
                    hasSnapshot ? item.ShelfLifeDiscountValue : null,
                    shelfLifePerUnit,
                    finalUnitPrice, item.NetAmount,
                    hasSnapshot && !string.IsNullOrWhiteSpace(item.PricingExplanation)
                        ? item.PricingExplanation!
                        : item.DiscountSourceCode is null ? "No shelf-life discount" :
                            $"Applied {item.DiscountSourceCode}");
            }).ToArray();

            var currentPickingLists = await (
                from list in dbContext.PickingListRecords.AsNoTracking()
                join po in dbContext.PurchaseOrderRecords.AsNoTracking() on list.PurchaseOrderId equals po.Id
                where (list.ExecutionOrderId ?? po.SalesOrderId) == orderId
                select list).ToArrayAsync(cancellationToken);
            var currentPickingIds = currentPickingLists.Select(item => item.Id).ToArray();
            var picked = await dbContext.PickingItemRecords.AsNoTracking()
                .Where(item => currentPickingIds.Contains(item.PickingListId))
                .GroupBy(item => item.PickingListId)
                .Select(group => new { PickingListId = group.Key, Quantity = group.Sum(item => item.PickedQuantity) })
                .ToDictionaryAsync(item => item.PickingListId, item => item.Quantity, cancellationToken);
            var currentShipments = await dbContext.ShipmentRecords.AsNoTracking()
                .Where(item => item.SalesOrderId == orderId && item.ReplacementCaseId == null && item.RetryOfShipmentId == null)
                .ToArrayAsync(cancellationToken);
            var currentProgress = currentWarehouseIds.Select(warehouseId =>
            {
                var picking = currentPickingLists.FirstOrDefault(item => item.WarehouseId == warehouseId);
                var shipment = currentShipments.FirstOrDefault(item => item.WarehouseId == warehouseId);
                return new OrderWarehouseProgressView(
                    warehouseId, currentWarehouses[warehouseId].Code,
                    picking?.Id, picking?.PickingCode, picking?.Status,
                    shipment?.Id, shipment?.ShipmentCode, shipment?.Status,
                    currentAllocations.Where(item => item.WarehouseId == warehouseId)
                        .Sum(item => item.AllocatedQuantity),
                    picking is null ? 0 : picked.GetValueOrDefault(picking.Id),
                    shipment?.ReceivedQuantity ?? 0);
            }).ToArray();
            return new OrderAllocationReadContext(
                currentRun.Id, currentRun.RunCode, currentRun.Status, currentRun.Status,
                currentRun.FailureReason, Guid.Empty, currentRun.AttemptNumber,
                AllocationPlanVersionStatuses.Approved,
                pricedAt, currentFragments, currentProgress) { Audit = AllocationAudit.Read(currentRun.AlgorithmSettings) };
        }

        return null;
    }

}


