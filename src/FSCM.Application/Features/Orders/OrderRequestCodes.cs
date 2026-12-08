namespace FSCM.Application.Features.Orders;

public static class OrderRequestCodes
{
    public const string Prefix = "YC-";
    public const string LegacyPrefix = "PO-";

    public static bool IsPending(string code) =>
        code.StartsWith(Prefix, StringComparison.Ordinal) || code.StartsWith(LegacyPrefix, StringComparison.Ordinal);

    public static string Create(string orderCode) => Prefix + orderCode[3..];
}
