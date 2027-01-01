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

/// <summary>
/// A project in its view (<c>Project.View</c>, chosen at the top and kept with the project): the list (the tasks without a section, then each section
/// with its tasks and editor, a new section at the end), the board (a column per section, plus the tasks without a section; a new column is a new section) or
/// the calendar (a month or a week by the due dates, the repeating tasks rolled forward, the tasks without a date in a strip). The done tasks on request.
/// </summary>
public sealed class ViewModel(MatDoDb db, ProjectService projects, TaskService tasks, QuickAddEditor editors) : AppPageModel
{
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

    public async Task<IActionResult> OnGetAsync(long id, bool done = false)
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
            Calendar = await CalendarModel.BuildAsync(HttpContext, Url.Page("/Projects/View")!, rows, Today, Filtered, Here,
                on => editors.CreateAsync(CalendarModel.DayEditorId, Here, projectId: id, due: on, open: true, addLabel: Text.T("Calendar.AddOn", Dates.Long(on))));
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
        else if (await projects.SectionNameTakenAsync(id, name.Length > 120 ? name[..120] : name))
        {
            FlashError(Text.T("Sections.Taken", name));
        }
        else
        {
            var section = await projects.AddSectionAsync(id, name);
            Flash(Text.T("Common.CreatedNamed", section.Name));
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
