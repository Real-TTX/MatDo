using System.Text.Json;
using MatDo.Data;
using MatDo.Hosting;
using Microsoft.EntityFrameworkCore;
using R = MatDo.Domain.Records;

namespace MatDo.Services.Import;

/// <summary>A list in the records of the format (ThixDo docs/FORMAT.md, MatDo.Domain.Records) to move into MatDo, and how many items could not even be read.</summary>
public sealed record ListToImport(
    IReadOnlyList<R.TaskProject> Projects,
    IReadOnlyList<R.TaskLabel> Labels,
    IReadOnlyList<R.TaskItem> Tasks,
    R.ListSettings? Settings,
    int Unreadable = 0);

/// <summary>What an import moved, and what it could not keep (logged per person).</summary>
public sealed record ImportCounts
{
    public int Projects { get; set; }

    public int Sections { get; set; }

    public int Labels { get; set; }

    public int Tasks { get; set; }

    public int Comments { get; set; }

    public int Completions { get; set; }

    public int Keywords { get; set; }

    /// <summary>Items that could not be read (counted by the host that read them).</summary>
    public int Unreadable { get; set; }

    /// <summary>Records with fields MatDo has no column for (a newer client's): the fields stay only in the old store.</summary>
    public int UnknownFields { get; set; }

    /// <summary>Records of a newer format version (their known fields are moved).</summary>
    public int NewerFormat { get; set; }

    public int TruncatedComments { get; set; }

    /// <summary>Rules of repeating tasks MatDo does not read (the task is moved without its rule).</summary>
    public int InvalidRules { get; set; }

    /// <summary>Labels of the same name (case ignored) moved into one.</summary>
    public int MergedLabels { get; set; }

    /// <summary>Completed tasks without a check-off: one is made from the moment of completion, so the list of check-offs shows them.</summary>
    public int MadeCompletions { get; set; }
}

/// <summary>
/// Moves a list of another store into MatDo, once per person and source (MatDesign docs/PRODUCT-MODULES.md section 5): the inbox becomes the person's inbox,
/// the other projects with their sections, the labels, the tasks with sub-tasks, labels, comments and check-offs, the keywords. Tombstones are not given to it.
/// Every record keeps its old key in <see cref="LegacyId"/>. One transaction: all or nothing, and the <see cref="ListImport"/> row makes it run once.
/// The host reads the list from its store and holds the store still while this runs; MatDo knows nothing about that store.
/// </summary>
public sealed class ListImportService(MatDoDb db, PeopleService people)
{
    /// <summary>How long the old keys are kept.</summary>
    public static readonly TimeSpan LegacyKeep = TimeSpan.FromDays(90);

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    /// <summary>Was the list of this source moved for the person already?</summary>
    public Task<bool> DoneAsync(long personId, string source, CancellationToken ct = default)
        => db.Imports.AnyAsync(i => i.PersonId == personId && i.Source == source, ct);

    /// <summary>Moves the list (see the class); null when it was moved before.</summary>
    public async Task<ImportCounts?> ImportAsync(DoPerson person, string source, ListToImport list, CancellationToken ct = default)
    {
        await people.EnsureAsync(person, ct: ct);
        if (await DoneAsync(person.Id, source, ct))
        {
            return null;
        }

        var me = person.Id;
        var counts = new ImportCounts { Unreadable = list.Unreadable };
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var legacy = new List<LegacyId>();
        void Remember(LegacyKind kind, string key, long id) => legacy.Add(new LegacyId { PersonId = me, Source = source, Kind = kind, OldKey = Cut(key, 100), NewId = id, CreateUserId = me });
        void Look(R.ITaskRecord record)
        {
            if (record.Extra is { Count: > 0 })
            {
                counts.UnknownFields++;
            }

            if (record.FormatVersion > 1)
            {
                counts.NewerFormat++;
            }
        }

        // ---- projects: the inbox (the stored one called "inbox" first, else the lowest id) is the person's; a second inbox's tasks go into it too
        var inbox = await db.Projects.FirstAsync(p => p.OwnerId == me && p.IsInbox, ct);
        var inboxes = list.Projects.Where(p => p.IsInbox).OrderBy(p => p.Id == "inbox" ? 0 : 1).ThenBy(p => p.Id, StringComparer.Ordinal).ToList();
        var projects = new Dictionary<string, Project>(StringComparer.Ordinal);
        var sectionsByKey = new Dictionary<string, (string Project, Section Section)>(StringComparer.Ordinal);
        foreach (var record in list.Projects)
        {
            Look(record);
            Project project;
            if (record.IsInbox)
            {
                project = inbox;
                if (record == inboxes.FirstOrDefault())
                {
                    project.View = R.ProjectViews.IsKnown(record.View) ? record.View : project.View;
                }
            }
            else
            {
                project = new Project
                {
                    OwnerId = me,
                    Name = Cut(record.Name, 120),
                    Color = Ui.IsColour(record.Color) ? record.Color : "#808080",
                    IsFavorite = record.IsFavorite,
                    IsArchived = record.IsArchived,
                    SortOrder = record.SortOrder,
                    View = string.IsNullOrEmpty(record.View) ? ProjectViews.List : Cut(record.View, 16),
                    CreateDate = record.UpdatedAt.UtcDateTime,
                    CreateUserId = me,
                };
                db.Projects.Add(project);
                counts.Projects++;
            }

            projects[record.Id] = project;
            foreach (var s in record.Sections)
            {
                var section = new Section { Project = project, Name = Cut(s.Name, 120), SortOrder = s.SortOrder, CreateUserId = me };
                db.Sections.Add(section);
                sectionsByKey[s.Id] = (record.Id, section);
                counts.Sections++;
            }
        }

        await db.SaveChangesAsync(ct);
        foreach (var record in list.Projects.Where(p => !p.IsInbox && p.ParentId is { } parent && projects.ContainsKey(parent) && parent != p.Id))
        {
            projects[record.Id].ParentId = projects[record.ParentId!].Id;
        }

        foreach (var (key, project) in projects)
        {
            Remember(LegacyKind.Project, key, project.Id);
        }

        foreach (var (key, (_, section)) in sectionsByKey)
        {
            Remember(LegacyKind.Section, key, section.Id);
        }

        // ---- labels: one per name (case ignored), merged with what the person has
        var labels = new Dictionary<string, Label>(StringComparer.Ordinal);
        var byName = (await db.Labels.Where(l => l.OwnerId == me).ToListAsync(ct)).ToDictionary(l => l.Name, StringComparer.OrdinalIgnoreCase);
        foreach (var record in list.Labels)
        {
            Look(record);
            var name = Cut(record.Name.Trim().TrimStart('@'), 60);
            if (name.Length == 0)
            {
                continue;
            }

            if (byName.TryGetValue(name, out var existing))
            {
                labels[record.Id] = existing;
                counts.MergedLabels++;
                continue;
            }

            var label = new Label { OwnerId = me, Name = name, Color = Ui.IsColour(record.Color) ? record.Color : "#808080", IsFavorite = record.IsFavorite, SortOrder = record.SortOrder, CreateDate = record.UpdatedAt.UtcDateTime, CreateUserId = me };
            db.Labels.Add(label);
            byName[name] = label;
            labels[record.Id] = label;
            counts.Labels++;
        }

        await db.SaveChangesAsync(ct);
        foreach (var (key, label) in labels)
        {
            Remember(LegacyKind.Label, key, label.Id);
        }

        // ---- tasks: first the rows, then their parents (a parent that is gone, the task itself or one of its descendants is none)
        var tasks = new Dictionary<string, TaskItem>(StringComparer.Ordinal);
        foreach (var record in list.Tasks)
        {
            Look(record);
            var project = projects.TryGetValue(record.ProjectId, out var p) ? p : inbox;
            var section = record.SectionId is { } sk && sectionsByKey.TryGetValue(sk, out var s) && projects.TryGetValue(s.Project, out var sp) && sp == project ? s.Section : null;
            var rule = record.Recurrence;
            if (!string.IsNullOrEmpty(rule) && !Recurrence.IsValid(rule))
            {
                counts.InvalidRules++;
                rule = null;
            }

            var task = new TaskItem
            {
                Project = project,
                Section = section,
                Content = Cut(record.Content, 500),
                Description = record.Description is null ? null : Cut(record.Description, 10000),
                Priority = record.Priority is >= 1 and <= 4 ? record.Priority : 4,
                DueDate = record.DueDate,
                DueTime = record.DueDate is null ? null : record.DueTime,
                DurationMinutes = R.TaskRules.Duration(record.DurationMinutes),
                PlannedAt = rule is null ? null : record.PlannedAt,
                Recurrence = rule is null ? null : Cut(rule, 60),
                RecurrenceText = rule is null || record.RecurrenceText is null ? null : Cut(record.RecurrenceText, 120),
                DeadlineDate = record.DeadlineDate,
                IsCompleted = record.IsCompleted,
                CompletedDate = record.IsCompleted ? (record.CompletedAt ?? record.UpdatedAt).UtcDateTime : null,
                SortOrder = record.SortOrder,
                Source = record.Source switch
                {
                    R.TaskSources.Webhook => TaskSource.Webhook,
                    R.TaskSources.Offline => TaskSource.Offline,
                    R.TaskSources.Mobile => TaskSource.Mobile,
                    _ => TaskSource.App,
                },
                CreateDate = record.CreatedAt == default ? record.UpdatedAt.UtcDateTime : record.CreatedAt.UtcDateTime,
                CreateUserId = me,

                // the old key (a uuid) is the task's clientId: a device that replays the create of a task the old store had already gets this one back
                ClientId = Guid.TryParse(record.Id, out var clientId) ? clientId : null,
            };
            foreach (var key in record.Labels.Distinct(StringComparer.Ordinal))
            {
                if (labels.TryGetValue(key, out var label) && task.Labels.All(l => l.Label != label))
                {
                    task.Labels.Add(new Data.TaskLabel { Label = label, CreateUserId = me });
                }
            }

            db.Tasks.Add(task);
            tasks[record.Id] = task;
            counts.Tasks++;
        }

        await db.SaveChangesAsync(ct);
        var parents = list.Tasks.Where(t => t.ParentId is { } parent && tasks.ContainsKey(parent)).ToDictionary(t => t.Id, t => t.ParentId!, StringComparer.Ordinal);
        foreach (var (child, parent) in parents)
        {
            if (!Circles(child, parent, parents) && tasks[child].ProjectId == tasks[parent].ProjectId)
            {
                tasks[child].ParentId = tasks[parent].Id;
            }
        }

        // ---- comments and check-offs: by the person (the names the store kept are not people of MatDo)
        foreach (var record in list.Tasks)
        {
            var task = tasks[record.Id];
            foreach (var c in record.Comments)
            {
                var text = c.Text ?? string.Empty;
                if (text.Length > Data.TaskComment.MaxLength)
                {
                    text = text[..Data.TaskComment.MaxLength];
                    counts.TruncatedComments++;
                }

                db.Comments.Add(new Data.TaskComment { TaskId = task.Id, AuthorId = me, Text = text, CreateDate = c.CreatedAt.UtcDateTime, CreateUserId = me });
                counts.Comments++;
            }

            foreach (var c in record.Completions)
            {
                db.TaskCompletions.Add(new Data.TaskCompletion { TaskId = task.Id, UserId = me, CompletedAt = c.At.UtcDateTime, DueDate = c.DueDate, NextDue = c.NextDue, CreateUserId = me });
                counts.Completions++;
            }

            if (record.IsCompleted && record.Completions.Count == 0)
            {
                db.TaskCompletions.Add(new Data.TaskCompletion { TaskId = task.Id, UserId = me, CompletedAt = task.CompletedDate!.Value, DueDate = record.DueDate, CreateUserId = me });
                counts.MadeCompletions++;
            }
        }

        foreach (var (key, task) in tasks)
        {
            Remember(LegacyKind.Task, key, task.Id);
        }

        // ---- the keywords of the list replace the defaults the person started with
        if (list.Settings is { } settings)
        {
            await db.Keywords.Where(k => k.UserId == me).ExecuteDeleteAsync(ct);
            foreach (var kind in Enum.GetValues<KeywordKind>())
            {
                foreach (var word in settings.WordsOf(kind).Select(w => w.Trim()).Where(w => w.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase))
                {
                    db.Keywords.Add(new UserKeyword { UserId = me, Kind = kind, Word = Cut(word, 40), CreateUserId = me });
                    counts.Keywords++;
                }
            }
        }

        db.LegacyIds.AddRange(legacy);
        db.Imports.Add(new ListImport { PersonId = me, Source = Cut(source, 40), Counts = JsonSerializer.Serialize(counts, Json), CreateUserId = me });
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return counts;
    }

    /// <summary>The old keys of the person's records (kind, old key, new id), for a device that renames its local copy.</summary>
    public async Task<IReadOnlyList<(LegacyKind Kind, string OldKey, long NewId)>> LegacyIdsAsync(long personId, CancellationToken ct = default)
        => [.. (await db.LegacyIds.AsNoTracking().Where(l => l.PersonId == personId).OrderBy(l => l.Kind).ThenBy(l => l.Id)
            .Select(l => new { l.Kind, l.OldKey, l.NewId }).ToListAsync(ct)).Select(l => (l.Kind, l.OldKey, l.NewId))];

    /// <summary>The new id of an old key of the person (the host's old addresses); null when unknown or forgotten.</summary>
    public Task<long?> NewIdAsync(long personId, LegacyKind kind, string oldKey, CancellationToken ct = default)
        => db.LegacyIds.Where(l => l.PersonId == personId && l.Kind == kind && l.OldKey == oldKey).Select(l => (long?)l.NewId).FirstOrDefaultAsync(ct);

    /// <summary>Forgets the old keys after <see cref="LegacyKeep"/> (the housekeeping): how many.</summary>
    public Task<int> ForgetAsync(DateTime now, CancellationToken ct = default)
    {
        var before = now - LegacyKeep;
        return db.LegacyIds.Where(l => l.CreateDate < before).ExecuteDeleteAsync(ct);
    }

    private static bool Circles(string child, string parent, IReadOnlyDictionary<string, string> parents)
    {
        var seen = new HashSet<string>(StringComparer.Ordinal) { child };
        for (var at = parent; at is not null; at = parents.GetValueOrDefault(at))
        {
            if (!seen.Add(at))
            {
                return true;
            }
        }

        return false;
    }

    private static string Cut(string? text, int max) => (text ?? string.Empty).Length <= max ? text ?? string.Empty : text![..max];
}
