using MatDo.Controls;
using MatDo.Localization;
using System.Globalization;
using MatDo.Services;
using Microsoft.AspNetCore.Mvc;

namespace MatDo.Pages.Projects;

/// <summary>
/// The list of projects: the toolbar (search, filter by team and state, sort), the table (the inbox first, then the projects with their team, open tasks,
/// sections and view), the pager, the list actions.
/// </summary>
public sealed class IndexModel(ProjectService projects, TeamService teams) : AppPageModel
{
    private const int PageSize = 25;

    public ToolbarModel Toolbar { get; private set; } = null!;

    public PagerModel Pager { get; private set; } = null!;

    public List<ProjectInfo> Items { get; private set; } = [];

    /// <summary>The inbox as the first row (on the first page, while the tools do not leave it out).</summary>
    public ProjectInfo? Inbox { get; private set; }

    /// <summary>The number of sections of each project.</summary>
    public Dictionary<long, int> SectionCounts { get; private set; } = [];

    public async Task OnGetAsync()
    {
        var everything = await projects.ListAsync(UserId, includeArchived: true);
        var all = everything.Where(p => !p.IsInbox).ToList();
        var search = ListQuery.Text(Request, "q");
        var team = ListQuery.Text(Request, "team");
        var state = ListQuery.Text(Request, "state");
        var sort = ListQuery.Text(Request, "sort") ?? "name";
        var desc = ListQuery.Descending(Request);

        IEnumerable<ProjectInfo> list = all;
        if (search is not null)
        {
            list = list.Where(p => p.Name.Contains(search, StringComparison.CurrentCultureIgnoreCase));
        }

        if (team == "personal")
        {
            list = list.Where(p => p.TeamId is null);
        }
        else if (long.TryParse(team, out var teamId))
        {
            list = list.Where(p => p.TeamId == teamId);
        }

        list = state switch
        {
            "archived" => list.Where(p => p.IsArchived),
            "favorite" => list.Where(p => p.IsFavorite && !p.IsArchived),
            "all" => list,
            _ => list.Where(p => !p.IsArchived),
        };

        list = sort switch
        {
            "open" => list.OrderBy(p => p.Open).ThenBy(p => p.Name, StringComparer.CurrentCultureIgnoreCase),
            "team" => list.OrderBy(p => p.TeamName ?? string.Empty, StringComparer.CurrentCultureIgnoreCase).ThenBy(p => p.Name, StringComparer.CurrentCultureIgnoreCase),
            _ => list.OrderBy(p => p.Name, StringComparer.CurrentCultureIgnoreCase),
        };

        var filtered = list.ToList();
        if (desc)
        {
            filtered.Reverse();
        }

        var myTeams = await teams.ListAsync(UserId);
        Toolbar = new ToolbarModel
        {
            Id = "projects",
            Action = Url.Page("/Projects/Index")!,
            Label = Text.T("Projects.Title"),
            Search = search,
            SearchField = true,
            SearchPlaceholder = Text.T("Projects.Search"),
            Filters =
            [
                new FilterField("team", Text.T("Projects.Col.Team"), new[] { new FilterOption("personal", Text.T("Projects.Personal")) }.Concat(myTeams.Select(t => new FilterOption(t.Id.ToString(CultureInfo.InvariantCulture), t.Name))).ToList(), team),
                new FilterField("state", Text.T("Common.Status"), [new("favorite", Text.T("Menu.Favorites")), new("archived", Text.T("Projects.Archived")), new("all", Text.T("Projects.AllWithArchived"))], state),
            ],
            SortOptions = [new("name", Text.T("Common.Name")), new("team", Text.T("Projects.Col.Team")), new("open", Text.T("Labels.Col.Open"))],
            Sort = sort,
            Descending = desc,
            DefaultSort = "name",
            Total = all.Count(p => !p.IsArchived),
            Matching = filtered.Count,
            Noun = Text.T("Projects.Many"),
            NounOne = Text.T("Projects.One"),
        };

        var page = ListQuery.Page(Request);
        Items = ListQuery.Slice(filtered, page, PageSize).ToList();
        var inbox = everything.FirstOrDefault(p => p.IsInbox);
        if (inbox is not null && page == 1 && (team is null or "personal") && (state is null or "all")
            && (search is null || Text.T("Project.Inbox").Contains(search, StringComparison.CurrentCultureIgnoreCase)))
        {
            Inbox = inbox;
        }

        SectionCounts = await projects.SectionCountsAsync(UserId);
        Pager = new PagerModel { Page = page, PageSize = PageSize, Total = filtered.Count, Url = Toolbar.UrlWithPage };
    }
}
