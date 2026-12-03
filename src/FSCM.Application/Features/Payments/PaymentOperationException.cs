namespace FSCM.Application.Features.Payments;

public sealed class PaymentOperationException(string code, string message) : Exception(message)
{
    public string Code { get; } = code;
    public static PaymentOperationException Validation(string message) => new("validation_error", message);
    public static PaymentOperationException NotFound(string message) => new("not_found", message);
    public static PaymentOperationException Forbidden(string message) => new("forbidden", message);
    public static PaymentOperationException Conflict(string message) => new("conflict", message);
    public static PaymentOperationException PendingComplaint() =>
        Conflict("Đơn công nợ đang có khiếu nại chưa giải quyết. Vui lòng thanh toán sau khi khiếu nại có kết quả.");
    public static PaymentOperationException Gateway(string message) => new("payment_gateway_error", message);
}
