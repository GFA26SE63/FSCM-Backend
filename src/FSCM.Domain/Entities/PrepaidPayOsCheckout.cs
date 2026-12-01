namespace FSCM.Domain.Entities;

public sealed class PrepaidPayOsCheckout
{
    public long OrderCode { get; set; }
    public Guid PaymentId { get; set; }
    public string PaymentLinkId { get; set; } = string.Empty;
}
