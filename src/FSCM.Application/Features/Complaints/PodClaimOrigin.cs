using System.Text.Json;

namespace FSCM.Application.Features.Complaints;

/// <summary>Immutable origin snapshot in the same audit ledger used for captured order entitlements.</summary>
public sealed record PodClaimOrigin(Guid RootSalesOrderId, Guid ShipmentId, Guid ReceiptId, string? GoodsCustody)
{
    public const string AuditAction = "CreatedFromPod";

    public static PodClaimOrigin Read(string? json)
    {
        try
        {
            var origin = JsonSerializer.Deserialize<PodClaimOrigin>(json ?? "null");
            if (origin is null || origin.RootSalesOrderId == Guid.Empty || origin.ShipmentId == Guid.Empty || origin.ReceiptId == Guid.Empty ||
                origin.GoodsCustody is not (null or "Driver" or "Retailer")) throw new JsonException();
            return origin;
        }
        catch (JsonException) { throw ComplaintOperationException.Conflict("Nguồn hồ sơ POD không hợp lệ; cần đối soát trước khi xử lý."); }
    }
}
