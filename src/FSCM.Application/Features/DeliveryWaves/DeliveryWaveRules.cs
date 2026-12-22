using FSCM.Application.Features.Orders;
using FSCM.Domain.Authorization;
using FSCM.Domain.Entities;

namespace FSCM.Application.Features.DeliveryWaves;

public static class DeliveryWaveRules
{
    public static void RequireStaff(string role)
    {
        if (role is not (SystemRoles.Admin or SystemRoles.Operator))
            throw OrderOperationException.Forbidden("Chỉ Admin/Operator được điều phối và duyệt đợt giao.");
    }

    public static void RequireVersion(DeliveryPlan plan, int expected)
    {
        if (plan.Version != expected)
            throw OrderOperationException.Conflict("Kế hoạch đã thay đổi. Tải lại trước khi thao tác.");
    }

    public static void RequireCoordination(DeliveryPlan plan)
    {
        if (plan.Status is "Completed" or "Withdrawn" or "Cancelled")
            throw OrderOperationException.Conflict("Kế hoạch giao đã đóng; chỉ tiếp tục đối soát và thanh toán các DO.");
    }

    public static void RequireApproval(DeliveryPlan plan, int expected, string role)
    {
        RequireStaff(role); RequireVersion(plan, expected);
        if (plan.Status != "AwaitingApproval")
            throw OrderOperationException.Conflict("Kế hoạch không còn chờ duyệt.");
    }

    public static void RequirePreparation(DeliveryPlan plan, DeliveryWave wave)
    {
        if (plan.Status != "Confirmed" || plan.RequiresReconfirmation || !wave.WarehouseId.HasValue || !wave.DeliveryDate.HasValue)
            throw OrderOperationException.Conflict("Cần retailer xác nhận lịch và xác định kho/ngày giao trước khi chuẩn bị DO.");
    }

    public static bool IsQuoteVisible(SalesOrder order) =>
        !order.ParentSalesOrderId.HasValue || order.ReviewedAt.HasValue;
}

public sealed record DeliveryExecutionContext(Guid ParentSalesOrderId, Guid WaveId, Guid WarehouseId,
    string DocumentCode, Guid? ResponsibleSalesUserId, bool DeferAllocation = false);

public interface IDeliveryPlanCapture
{
    Task CaptureAsync(Guid salesOrderId, CancellationToken cancellationToken);
}
