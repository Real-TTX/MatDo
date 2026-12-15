using MatDo.Data;
using Microsoft.EntityFrameworkCore;

namespace MatDo.Services;

/// <summary>What MatDo's housekeeping removed.</summary>
public sealed record DoCleanUp(int Tasks, int Comments, int LegacyIds = 0);

/// <summary>MatDo's housekeeping, run by the host (the standalone MatDo every hour with its own, MatCloud's hourly maintenance): what was deleted more than 30 days ago goes for good,
/// and the old keys of moved lists after 90 days.</summary>
public sealed class DoHousekeeping(MatDoDb db, Import.ListImportService imports)
{
    public async Task<DoCleanUp> CleanUpAsync(DateTime now, CancellationToken ct = default)
    {
        var limit = now.AddDays(-30);
        var comments = await db.Comments.IgnoreQueryFilters().Where(c => c.UpdateState == SoftEntity.Deleted && c.UpdateDate < limit).ExecuteDeleteAsync(ct);
        await db.Attachments.IgnoreQueryFilters().Where(a => a.UpdateState == SoftEntity.Deleted && a.UpdateDate < limit).ExecuteDeleteAsync(ct);
        var tasks = await db.Tasks.IgnoreQueryFilters().Where(t => t.UpdateState == SoftEntity.Deleted && t.UpdateDate < limit).ExecuteDeleteAsync(ct);
        var legacy = await imports.ForgetAsync(now, ct);
        return new DoCleanUp(tasks, comments, legacy);
    }
}
