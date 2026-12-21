namespace FSCM.Domain.Entities;

public sealed class ProductionPlan
{
    public const string Pending = "Pending";
    public const string Published = "Published";
    public const string Superseded = "Superseded";
    public const string Rejected = "Rejected";

    public Guid Id { get; set; }
    public string Period { get; set; } = "";
    public DateOnly StartDate { get; set; }
    public DateOnly EndDate { get; set; }
    public DateOnly HistoryStart { get; set; }
    public DateOnly HistoryEnd { get; set; }
    // The version is explicit so older publications retain their original semantics.
    public int AlgorithmVersion { get; set; } = 1;
    public DateOnly? ForecastAsOf { get; set; }
    public string? PolicyJson { get; set; }
    public string[] Warnings { get; set; } = [];
    public bool Blocked { get; set; }
    public int Revision { get; set; }
    public string Status { get; set; } = Pending;
    public DateTimeOffset CreatedAt { get; set; }
    public Guid? CreatedByUserId { get; set; }
    public string CreatedBy { get; set; } = "";
    public Guid? ReviewedByUserId { get; set; }
    public string? ReviewedBy { get; set; }
    public DateTimeOffset? ReviewedAt { get; set; }
    public DateTimeOffset? PublishedAt { get; set; }
    public string? Reason { get; set; }
    public string? RejectionReason { get; set; }
    public int SkuCount { get; set; }
    public int WarehouseCount { get; set; }
    public long PlannedCartons { get; set; }
}

// Immutable input and output snapshot. Revisions never rewrite an earlier run's demand or schedule.
public sealed class ProductionPlanLine
{
    public Guid PlanId { get; set; }
    public DateOnly Month { get; set; }
    public DateOnly HistoryMonth { get; set; }
    public Guid ProductId { get; set; }
    public string Sku { get; set; } = "";
    public string ProductName { get; set; } = "";
    public Guid WarehouseId { get; set; }
    public string WarehouseCode { get; set; } = "";
    public string WarehouseName { get; set; } = "";
    // Legacy runs only captured totals. Null distinguishes them from a captured empty month.
    public string? SourceOrdersJson { get; set; }
    public string? AnalysisJson { get; set; }
    public int TransitDays { get; set; } = 1;
    public int OrderCount { get; set; }
    public decimal OrderedCartons { get; set; }
    public int SuggestedCartons { get; set; }
    public int PlannedCartons { get; set; }
    public int? PreviousCartons { get; set; }
    // Frozen effective publication at the start of the proposal, independent of its edit history.
    public int? PublishedCartons { get; set; }
    public DateTimeOffset? ModifiedAt { get; set; }
    public string? ModifiedBy { get; set; }
    public bool Recalculated { get; set; }
    public int[] DailyCartons { get; set; } = [];
}
