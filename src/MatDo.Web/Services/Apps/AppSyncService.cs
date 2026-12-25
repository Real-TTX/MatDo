using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using MatDo.Data;
using MatDo.Localization;
using Microsoft.EntityFrameworkCore;

namespace MatDo.Services.Apps;

/// <summary>
/// What the API for apps reads, in ThixDo's format: the person (<see cref="MeAsync"/>), the change feed (<see cref="ChangesAsync"/>), the older completed tasks and
/// single records after a change. Everything starts with what the person sees (<see cref="ProjectService.Visible"/>, <see cref="TaskService.Visible"/>, their own
/// labels); of the labels on a task only the person's own are named (the labels of a team's members are personal).
/// </summary>
public sealed class AppSyncService(MatDoDb db, ProjectService projects, TaskService tasks)
{
    /// <summary>How far before the moment it read a cursor starts (a save that was running then is read again: a record may come twice).</summary>
    public static readonly TimeSpan Slack = TimeSpan.FromSeconds(5);

    /// <summary>A cursor older than this answers everything: the housekeeping removes what was deleted 30 days ago, so the deleted ones would be missed.</summary>
    public static readonly TimeSpan CursorLife = TimeSpan.FromDays(25);

    /// <summary>The completed tasks the full answer carries (older ones: <see cref="CompletedAsync"/>).</summary>
    public static readonly TimeSpan CompletedWindow = TimeSpan.FromDays(30);

    public const int MaxCompletions = 100;

    public static readonly IReadOnlyList<string> Features = ["quick", "parse", "teams", "comments", "events", "teamAdmin", "rotation", "reorder", "attachments", "duration"];

    public async Task<ApiMe> MeAsync(long userId, CancellationToken ct = default)
    {
        var user = await db.People.AsNoTracking().FirstAsync(u => u.Id == userId, ct);
        var settings = await SettingsAsync(userId, ct);
        return new ApiMe(ApiId.Of(user.Id), user.DisplayName, user.Email, user.TimeZone, Languages.IsSupported(user.Language) ? user.Language : Languages.Current,
            Dates.Iso(Dates.Today(user.TimeZone)), settings.Keywords, Features,
            new ApiLimits(Domain.Records.AttachmentRules.MaxBytes, Domain.Records.AttachmentRules.MaxPerTask, Domain.Records.AttachmentRules.MaxBytesPerPerson));
    }

    /// <summary>
    /// The change feed. Without a usable <paramref name="cursor"/> (none, unreadable, too old, or the person sees other projects than then): everything – the projects
    /// and labels, the open tasks and those completed in the last 30 days (<c>full</c>). Else what changed after it, and the soft-deleted records.
    /// <para>
    /// The cursor is the moment it read (a little before, <see cref="Slack"/>) and a hash of the ids of the projects the person saw then. It still fits when the
    /// projects seen now that are older than that moment, with those deleted since, are the same set: a project made or deleted comes as a change, but a project
    /// shared with the person (its tasks are older than the cursor) or taken away (no deletion says so) makes the answer full.
    /// </para>
    /// </summary>
    public async Task<ApiChanges> ChangesAsync(long userId, string? cursor, CancellationToken ct = default)
    {
        var now = DateTime.UtcNow;
        var visible = await projects.Visible(userId).AsNoTracking().Select(p => new { p.Id, p.CreateDate }).ToListAsync(ct);
        var next = $"{(now - Slack).Ticks.ToString(CultureInfo.InvariantCulture)}.{ProjectsHash(visible.Select(p => p.Id))}";
        var settings = await SettingsAsync(userId, ct);

        List<long>? goneProjects = null;
        if (Since(cursor, now) is { Since: var after, Hash: var seen })
        {
            var read = after + Slack;
            var gone = await db.Projects.IgnoreQueryFilters().AsNoTracking()
                .Where(p => p.UpdateState == SoftEntity.Deleted && p.UpdateDate > after && p.CreateDate <= read
                            && ((p.TeamId == null && p.OwnerId == userId) || (p.TeamId != null && db.TeamMembers.Any(m => m.TeamId == p.TeamId && m.UserId == userId))))
                .Select(p => new { p.Id, p.UpdateDate }).ToListAsync(ct);
            // the set then: the projects seen now that were there, and those deleted after it read (a project deleted in the slack before was not in it)
            var then = visible.Where(p => p.CreateDate <= read).Select(p => p.Id).Concat(gone.Where(p => p.UpdateDate > read).Select(p => p.Id));
            goneProjects = gone.Select(p => p.Id).ToList();
            if (ProjectsHash(then) != seen)
            {
                goneProjects = null;
            }
        }

        if (goneProjects is null)
        {
            var completedFrom = now - CompletedWindow;
            return new ApiChanges(true,
                await ProjectsAsync(userId, projects.Visible(userId), ct),
                await LabelsAsync(db.Labels.Where(l => l.OwnerId == userId), ct),
                await TasksAsync(userId, tasks.Visible(userId).Where(t => !t.IsCompleted || t.CompletedDate >= completedFrom), ct),
                settings, [], next);
        }

        var since = Since(cursor, now)!.Value.Since;
        var taskProjects = visible.Select(p => p.Id).Concat(goneProjects).ToList();
        var goneTasks = await db.Tasks.IgnoreQueryFilters().AsNoTracking()
            .Where(t => t.UpdateState == SoftEntity.Deleted && t.UpdateDate > since && taskProjects.Contains(t.ProjectId)).Select(t => t.Id).ToListAsync(ct);
        var goneLabels = await db.Labels.IgnoreQueryFilters().AsNoTracking()
            .Where(l => l.UpdateState == SoftEntity.Deleted && l.UpdateDate > since && l.OwnerId == userId).Select(l => l.Id).ToListAsync(ct);
        var deleted = new List<ApiDeleted>();
        deleted.AddRange(goneTasks.Select(id => new ApiDeleted("task", ApiId.Of(id))));
        deleted.AddRange(goneProjects.Select(id => new ApiDeleted("project", ApiId.Of(id))));
        deleted.AddRange(goneLabels.Select(id => new ApiDeleted("label", ApiId.Of(id))));

        return new ApiChanges(false,
            await ProjectsAsync(userId, projects.Visible(userId).Where(p => p.UpdateDate > since), ct),
            await LabelsAsync(db.Labels.Where(l => l.OwnerId == userId && l.UpdateDate > since), ct),
            await TasksAsync(userId, tasks.Visible(userId).Where(t => t.UpdateDate > since), ct),
            settings, deleted, next);
    }

    /// <summary>The moment and the hash of the projects of a cursor; null when it cannot be used (then the answer is full).</summary>
    public static (DateTime Since, string Hash)? Since(string? cursor, DateTime now)
    {
        var parts = (cursor ?? string.Empty).Split('.');
        if (parts.Length != 2 || parts[1].Length != 12 || !long.TryParse(parts[0], NumberStyles.None, CultureInfo.InvariantCulture, out var ticks)
            || ticks < DateTime.MinValue.Ticks || ticks > DateTime.MaxValue.Ticks)
        {
            return null;
        }

        var since = new DateTime(ticks, DateTimeKind.Utc);
        return since < now - CursorLife || since > now + TimeSpan.FromMinutes(1) ? null : (since, parts[1]);
    }

    public static string ProjectsHash(IEnumerable<long> ids)
        => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(string.Join(',', ids.Order().Select(i => i.ToString(CultureInfo.InvariantCulture))))))[..12];

    /// <summary>The completed tasks completed before <paramref name="before"/>, newest first (what is older than the full answer of the feed).</summary>
    public Task<List<ApiTask>> CompletedAsync(long userId, DateTime? before, int limit, CancellationToken ct = default)
    {
        var until = before ?? DateTime.UtcNow;
        var query = tasks.Visible(userId).Where(t => t.IsCompleted && t.CompletedDate < until).OrderByDescending(t => t.CompletedDate).ThenByDescending(t => t.Id)
            .Take(Math.Clamp(limit, 1, 500));
        return TasksAsync(userId, query, ct, keepOrder: true);
    }

    public async Task<ApiTask?> TaskAsync(long userId, long id, CancellationToken ct = default)
        => (await TasksAsync(userId, tasks.Visible(userId).Where(t => t.Id == id), ct)).FirstOrDefault();

    public async Task<ApiProject?> ProjectAsync(long userId, long id, CancellationToken ct = default)
        => (await ProjectsAsync(userId, projects.Visible(userId).Where(p => p.Id == id), ct)).FirstOrDefault();

    public async Task<ApiLabel?> LabelAsync(long userId, long id, CancellationToken ct = default)
        => (await LabelsAsync(db.Labels.Where(l => l.OwnerId == userId && l.Id == id), ct)).FirstOrDefault();

    /// <summary>The members of a team project (for the assignee); a personal project has none. Null when the person does not see the project.</summary>
    public async Task<List<ApiMember>?> MembersAsync(long userId, long projectId, CancellationToken ct = default)
    {
        var project = await projects.FindAsync(userId, projectId);
        return project is null ? null : (await projects.AssigneesAsync(project)).Select(m => new ApiMember(ApiId.Of(m.Id), m.Name)).ToList();
    }

    public async Task<ApiSettings> SettingsAsync(long userId, CancellationToken ct = default)
    {
        var words = await db.Keywords.AsNoTracking().Where(k => k.UserId == userId).OrderBy(k => k.Id).Select(k => new { k.Kind, k.Word, k.UpdateDate }).ToListAsync(ct);
        var changed = await db.Keywords.IgnoreQueryFilters().AsNoTracking().Where(k => k.UserId == userId).MaxAsync(k => (DateTime?)k.UpdateDate, ct);
        var keywords = Enum.GetValues<KeywordKind>().ToDictionary(
            k => JsonName(k.ToString()),
            k => (IReadOnlyList<string>)words.Where(w => w.Kind == k).Select(w => w.Word).ToList());
        return new ApiSettings("settings", changed?.Ticks ?? 0, ApiId.Moment(changed), keywords);
    }

    public async Task<List<ApiProject>> ProjectsAsync(long userId, IQueryable<Project> query, CancellationToken ct = default)
    {
        var rows = await query.AsNoTracking()
            .Select(p => new { Project = p, TeamName = p.Team != null ? p.Team.Name : null })
            .ToListAsync(ct);
        var ids = rows.Select(r => r.Project.Id).ToList();
        var sections = (await db.Sections.AsNoTracking().Where(s => ids.Contains(s.ProjectId)).ToListAsync(ct))
            .GroupBy(s => s.ProjectId).ToDictionary(g => g.Key, g => g.OrderBy(s => s.SortOrder).ThenBy(s => s.Id).Select(s => new ApiSection(ApiId.Of(s.Id), s.Name, s.SortOrder)).ToList());
        var names = await NamesAsync(rows.Select(r => r.Project.UpdateUserId), ct);
        return rows
            .OrderByDescending(r => r.Project.IsInbox).ThenBy(r => r.Project.SortOrder).ThenBy(r => r.Project.Id)
            .Select(r =>
            {
                var p = r.Project;
                return new ApiProject(ApiId.Of(p.Id), p.UpdateDate.Ticks, ApiId.Moment(p.UpdateDate), Name(names, p.UpdateUserId),
                    p.IsInbox ? Text.T("Project.Inbox") : p.Name, p.Color, ApiId.Of(p.ParentId), p.IsInbox, p.IsFavorite, p.IsArchived, p.SortOrder,
                    sections.GetValueOrDefault(p.Id) ?? [], ApiId.Of(p.TeamId), r.TeamName, p.View);
            })
            .ToList();
    }

    public async Task<List<ApiLabel>> LabelsAsync(IQueryable<Label> query, CancellationToken ct = default)
    {
        var rows = await query.AsNoTracking().OrderBy(l => l.SortOrder).ThenBy(l => l.Id).ToListAsync(ct);
        var names = await NamesAsync(rows.Select(r => r.UpdateUserId), ct);
        return rows.Select(l => new ApiLabel(ApiId.Of(l.Id), l.UpdateDate.Ticks, ApiId.Moment(l.UpdateDate), Name(names, l.UpdateUserId), l.Name, l.Color, l.IsFavorite, l.SortOrder))
            .ToList();
    }

    /// <summary>The tasks of a query with their labels (the person's own), comments, attachments and check-offs (newest first, at most <see cref="MaxCompletions"/>).</summary>
    public async Task<List<ApiTask>> TasksAsync(long userId, IQueryable<TaskItem> query, CancellationToken ct = default, bool keepOrder = false)
    {
        var rows = await query.AsNoTracking().ToListAsync(ct);
        var ids = rows.Select(t => t.Id).ToList();
        var labels = (await db.TaskLabels.AsNoTracking().Where(x => ids.Contains(x.TaskId) && x.Label!.OwnerId == userId && x.Label.UpdateState != SoftEntity.Deleted)
                .Select(x => new { x.TaskId, x.LabelId }).ToListAsync(ct))
            .GroupBy(x => x.TaskId).ToDictionary(g => g.Key, g => g.Select(x => ApiId.Of(x.LabelId)).Order(StringComparer.Ordinal).ToList());
        var comments = (await db.Comments.AsNoTracking().Where(c => ids.Contains(c.TaskId))
                .Select(c => new { c.Id, c.TaskId, c.AuthorId, Author = c.Author!.DisplayName, c.Text, c.CreateDate }).ToListAsync(ct))
            .GroupBy(c => c.TaskId).ToDictionary(g => g.Key, g => g.OrderBy(c => c.CreateDate).ThenBy(c => c.Id)
                .Select(c => new ApiComment(ApiId.Of(c.Id), c.Author, c.Text, ApiId.Moment(c.CreateDate), ApiId.Of(c.AuthorId))).ToList());
        var rotations = (await db.TaskRotations.AsNoTracking().Where(r => ids.Contains(r.TaskId)).Select(r => new { r.TaskId, r.UserId, r.SortOrder, r.Id }).ToListAsync(ct))
            .GroupBy(r => r.TaskId).ToDictionary(g => g.Key, g => g.OrderBy(r => r.SortOrder).ThenBy(r => r.Id).Select(r => ApiId.Of(r.UserId)).ToList());
        var completions = (await db.TaskCompletions.AsNoTracking().Where(c => ids.Contains(c.TaskId))
                .Select(c => new { c.Id, c.TaskId, c.CompletedAt, By = c.User != null ? c.User.DisplayName : null, c.DueDate, c.NextDue }).ToListAsync(ct))
            .GroupBy(c => c.TaskId).ToDictionary(g => g.Key, g => g.OrderByDescending(c => c.CompletedAt).ThenByDescending(c => c.Id).Take(MaxCompletions)
                .Select(c => new ApiCompletion(ApiId.Of(c.Id), ApiId.Moment(c.CompletedAt), c.By, Iso(c.DueDate), Iso(c.NextDue))).ToList());
        var attachments = (await db.Attachments.AsNoTracking().Where(a => ids.Contains(a.TaskId))
                .Select(a => new { a.Id, a.TaskId, a.Name, a.Size, a.ContentType, a.CreateDate, a.AuthorId, Author = a.Author!.DisplayName }).ToListAsync(ct))
            .GroupBy(a => a.TaskId).ToDictionary(g => g.Key, g => g.OrderBy(a => a.CreateDate).ThenBy(a => a.Id)
                .Select(a => new ApiAttachment(ApiId.Of(a.Id), a.Name, a.Size, a.ContentType, ApiId.Moment(a.CreateDate), a.Author, ApiId.Of(a.AuthorId))).ToList());
        var names = await NamesAsync(rows.Select(r => r.UpdateUserId).Concat(rows.Select(r => r.AssigneeId)), ct);

        IEnumerable<TaskItem> ordered = keepOrder ? rows : rows.OrderBy(t => t.ProjectId).ThenBy(t => t.SortOrder).ThenBy(t => t.Id);
        return ordered.Select(t => new ApiTask(
                ApiId.Of(t.Id), t.UpdateDate.Ticks, ApiId.Moment(t.UpdateDate), Name(names, t.UpdateUserId), ApiId.Moment(t.CreateDate),
                ApiId.Of(t.ProjectId), ApiId.Of(t.SectionId), ApiId.Of(t.ParentId),
                t.Content, t.Description, t.Priority,
                Iso(t.DueDate), t.DueTime is { } time ? Dates.Time(time) : null,
                t.DurationMinutes, t.PlannedAt?.ToString(MatDo.Domain.Records.ShortMomentConverter.Format, CultureInfo.InvariantCulture),
                t.Recurrence, t.Recurrence is null ? null : t.RecurrenceText ?? Recurrence.Describe(t.Recurrence),
                Iso(t.DeadlineDate),
                labels.GetValueOrDefault(t.Id) ?? [],
                t.IsCompleted, ApiId.Moment(t.CompletedDate), t.SortOrder,
                ApiId.Of(t.AssigneeId), t.AssigneeId is { } a ? names.GetValueOrDefault(a) : null,
                t.Source.ToString(),
                comments.GetValueOrDefault(t.Id) ?? [],
                completions.GetValueOrDefault(t.Id) ?? [],
                rotations.GetValueOrDefault(t.Id) ?? [],
                attachments.GetValueOrDefault(t.Id) ?? []))
            .ToList();
    }

    private async Task<Dictionary<long, string>> NamesAsync(IEnumerable<long?> ids, CancellationToken ct)
    {
        var wanted = ids.Where(i => i is not null).Select(i => i!.Value).Distinct().ToList();
        return wanted.Count == 0
            ? []
            : await db.People.IgnoreQueryFilters().AsNoTracking().Where(u => wanted.Contains(u.Id)).ToDictionaryAsync(u => u.Id, u => u.DisplayName, ct);
    }

    private static string? Name(Dictionary<long, string> names, long? id) => id is { } v ? names.GetValueOrDefault(v) : null;

    private static string? Iso(DateOnly? date) => date is { } d ? Dates.Iso(d) : null;

    private static string JsonName(string name) => char.ToLowerInvariant(name[0]) + name[1..];
}
