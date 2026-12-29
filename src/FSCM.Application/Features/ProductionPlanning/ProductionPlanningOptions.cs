using FSCM.Application.Features.Inventory;

namespace FSCM.Application.Features.ProductionPlanning;

public sealed record ProductionPlanningOptions
{
    public bool Enabled { get; set; } = true;
    public int FiscalYearStartMonth { get; set; } = 1;
    public int SafetyDays { get; set; }
    public int TransitDays { get; set; } = 1;
    public Dictionary<string, int> WarehouseTransitDays { get; set; } = [];
    public Dictionary<string, int> DailyLineCapacity { get; set; } = [];
    public DayOfWeek[] DaysOff { get; set; } = [];
    public DateOnly[] Holidays { get; set; } = [];

    public void Validate()
    {
        if (FiscalYearStartMonth is < 1 or > 12 || SafetyDays is < 0 or > 365 || TransitDays is < 1 or > 27 ||
            WarehouseTransitDays.Any(x => x.Value is < 1 or > 27) ||
            DailyLineCapacity.Any(x => x.Key is not ("A" or "B" or "C" or "D") || x.Value < 0) ||
            DaysOff.Any(x => !Enum.IsDefined(x)))
            throw InventoryOperationException.Validation("Kiểm tra số ngày tồn an toàn, vận chuyển, lịch nghỉ và công suất dây chuyền.");
    }
}
