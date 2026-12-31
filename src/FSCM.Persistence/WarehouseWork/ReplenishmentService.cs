using System.Data;
using System.Text.Json;
using FSCM.Application.Features.Inventory;
using FSCM.Application.Features.QrLabels;
using FSCM.Application.Features.WarehouseConfiguration;
using FSCM.Domain.Authorization;
using FSCM.Domain.Entities;
using FSCM.Persistence.DbContexts;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace FSCM.Persistence.WarehouseWork;

public sealed record CreateReplenishmentRequest(decimal Quantity, string? Note);
public sealed record ReviewReplenishmentRequest(int ExpectedVersion, bool Approved, string Note);
public sealed record ChangeReplenishmentRequest(int ExpectedVersion);
public sealed record CompleteReplenishmentRequest(string FactoryBatchCode);

public sealed record CreateManualReplenishmentRequest(Guid WarehouseId, Guid ProductId, decimal Quantity, string Reason, string? Note);
public sealed record CreateReplenishmentBatchRequest(Guid[] ClaimIds, string? Note);
/// <summary>Một ca giao bù/đổi hàng chờ giao. Suggested là số thùng còn thiếu sau khi trừ tồn kho theo thứ tự đơn.</summary>
public sealed record ReplenishmentShortage(Guid ClaimId, string OrderCode, string Sku, string ProductName, Guid WarehouseId,
    string WarehouseCode, decimal Outstanding, decimal Available, decimal Suggested, bool HasOpenRequest, Guid OrderId = default);
public sealed record ReplenishmentWarehouseOption(Guid Id, string Code, string Name);
public sealed record ReplenishmentProductOption(Guid Id, string Sku, string Name);
public sealed record ReplenishmentOptions(ReplenishmentWarehouseOption[] Warehouses, ReplenishmentProductOption[] Products,
    string[] Reasons);

/// <summary>ClaimId và OrderCode để trống khi yêu cầu tạo thủ công (Source = Manual).</summary>
public sealed record ReplenishmentView(Guid Id, string Code, string Source, Guid? ClaimId, string? OrderCode, string Sku,
    string ProductName, Guid WarehouseId, string WarehouseCode, decimal Quantity, string Status, string? Reason,
    string? Note, string? ReviewNote, string? FactoryBatchCode, DateTimeOffset CreatedAt, DateTimeOffset? ReviewedAt, int Version, Guid? OrderId = null);

/// <summary>Yêu cầu sản xuất bù khi kho thiếu tồn để giao bù/đổi hàng theo khiếu nại.</summary>
public sealed class ReplenishmentService(AppDbContext db, TimeProvider clock, ReplenishmentReasonSettings reasonSettings)
{
    private static readonly string[] Open = ["Pending", "Approved", "InProduction"];

    private DbSet<ReplenishmentRequest> Requests => db.Set<ReplenishmentRequest>();

    private static bool Reviewer(string role) => role is SystemRoles.Admin or SystemRoles.Operator or SystemRoles.SalesManager;
    private static bool Requester(string role) => role is SystemRoles.Admin or SystemRoles.Operator or SystemRoles.WarehouseKeeper;

    private IQueryable<ReplenishmentView> Views(IQueryable<ReplenishmentRequest> requests) =>
        from request in requests
        join replacement in db.Set<ReplacementCase>().AsNoTracking() on request.ReplacementCaseId equals (Guid?)replacement.Id into replacements
        from replacement in replacements.DefaultIfEmpty()
        join claim in db.ReceiptDiscrepancyRecords.AsNoTracking() on replacement.ReceiptDiscrepancyId equals (Guid?)claim.Id into claims
        from claim in claims.DefaultIfEmpty()
        join order in db.SalesOrderRecords.AsNoTracking() on claim.SalesOrderId equals (Guid?)order.Id into orders
        from order in orders.DefaultIfEmpty()
        join product in db.ProductRecords.AsNoTracking() on request.ProductId equals product.Id
        join warehouse in db.WarehouseRecords.AsNoTracking() on request.WarehouseId equals warehouse.Id
        orderby request.CreatedAt descending
        select new ReplenishmentView(request.Id, request.Code, request.Source,
            replacement == null ? null : (Guid?)replacement.ReceiptDiscrepancyId, order == null ? null : order.OrderCode,
            product.Sku, product.Name, warehouse.Id, warehouse.Code, request.Quantity, request.Status, request.Reason,
            request.Note, request.ReviewNote, request.FactoryBatchCode, request.CreatedAt, request.ReviewedAt, request.Version, order == null ? null : order.Id);

    public Task<ReplenishmentView[]> ListAsync(Guid actor, string role, CancellationToken ct)
    {
        var query = Requests.AsNoTracking();
        if (role is not (SystemRoles.Admin or SystemRoles.Operator or SystemRoles.SalesManager))
            query = query.Where(row => ReportingScopeQueries.ManagedWarehouses(db, actor).Any(wh => wh.Id == row.WarehouseId));
        return Views(query).ToArrayAsync(ct);
    }

    public Task<ReplenishmentView[]> ListForFactoryAsync(CancellationToken ct) =>
        Views(Requests.AsNoTracking().Where(row => row.Status == "Approved" || row.Status == "InProduction")).ToArrayAsync(ct);

    public async Task<ReplenishmentOptions> OptionsAsync(Guid actor, string role, CancellationToken ct)
    {
        if (!Requester(role)) throw InventoryOperationException.Forbidden("Không có quyền tạo yêu cầu sản xuất bù.");
        var warehouses = db.WarehouseRecords.AsNoTracking().Where(wh => wh.IsActive);
        if (role == SystemRoles.WarehouseKeeper)
            warehouses = warehouses.Where(wh => ReportingScopeQueries.ManagedWarehouses(db, actor).Any(managed => managed.Id == wh.Id));
        return new(
            await warehouses.OrderBy(wh => wh.Code).Select(wh => new ReplenishmentWarehouseOption(wh.Id, wh.Code, wh.Name)).ToArrayAsync(ct),
            await db.ProductRecords.AsNoTracking().Where(product => product.Status == "Published").OrderBy(product => product.Sku)
                .Select(product => new ReplenishmentProductOption(product.Id, product.Sku, product.Name)).ToArrayAsync(ct),
            [.. await reasonSettings.ReasonsAsync(ct), ReplenishmentReasonSettings.OtherReason]);
    }

    private async Task<Dictionary<(Guid, Guid), decimal>> IssuableStockAsync(Guid[] warehouseIds, Guid[] productIds, CancellationToken ct)
    {
        var now = clock.GetUtcNow();
        var today = FactoryTraceabilityService.VietnamDate(now);
        var batches = await (from batch in db.BatchRecords.AsNoTracking()
            join balance in db.InventoryBalanceRecords.AsNoTracking() on batch.Id equals balance.BatchId
            join warehouse in db.WarehouseRecords.AsNoTracking() on batch.WarehouseId equals warehouse.Id
            where warehouseIds.Contains(warehouse.Id) && productIds.Contains(batch.ProductId) && warehouse.IsActive
                && batch.ExpirationDate > today && batch.ExpiryStatus != "Expired"
                && !db.RecallHeldBatches.Any(held => held.Id == batch.Id)
                && !db.InventoryLockRecords.Any(held => held.BatchId == batch.Id && held.Status == "Active" &&
                    (held.TargetCode == null || held.RequiresResolution))
            select new {
                batch.Id, batch.WarehouseId, batch.ProductId, balance.AvailableQuantity,
                Locked = db.InventoryLockRecords.Where(held => held.BatchId == batch.Id && held.Status == "Active")
                    .Sum(held => (decimal?)held.LockedQuantity) ?? 0m,
                Cartons = db.BatchQrLabelRecords.Where(label => label.BatchId == batch.Id && label.CurrentWarehouseId == warehouse.Id &&
                    label.Status == QrLabelStatuses.Available).Sum(label => (decimal?)label.Quantity) ?? 0m,
            }).ToArrayAsync(ct);
        var holds = await FSCM.Persistence.DeliveryWaves.DeliveryInventoryHolds.ReadAsync(db, null, ct, now, includeTentatives: true);
        return batches.GroupBy(batch => (batch.WarehouseId, batch.ProductId)).ToDictionary(group => group.Key,
            group => group.Sum(batch => ReplenishmentStockRules.IssuableCartons(batch.Cartons, batch.AvailableQuantity, batch.Locked,
                holds.Where(hold => hold.BatchId == batch.Id).Sum(hold => hold.Quantity))));
    }

    private sealed record DemandRow(Guid ClaimId, Guid CaseId, Guid OrderId, string OrderCode, Guid ProductId, string Sku, string ProductName,
        Guid WarehouseId, string WarehouseCode, decimal Outstanding);

    /// <summary>
    /// Các ca giao bù/đổi hàng còn phải giao. Tồn khả dụng của từng cặp kho + SKU được trừ dần theo thứ tự đơn,
    /// nên phần thiếu của ca sau không bị tính trùng với hàng đã đủ cho ca trước.
    /// </summary>
    public async Task<ReplenishmentShortage[]> ShortagesAsync(Guid actor, string role, CancellationToken ct)
    {
        if (!Requester(role)) throw InventoryOperationException.Forbidden("Không có quyền tạo yêu cầu sản xuất bù.");
        var query = from replacement in db.Set<ReplacementCase>().AsNoTracking()
                    join claim in db.ReceiptDiscrepancyRecords.AsNoTracking() on replacement.ReceiptDiscrepancyId equals claim.Id
                    join item in db.ReceiptDiscrepancyItemRecords.AsNoTracking() on claim.Id equals item.ReceiptDiscrepancyId
                    join order in db.SalesOrderRecords.AsNoTracking() on claim.SalesOrderId equals order.Id
                    join batch in db.BatchRecords.AsNoTracking() on item.BatchId equals batch.Id
                    join product in db.ProductRecords.AsNoTracking() on batch.ProductId equals product.Id
                    join warehouse in db.WarehouseRecords.AsNoTracking() on replacement.WarehouseId equals warehouse.Id
                    where replacement.Status == "Approved" && claim.Status == "Approved" && claim.PhysicalHandlingCompleted
                    select new { replacement, claim, order.OrderCode, OrderId = order.Id, product, warehouse };
        if (role is not (SystemRoles.Admin or SystemRoles.Operator))
            query = query.Where(row => ReportingScopeQueries.ManagedWarehouses(db, actor).Any(wh => wh.Id == row.replacement.WarehouseId));
        var demands = (await query.Select(row => new
        {
            row.claim.Id, CaseId = row.replacement.Id, row.OrderId, row.OrderCode, ProductId = row.product.Id, row.product.Sku, ProductName = row.product.Name,
            row.warehouse.Code, WarehouseId = row.warehouse.Id,
            Outstanding = (row.claim.ZeroCollectionWaived ? row.claim.ApprovedQuantity ?? 0 : row.claim.HandledQuantity ?? row.claim.ApprovedQuantity ?? 0) -
                db.ShipmentRecords.Where(part => part.ReplacementCaseId == row.replacement.Id).Sum(part => part.ReceivedQuantity)
        }).Where(row => row.Outstanding > 0).OrderBy(row => row.OrderCode).ThenBy(row => row.Id).ToArrayAsync(ct))
            .Select(row => new DemandRow(row.Id, row.CaseId, row.OrderId, row.OrderCode, row.ProductId, row.Sku, row.ProductName, row.WarehouseId, row.Code, row.Outstanding))
            .ToArray();
        if (demands.Length == 0) return [];

        var warehouseIds = demands.Select(row => row.WarehouseId).Distinct().ToArray();
        var productIds = demands.Select(row => row.ProductId).Distinct().ToArray();
        var stock = await IssuableStockAsync(warehouseIds, productIds, ct);
        var openCases = (await Requests.AsNoTracking().Where(row => row.ReplacementCaseId != null && Open.Contains(row.Status))
            .Select(row => row.ReplacementCaseId!.Value).ToArrayAsync(ct)).ToHashSet();

        var remaining = new Dictionary<(Guid, Guid), decimal>(stock);
        var rows = new List<ReplenishmentShortage>();
        foreach (var demand in demands)
        {
            var key = (demand.WarehouseId, demand.ProductId);
            var covered = Math.Min(remaining.GetValueOrDefault(key), demand.Outstanding);
            remaining[key] = remaining.GetValueOrDefault(key) - covered;
            rows.Add(new(demand.ClaimId, demand.OrderCode, demand.Sku, demand.ProductName, demand.WarehouseId, demand.WarehouseCode,
                demand.Outstanding, stock.GetValueOrDefault(key), demand.Outstanding - covered, openCases.Contains(demand.CaseId), demand.OrderId));
        }
        return [.. rows];
    }

    /// <summary>Tạo một lần nhiều yêu cầu, mỗi ca một yêu cầu với số thùng còn thiếu; lỗi ở ca nào thì không tạo ca nào.</summary>
    public Task<ReplenishmentView[]> CreateBatchAsync(CreateReplenishmentBatchRequest request, Guid actor, string role, CancellationToken ct) =>
        InTransactionAsync(async () =>
        {
            var claimIds = request.ClaimIds?.Distinct().ToArray() ?? [];
            if (claimIds.Length is 0 or > 100) throw InventoryOperationException.Validation("Chọn từ 1 đến 100 ca cần sản xuất bù.");
            var note = request.Note?.Trim();
            if (note is { Length: > 500 }) throw InventoryOperationException.Validation("Ghi chú tối đa 500 ký tự.");
            var shortages = (await ShortagesAsync(actor, role, ct)).ToDictionary(row => row.ClaimId);
            var cases = await db.Set<ReplacementCase>().AsNoTracking().Where(row => claimIds.Contains(row.ReceiptDiscrepancyId))
                .ToDictionaryAsync(row => row.ReceiptDiscrepancyId, ct);
            var now = clock.GetUtcNow();
            var created = new List<ReplenishmentRequest>();
            foreach (var claimId in claimIds)
            {
                if (!shortages.TryGetValue(claimId, out var row) || !cases.TryGetValue(claimId, out var replacement))
                    throw InventoryOperationException.NotFound("Có ca không còn chờ giao bù hoặc ngoài phạm vi của bạn. Hãy tải lại danh sách.");
                if (row.HasOpenRequest)
                    throw InventoryOperationException.Conflict($"Đơn {row.OrderCode} đã có yêu cầu sản xuất bù đang xử lý.");
                if (row.Suggested <= 0)
                    throw InventoryOperationException.Conflict($"Kho còn đủ hàng để giao bù đơn {row.OrderCode}, hãy soạn hàng thay vì yêu cầu sản xuất.");
                var productId = await db.ProductRecords.Where(product => product.Sku == row.Sku).Select(product => product.Id).SingleAsync(ct);
                var entity = new ReplenishmentRequest
                {
                    Id = Guid.NewGuid(), Code = await BusinessDocumentNumbers.NextCodeAsync(db, "SB", now, ct),
                    ReplacementCaseId = replacement.Id, WarehouseId = row.WarehouseId, ProductId = productId,
                    Quantity = row.Suggested, Note = note, RequestedByUserId = actor, CreatedAt = now, UpdatedAt = now
                };
                Requests.Add(entity);
                Audit(entity.Id, actor, "CreateReplenishment", new { entity.Code, entity.Quantity, ClaimId = claimId }, note);
                await db.SaveChangesAsync(ct);
                created.Add(entity);
            }
            var views = new List<ReplenishmentView>();
            foreach (var entity in created) views.Add(await GetAsync(entity.Id, ct));
            return views.ToArray();
        }, ct);

    /// <summary>Tạo yêu cầu không gắn với khiếu nại; vẫn phải qua bước duyệt như yêu cầu từ ca giao bù.</summary>
    public Task<ReplenishmentView> CreateManualAsync(CreateManualReplenishmentRequest request, Guid actor, string role, CancellationToken ct) =>
        InTransactionAsync(async () =>
        {
            if (!Requester(role)) throw InventoryOperationException.Forbidden("Không có quyền tạo yêu cầu sản xuất bù.");
            if (request.Quantity <= 0 || decimal.Truncate(request.Quantity) != request.Quantity)
                throw InventoryOperationException.Validation("Số thùng phải là số nguyên lớn hơn 0.");
            var reason = request.Reason?.Trim();
            var allowed = await reasonSettings.ReasonsAsync(ct);
            if (reason != ReplenishmentReasonSettings.OtherReason && !allowed.Contains(reason))
                throw InventoryOperationException.Validation("Lý do sản xuất bù không hợp lệ.");
            var note = request.Note?.Trim();
            if (note is { Length: > 500 }) throw InventoryOperationException.Validation("Ghi chú tối đa 500 ký tự.");
            if (reason == ReplenishmentReasonSettings.OtherReason && string.IsNullOrEmpty(note))
                throw InventoryOperationException.Validation("Chọn lý do khác thì phải nhập ghi chú.");
            if (!await db.WarehouseRecords.AnyAsync(wh => wh.Id == request.WarehouseId && wh.IsActive, ct))
                throw InventoryOperationException.NotFound("Không tìm thấy kho đang hoạt động.");
            if (role == SystemRoles.WarehouseKeeper &&
                !await ReportingScopeQueries.ManagedWarehouses(db, actor).AnyAsync(wh => wh.Id == request.WarehouseId, ct))
                throw InventoryOperationException.Forbidden("Kho này không thuộc phạm vi quản lý của bạn.");
            if (!await db.ProductRecords.AnyAsync(product => product.Id == request.ProductId && product.Status == "Published", ct))
                throw InventoryOperationException.NotFound("Không tìm thấy sản phẩm đang bán.");
            var now = clock.GetUtcNow();
            var entity = new ReplenishmentRequest
            {
                Id = Guid.NewGuid(), Code = await BusinessDocumentNumbers.NextCodeAsync(db, "SB", now, ct), Source = "Manual",
                Reason = reason, WarehouseId = request.WarehouseId, ProductId = request.ProductId,
                Quantity = request.Quantity, Note = note, RequestedByUserId = actor, CreatedAt = now, UpdatedAt = now
            };
            Requests.Add(entity);
            Audit(entity.Id, actor, "CreateManualReplenishment", new { entity.Code, entity.Quantity, entity.Reason }, note);
            await db.SaveChangesAsync(ct);
            return await GetAsync(entity.Id, ct);
        }, ct);

    public Task<ReplenishmentView> CreateAsync(Guid claimId, CreateReplenishmentRequest request, Guid actor, string role, CancellationToken ct) =>
        InTransactionAsync(async () =>
        {
            if (!Requester(role)) throw InventoryOperationException.Forbidden("Không có quyền tạo yêu cầu sản xuất bù.");
            if (request.Quantity <= 0 || decimal.Truncate(request.Quantity) != request.Quantity)
                throw InventoryOperationException.Validation("Số thùng phải là số nguyên lớn hơn 0.");
            var note = request.Note?.Trim();
            if (note is { Length: > 500 }) throw InventoryOperationException.Validation("Ghi chú tối đa 500 ký tự.");
            var source = await (from claim in db.ReceiptDiscrepancyRecords
                                join replacement in db.Set<ReplacementCase>() on claim.Id equals replacement.ReceiptDiscrepancyId
                                join item in db.ReceiptDiscrepancyItemRecords on claim.Id equals item.ReceiptDiscrepancyId
                                join batch in db.BatchRecords on item.BatchId equals batch.Id
                                where claim.Id == claimId
                                select new { Claim = claim, Case = replacement, batch.ProductId }).SingleOrDefaultAsync(ct)
                ?? throw InventoryOperationException.NotFound("Không tìm thấy yêu cầu giao bù hoặc đổi hàng.");
            if (role != SystemRoles.Admin && role != SystemRoles.Operator &&
                !await ReportingScopeQueries.ManagedWarehouses(db, actor).AnyAsync(wh => wh.Id == source.Case.WarehouseId, ct))
                throw InventoryOperationException.Forbidden("Kho này không thuộc phạm vi quản lý của bạn.");
            if (source.Claim.Status != "Approved" || !source.Claim.PhysicalHandlingCompleted || source.Case.Status != "Approved")
                throw InventoryOperationException.Conflict("Chỉ tạo yêu cầu khi ca giao bù đã duyệt và hoàn tất xử lý hàng cũ.");
            var shipped = await db.ShipmentRecords.Where(part => part.ReplacementCaseId == source.Case.Id).SumAsync(part => part.ReceivedQuantity, ct);
            var target = source.Claim.ZeroCollectionWaived ? source.Claim.ApprovedQuantity ?? 0
                : source.Claim.HandledQuantity ?? source.Claim.ApprovedQuantity ?? 0;
            var outstanding = target - shipped;
            if (request.Quantity > outstanding)
                throw InventoryOperationException.Validation($"Số thùng vượt phần còn phải giao bù ({outstanding}).");
            // Chỉ sản xuất khi kho thực sự thiếu: tồn khả dụng của SKU tại kho phải nhỏ hơn số thùng cần giao bù.
            var available = (await IssuableStockAsync([source.Case.WarehouseId], [source.ProductId], ct))
                .GetValueOrDefault((source.Case.WarehouseId, source.ProductId));
            if (available >= outstanding)
                throw InventoryOperationException.Conflict("Kho còn đủ hàng để giao bù, hãy soạn hàng thay vì yêu cầu sản xuất.");
            if (await Requests.AnyAsync(row => row.ReplacementCaseId == source.Case.Id && Open.Contains(row.Status), ct))
                throw InventoryOperationException.Conflict("Ca giao bù này đã có yêu cầu sản xuất bù đang xử lý.");
            var now = clock.GetUtcNow();
            var entity = new ReplenishmentRequest
            {
                Id = Guid.NewGuid(), Code = await BusinessDocumentNumbers.NextCodeAsync(db, "SB", now, ct),
                ReplacementCaseId = source.Case.Id, WarehouseId = source.Case.WarehouseId, ProductId = source.ProductId,
                Quantity = request.Quantity, Note = note, RequestedByUserId = actor, CreatedAt = now, UpdatedAt = now
            };
            Requests.Add(entity);
            Audit(entity.Id, actor, "CreateReplenishment", new { entity.Code, entity.Quantity, ClaimId = claimId }, note);
            await db.SaveChangesAsync(ct);
            return await GetAsync(entity.Id, ct);
        }, ct);

    public Task<ReplenishmentView> ReviewAsync(Guid id, ReviewReplenishmentRequest request, Guid actor, string role, CancellationToken ct) =>
        InTransactionAsync(async () =>
        {
            if (!Reviewer(role)) throw InventoryOperationException.Forbidden("Không có quyền duyệt yêu cầu sản xuất bù.");
            var note = request.Note?.Trim();
            if (string.IsNullOrEmpty(note) || note.Length > 500)
                throw InventoryOperationException.Validation("Ghi chú duyệt phải có từ 1 đến 500 ký tự.");
            var row = await Load(id, request.ExpectedVersion, "Pending", ct);
            row.Status = request.Approved ? "Approved" : "Rejected";
            row.ReviewedByUserId = actor; row.ReviewedAt = clock.GetUtcNow(); row.ReviewNote = note;
            Touch(row);
            Audit(id, actor, request.Approved ? "ApproveReplenishment" : "RejectReplenishment", new { row.Code }, note);
            await db.SaveChangesAsync(ct);
            return await GetAsync(id, ct);
        }, ct);

    public Task<ReplenishmentView> CancelAsync(Guid id, int expectedVersion, Guid actor, string role, CancellationToken ct) =>
        InTransactionAsync(async () =>
        {
            var row = await Load(id, expectedVersion, null, ct);
            if (row.Status is not ("Pending" or "Approved"))
                throw InventoryOperationException.Conflict("Chỉ hủy được yêu cầu chưa bắt đầu sản xuất.");
            if (!Reviewer(role) && (row.RequestedByUserId != actor || !Requester(role)))
                throw InventoryOperationException.Forbidden("Không có quyền hủy yêu cầu này.");
            row.Status = "Cancelled";
            Touch(row);
            Audit(id, actor, "CancelReplenishment", new { row.Code }, null);
            await db.SaveChangesAsync(ct);
            return await GetAsync(id, ct);
        }, ct);

    public Task<ReplenishmentView> StartProductionAsync(Guid id, CancellationToken ct) =>
        InTransactionAsync(async () =>
        {
            var row = await Load(id, null, "Approved", ct);
            row.Status = "InProduction";
            Touch(row);
            Audit(id, null, "StartReplenishmentProduction", new { row.Code }, null);
            await db.SaveChangesAsync(ct);
            return await GetAsync(id, ct);
        }, ct);

    public Task<ReplenishmentView> CompleteProductionAsync(Guid id, CompleteReplenishmentRequest request, CancellationToken ct) =>
        InTransactionAsync(async () =>
        {
            var bid = request.FactoryBatchCode?.Trim();
            if (string.IsNullOrEmpty(bid) || bid.Length > 80)
                throw InventoryOperationException.Validation("Mã BID phải có từ 1 đến 80 ký tự.");
            var row = await Load(id, null, "InProduction", ct);
            row.Status = "Completed"; row.FactoryBatchCode = bid;
            Touch(row);
            Audit(id, null, "CompleteReplenishmentProduction", new { row.Code, Bid = bid }, null);
            await db.SaveChangesAsync(ct);
            return await GetAsync(id, ct);
        }, ct);

    private async Task<ReplenishmentRequest> Load(Guid id, int? expectedVersion, string? requiredStatus, CancellationToken ct)
    {
        var row = await Requests.SingleOrDefaultAsync(item => item.Id == id, ct)
            ?? throw InventoryOperationException.NotFound("Không tìm thấy yêu cầu sản xuất bù.");
        if (expectedVersion.HasValue && row.Version != expectedVersion)
            throw InventoryOperationException.Conflict("Yêu cầu đã thay đổi, hãy tải lại trước khi xử lý.");
        if (requiredStatus is not null && row.Status != requiredStatus)
            throw InventoryOperationException.Conflict($"Yêu cầu không ở trạng thái {requiredStatus}.");
        return row;
    }

    private void Touch(ReplenishmentRequest row) { row.Version++; row.UpdatedAt = clock.GetUtcNow(); }

    private async Task<ReplenishmentView> GetAsync(Guid id, CancellationToken ct) =>
        await Views(Requests.AsNoTracking().Where(row => row.Id == id)).SingleAsync(ct);

    private async Task<TResult> InTransactionAsync<TResult>(Func<Task<TResult>> action, CancellationToken ct)
    {
        try
        {
            return await db.Database.CreateExecutionStrategy().ExecuteAsync(async () =>
            {
                db.ChangeTracker.Clear();
                await using var transaction = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable, ct);
                var result = await action();
                await transaction.CommitAsync(ct);
                return result;
            });
        }
        catch (Exception error) when (error is DbUpdateConcurrencyException ||
            (error is PostgresException || error is DbUpdateException { InnerException: PostgresException }) &&
            (error as PostgresException ?? (PostgresException)error.InnerException!).SqlState is
                PostgresErrorCodes.UniqueViolation or PostgresErrorCodes.SerializationFailure)
        {
            throw InventoryOperationException.Conflict("Yêu cầu sản xuất bù đã thay đổi, tải lại và thử lại.");
        }
    }

    private void Audit(Guid id, Guid? actor, string action, object details, string? reason) =>
        db.AuditLogRecords.Add(new AuditLog
        {
            Id = Guid.NewGuid(), EntityId = id, EntityName = nameof(ReplenishmentRequest), UserAccountId = actor,
            Action = action, NewValues = JsonSerializer.Serialize(details), Reason = reason, CreatedAt = clock.GetUtcNow()
        });
}
