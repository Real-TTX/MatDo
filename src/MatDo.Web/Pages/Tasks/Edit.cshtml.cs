using MatDo.Localization;
using System.Globalization;
using MatDo.Controls;
using MatDo.Data;
using MatDo.Services;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace MatDo.Pages.Tasks;

public sealed record CommentView(long Id, string Author, bool Mine, string Text, DateTime Date);

/// <summary>An attachment as the page shows it: name, size, who added it and when, whether the person may remove it, a picture or not.</summary>
public sealed record AttachmentView(long Id, string Name, long Size, string Author, bool Mine, DateTime Date, bool IsPicture);

/// <summary>
/// The page of a task: what it is (name, description), where it stands (project, section), when (date, time, repeating, deadline), how important (priority), labels and the
/// person it is given to; under it the sub-tasks (with their own editor) and the comments. Delete is on this page, apart from the other buttons.
/// Saving merges per field (<see cref="FieldMerge"/>): a field the person did not change keeps what a device wrote while the page was open.
/// </summary>
public sealed class EditModel(MatDoDb db, ProjectService projects, TaskService tasks, QuickAddService quick, QuickAddEditor editors, AttachmentService files) : AppPageModel
{
    [BindProperty(SupportsGet = true)] public long Id { get; set; }

    [BindProperty] public string Name { get; set; } = string.Empty;

    [BindProperty] public string Description { get; set; } = string.Empty;

    [BindProperty] public long ProjectId { get; set; }

    [BindProperty] public string SectionId { get; set; } = string.Empty;

    [BindProperty] public string DueDate { get; set; } = string.Empty;

    [BindProperty] public string DueTime { get; set; } = string.Empty;

    /// <summary>How long it takes, in minutes (empty: not said).</summary>
    [BindProperty] public string Duration { get; set; } = string.Empty;

    [BindProperty] public string DueText { get; set; } = string.Empty;

    [BindProperty] public string Recurrence { get; set; } = string.Empty;

    [BindProperty] public string Deadline { get; set; } = string.Empty;

    [BindProperty] public int Priority { get; set; } = 4;

    [BindProperty] public string LabelIds { get; set; } = string.Empty;

    [BindProperty] public string AssigneeId { get; set; } = string.Empty;

    [BindProperty] public string RotationIds { get; set; } = string.Empty;

    [BindProperty] public string CommentText { get; set; } = string.Empty;

    /// <summary>The values the page showed (JSON, <see cref="FieldMerge"/>).</summary>
    [BindProperty] public string Shown { get; set; } = string.Empty;

    /// <summary>The task's change date when the page was drawn (the base of the merge).</summary>
    [BindProperty] public string ShownStamp { get; set; } = string.Empty;

    [BindProperty(SupportsGet = true)] public string ReturnUrl { get; set; } = string.Empty;

    public TaskItem Item { get; private set; } = null!;

    /// <summary>The time of just this occurrence, when a repeating task was moved in the timeline of its day.</summary>
    public TimeOnly? PlannedOnce => Item.Time != Item.DueTime ? Item.Time : null;

    /// <summary>The task this one is a sub-task of (null: a task of its own).</summary>
    public TaskItem? Parent { get; private set; }

    /// <summary>Every task above this one, the top one first (the breadcrumbs: project › parents › task).</summary>
    public List<TaskItem> Parents { get; private set; } = [];

    public List<Choice> ProjectChoices { get; private set; } = [];

    public List<Choice> SectionChoices { get; private set; } = [];

    public List<Choice> LabelChoices { get; private set; } = [];

    public List<Choice> AssigneeChoices { get; private set; } = [];

    public List<Choice> RotationChoices { get; private set; } = [];

    public List<Choice> PriorityChoices { get; } = Ui.Priorities.Select(p => new Choice(p.Value.ToString(CultureInfo.InvariantCulture), p.Label)).ToList();

    public TaskListModel SubTasks { get; private set; } = null!;

    public QuickAddModel SubEditor { get; private set; } = null!;

    public List<CommentView> Comments { get; private set; } = [];

    public List<AttachmentView> Attachments { get; private set; } = [];

    /// <summary>Who checked the task off and when, newest first.</summary>
    public List<CompletionView> History { get; private set; } = [];

    public string BackUrl => !string.IsNullOrEmpty(ReturnUrl) && Url.IsLocalUrl(ReturnUrl) ? ReturnUrl : Parent is not null ? Url.Page("/Tasks/Edit", new { id = Parent.Id })! : Url.Page("/Projects/View", new { id = Item.ProjectId })!;

    public async Task<IActionResult> OnGetAsync()
    {
        if (!await LoadAsync())
        {
            return NotFound();
        }

        Name = Item.Content;
        Description = Item.Description ?? string.Empty;
        ProjectId = Item.ProjectId;
        SectionId = Item.SectionId?.ToString(CultureInfo.InvariantCulture) ?? string.Empty;
        DueDate = Item.DueDate is { } d ? Dates.Iso(d) : string.Empty;
        DueTime = Item.DueTime is { } t ? Dates.Time(t) : string.Empty;
        Duration = Item.DurationMinutes?.ToString(CultureInfo.InvariantCulture) ?? string.Empty;
        Recurrence = Item.Recurrence ?? string.Empty;
        Deadline = Item.DeadlineDate is { } dl ? Dates.Iso(dl) : string.Empty;
        Priority = Item.Priority;
        LabelIds = string.Join(", ", Item.Labels.Where(l => l.Label?.OwnerId == UserId).Select(l => l.LabelId));
        AssigneeId = Item.AssigneeId?.ToString(CultureInfo.InvariantCulture) ?? string.Empty;
        RotationIds = string.Join(", ", Item.Rotations.OrderBy(r => r.SortOrder).ThenBy(r => r.Id).Select(r => r.UserId));
        Shown = FieldMerge.Write(Fields());
        ShownStamp = FieldMerge.Stamp(Item.UpdateDate);
        await ChoicesAsync();
        return Page();
    }

    public async Task<IActionResult> OnPostAsync()
    {
        if (!await LoadAsync())
        {
            return NotFound();
        }

        // a device changed the task while the page was open: what the person left as it was takes the device's value
        var merged = await MergeAsync();
        var content = Name.Trim();
        if (content.Length == 0)
        {
            ModelState.AddModelError(nameof(Name), Text.T("Common.NameRequired"));
        }

        var project = await projects.FindAsync(UserId, ProjectId);
        if (project is null)
        {
            ModelState.AddModelError(nameof(ProjectId), Text.T("Projects.NotFound"));
        }

        DateOnly? due = Dates.ParseIso(DueDate);
        TimeOnly? time = Dates.ParseTime(DueTime);
        int? length = MatDo.Domain.Records.TaskRules.Duration(int.TryParse(Duration, out var minutes) ? minutes : null);
        string? rule = string.IsNullOrWhiteSpace(Recurrence) ? null : Recurrence;
        string? ruleText = rule == Item.Recurrence ? Item.RecurrenceText : null;
        if (!string.IsNullOrWhiteSpace(DueText))
        {
            // the date in words, read like the quick add: "jeden Montag 9 Uhr", "übermorgen", "am 24.12. um 15 Uhr"
            var user = await db.People.AsNoTracking().FirstAsync(u => u.Id == UserId);
            var ctx = await quick.ContextAsync(user, new HashSet<TokenKind> { TokenKind.Project, TokenKind.Label, TokenKind.Priority, TokenKind.Section, TokenKind.Description, TokenKind.Deadline });
            var parse = QuickAddParser.Parse(DueText, ctx);
            length = parse.DurationMinutes ?? length;
            if (parse.DueDate is null && parse.DurationMinutes is not null)
            {
                // only a length: the date stays
            }
            else if (parse.DueDate is null)
            {
                ModelState.AddModelError(nameof(DueText), Text.T("Tasks.DueText.NotUnderstood"));
            }
            else
            {
                due = parse.DueDate;
                time = parse.DueTime;
                rule = parse.Recurrence;
                ruleText = parse.RecurrenceText;
            }
        }

        rule = MatDo.Domain.Parsing.Recurrence.Parse(rule)?.ToString();

        if (rule is not null && due is null)
        {
            due = Today;
        }

        // a repeat chosen in the panel starts on its first day on or after the date ("every Mon and Thu" from a Saturday: Monday)
        if (rule is not null && rule != Item.Recurrence && string.IsNullOrWhiteSpace(DueText))
        {
            due = MatDo.Domain.Parsing.Recurrence.FirstOnOrAfter(rule, due!.Value);
        }

        if (!ModelState.IsValid)
        {
            await ChoicesAsync();
            return Page();
        }

        Item.Content = content.Length > 500 ? content[..500] : content;
        Item.Description = string.IsNullOrWhiteSpace(Description) ? null : Description.Trim();
        if (Item.ProjectId != project!.Id)
        {
            // another project (as the menu's drag): the task leaves its section and its parent, its sub-tasks go along to any depth
            Item.ParentId = null;
            await tasks.MoveToProjectAsync(Item, project, keepSection: false);
        }

        long? section = long.TryParse(SectionId, out var s) && await db.Sections.AnyAsync(x => x.Id == s && x.ProjectId == Item.ProjectId) ? s : null;
        if (section != Item.SectionId && (section is not null || string.IsNullOrEmpty(SectionId)))
        {
            // another section (as a card moved on the board): a sub-task stands on its own there; its sub-tasks go along
            Item.SectionId = section;
            Item.ParentId = null;
            (await tasks.DescendantsAsync(Item.Id)).ForEach(c => c.SectionId = section);
        }

        if ((due, time, rule) != (Item.DueDate, Item.DueTime, Item.Recurrence))
        {
            Item.PlannedAt = null; // another date, time or repeat ends the plan of just this occurrence
        }

        Item.DueDate = due;
        Item.DueTime = due is null ? null : time;
        Item.DurationMinutes = length;
        Item.Recurrence = due is null ? null : rule;
        Item.RecurrenceText = Item.Recurrence is null ? null : ruleText;
        Item.DeadlineDate = Dates.ParseIso(Deadline);
        Item.Priority = Priority is >= 1 and <= 4 ? Priority : 4;
        Item.AssigneeId = long.TryParse(AssigneeId, out var a) && project.TeamId is not null && await db.TeamMembers.AnyAsync(m => m.TeamId == project.TeamId && m.UserId == a) ? a : null;
        await SaveRotationAsync(project);
        await db.SaveChangesAsync();

        var ids = LabelIds.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(x => long.TryParse(x, out var v) ? v : 0).Where(v => v > 0).ToList();
        // labels of other members on a shared task stay; the person only sets their own
        var own = await db.TaskLabels.Where(l => l.TaskId == Item.Id && l.Label!.OwnerId == UserId).ToListAsync();
        db.TaskLabels.RemoveRange(own.Where(l => !ids.Contains(l.LabelId)));
        foreach (var id in ids.Where(i => own.All(o => o.LabelId != i)))
        {
            if (await db.Labels.AnyAsync(l => l.Id == id && l.OwnerId == UserId))
            {
                db.TaskLabels.Add(new TaskLabel { TaskId = Item.Id, LabelId = id });
            }
        }

        await db.SaveChangesAsync();
        Flash(Text.T(merged ? "Common.SavedMerged" : "Common.Saved"));
        // a sub-task that left its parent goes back to its new place, not to the parent it left
        return LocalRedirect(Parent is not null && Item.ParentId is null && string.IsNullOrEmpty(ReturnUrl) ? Url.Page("/Projects/View", new { id = Item.ProjectId })! : BackUrl);
    }

    public async Task<IActionResult> OnPostCompleteAsync()
    {
        if (!await LoadAsync())
        {
            return NotFound();
        }

        var (completed, next) = await tasks.CompleteAsync(UserId, Id, Today);
        Flash(completed ? Text.T("Tasks.CompletedNamed", Item.Content) : next is { } n ? Text.T("Tasks.NextDue", Dates.Relative(n, Today)) : Text.T("Common.Saved"));
        return LocalRedirect(completed ? BackUrl : Url.Page("/Tasks/Edit", new { id = Id })!);
    }

    /// <summary>Opens a completed task again (through <see cref="TaskService.ReopenAsync"/>: its check-off leaves the history; a task completed without one opens too).</summary>
    public async Task<IActionResult> OnPostReopenAsync()
    {
        if (!await LoadAsync())
        {
            return NotFound();
        }

        if (Item.IsCompleted && await tasks.ReopenAsync(UserId, Id))
        {
            Flash(Text.T("Tasks.Reopened"));
        }

        return RedirectToPage("/Tasks/Edit", new { id = Id });
    }

    /// <summary>Takes the newest check-off back (a repeating task goes back to that date and that person).</summary>
    public async Task<IActionResult> OnPostUndoAsync()
    {
        if (!await LoadAsync())
        {
            return NotFound();
        }

        if (await tasks.ReopenAsync(UserId, Id))
        {
            Flash(Text.T("Tasks.History.Undone"));
        }
        else
        {
            FlashError(Text.T("Tasks.History.CannotUndo"));
        }

        return RedirectToPage("/Tasks/Edit", null, new { id = Id }, "history");
    }

    public async Task<IActionResult> OnPostDeleteAsync()
    {
        if (!await LoadAsync())
        {
            return NotFound();
        }

        var back = Parent is not null ? Url.Page("/Tasks/Edit", new { id = Parent.Id })! : Url.Page("/Projects/View", new { id = Item.ProjectId })!;
        await tasks.DeleteAsync(UserId, Id);
        Flash(Text.T("Common.DeletedNamed", Item.Content));
        return LocalRedirect(!string.IsNullOrEmpty(ReturnUrl) && Url.IsLocalUrl(ReturnUrl) && !ReturnUrl.Contains($"id={Id}", StringComparison.Ordinal) ? ReturnUrl : back);
    }

    public async Task<IActionResult> OnPostCommentAsync()
    {
        if (!await LoadAsync())
        {
            return NotFound();
        }

        var text = CommentText.Trim();
        if (text.Length > 0)
        {
            await tasks.AddCommentAsync(UserId, Id, text);
            Flash(Text.T("Comments.Saved"));
        }

        return RedirectToPage("/Tasks/Edit", null, new { id = Id }, "comments");
    }

    public async Task<IActionResult> OnPostDeleteCommentAsync(long commentId)
    {
        if (!await LoadAsync())
        {
            return NotFound();
        }

        var comment = await db.Comments.FirstOrDefaultAsync(c => c.Id == commentId && c.TaskId == Id && c.AuthorId == UserId);
        if (comment is not null)
        {
            db.Comments.Remove(comment);
            await db.SaveChangesAsync();
            Flash(Text.T("Comments.Deleted"));
        }

        return RedirectToPage("/Tasks/Edit", null, new { id = Id }, "comments");
    }

    /// <summary>Files chosen without the script (attachments.js sends them one by one through the API): the ones that fit are attached, the page names the others.</summary>
    public async Task<IActionResult> OnPostAttachAsync(List<IFormFile>? upload)
    {
        if (!await LoadAsync())
        {
            return NotFound();
        }

        var problems = new List<string>();
        foreach (var file in upload ?? [])
        {
            await using var stream = file.OpenReadStream();
            var result = await files.AddAsync(UserId, Id, new AttachmentUpload(file.FileName, stream));
            if (result.Problem is { } problem)
            {
                problems.Add(Text.T("Attachments.Failed", file.FileName, AttachmentService.Message(problem, problem == Domain.Records.AttachmentProblem.Quota ? await files.UsedAsync(UserId) : 0)));
            }
        }

        if (problems.Count > 0)
        {
            FlashError(string.Join(" ", problems));
        }

        return RedirectToPage("/Tasks/Edit", null, new { id = Id }, "attachments");
    }

    /// <summary>The bytes of an attachment of the task (a download, never shown as a page).</summary>
    public async Task<IActionResult> OnGetFileAsync(long attachmentId)
    {
        if (await files.OpenAsync(UserId, attachmentId) is not { Content: { } content } attachment || attachment.TaskId != Id)
        {
            return NotFound();
        }

        Response.Headers["X-Content-Type-Options"] = "nosniff";
        Response.Headers.ContentSecurityPolicy = "default-src 'none'; sandbox";
        return File(content.Bytes, AttachmentService.ServedType(attachment), attachment.Name);
    }

    public async Task<IActionResult> OnPostDeleteAttachmentAsync(long attachmentId)
    {
        if (!await LoadAsync())
        {
            return NotFound();
        }

        var attachment = (await files.ListAsync(UserId, Id)).FirstOrDefault(a => a.Id == attachmentId);
        if (attachment is not null)
        {
            switch (await files.RemoveAsync(UserId, attachmentId))
            {
                case AttachmentRemoval.Removed:
                    Flash(Text.T("Attachments.Removed", attachment.Name));
                    break;
                case AttachmentRemoval.NotYours:
                    FlashError(Text.T("Attachments.NotYours"));
                    break;
            }
        }

        return RedirectToPage("/Tasks/Edit", null, new { id = Id }, "attachments");
    }

    /// <summary>The fields of the task as the page shows them (the person's own labels, the rotation in its order; date, time and repeat are one field).</summary>
    private Dictionary<string, string> Fields() => new()
    {
        [nameof(Name)] = Item.Content,
        [nameof(Description)] = Item.Description ?? string.Empty,
        [nameof(ProjectId)] = Item.ProjectId.ToString(CultureInfo.InvariantCulture),
        [nameof(SectionId)] = Item.SectionId?.ToString(CultureInfo.InvariantCulture) ?? string.Empty,
        ["Due"] = When(Item.DueDate is { } d ? Dates.Iso(d) : string.Empty, Item.DueTime is { } t ? Dates.Time(t) : string.Empty, Item.Recurrence ?? string.Empty),
        [nameof(Duration)] = Item.DurationMinutes?.ToString(CultureInfo.InvariantCulture) ?? string.Empty,
        [nameof(Deadline)] = Item.DeadlineDate is { } dl ? Dates.Iso(dl) : string.Empty,
        [nameof(Priority)] = Item.Priority.ToString(CultureInfo.InvariantCulture),
        [nameof(LabelIds)] = FieldMerge.Ids(string.Join(',', Item.Labels.Where(l => l.Label?.OwnerId == UserId).Select(l => l.LabelId)), sorted: true),
        [nameof(AssigneeId)] = Item.AssigneeId?.ToString(CultureInfo.InvariantCulture) ?? string.Empty,
        [nameof(RotationIds)] = FieldMerge.Ids(string.Join(',', Item.Rotations.OrderBy(r => r.SortOrder).ThenBy(r => r.Id).Select(r => r.UserId)), sorted: false),
    };

    private static string When(string date, string time, string rule) => $"{date}|{time}|{rule}";

    /// <summary>
    /// The merge per field (<see cref="FieldMerge"/>): every field the person left as the page showed it while the task has another value now takes that value
    /// (the date, time and repeat together). True when something of a device was kept.
    /// </summary>
    private async Task<bool> MergeAsync()
    {
        var own = (await db.Labels.Where(l => l.OwnerId == UserId).Select(l => l.Id).ToListAsync()).ToHashSet();
        var mine = new Dictionary<string, string>
        {
            [nameof(Name)] = Name,
            [nameof(Description)] = Description,
            [nameof(ProjectId)] = ProjectId.ToString(CultureInfo.InvariantCulture),
            [nameof(SectionId)] = SectionId,
            // the date in words is always a change of the person
            ["Due"] = string.IsNullOrWhiteSpace(DueText) ? When(DueDate, DueTime, Recurrence) : "\u0001" + DueText,
            [nameof(Duration)] = Duration,
            [nameof(Deadline)] = Deadline,
            [nameof(Priority)] = Priority.ToString(CultureInfo.InvariantCulture),
            [nameof(LabelIds)] = FieldMerge.Ids(string.Join(',', FieldMerge.Ids(LabelIds, sorted: true).Split(',').Where(x => long.TryParse(x, out var v) && own.Contains(v))), sorted: true),
            [nameof(AssigneeId)] = AssigneeId,
            [nameof(RotationIds)] = FieldMerge.Ids(RotationIds, sorted: false),
        };
        var current = Fields();
        var theirs = FieldMerge.Theirs(Shown, ShownStamp, Item.UpdateDate, mine, current);
        foreach (var key in theirs)
        {
            var value = current[key];
            switch (key)
            {
                case nameof(Name): Name = value; break;
                case nameof(Description): Description = value; break;
                case nameof(ProjectId): ProjectId = long.Parse(value, CultureInfo.InvariantCulture); break;
                case nameof(SectionId): SectionId = value; break;
                case nameof(Duration): Duration = value; break;
                case nameof(Deadline): Deadline = value; break;
                case nameof(Priority): Priority = int.Parse(value, CultureInfo.InvariantCulture); break;
                case nameof(LabelIds): LabelIds = value; break;
                case nameof(AssigneeId): AssigneeId = value; break;
                case nameof(RotationIds): RotationIds = value; break;
                case "Due":
                    var parts = value.Split('|', 3);
                    (DueDate, DueTime, Recurrence) = (parts[0], parts[1], parts[2]);
                    break;
            }
        }

        return theirs.Count > 0;
    }

    /// <summary>Writes the rotation pool (the "Putzplan") of the task from the picker: only members of the project's team, in the order given. A rotation needs a current holder, so the assignee becomes its first person when it is not one of them.</summary>
    private async Task SaveRotationAsync(Project project)
    {
        var ids = RotationIds.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(x => long.TryParse(x, out var v) ? v : 0).Where(v => v > 0).Distinct().ToList();
        if (project.TeamId is { } team && ids.Count > 0)
        {
            var members = await db.TeamMembers.Where(m => m.TeamId == team).Select(m => m.UserId).ToListAsync();
            ids = ids.Where(members.Contains).ToList();
        }
        else
        {
            ids = [];
        }

        var existing = await db.TaskRotations.Where(r => r.TaskId == Item.Id).ToListAsync();
        db.TaskRotations.RemoveRange(existing.Where(r => !ids.Contains(r.UserId)));
        for (var i = 0; i < ids.Count; i++)
        {
            var row = existing.FirstOrDefault(r => r.UserId == ids[i]);
            if (row is null)
            {
                db.TaskRotations.Add(new TaskRotation { TaskId = Item.Id, UserId = ids[i], SortOrder = i });
            }
            else
            {
                row.SortOrder = i;
            }
        }

        if (ids.Count > 0 && (Item.AssigneeId is not { } cur || !ids.Contains(cur)))
        {
            Item.AssigneeId = ids[0];
        }
    }

    private async Task<bool> LoadAsync()
    {
        var task = await tasks.FindAsync(UserId, Id);
        if (task is null)
        {
            return false;
        }

        Item = task;
        Parents = [];
        var seen = new HashSet<long> { task.Id }; // a loop in the data never runs forever
        for (var up = task.ParentId; up is { } p && seen.Add(p);)
        {
            var parent = await tasks.Visible(UserId).AsNoTracking().FirstOrDefaultAsync(t => t.Id == p);
            if (parent is null)
            {
                break;
            }

            Parents.Insert(0, parent);
            up = parent.ParentId;
        }

        Parent = Parents.Count > 0 ? Parents[^1] : null;
        ViewData["ActiveProject"] = task.ProjectId;
        return true;
    }

    private async Task ChoicesAsync()
    {
        var all = await projects.ListAsync(UserId);
        ProjectChoices = all.Select(p => new Choice(p.Id.ToString(CultureInfo.InvariantCulture), p.IsInbox ? Text.T("Project.Inbox") : p.TeamName is null ? p.Name : $"{p.Name} ({p.TeamName})", null, p.IsInbox ? null : p.Color)).ToList();
        SectionChoices = [new Choice(string.Empty, Text.T("Tasks.NoSection"))];
        SectionChoices.AddRange(await db.Sections.Where(s => s.ProjectId == Item.ProjectId).OrderBy(s => s.SortOrder).Select(s => new Choice(s.Id.ToString(), s.Name, null, null)).ToListAsync());

        LabelChoices = (await tasks.LabelChipsAsync(UserId)).Select(l => new Choice(l.Id.ToString(CultureInfo.InvariantCulture), l.Name, null, l.Color)).ToList();
        var project = Item.Project ?? await db.Projects.FirstAsync(p => p.Id == Item.ProjectId);
        var assignees = (await projects.AssigneesAsync(project)).Select(m => new Choice(m.Id.ToString(CultureInfo.InvariantCulture), m.Name)).ToList();
        RotationChoices = assignees;
        AssigneeChoices = [.. assignees];
        if (AssigneeChoices.Count > 0)
        {
            AssigneeChoices.Insert(0, new Choice(string.Empty, Text.T("Tasks.Nobody")));
        }

        var children = tasks.Visible(UserId).Where(t => t.ParentId == Id);
        var rows = await tasks.RowsAsync(children, new TaskQuery(), Today);
        SubTasks = new TaskListModel
        {
            Id = "subtasks",
            Rows = rows.OrderBy(r => r.IsCompleted).ThenBy(r => r.SortOrder).ToList(),
            Today = Today,
            ReturnUrl = Url.Page("/Tasks/Edit", new { id = Id })!,
            ShowProject = false,
            Reorder = true,
        };
        QuickAddDefaults(new QuickAddContext(ProjectId: Item.ProjectId, SectionId: Item.SectionId));
        SubEditor = await editors.CreateAsync("qa-sub", Url.Page("/Tasks/Edit", new { id = Id })!, projectId: Item.ProjectId, parentId: Id, open: Request.Query["qa"] == "qa-sub", addLabel: Text.T("Tasks.AddSubTask"));

        History = await tasks.HistoryAsync(Item);
        Comments = (await db.Comments.Where(c => c.TaskId == Id).OrderBy(c => c.CreateDate)
                .Select(c => new { c.Id, c.AuthorId, Author = c.Author!.DisplayName, c.Text, c.CreateDate }).AsNoTracking().ToListAsync())
            .Select(c => new CommentView(c.Id, c.Author, c.AuthorId == UserId, c.Text, c.CreateDate)).ToList();
        Attachments = (await files.ListAsync(UserId, Id))
            .Select(a => new AttachmentView(a.Id, a.Name, a.Size, a.Author?.DisplayName ?? string.Empty, a.AuthorId == UserId, a.CreateDate, a.ContentType.StartsWith("image/", StringComparison.Ordinal))).ToList();
    }
}
