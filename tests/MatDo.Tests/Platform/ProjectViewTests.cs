using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using MatDo.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace MatDo.Tests.Platform;

/// <summary>
/// The view of a project (list, board, calendar) on a real database: the field <c>view</c> of the API for apps (every member may switch it, a newer client's
/// view survives), the switch and the board and calendar of the page, and a card moved into another column (<c>/api/app/tasks/{id}/move</c>).
/// </summary>
public sealed class ProjectViewTests(MatDoFactory site) : IClassFixture<MatDoFactory>
{
    private readonly AppKit kit = new(site);

    private static string P(string path) => AppKit.Prefix + path;

    private static async Task<JsonNode> OkAsync(HttpResponseMessage response, HttpStatusCode status = HttpStatusCode.OK)
    {
        var text = await response.Content.ReadAsStringAsync();
        Assert.True(response.StatusCode == status, $"{(int)response.StatusCode}: {text}");
        return JsonNode.Parse(text)!;
    }

    private async Task<(HttpClient Api, Browser Browser)> PersonAsync(string email, string name)
    {
        var (_, browser) = await kit.PersonAsync(email, name);
        return (kit.Client(await kit.TokenAsync(browser, "thixdo", name.ToUpperInvariant() + "-PC")), browser);
    }

    private static Task<HttpResponseMessage> PostAppAsync(Browser browser, string path, object body)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, path) { Content = new StringContent(JsonSerializer.Serialize(body), Encoding.UTF8, "application/json") };
        request.Headers.Add("X-MatDo-Request", "1");
        return browser.SendAsync(request);
    }

    [DbFact]
    public async Task The_view_is_a_field_of_the_project_that_every_member_may_switch()
    {
        var (anna, _) = await PersonAsync("v-anna1@example.com", "Anna");
        var (ben, _) = await PersonAsync("v-ben1@example.com", "Ben");
        var project = await OkAsync(await anna.PostJsonAsync(P("projects"), new { name = "Umzug" }), HttpStatusCode.Created);
        var pid = (string)project["id"]!;
        Assert.Equal("list", (string)project["view"]!);

        var board = await OkAsync(await anna.PatchJsonAsync(P($"projects/{pid}"), new { view = "board" }));
        Assert.Equal("board", (string)board["view"]!);
        Assert.Equal("Umzug", (string)board["name"]!);
        var feed = await OkAsync(await anna.GetAsync(P("changes")));
        Assert.Equal("board", (string)feed["projects"]!.AsArray().Single(p => (string)p!["id"]! == pid)!["view"]!);

        var bad = await anna.PatchJsonAsync(P($"projects/{pid}"), new { view = "Kanban!" });
        Assert.Equal(HttpStatusCode.UnprocessableEntity, bad.StatusCode);
        Assert.Equal("view", (string)(await AppKit.ReadAsync(bad))["field"]!);

        // a newer client's view is kept (and the page shows the list); null is the list
        Assert.Equal("timeline", (string)(await OkAsync(await anna.PatchJsonAsync(P($"projects/{pid}"), new { view = "timeline" })))["view"]!);
        Assert.Equal("list", (string)(await OkAsync(await anna.PatchJsonAsync(P($"projects/{pid}"), new { view = (string?)null })))["view"]!);
        var made = await OkAsync(await anna.PostJsonAsync(P("projects"), new { name = "Kalender gleich", view = "calendar" }), HttpStatusCode.Created);
        Assert.Equal("calendar", (string)made["view"]!);

        // a team project: a member who may not manage it switches the view, but nothing else
        var team = await OkAsync(await anna.PostJsonAsync(P("teams"), new { name = "Familie" }), HttpStatusCode.Created);
        await OkAsync(await anna.PostJsonAsync(P($"teams/{(string)team["id"]!}/members"), new { email = "v-ben1@example.com" }), HttpStatusCode.Created);
        var shared = await OkAsync(await anna.PostJsonAsync(P("projects"), new { name = "Haushalt", teamId = (string)team["id"]! }), HttpStatusCode.Created);
        var sid = (string)shared["id"]!;
        Assert.Equal("calendar", (string)(await OkAsync(await ben.PatchJsonAsync(P($"projects/{sid}"), new { view = "calendar" })))["view"]!);
        Assert.Equal(HttpStatusCode.Forbidden, (await ben.PatchJsonAsync(P($"projects/{sid}"), new { view = "board", name = "Meins" })).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await ben.PatchJsonAsync(P($"projects/{sid}"), new { isFavorite = true })).StatusCode);
        Assert.Equal("calendar", (string)(await OkAsync(await anna.GetAsync(P("changes"))))["projects"]!.AsArray().Single(p => (string)p!["id"]! == sid)!["view"]!);
    }

    [DbFact]
    public async Task The_page_switches_the_view_and_draws_the_board_and_the_calendar()
    {
        var (api, browser) = await PersonAsync("v-anna2@example.com", "Anna");
        var project = await OkAsync(await api.PostJsonAsync(P("projects"), new { name = "Garten", sections = new[] { "Frühling", "Sommer" } }), HttpStatusCode.Created);
        var pid = (string)project["id"]!;
        var spring = (string)project["sections"]![0]!["id"]!;
        var monday = new DateOnly(2027, 3, 1);                // a fixed week (Monday to Sunday), not the one of the day the test runs
        await OkAsync(await api.PostJsonAsync(P("tasks"), new { content = "Beet umgraben", projectId = pid, sectionId = spring, priority = 1 }), HttpStatusCode.Created);
        await OkAsync(await api.PostJsonAsync(P("tasks"), new { content = "Rasen mähen", projectId = pid, dueDate = monday.ToString("yyyy-MM-dd"), recurrence = "d:1" }), HttpStatusCode.Created);
        await OkAsync(await api.PostJsonAsync(P("tasks"), new { content = "Samen kaufen", projectId = pid }), HttpStatusCode.Created);

        var list = await browser.GetAsync($"/Projects/View?id={pid}");
        var html = await list.Content.ReadAsStringAsync();
        Assert.Contains("md-viewswitch", html);
        Assert.DoesNotContain("data-board", html);

        var switched = await browser.PostAsync($"/Projects/View?id={pid}&handler=View", new Dictionary<string, string>
        {
            ["__RequestVerificationToken"] = Browser.Antiforgery(html),
            ["view"] = "board",
        });
        Assert.Equal(HttpStatusCode.Redirect, switched.StatusCode);
        var boardHtml = await (await browser.GetAsync($"/Projects/View?id={pid}")).Content.ReadAsStringAsync();
        Assert.Contains("data-board", boardHtml);
        Assert.Equal(3, System.Text.RegularExpressions.Regex.Matches(boardHtml, "data-board-col").Count);
        Assert.Contains("data-drag-task=\"board\"", boardHtml);
        Assert.Contains(">P1<", boardHtml.Replace("</svg>", string.Empty));
        Assert.DoesNotContain("data-drag-task=\"\"", boardHtml);

        // an unknown view is refused by the page, the project stays as it was
        await browser.PostAsync($"/Projects/View?id={pid}&handler=View", new Dictionary<string, string> { ["__RequestVerificationToken"] = Browser.Antiforgery(boardHtml), ["view"] = "gantt" });
        Assert.Equal("board", (string)(await OkAsync(await api.GetAsync(P("changes"))))["projects"]!.AsArray().Single(p => (string)p!["id"]! == pid)!["view"]!);

        await api.PatchJsonAsync(P($"projects/{pid}"), new { view = "calendar" });
        var calHtml = await (await browser.GetAsync($"/Projects/View?id={pid}&cal=week&date=2027-03-03")).Content.ReadAsStringAsync();
        Assert.Contains("md-cal--week", calHtml);
        Assert.Equal(7, System.Text.RegularExpressions.Regex.Matches(calHtml, "data-cal-day=").Count);
        Assert.Contains("is-occurrence", calHtml);            // the daily task on the other days of the week
        Assert.Contains("Samen kaufen", calHtml);             // without a date: the strip
        var month = await (await browser.GetAsync($"/Projects/View?id={pid}&cal=month&date=2027-02-10")).Content.ReadAsStringAsync();
        Assert.Contains("md-cal--month", month);
        Assert.Equal(28, System.Text.RegularExpressions.Regex.Matches(month, "data-cal-list=").Count); // February 2027: a list per day of the month for the phone
    }

    [DbFact]
    public async Task All_tasks_are_a_list_a_board_with_a_column_per_project_or_a_calendar()
    {
        var (api, browser) = await PersonAsync("v-alltasks@example.com", "Anna");
        var garden = (string)(await OkAsync(await api.PostJsonAsync(P("projects"), new { name = "Garten" }), HttpStatusCode.Created))["id"]!;
        var house = (string)(await OkAsync(await api.PostJsonAsync(P("projects"), new { name = "Haus" }), HttpStatusCode.Created))["id"]!;
        await OkAsync(await api.PostJsonAsync(P("projects"), new { name = "Leer" }), HttpStatusCode.Created);
        var mow = await OkAsync(await api.PostJsonAsync(P("tasks"), new { content = "Rasen mähen", projectId = garden, dueDate = "2027-03-03" }), HttpStatusCode.Created);
        await OkAsync(await api.PostJsonAsync(P("tasks"), new { content = "Benzin holen", projectId = garden, parentId = (string)mow["id"]! }), HttpStatusCode.Created);
        await OkAsync(await api.PostJsonAsync(P("tasks"), new { content = "Fenster putzen", projectId = house }), HttpStatusCode.Created);

        static int Count(string html, string text) => System.Text.RegularExpressions.Regex.Matches(html, text).Count;
        async Task<string> ViewAsync(string html, string view)
        {
            var switched = await browser.PostAsync("/Tasks?handler=View", new Dictionary<string, string> { ["__RequestVerificationToken"] = Browser.Antiforgery(html), ["view"] = view });
            Assert.Equal(HttpStatusCode.Redirect, switched.StatusCode);
            return WebUtility.HtmlDecode(await (await browser.GetAsync("/Tasks")).Content.ReadAsStringAsync());
        }

        var list = await (await browser.GetAsync("/Tasks")).Content.ReadAsStringAsync();
        Assert.Contains("md-viewswitch", list);
        Assert.DoesNotContain("data-board", list);

        // a column per project with a task, the inbox always; a sub-task is counted on its card
        var board = await ViewAsync(list, "board");
        Assert.Equal(3, Count(board, "data-board-project=\""));
        Assert.Contains($"data-board-project=\"{garden}\"", board);
        Assert.Contains($"data-board-project=\"{house}\"", board);
        Assert.Equal(2, Count(board, "data-drag-task=\"board\""));

        // with a filter: only what matches, no empty inbox and no editors
        var filtered = await (await browser.GetAsync($"/Tasks?project={house}")).Content.ReadAsStringAsync();
        Assert.Equal(1, Count(filtered, "data-board-project=\""));

        var calendar = await ViewAsync(board, "calendar");
        Assert.DoesNotContain("data-board-project", calendar);
        var week = WebUtility.HtmlDecode(await (await browser.GetAsync("/Tasks?cal=week&date=2027-03-03")).Content.ReadAsStringAsync());
        Assert.Contains("md-cal--week", week);
        Assert.Contains("Rasen mähen · Garten", week);        // whose task it is
        Assert.Contains("Fenster putzen", week);              // without a date: the strip
        Assert.Contains("/Tasks?cal=week&date=2027-03-10", week);

        Assert.DoesNotContain("data-cal-day=", await ViewAsync(calendar, "gantt")); // an unknown view is the list
    }

    [DbFact]
    public async Task A_card_moved_into_another_column_changes_its_section_with_its_sub_tasks_and_the_order()
    {
        var (api, browser) = await PersonAsync("v-anna3@example.com", "Anna");
        var project = await OkAsync(await api.PostJsonAsync(P("projects"), new { name = "Küche", sections = new[] { "Offen", "Fertig" } }), HttpStatusCode.Created);
        var pid = (string)project["id"]!;
        var open = long.Parse((string)project["sections"]![0]!["id"]!);
        var done = long.Parse((string)project["sections"]![1]!["id"]!);
        var a = long.Parse((string)(await OkAsync(await api.PostJsonAsync(P("tasks"), new { content = "Fliesen", projectId = pid, sectionId = open.ToString() }), HttpStatusCode.Created))["id"]!);
        var a1 = long.Parse((string)(await OkAsync(await api.PostJsonAsync(P("tasks"), new { content = "Fugen", parentId = a.ToString() }), HttpStatusCode.Created))["id"]!);
        var b = long.Parse((string)(await OkAsync(await api.PostJsonAsync(P("tasks"), new { content = "Spüle", projectId = pid, sectionId = done.ToString() }), HttpStatusCode.Created))["id"]!);

        Assert.Equal(HttpStatusCode.OK, (await PostAppAsync(browser, $"/api/app/tasks/{a}/move", new { sectionId = done, ids = new[] { a, b } })).StatusCode);
        var tasks = await kit.WithAsync(s => s.GetRequiredService<MatDoDb>().Tasks.AsNoTracking().Where(t => t.Id == a || t.Id == a1 || t.Id == b).ToDictionaryAsync(t => t.Id));
        Assert.Equal(done, tasks[a].SectionId);
        Assert.Equal(done, tasks[a1].SectionId);
        Assert.True(tasks[a].SortOrder < tasks[b].SortOrder);

        // a sub-task moved on its own is a card of its own; no section = the column without one
        Assert.Equal(HttpStatusCode.OK, (await PostAppAsync(browser, $"/api/app/tasks/{a1}/move", new { sectionId = (long?)null, ids = new[] { a1 } })).StatusCode);
        var sub = await kit.WithAsync(s => s.GetRequiredService<MatDoDb>().Tasks.AsNoTracking().SingleAsync(t => t.Id == a1));
        Assert.Null(sub.SectionId);
        Assert.Null(sub.ParentId);

        // a section of another project, or a task another person has, is not found
        var other = await OkAsync(await api.PostJsonAsync(P("projects"), new { name = "Bad", sections = new[] { "X" } }), HttpStatusCode.Created);
        Assert.Equal(HttpStatusCode.NotFound, (await PostAppAsync(browser, $"/api/app/tasks/{a}/move", new { sectionId = long.Parse((string)other["sections"]![0]!["id"]!) })).StatusCode);
        var (_, ben) = await PersonAsync("v-ben3@example.com", "Ben");
        Assert.Equal(HttpStatusCode.NotFound, (await PostAppAsync(ben, $"/api/app/tasks/{a}/move", new { sectionId = open })).StatusCode);
    }

    [DbFact]
    public async Task A_task_dragged_onto_a_project_of_the_menu_moves_there_with_its_sub_tasks()
    {
        var (api, browser) = await PersonAsync("v-anna4@example.com", "Anna");
        var home = await OkAsync(await api.PostJsonAsync(P("projects"), new { name = "Haus", sections = new[] { "Keller" } }), HttpStatusCode.Created);
        var garden = await OkAsync(await api.PostJsonAsync(P("projects"), new { name = "Garten" }), HttpStatusCode.Created);
        var cellar = (string)home["sections"]![0]!["id"]!;
        var a = long.Parse((string)(await OkAsync(await api.PostJsonAsync(P("tasks"), new { content = "Regale", projectId = (string)home["id"]!, sectionId = cellar }), HttpStatusCode.Created))["id"]!);
        var a1 = long.Parse((string)(await OkAsync(await api.PostJsonAsync(P("tasks"), new { content = "Schrauben", parentId = a.ToString() }), HttpStatusCode.Created))["id"]!);
        var gid = long.Parse((string)garden["id"]!);

        // the menu of every page names the projects as targets
        var html = await (await browser.GetAsync("/Today")).Content.ReadAsStringAsync();
        Assert.Contains($"data-drop-project=\"{gid}\"", html);
        Assert.Contains("data-drop-today", html);

        var moved = await PostAppAsync(browser, $"/api/app/tasks/{a}/project", new { projectId = gid });
        Assert.Equal(HttpStatusCode.OK, moved.StatusCode);
        Assert.Contains("Garten", await moved.Content.ReadAsStringAsync());
        var tasks = await kit.WithAsync(s => s.GetRequiredService<MatDoDb>().Tasks.AsNoTracking().Where(t => t.Id == a || t.Id == a1).ToDictionaryAsync(t => t.Id));
        Assert.Equal(gid, tasks[a].ProjectId);
        Assert.Equal(gid, tasks[a1].ProjectId);
        Assert.Null(tasks[a].SectionId);
        Assert.Equal(a, tasks[a1].ParentId);

        // a sub-task dragged on its own leaves its parent
        Assert.Equal(HttpStatusCode.OK, (await PostAppAsync(browser, $"/api/app/tasks/{a1}/project", new { projectId = long.Parse((string)home["id"]!) })).StatusCode);
        var sub = await kit.WithAsync(s => s.GetRequiredService<MatDoDb>().Tasks.AsNoTracking().SingleAsync(t => t.Id == a1));
        Assert.Null(sub.ParentId);

        // a project or a task of another person is not found
        var (benApi, ben) = await PersonAsync("v-ben4@example.com", "Ben");
        var bens = await OkAsync(await benApi.PostJsonAsync(P("projects"), new { name = "Bens" }), HttpStatusCode.Created);
        Assert.Equal(HttpStatusCode.NotFound, (await PostAppAsync(browser, $"/api/app/tasks/{a}/project", new { projectId = long.Parse((string)bens["id"]!) })).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await PostAppAsync(ben, $"/api/app/tasks/{a}/project", new { projectId = long.Parse((string)bens["id"]!) })).StatusCode);
    }

    [DbFact]
    public async Task The_list_of_projects_starts_with_the_inbox_and_names_sections_and_views()
    {
        var (api, browser) = await PersonAsync("v-anna5@example.com", "Anna");
        await OkAsync(await api.PostJsonAsync(P("projects"), new { name = "Garten", view = "board", sections = new[] { "Frühling", "Sommer" } }), HttpStatusCode.Created);

        var html = await (await browser.GetAsync("/Projects")).Content.ReadAsStringAsync();
        var body = html.Split("<tbody>")[1].Split("</tbody>")[0];
        Assert.True(body.IndexOf(">Inbox<", StringComparison.Ordinal) is > 0 and var inbox && inbox < body.IndexOf(">Garten<", StringComparison.Ordinal), "the inbox is the first row");
        var garden = body[body.IndexOf(">Garten<", StringComparison.Ordinal)..];
        garden = garden[..garden.IndexOf("</tr>", StringComparison.Ordinal)];
        Assert.Matches(">2</td>", garden);
        Assert.Contains("Board", garden);

        // a search that does not fit the inbox leaves it out; the archived projects too
        Assert.DoesNotContain(">Inbox<", (await (await browser.GetAsync("/Projects?q=Gart")).Content.ReadAsStringAsync()).Split("<tbody>")[1].Split("</tbody>")[0]);
    }

    [DbFact]
    public async Task The_view_is_a_field_of_the_page_of_the_project_and_a_newer_clients_view_stays()
    {
        var (api, browser) = await PersonAsync("v-anna6@example.com", "Anna");
        var pid = (string)(await OkAsync(await api.PostJsonAsync(P("projects"), new { name = "Umzug" }), HttpStatusCode.Created))["id"]!;

        var html = await (await browser.GetAsync($"/Projects/Edit?id={pid}")).Content.ReadAsStringAsync();
        var form = PageForm.Read(html, "name=\"Name\"");
        Assert.Equal("list", form["View"]);
        form["View"] = "calendar";
        form["__RequestVerificationToken"] = Browser.Antiforgery(html);
        Assert.Equal(HttpStatusCode.Redirect, (await browser.PostAsync($"/Projects/Edit?id={pid}", form)).StatusCode);
        Assert.Equal("calendar", await ViewOfAsync(api, pid));

        // a newer client's view shows as the list and stays while the page does not choose another
        await api.PatchJsonAsync(P($"projects/{pid}"), new { view = "timeline" });
        html = await (await browser.GetAsync($"/Projects/Edit?id={pid}")).Content.ReadAsStringAsync();
        form = PageForm.Read(html, "name=\"Name\"");
        Assert.Equal("list", form["View"]);
        form["Color"] = "#299438";
        form["__RequestVerificationToken"] = Browser.Antiforgery(html);
        Assert.Equal(HttpStatusCode.Redirect, (await browser.PostAsync($"/Projects/Edit?id={pid}", form)).StatusCode);
        Assert.Equal("timeline", await ViewOfAsync(api, pid));
    }

    private static async Task<string> ViewOfAsync(HttpClient api, string pid)
        => (string)(await OkAsync(await api.GetAsync(P("changes"))))["projects"]!.AsArray().Single(p => (string)p!["id"]! == pid)!["view"]!;
}
