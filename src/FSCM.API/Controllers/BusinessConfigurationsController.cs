using System.Security.Claims;
using FSCM.API.Contracts.WarehouseConfiguration;
using FSCM.Application.Features.Complaints;
using FSCM.Application.Features.Inventory;
using FSCM.Application.Features.WarehouseConfiguration;
using FSCM.Domain.Authorization;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace FSCM.API.Controllers;

[ApiController]
[Authorize]
[Route("api/v1/configurations")]
public sealed class BusinessConfigurationsController(WarehouseConfigurationService service) : ControllerBase
{
    // Use the configuration screen's grants, separate from the retailer's read-only list.
    [ActionName(nameof(History))]
    [HttpGet("/api/v1/complaints/reasons/config")]
    public Task<ComplaintReasonTree> ComplaintReasons([FromServices] ComplaintService complaints, CancellationToken ct) =>
        complaints.ReadReasonsAsync(ct);

    [ActionName(nameof(Update))]
    [HttpPut("/api/v1/complaints/reasons/config")]
    public Task<ComplaintReasonTree> UpdateComplaintReasons(ComplaintReasonTree tree,
        [FromServices] ComplaintService complaints, CancellationToken ct)
    {
        if (!Guid.TryParse(User.FindFirstValue(ClaimTypes.NameIdentifier), out var actor))
            throw ComplaintOperationException.Validation("Authenticated user identifier is invalid.");
        return complaints.SaveReasonsAsync(tree, actor, ct);
    }

    [HttpGet]
    public async Task<IReadOnlyCollection<ConfigurationResult>> List(CancellationToken cancellationToken)
    {
        var all = await service.ListCurrentConfigurationsAsync(cancellationToken);
        // Callers reaching this via a mobile order screen must not see allocation/MLOR settings.
        return User.IsInRole(SystemRoles.Admin) ||
               User.HasClaim(FSCM.API.Security.PermissionAuthorizationHandler.GrantClaim, SystemScreenKeys.Config)
            ? all
            : all.Where(item => item.Key is BusinessConfigurationKeys.OrderStepCartons
                or BusinessConfigurationKeys.DemoFastScanEnabled
                or BusinessConfigurationKeys.ComplaintMaxEvidenceImages).ToArray();
    }

    [HttpGet("{key}/history")]
    public Task<IReadOnlyCollection<ConfigurationResult>> History(string key, CancellationToken cancellationToken) =>
        service.ListConfigurationHistoryAsync(key, cancellationToken);

    [Authorize]
    [HttpPut("batch")]
    public Task<IReadOnlyCollection<ConfigurationResult>> UpdateBatch(
        UpdateConfigurationsRequest request, CancellationToken cancellationToken)
    {
        if (request.Entries is null || request.Entries.Any(entry => entry is null ||
            entry.Value.ValueKind == System.Text.Json.JsonValueKind.Undefined))
            throw WarehouseConfigurationOperationException.Validation("Configuration entries and values are required.");
        foreach (var entry in request.Entries) EnsurePlanningAccess(entry.Key);
        if (!Guid.TryParse(User.FindFirstValue(ClaimTypes.NameIdentifier), out var userId))
            throw WarehouseConfigurationOperationException.Validation("Authenticated user identifier is invalid.");
        return service.UpdateConfigurationsAsync(request.Entries.Select(entry =>
            new ConfigurationValueData(entry.Key, entry.Value.GetRawText())).ToArray(), userId, cancellationToken);
    }

    [Authorize]
    [HttpPut("{key}")]
    public Task<ConfigurationResult> Update(
        string key, UpdateBusinessConfigurationRequest request, CancellationToken cancellationToken)
    {
        if (request.Value.ValueKind == System.Text.Json.JsonValueKind.Undefined)
            throw WarehouseConfigurationOperationException.Validation("Configuration value is required.");
        EnsurePlanningAccess(key);
        var rawUserId = User.FindFirstValue(ClaimTypes.NameIdentifier);
        if (!Guid.TryParse(rawUserId, out var userId))
            throw WarehouseConfigurationOperationException.Validation("Authenticated user identifier is invalid.");
        return service.UpdateConfigurationAsync(key, request.Value.GetRawText(), userId, cancellationToken);
    }

    private void EnsurePlanningAccess(string key)
    {
        // Changing this job can publish a new schedule without a manual review.
        if (key?.Trim().ToLowerInvariant() is BackgroundJobSettings.ProductionPlanningKey or BusinessConfigurationKeys.ProductionHolidays
            or BusinessConfigurationKeys.DisabledProductionHolidays
            && User.FindFirstValue(ClaimTypes.Role) != SystemRoles.Admin)
            throw InventoryOperationException.Forbidden("Chỉ quản trị viên được cấu hình kế hoạch sản xuất.");
    }
}
