using MatDo.Controls;
using MatDo.Localization;
using System.Globalization;
using MatDo.Data;
using MatDo.Services;
using Microsoft.AspNetCore.Mvc;

namespace MatDo.Pages.Tasks;

/// <summary>A column of the board of all tasks: a project, its cards and the editor of a new task in it.</summary>
public sealed record ProjectColumn(long Id, string Name, string? Color, bool IsInbox, TaskListModel List, QuickAddModel? Editor);

/// <summary>
/// Filter and search: every open task the person sees, with the whole toolbar (project, label, priority, due, assigned) – as a list with pages, as a board
/// (a column per project) or as a calendar. The view is this browser's (a project keeps its own, <c>Project.View</c>).
/// </summary>
public sealed class IndexModel(ProjectService projects, TaskService tasks, QuickAddEditor editors) : AppPageModel
{
    /// <summary>The view this browser saw last (<see cref="ProjectViews"/>).</summary>
    public const string ViewCookie = "md-tasks";

    private const int PageSize = 50;

    public string View { get; private set; } = ProjectViews.List;

    public List<ProjectColumn> Board { get; } = [];

    public CalendarModel? Calendar { get; private set; }

    public ToolbarModel Toolbar { get; private set; } = null!;

    public TaskListModel List { get; private set; } = null!;

    public PagerModel Pager { get; private set; } = null!;

    public async Task OnGetAsync()
    {
        var q = TaskTools.Read(Request, "due");
        var query = tasks.Visible(UserId).Where(t => !t.IsCompleted);
        var project = long.TryParse(Request.Query["project"], out var p) ? p : (long?)null;
        if (project is not null)
        {
            query = query.Where(t => t.ProjectId == project);
        }

        var who = ListQuery.Text(Request, "who");
        if (who == "me")
        {
            query = query.Where(t => t.AssigneeId == UserId);
        }
        else if (who == "others")
        {
            query = query.Where(t => t.AssigneeId != null && t.AssigneeId != UserId);
        }

        var total = tasks.Visible(UserId).Count(t => !t.IsCompleted);
        var rows = await tasks.RowsAsync(query, q, Today);
        var all = await projects.ListAsync(UserId);
        Toolbar = TaskTools.Toolbar("filter", Url.Page("/Tasks/Index")!, q, await tasks.LabelChipsAsync(UserId), total, rows.Count, defaultSort: "due", extra:
        [
            new FilterField("project", Text.T("Tasks.Project"), all.Select(x => new FilterOption(x.Id.ToString(CultureInfo.InvariantCulture), x.IsInbox ? Text.T("Project.Inbox") : x.Name)).ToList(), project?.ToString(CultureInfo.InvariantCulture)),
            new FilterField("who", Text.T("Filter.Assigned"), [new("me", Text.T("Filter.ToMe")), new("others", Text.T("Filter.ToOthers"))], who),
        ]);

        View = ProjectViews.Of(Request.Cookies[ViewCookie]);
        var filtered = TaskTools.Active(q, "due") || project is not null || who is not null;
        if (View == ProjectViews.Board)
        {
            await BuildBoardAsync(rows, all, filtered);
        }
        else if (View == ProjectViews.Calendar)
        {
            Calendar = await CalendarModel.BuildAsync(HttpContext, Url.Page("/Tasks/Index")!, filtered ? rows : TaskService.Tree(rows), Today, filtered, Here,
                on => editors.CreateAsync(CalendarModel.DayEditorId, Here, due: on, open: true, addLabel: Text.T("Calendar.AddOn", Dates.Long(on))), showProject: true);
        }

        var page = ListQuery.Page(Request);
        List = new TaskListModel { Id = "filter-list", Rows = ListQuery.Slice(rows, page, PageSize).ToList(), Today = Today, ReturnUrl = Here };
        Pager = new PagerModel { Page = page, PageSize = PageSize, Total = rows.Count, Url = Toolbar.UrlWithPage };
    }

    /// <summary>The view, chosen at the top of the page and remembered by this browser.</summary>
    public IActionResult OnPostView(string? view, string? returnUrl)
    {
        Response.Cookies.Append(ViewCookie, ProjectViews.Of(view), new CookieOptions { MaxAge = TimeSpan.FromDays(365), HttpOnly = true, SameSite = SameSiteMode.Lax, IsEssential = true, Secure = Request.IsHttps });
        return Back(returnUrl, Url.Page("/Tasks/Index")!);
    }

    /// <summary>The board: a column per project that has a task here (the inbox always), in the order of the menu. A card is a task of its own (its sub-tasks are
    /// counted on it); with a tool in effect every row that matches is a card.</summary>
    private async Task BuildBoardAsync(List<TaskRow> rows, IReadOnlyList<ProjectInfo> all, bool filtered)
    {
        var cards = (filtered ? rows : TaskService.Tree(rows).Where(r => r.Depth == 0)).ToLookup(r => r.ProjectId);
        var columns = all.Where(p => cards.Contains(p.Id) || (p.IsInbox && !filtered)).Select(p => (p.Id, p.Name, (string?)p.Color, p.IsInbox)).ToList();
        // a project that is not in the menu (archived) keeps its tasks in sight
        columns.AddRange(cards.Where(g => all.All(p => p.Id != g.Key)).Select(g => (g.Key, g.First().ProjectName, (string?)g.First().ProjectColor, false)));
        var qa = Request.Query["qa"].ToString();
        foreach (var (id, name, color, isInbox) in columns)
        {
            var editorId = $"qa-p{id}";
            Board.Add(new ProjectColumn(id, isInbox ? Text.T("Project.Inbox") : name, color, isInbox,
                new TaskListModel { Id = $"list-p{id}", Rows = cards[id].ToList(), Today = Today, ReturnUrl = Here, ShowProject = false, Board = true, BoardProject = id },
                filtered ? null : await editors.CreateAsync(editorId, Here, projectId: id, open: qa == editorId, addLabel: Text.T("Board.AddCard"))));
        }
    }
}
