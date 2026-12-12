using MatDo.Controls;
using System.Globalization;
using MatDo.Localization;
using MatDo.Data;
using MatDo.Services;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace MatDo.Pages.Projects;

/// <summary>A column of the board: a section (null: the tasks without one), its cards and the editor of a new task in it.</summary>
public sealed record BoardColumn(Section? Section, TaskListModel List, QuickAddModel? Editor);

/// <summary>The calendar of a project: the period shown, its days with their tasks, the tasks without a date, and the addresses of the pages around it.</summary>
public sealed class CalendarModel
{
    public required string Mode { get; init; }

    public required DateOnly Anchor { get; init; }

    public required string Title { get; init; }

    public required int Week { get; init; }

    public required IReadOnlyList<CalendarDay> Days { get; init; }

    public required IReadOnlyList<TaskRow> Undated { get; init; }

    /// <summary>The day whose tasks a phone lists under the month (the chosen one, else today in that month, else the first).</summary>
    public required DateOnly Selected { get; init; }

    public required Func<string?, DateOnly?, string> Url { get; init; }

    /// <summary>The address that adds a task on a day without the script: the day chosen and its editor open (<c>qa=qa-day</c>, again after each task).</summary>
    public required Func<DateOnly, string> AddUrl { get; init; }

    /// <summary>The editor of a new task on the chosen day (only while <c>qa=qa-day</c> asks for it: the page without the script, or after a task added there).</summary>
    public QuickAddModel? DayEditor { get; init; }
}

/// <summary>
/// A project in its view (<c>Project.View</c>, chosen at the top and kept with the project): the list (the tasks without a section, then each section
/// with its tasks and editor, a new section at the end), the board (a column per section, plus the tasks without a section; a new column is a new section) or
/// the calendar (a month or a week by the due dates, the repeating tasks rolled forward, the tasks without a date in a strip). The done tasks on request.
/// </summary>
public sealed class ViewModel(MatDoDb db, ProjectService projects, TaskService tasks, QuickAddEditor editors) : AppPageModel
{
    /// <summary>The month or week of the calendar this browser saw last (the period is the address's, the kind of period is remembered).</summary>
    public const string CalendarCookie = "md-cal";

    /// <summary>The editor of a day of the calendar (<see cref="CalendarModel.DayEditor"/>).</summary>
    public const string DayEditorId = "qa-day";

    public Project Project { get; private set; } = null!;

    public string View { get; private set; } = ProjectViews.List;

    public bool CanManage { get; private set; }

    public ToolbarModel Toolbar { get; private set; } = null!;

    public bool Filtered { get; private set; }

    public bool ShowDone { get; private set; }

    public TaskListModel Loose { get; private set; } = null!;

    public QuickAddModel? LooseEditor { get; private set; }

    public List<(Section Section, TaskListModel List, QuickAddModel Editor)> Sections { get; } = [];

    public List<BoardColumn> Board { get; } = [];

    public CalendarModel? Calendar { get; private set; }

    public TaskListModel? Done { get; private set; }

    [BindProperty] public string SectionName { get; set; } = string.Empty;

    public string Title => Project.IsInbox ? Text.T("Project.Inbox") : Project.Name;

    public async Task<IActionResult> OnGetAsync(long id, bool done = false, string? cal = null, string? date = null, string? day = null)
    {
        var project = await projects.FindAsync(UserId, id);
        if (project is null)
        {
            return NotFound();
        }

        Project = project;
        View = ProjectViews.Of(project.View);
        QuickAddDefaults(new QuickAddContext(ProjectId: project.Id));
        ShowDone = done;
        CanManage = await projects.CanManageAsync(UserId, project);
        var q = TaskTools.Read(Request);
        Filtered = TaskTools.Active(q);

        // the sub-tasks too: without a tool in effect they stand under their task (a tree, like Todoist), with one they are rows like the others
        var all = tasks.Visible(UserId).Where(t => t.ProjectId == id);
        var rows = await tasks.RowsAsync(all.Where(t => !t.IsCompleted), q, Today);
        if (!Filtered)
        {
            rows = TaskService.Tree(rows);
        }
        var keep = new Dictionary<string, string?> { ["id"] = id.ToString(CultureInfo.InvariantCulture) };
        // the completed tasks are a filter like the others (a chip, reset with them)
        FilterField[] showDone = [new("done", Text.T("Projects.View.Done"), [new("true", Text.T("Projects.View.ShowDone"))], done ? "true" : null)];
        Toolbar = TaskTools.Toolbar("project", Url.Page("/Projects/View")!, q, await tasks.LabelChipsAsync(UserId), await all.CountAsync(t => !t.IsCompleted && t.ParentId == null), Filtered ? rows.Count : rows.Count(r => r.Depth == 0), keep, extra: showDone);

        var sections = await db.Sections.Where(s => s.ProjectId == id).OrderBy(s => s.SortOrder).ThenBy(s => s.Id).AsNoTracking().ToListAsync();
        var qa = Request.Query["qa"].ToString();
        if (View == ProjectViews.Board)
        {
            await BuildBoardAsync(id, rows, sections, qa);
        }
        else if (View == ProjectViews.Calendar)
        {
            await BuildCalendarAsync(id, rows, cal, date, day, qa);
        }
        else
        {
            await BuildListAsync(id, rows, sections, qa);
        }

        if (done)
        {
            var finished = await tasks.RowsAsync(all.Where(t => t.IsCompleted), q with { Sort = "completed", Descending = true }, Today, 200);
            Done = new TaskListModel { Id = "list-done", Rows = finished, Today = Today, ReturnUrl = Here, ShowProject = false, Empty = Text.T("Projects.View.NothingDone") };
        }

        ViewData["ActiveProject"] = id;
        return Page();
    }

    private async Task BuildListAsync(long id, List<TaskRow> rows, List<Section> sections, string qa)
    {
        var reorder = !Filtered;
        Loose = new TaskListModel
        {
            Id = "list-loose",
            Rows = Filtered ? rows : InSection(rows, null, sections),
            Today = Today,
            ReturnUrl = Here,
            ShowProject = false,
            Reorder = reorder,
        };

        if (!Filtered)
        {
            LooseEditor = await editors.CreateAsync("qa-loose", Here, projectId: id, open: qa == "qa-loose");
            foreach (var s in sections)
            {
                var editorId = $"qa-s{s.Id}";
                Sections.Add((s,
                    new TaskListModel { Id = $"list-s{s.Id}", Rows = InSection(rows, s.Id, sections), Today = Today, ReturnUrl = Here, ShowProject = false, Reorder = reorder },
                    await editors.CreateAsync(editorId, Here, projectId: id, sectionId: s.Id, open: qa == editorId)));
            }
        }
    }

    /// <summary>The board: a column for the tasks without a section, then one per section. A card is a task of its own (its sub-tasks are counted on it);
    /// with a tool in effect every row that matches is a card. The order is the manual one unless the person sorts.</summary>
    private async Task BuildBoardAsync(long id, List<TaskRow> rows, List<Section> sections, string qa)
    {
        var cards = Filtered ? rows : rows.Where(r => r.Depth == 0).ToList();
        long? Own(TaskRow r) => r.SectionId is { } sid && sections.Any(s => s.Id == sid) ? sid : null;
        var columns = new List<Section?> { null };
        columns.AddRange(sections);
        foreach (var s in columns)
        {
            var key = s is null ? "loose" : $"s{s.Id}";
            var editorId = $"qa-{key}";
            Board.Add(new BoardColumn(s,
                new TaskListModel
                {
                    Id = $"list-{key}", Rows = cards.Where(r => Own(r) == s?.Id).ToList(), Today = Today, ReturnUrl = Here, ShowProject = false,
                    Board = true, Section = s?.Id,
                },
                Filtered ? null : await editors.CreateAsync(editorId, Here, projectId: id, sectionId: s?.Id, open: qa == editorId, addLabel: Text.T("Board.AddCard"))));
        }
    }

    private async Task BuildCalendarAsync(long id, List<TaskRow> rows, string? cal, string? date, string? day, string qa)
    {
        var mode = ProjectCalendar.ModeOf(cal ?? Request.Cookies[CalendarCookie]);
        if (cal is not null)
        {
            Response.Cookies.Append(CalendarCookie, mode, new CookieOptions { MaxAge = TimeSpan.FromDays(365), HttpOnly = false, SameSite = SameSiteMode.Lax, IsEssential = true, Secure = Request.IsHttps });
        }

        var anchor = Dates.ParseIso(date) ?? Today;
        var days = TaskCalendar.Days(mode, anchor, Today, rows);
        var chosen = Dates.ParseIso(day);
        var selected = chosen is { } c && days.Any(d => d.Date == c) ? c
            : days.Any(d => d.Date == Today && d.InPeriod) ? Today
            : days.First(d => d.InPeriod).Date;
        var (from, to) = ProjectCalendar.Range(mode, anchor);
        var page = Url.Page("/Projects/View")!;
        string PeriodUrl(string? m, DateOnly? at)
        {
            var query = Request.Query.Where(kv => kv.Key is not ("cal" or "date" or "day" or "qa"))
                .Select(kv => $"{Uri.EscapeDataString(kv.Key)}={Uri.EscapeDataString(kv.Value.ToString())}").ToList();
            query.Add($"cal={m ?? mode}");
            if (at is { } a)
            {
                query.Add($"date={Dates.Iso(a)}");
            }

            return page + "?" + string.Join('&', query);
        }

        Calendar = new CalendarModel
        {
            Mode = mode,
            Anchor = anchor,
            Title = mode == ProjectCalendar.Week
                ? (from.Month == to.Month ? Dates.MonthYear(from) : $"{Dates.Short(from)} – {Dates.Short(to)} {to.Year}")
                : Dates.MonthYear(anchor),
            Week = ProjectCalendar.WeekNumber(from),
            Days = days,
            Undated = rows.Where(r => r.DueDate is null && (Filtered || r.Depth == 0)).ToList(),
            Selected = selected,
            Url = PeriodUrl,
            AddUrl = d => $"{PeriodUrl(mode, anchor)}&day={Dates.Iso(d)}&qa={DayEditorId}#{DayEditorId}",
            DayEditor = qa == DayEditorId && chosen == selected && !Filtered
                ? await editors.CreateAsync(DayEditorId, Here, projectId: id, due: selected, open: true, addLabel: Text.T("Calendar.AddOn", Dates.Long(selected)))
                : null,
        };
    }

    /// <summary>The view of the project, chosen at the top of its page: everyone who sees the project may switch it (it is the project's, as in Todoist).</summary>
    public async Task<IActionResult> OnPostViewAsync(long id, string? view)
    {
        var project = await projects.FindAsync(UserId, id);
        if (project is null)
        {
            return NotFound();
        }

        if (ProjectViews.IsKnown(view) && project.View != view)
        {
            project.View = view!;
            await db.SaveChangesAsync();
        }

        return RedirectToPage("/Projects/View", new { id });
    }

    public async Task<IActionResult> OnPostAddSectionAsync(long id)
    {
        var project = await projects.FindAsync(UserId, id);
        if (project is null)
        {
            return NotFound();
        }

        var name = SectionName.Trim();
        if (name.Length == 0)
        {
            FlashError(Text.T("Common.NameRequired"));
        }
        else
        {
            var order = (await db.Sections.Where(s => s.ProjectId == id).MaxAsync(s => (int?)s.SortOrder) ?? 0) + 1;
            db.Sections.Add(new Section { ProjectId = id, Name = name.Length > 120 ? name[..120] : name, SortOrder = order });
            await db.SaveChangesAsync();
            Flash(Text.T("Common.CreatedNamed", name));
        }

        return RedirectToPage("/Projects/View", new { id });
    }

    /// <summary>The rows of the tree whose top task stands in a section (null: in none, or in one that is gone); a sub-task goes with its task.</summary>
    private static List<TaskRow> InSection(List<TaskRow> tree, long? section, List<Section> sections)
    {
        var result = new List<TaskRow>();
        var take = false;
        foreach (var r in tree)
        {
            if (r.Depth == 0)
            {
                var own = r.SectionId is { } sid && sections.Any(s => s.Id == sid) ? r.SectionId : null;
                take = own == section;
            }

            if (take)
            {
                result.Add(r);
            }
        }

        return result;
    }
}
