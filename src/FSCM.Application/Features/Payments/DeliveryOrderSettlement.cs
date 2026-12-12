using FSCM.Domain.Entities;

namespace FSCM.Application.Features.Payments;

public static class DeliveryOrderSettlement
{
    public static void RequireFull(SalesOrder order, Payment payment, decimal amount, decimal disputed)
    {
        if (!order.ParentSalesOrderId.HasValue) return;
        var remaining = payment.AdjustedAmount - payment.ConfirmedAmount;
        if (disputed > 0 || remaining <= 0 || amount != remaining)
            throw PaymentOperationException.Conflict(
                "Mỗi DO phải được thanh toán trọn khoản phải thu; xử lý xong khiếu nại trước khi thanh toán.");
    }
}
