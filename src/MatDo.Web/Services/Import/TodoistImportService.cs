using System.Text.Json;
using MatDo.Data;
using MatDo.Localization;
using Microsoft.EntityFrameworkCore;

namespace MatDo.Services.Import;

/// <summary>What a task of an import needs a look for (the page has the words, <c>Import.Check.*</c>).</summary>
public enum TodoistCheckKind
{
    /// <summary>It repeats, but Todoist left out where the rule starts: the first date is a guess.</summary>
    Start,

    /// <summary>The words of its date could not be read: it has none.</summary>
    Date,

    /// <summary>The words of its deadline could not be read.</summary>
    Deadline,

    /// <summary>Its title or description was longer than MatDo keeps.</summary>
    Shortened,
}

public sealed record TodoistCheck(long TaskId, string Task, TodoistCheckKind Kind, string? Words, DateOnly? Date);

public sealed record TodoistImported(long Id, string Name, bool IsInbox, int Tasks);

/// <summary>What an import brought (kept as the JSON of its <see cref="ListImport"/>, so the page can show it after the redirect).</summary>
public sealed record TodoistResult
{
    public List<TodoistImported> Projects { get; init; } = [];

    public int Tasks { get; set; }

    public int Sections { get; set; }

    public int Labels { get; set; }

    public int Comments { get; set; }

    public int Repeating { get; set; }

    /// <summary>Files in comments that came as a link only.</summary>
    public int Files { get; set; }

    /// <summary>Tasks that were assigned to somebody in Todoist.</summary>
    public int Assigned { get; set; }

    /// <summary>Tasks beyond the limit of a project.</summary>
    public int TooMany { get; set; }

    public List<TodoistSkipped> Skipped { get; init; } = [];

    /// <summary>The tasks to look at, at most <see cref="TodoistImportService.MaxChecks"/>.</summary>
    public List<TodoistCheck> Checks { get; init; } = [];

    public int MoreChecks { get; set; }
}

/// <summary>
/// Brings projects of Todoist (<see cref="TodoistReader"/>) into MatDo as personal projects: sections, sub-tasks, labels, priorities, dates, repeats, deadlines,
/// durations and comments. The inbox goes into the person's inbox; a project whose name is taken gets a number ("Haus (2)"), nothing that exists is changed.
/// One transaction: a file comes over as a whole or not at all.
/// </summary>
public sealed class TodoistImportService(MatDoDb db, ProjectService projects, TaskService tasks, LiveService live)
{
    public const int MaxChecks = 100;

    /// <summary>The start of <see cref="ListImport.Source"/>; each import has its own (a file may be imported again).</summary>
    private const string SourcePrefix = "todoist:";

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    /// <summary>Imports what was read; the id is the one of <see cref="FindAsync"/>.</summary>
    public async Task<long> ImportAsync(long personId, TodoistFile file, CancellationToken ct = default)
    {
        var result = new TodoistResult { Skipped = [.. file.Skipped] };
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var inbox = await projects.InboxAsync(personId);
        var taken = (await db.Projects.Where(p => p.OwnerId == personId && p.TeamId == null && !p.IsInbox).Select(p => p.Name).ToListAsync(ct)).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var labels = (await db.Labels.Where(l => l.OwnerId == personId).ToListAsync(ct))
            .GroupBy(l => l.Name, StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);
        var known = labels.Count;
        var order = await projects.NextSortOrderAsync(personId);
        var labelOrder = labels.Values.Select(l => l.SortOrder).DefaultIfEmpty(0).Max();

        var made = new List<(Project Project, List<(TodoistTask? From, TaskItem Task, IReadOnlyList<TodoistComment> Comments)> Tasks)>();
        foreach (var source in file.Projects)
        {
            var project = source.IsInbox ? inbox : new Project { OwnerId = personId, Name = FreeName(source.Name, taken), View = source.View, SortOrder = order++, CreateUserId = personId };
            if (!source.IsInbox)
            {
                db.Projects.Add(project);
            }

            var sections = await SectionsAsync(source, project, personId, result, ct);
            var first = source.IsInbox ? await tasks.NextSortOrderAsync(inbox.Id) : 1;
            var rows = new List<(TodoistTask?, TaskItem, IReadOnlyList<TodoistComment>)>();
            var byTask = new Dictionary<TodoistTask, TaskItem>();
            foreach (var t in source.Tasks)
            {
                var task = new TaskItem
                {
                    Project = project,
                    Section = t.Section is null ? null : sections[t.Section],
                    Parent = t.Parent is null ? null : byTask[t.Parent],
                    Content = Cut(t.Content, 500),
                    Description = t.Description is null ? null : Cut(t.Description, 10000),
                    Priority = t.Priority,
                    DueDate = t.Date?.Due,
                    DueTime = t.Date?.Time,
                    Recurrence = t.Date?.Rule,
                    RecurrenceText = t.Date?.RuleText is { } words ? Cut(words, 120) : null,
                    DurationMinutes = t.DurationMinutes,
                    DeadlineDate = t.Deadline,
                    SortOrder = first++,
                    CreateUserId = personId,
                };
                foreach (var name in t.Labels.Select(l => Cut(l, 60)).Distinct(StringComparer.OrdinalIgnoreCase))
                {
                    if (!labels.TryGetValue(name, out var label))
                    {
                        labels[name] = label = new Label { OwnerId = personId, Name = name, SortOrder = ++labelOrder, CreateUserId = personId };
                        db.Labels.Add(label);
                    }

                    task.Labels.Add(new TaskLabel { Label = label, CreateUserId = personId });
                }

                db.Tasks.Add(task);
                byTask[t] = task;
                rows.Add((t, task, t.Comments));
                result.Repeating += task.Recurrence is null ? 0 : 1;
                result.Assigned += t.IsAssigned ? 1 : 0;
            }

            // MatDo has no comments of a project: they come as a task, so nothing written is lost
            if (source.Comments.Count > 0)
            {
                var notes = new TaskItem { Project = project, Content = Text.T("Import.ProjectComments"), SortOrder = first, CreateUserId = personId };
                db.Tasks.Add(notes);
                rows.Add((null, notes, source.Comments));
            }

            result.Files += source.Files;
            result.TooMany += source.TooMany;
            made.Add((project, rows));
        }

        await db.SaveChangesAsync(ct);

        // the comments by the person (nobody of Todoist is a person here); when several people wrote in the file, each comment names its author
        var authors = made.SelectMany(p => p.Tasks).SelectMany(t => t.Comments).Select(c => c.Author).OfType<string>().Distinct(StringComparer.Ordinal).Take(2).Count();
        var now = DateTime.UtcNow;
        foreach (var (_, task, comments) in made.SelectMany(p => p.Tasks))
        {
            foreach (var part in comments.SelectMany(c => Parts(authors > 1 && c.Author is { } a ? $"{a}: {c.Text}" : c.Text)))
            {
                // the order of the file, also where a list sorts by the moment
                now = now.AddMilliseconds(1);
                db.Comments.Add(new TaskComment { TaskId = task.Id, AuthorId = personId, Text = part, CreateDate = now, CreateUserId = personId });
            }

            result.Comments += comments.Count;
        }

        foreach (var (project, rows) in made)
        {
            result.Projects.Add(new TodoistImported(project.Id, project.Name, project.IsInbox, rows.Count));
            result.Tasks += rows.Count;
            foreach (var check in rows.Where(r => r.From is not null).SelectMany(r => Checks(r.From!, r.Task)))
            {
                if (result.Checks.Count < MaxChecks)
                {
                    result.Checks.Add(check);
                }
                else
                {
                    result.MoreChecks++;
                }
            }
        }

        result.Labels = labels.Count - known;
        var import = new ListImport { PersonId = personId, Source = SourcePrefix + Guid.NewGuid().ToString("N"), Counts = JsonSerializer.Serialize(result, Json), CreateUserId = personId };
        db.Imports.Add(import);
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);

        // told again after the commit: what the saves told came before anybody else could see the rows
        await live.AppsChangedAsync([.. made.Select(m => m.Project.Id)], [], [personId], null);
        await live.TasksChangedAsync(inbox.Id, new LiveEvent("tasks"));
        return import.Id;
    }

    /// <summary>What an import of the person brought; null when there is none with this id.</summary>
    public async Task<TodoistResult?> FindAsync(long personId, long id, CancellationToken ct = default)
        => await db.Imports.Where(i => i.Id == id && i.PersonId == personId && i.Source.StartsWith(SourcePrefix)).Select(i => i.Counts).FirstOrDefaultAsync(ct) is { } json
            ? JsonSerializer.Deserialize<TodoistResult>(json, Json)
            : null;

    /// <summary>The sections of a project by name; those the inbox has already are taken.</summary>
    private async Task<Dictionary<string, Section>> SectionsAsync(TodoistProject source, Project project, long personId, TodoistResult result, CancellationToken ct)
    {
        var sections = new Dictionary<string, Section>(StringComparer.OrdinalIgnoreCase);
        if (source.IsInbox)
        {
            foreach (var s in await db.Sections.Where(s => s.ProjectId == project.Id).OrderBy(s => s.Id).ToListAsync(ct))
            {
                sections.TryAdd(s.Name, s);
            }

            // a second inbox of the same file: its sections are not saved yet
            foreach (var s in db.Sections.Local.Where(s => s.Project == project))
            {
                sections.TryAdd(s.Name, s);
            }
        }

        var order = sections.Values.Select(s => s.SortOrder).DefaultIfEmpty(0).Max();
        foreach (var name in source.Sections)
        {
            var cut = Cut(name, 120);
            if (!sections.TryGetValue(cut, out var section))
            {
                section = new Section { Project = project, Name = cut, SortOrder = ++order, CreateUserId = personId };
                db.Sections.Add(section);
                sections[cut] = section;
                result.Sections++;
            }

            sections[name] = section;
        }

        return sections;
    }

    private static IEnumerable<TodoistCheck> Checks(TodoistTask from, TaskItem task)
    {
        TodoistCheck Check(TodoistCheckKind kind, string? words = null, DateOnly? date = null) => new(task.Id, Cut(task.Content, 120), kind, words is null ? null : Cut(words, 120), date);

        if (from.UnreadDate is { } words)
        {
            yield return Check(TodoistCheckKind.Date, words);
        }

        if (from.Date is { StartGuessed: true } date)
        {
            yield return Check(TodoistCheckKind.Start, date.RuleText, date.Due);
        }

        if (from.UnreadDeadline is { } deadline)
        {
            yield return Check(TodoistCheckKind.Deadline, deadline);
        }

        if (from.Content.Length > task.Content.Length || from.Description?.Length > task.Description?.Length)
        {
            yield return Check(TodoistCheckKind.Shortened);
        }
    }

    /// <summary>A name no other personal project has: "Haus", "Haus (2)", "Haus (3)" …</summary>
    private static string FreeName(string name, HashSet<string> taken)
    {
        var free = Cut(name, 120);
        for (var n = 2; !taken.Add(free); n++)
        {
            free = $"{Cut(name, 110)} ({n})";
        }

        return free;
    }

    /// <summary>Todoist allows longer comments than MatDo: a long one becomes several.</summary>
    private static IEnumerable<string> Parts(string text)
    {
        while (text.Length > TaskComment.MaxLength)
        {
            var part = Cut(text, TaskComment.MaxLength);
            yield return part;
            text = text[part.Length..];
        }

        yield return text;
    }

    // never between the two halves of an emoji: half of one is no text for PostgreSQL
    private static string Cut(string text, int max) => text.Length <= max ? text : text[..(char.IsHighSurrogate(text[max - 1]) ? max - 1 : max)];
}
