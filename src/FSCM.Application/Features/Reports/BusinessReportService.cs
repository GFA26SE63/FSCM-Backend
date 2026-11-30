namespace FSCM.Application.Features.Reports;

public sealed class BusinessReportService(IBusinessReportStore store)
{
    public Task<FinancialReportResult> Financial(FinancialReportQuery query, Guid actorId, string actorRole, CancellationToken ct)
    {
        ValidatePeriod(query.FromDate, query.ToDate);
        ValidatePaging(query.Page, query.PageSize);
        if (query.Tab is not ("orders" or "receipts" or "refunds"))
            throw ReportOperationException.Validation("Tab must be orders, receipts, or refunds.");
        return store.GetFinancialAsync(query, actorId, actorRole, ct);
    }

    public Task<ReceivablesReportResult> Receivables(ReceivablesReportQuery query, Guid actorId, string actorRole, CancellationToken ct)
    {
        if (query.DueFrom.HasValue && query.DueTo.HasValue)
            ValidatePeriod(query.DueFrom.Value, query.DueTo.Value);
        ValidatePaging(query.Page, query.PageSize);
        if (query.View is not ("invoices" or "customers"))
            throw ReportOperationException.Validation("View must be invoices or customers.");
        return store.GetReceivablesAsync(query, actorId, actorRole, ct);
    }

    public Task<PromotionsReportResult> Promotions(PromotionsReportQuery query, Guid actorId, string actorRole, CancellationToken ct)
    {
        ValidatePeriod(query.FromDate, query.ToDate);
        ValidatePaging(query.Page, query.PageSize);
        return store.GetPromotionsAsync(query, actorId, actorRole, ct);
    }

    public Task<LoyaltyReportResult> Loyalty(LoyaltyReportQuery query, Guid actorId, string actorRole, CancellationToken ct)
    {
        ValidatePeriod(query.FromDate, query.ToDate);
        ValidatePaging(query.Page, query.PageSize);
        if (query.Tab is not ("redemptions" or "ledger" or "balances"))
            throw ReportOperationException.Validation("Tab must be redemptions, ledger, or balances.");
        return store.GetLoyaltyAsync(query, actorId, actorRole, ct);
    }

    public Task<ClaimsReportResult> Claims(ClaimsReportQuery query, Guid actorId, string actorRole, CancellationToken ct)
    {
        ValidatePeriod(query.FromDate, query.ToDate);
        ValidatePaging(query.Page, query.PageSize);
        return store.GetClaimsAsync(query, actorId, actorRole, ct);
    }

    public Task<FulfillmentReportResult> Fulfillment(FulfillmentReportQuery query, Guid actorId, string actorRole, CancellationToken ct)
    {
        ValidatePeriod(query.FromDate, query.ToDate);
        ValidatePaging(query.Page, query.PageSize);
        if (query.Tab is not ("shipments" or "drivers" or "inbound" or "picking" or "transfers"))
            throw ReportOperationException.Validation("Tab must be shipments, drivers, inbound, picking, or transfers.");
        return store.GetFulfillmentAsync(query, actorId, actorRole, ct);
    }

    public Task<InventoryRiskReportResult> InventoryRisk(InventoryRiskReportQuery query, Guid actorId, string actorRole, CancellationToken ct)
    {
        ValidatePeriod(query.FromDate, query.ToDate);
        ValidatePaging(query.Page, query.PageSize);
        if (query.Tab is not ("expiry" or "locks" or "disposals"))
            throw ReportOperationException.Validation("Tab must be expiry, locks, or disposals.");
        return store.GetInventoryRiskAsync(query, actorId, actorRole, ct);
    }

    private static void ValidatePeriod(DateOnly fromDate, DateOnly toDate)
    {
        if (fromDate == default || toDate == default || toDate < fromDate ||
            toDate == DateOnly.MaxValue ||
            toDate.DayNumber - fromDate.DayNumber >= ReportPaginationLimits.MaxPeriodDays)
            throw ReportOperationException.Validation("Select a valid reporting period of at most 367 days.");
    }

    private static void ValidatePaging(int page, int pageSize)
    {
        if (page < 1 || page > 1_000_000 || pageSize is < 1 or > ReportPaginationLimits.MaxPageSize)
            throw ReportOperationException.Validation("Page must be positive; page size must be between 1 and 200.");
    }
}
