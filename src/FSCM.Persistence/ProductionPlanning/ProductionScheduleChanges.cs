using System.Security.Cryptography;
using System.Text.Json;
using FSCM.Application.Features.ProductionPlanning;
using FSCM.Domain.Entities;
using Microsoft.EntityFrameworkCore;

namespace FSCM.Persistence.ProductionPlanning;

public sealed record ScheduleCursor(string? Publication, Dictionary<DateOnly, string> Months);
public sealed record ScheduleDelta(string Publication, Dictionary<DateOnly, string> Months,
    Dictionary<DateOnly, FactoryScheduleItem[]> Changed, DateOnly[] Removed,
    Dictionary<DateOnly, DateOnly[]>? PartialMonths = null);

public sealed partial class ProductionPlanService
{
    public async Task<ScheduleDelta?> ScheduleChangesAsync(ScheduleCursor cursor, CancellationToken ct)
    {
        // Every published revision and its lines are immutable. Capture the IDs in a single
        // statement, then use those exact versions even if an approval races this request.
        var ids = await Plans.AsNoTracking().Where(x => x.Status == ProductionPlan.Published)
            .OrderBy(x => x.Id).Select(x => x.Id).ToArrayAsync(ct);
        var publication = Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(ids)));
        if (cursor.Publication == publication) return null;

        var snapshot = await ScheduleFeedAsync(DateOnly.MinValue, DateOnly.MaxValue, ct, ids);
        var byMonth = snapshot.Lines.ToLookup(x => new DateOnly(x.Date.Year, x.Date.Month, 1));
        var versions = new Dictionary<DateOnly, string>();
        var changed = new Dictionary<DateOnly, FactoryScheduleItem[]>();
        foreach (var month in snapshot.Months)
        {
            // Hash the effective output, not the revision ID. Republish one changed month
            // of an annual plan without transferring the other eleven months.
            var rows = byMonth[month].ToArray();
            var digest = Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(rows, JsonSerializerOptions.Web)));
            versions.Add(month, digest);
            if (cursor.Months.GetValueOrDefault(month) != digest) changed.Add(month, rows);
        }
        return new(publication, versions, changed, cursor.Months.Keys.Except(snapshot.Months).ToArray(),
            snapshot.PartialMonths);
    }
}
