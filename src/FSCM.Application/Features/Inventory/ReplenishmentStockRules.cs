namespace FSCM.Application.Features.Inventory;

public static class ReplenishmentStockRules
{
    public static decimal IssuableCartons(decimal readyCartons, decimal available, decimal locked, decimal promised) =>
        Math.Min(Math.Max(0m, readyCartons), Math.Max(0m, available - locked - promised));
}
