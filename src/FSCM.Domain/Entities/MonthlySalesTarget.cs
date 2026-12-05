namespace FSCM.Domain.Entities;

public sealed class MonthlySalesTarget
{
    public DateOnly Month { get; set; }
    public Guid SalesGroupId { get; set; }
    public Guid SalesUserId { get; set; }
    public decimal RevenueTarget { get; set; }
    public int ApprovedRetailerTarget { get; set; }
}
