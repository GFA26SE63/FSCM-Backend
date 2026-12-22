using System.Text.Json;
using FSCM.Application.Features.Complaints;
using FSCM.Domain.Entities;
using Microsoft.EntityFrameworkCore;

namespace FSCM.Persistence.Complaints;

public sealed partial class ComplaintStore
{
    private const string ReasonsKey = "complaints.reason_tree";

    public async Task<ComplaintReasonTree> ReadReasonsAsync(CancellationToken ct)
    {
        var current = await db.SystemConfigurationRecords.AsNoTracking()
            .SingleOrDefaultAsync(row => row.ConfigKey == ReasonsKey && row.IsActive, ct);
        if (current is null) return ComplaintReasonTree.Defaults();
        var reasons = JsonSerializer.Deserialize<ComplaintReason[]>(current.ConfigValue, JsonSerializerOptions.Web)
            ?? throw ComplaintOperationException.Conflict("Không đọc được cấu hình lý do hoàn hàng.");
        return new(current.Version, reasons);
    }

    public async Task<ComplaintReasonTree> SaveReasonsAsync(ComplaintReasonTree tree, Guid actor, DateTimeOffset now, CancellationToken ct)
    {
        // Use the same transaction lock as creation so a version cannot change mid-submission.
        var next = tree with { Version = tree.Version + 1 };
        await ExecuteInTransactionAsync(async token =>
        {
            var current = await db.SystemConfigurationRecords
                .SingleOrDefaultAsync(row => row.ConfigKey == ReasonsKey && row.IsActive, token);
            if (tree.Version != (current?.Version ?? 0)) throw ComplaintOperationException.ReasonsChanged();
            if (current is not null)
            {
                current.IsActive = false;
                current.UpdatedAt = now;
                await db.SaveChangesAsync(token);
            }
            db.SystemConfigurationRecords.Add(new SystemConfiguration
            {
                Id = Guid.NewGuid(), ConfigKey = ReasonsKey, Version = next.Version,
                ConfigValue = JsonSerializer.Serialize(tree.Reasons, JsonSerializerOptions.Web),
                Description = "Lý do hoàn hàng và hình thức xử lý mong muốn", ValueType = "array",
                IsActive = true, UpdatedByUserId = actor, EffectiveFrom = now, CreatedAt = now, UpdatedAt = now
            });
            await db.SaveChangesAsync(token);
        }, ct);
        return next;
    }
}
