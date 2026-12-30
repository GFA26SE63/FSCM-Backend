using System.Security.Claims;
using FSCM.Application.Features.Reports;
using FSCM.Persistence.Reports;
using FSCM.Persistence.WarehouseWork;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace FSCM.API.Controllers;

[ApiController]
[Authorize]
[Route("api/v1/reports")]
public sealed class BusinessReportsController(BusinessReportService service) : ControllerBase
{
    [HttpGet("financial")]
    public Task<FinancialReportResult> Financial([FromQuery] FinancialReportQuery query, CancellationToken ct) =>
        service.Financial(query, ActorId(), ActorRole(), ct);

    [HttpGet("picking-lot-differences")]
    public Task<PickingLotDifferenceReport> PickingLotDifferences([FromServices] WarehouseWorkService warehouse,
        DateOnly fromDate, DateOnly toDate, CancellationToken ct, int page = 1, string? search = null) =>
        warehouse.ListPickingLotDifferencesAsync(fromDate, toDate, page, search, ActorRole(), ct);

    [HttpGet("receivables")]
    public Task<ReceivablesReportResult> Receivables([FromQuery] ReceivablesReportQuery query, CancellationToken ct) =>
        service.Receivables(query, ActorId(), ActorRole(), ct);

    [HttpGet("promotions")]
    public Task<PromotionsReportResult> Promotions([FromQuery] PromotionsReportQuery query, CancellationToken ct) =>
        service.Promotions(query, ActorId(), ActorRole(), ct);

    [HttpGet("loyalty")]
    public Task<LoyaltyReportResult> Loyalty([FromQuery] LoyaltyReportQuery query, CancellationToken ct) =>
        service.Loyalty(query, ActorId(), ActorRole(), ct);

    [HttpGet("claims")]
    public Task<ClaimsReportResult> Claims([FromQuery] ClaimsReportQuery query, CancellationToken ct) =>
        service.Claims(query, ActorId(), ActorRole(), ct);

    [HttpGet("fulfillment")]
    public Task<FulfillmentReportResult> Fulfillment([FromQuery] FulfillmentReportQuery query, CancellationToken ct) =>
        service.Fulfillment(query, ActorId(), ActorRole(), ct);

    [HttpGet("inventory-risk")]
    public Task<InventoryRiskReportResult> InventoryRisk([FromQuery] InventoryRiskReportQuery query, CancellationToken ct) =>
        service.InventoryRisk(query, ActorId(), ActorRole(), ct);

    [HttpGet("production-variance")]
    public Task<ProductionVarianceReportResult> ProductionVariance(
        [FromQuery] ProductionVarianceReportQuery query,
        [FromServices] ProductionVarianceReportStore varianceStore,
        CancellationToken ct) =>
        varianceStore.ReadAsync(query, ActorRole(), ct);

    private Guid ActorId() => Guid.TryParse(User.FindFirstValue(ClaimTypes.NameIdentifier), out var uid)
        ? uid
        : throw ReportOperationException.Validation("Authenticated user identifier is invalid.");

    private string ActorRole() => User.FindFirstValue(ClaimTypes.Role)
        ?? throw ReportOperationException.Validation("Authenticated user role is invalid.");
}
