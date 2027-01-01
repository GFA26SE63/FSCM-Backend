using FSCM.Application.Features.Reports;
using FSCM.Domain.Authorization;
namespace FSCM.UnitTests.Reports;
internal sealed class BusinessReportStoreSpy : IBusinessReportStore
{
    internal static readonly Guid Actor = Guid.Parse("c4000000-0000-0000-0000-000000000001");
    internal static readonly Guid Region = Guid.Parse("c4000000-0000-0000-0000-000000000002");
    internal List<(string Method, object Query, Guid Actor, string Role, CancellationToken Token)> Calls { get; } = [];
    internal IOException? Failure;
    private Task<T> Call<T>(string method, object query, Guid actor, string role, CancellationToken ct, T result)
    { Calls.Add((method, query, actor, role, ct)); if (Failure is not null) throw Failure; return Task.FromResult(result); }
    public Task<FinancialReportResult> GetFinancialAsync(FinancialReportQuery query, Guid actor, string role, CancellationToken ct)
        => Call("Financial", query, actor, role, ct, new FinancialReportResult(query.FromDate, query.ToDate, query.Tab, "Provider scope", new(0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, true, 0), new BusinessPagedList<FinancialOrderItem>([], 0, query.Page, query.PageSize), new BusinessPagedList<FinancialReceiptItem>([], 0, query.Page, query.PageSize), new BusinessPagedList<FinancialRefundItem>([], 0, query.Page, query.PageSize), ["Provider note"]));
    public Task<ReceivablesReportResult> GetReceivablesAsync(ReceivablesReportQuery query, Guid actor, string role, CancellationToken ct)
        => Call("Receivables", query, actor, role, ct, new ReceivablesReportResult(new DateOnly(2027, 1, 31), query.View, "Provider scope", new(0, 0, 0, 0, 0, 0, 0, 0, 0), [], new BusinessPagedList<ReceivableInvoiceItem>([], 0, query.Page, query.PageSize), new BusinessPagedList<ReceivableCustomerItem>([], 0, query.Page, query.PageSize), ["Provider note"]));
    public Task<PromotionsReportResult> GetPromotionsAsync(PromotionsReportQuery query, Guid actor, string role, CancellationToken ct)
        => Call("Promotions", query, actor, role, ct, new PromotionsReportResult(query.FromDate, query.ToDate, "Provider scope", new(0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0), [], new BusinessPagedList<PromotionUsageItem>([], 0, query.Page, query.PageSize), ["Provider note"]));
    public Task<LoyaltyReportResult> GetLoyaltyAsync(LoyaltyReportQuery query, Guid actor, string role, CancellationToken ct)
        => Call("Loyalty", query, actor, role, ct, new LoyaltyReportResult(query.FromDate, query.ToDate, query.Tab, "Provider scope", new(0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0), new BusinessPagedList<LoyaltyRedemptionItem>([], 0, query.Page, query.PageSize), new BusinessPagedList<LoyaltyLedgerItem>([], 0, query.Page, query.PageSize), new BusinessPagedList<LoyaltyBalanceItem>([], 0, query.Page, query.PageSize), ["Provider note"]));
    public Task<ClaimsReportResult> GetClaimsAsync(ClaimsReportQuery query, Guid actor, string role, CancellationToken ct)
        => Call("Claims", query, actor, role, ct, new ClaimsReportResult(query.FromDate, query.ToDate, "Provider scope", new(0, 0, 0, 0, 0, 0, 0, 0, 0, 0), [], new BusinessPagedList<ClaimReportItem>([], 0, query.Page, query.PageSize), ["Provider note"]));
    public Task<FulfillmentReportResult> GetFulfillmentAsync(FulfillmentReportQuery query, Guid actor, string role, CancellationToken ct)
        => Call("Fulfillment", query, actor, role, ct, new FulfillmentReportResult(query.FromDate, query.ToDate, query.Tab, "Provider scope", new(0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0), new BusinessPagedList<FulfillmentShipmentItem>([], 0, query.Page, query.PageSize), new BusinessPagedList<FulfillmentDriverItem>([], 0, query.Page, query.PageSize), new BusinessPagedList<FulfillmentInboundItem>([], 0, query.Page, query.PageSize), new BusinessPagedList<FulfillmentPickingItem>([], 0, query.Page, query.PageSize), new BusinessPagedList<FulfillmentTransferItem>([], 0, query.Page, query.PageSize), ["Provider note"]));
    public Task<InventoryRiskReportResult> GetInventoryRiskAsync(InventoryRiskReportQuery query, Guid actor, string role, CancellationToken ct)
        => Call("InventoryRisk", query, actor, role, ct, new InventoryRiskReportResult(query.FromDate, query.ToDate, query.Tab, "Provider scope", new(0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0), new BusinessPagedList<ExpiryActionBatchItem>([], 0, query.Page, query.PageSize), new BusinessPagedList<InventoryLockReportItem>([], 0, query.Page, query.PageSize), new BusinessPagedList<DisposalReportItem>([], 0, query.Page, query.PageSize), ["Provider note"]));
}
