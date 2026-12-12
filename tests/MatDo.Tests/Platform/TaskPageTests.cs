using System.Net;
using System.Text.Json.Nodes;
using MatDo.Data;
using MatDo.Services;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace MatDo.Tests.Platform;

/// <summary>
/// The page of a task on a real database: a sub-task moved to another project or section on its page, the breadcrumbs up the chain of parents, the
/// button that reopens a completed task, the next date of a repeating check-off in the history, and comments of up to 10,000 characters.
/// </summary>
public sealed class TaskPageTests(MatDoFactory site) : IClassFixture<MatDoFactory>
{
    private readonly AppKit kit = new(site);

    private static readonly DateOnly Today = DateOnly.FromDateTime(DateTime.UtcNow);

    [DbFact]
    public async Task A_sub_task_moves_to_another_project_or_section_on_its_page_and_leaves_its_parent()
    {
        var (anna, browser) = await kit.PersonAsync("tp-anna1@example.com", "Anna");
        var (home, garden, cellar, top, mid, leaf, leafChild) = await kit.WithAsync(async s =>
        {
            var db = s.GetRequiredService<MatDoDb>();
            var h = new Project { OwnerId = anna, Name = "Haus" };
            var g = new Project { OwnerId = anna, Name = "Garten" };
            db.Projects.AddRange(h, g);
            await db.SaveChangesAsync();
            var c = new Section { ProjectId = h.Id, Name = "Keller", SortOrder = 1 };
            db.Sections.Add(c);
            await db.SaveChangesAsync();
            var t = new TaskItem { ProjectId = h.Id, Content = "Umzug" };
            db.Tasks.Add(t);
            await db.SaveChangesAsync();
            var m = new TaskItem { ProjectId = h.Id, ParentId = t.Id, Content = "Kisten" };
            db.Tasks.Add(m);
            await db.SaveChangesAsync();
            var l = new TaskItem { ProjectId = h.Id, ParentId = m.Id, Content = "Bücher packen" };
            db.Tasks.Add(l);
            await db.SaveChangesAsync();
            var lc = new TaskItem { ProjectId = h.Id, ParentId = l.Id, Content = "Regal leeren" };
            db.Tasks.Add(lc);
            await db.SaveChangesAsync();
            return (h.Id, g.Id, c.Id, t.Id, m.Id, l.Id, lc.Id);
        });

        // the breadcrumbs: the project, every parent up the chain, the task; the sub-task's page offers the project and the section
        var html = await (await browser.GetAsync($"/Tasks/Edit?id={leaf}")).Content.ReadAsStringAsync();
        var crumbs = html[html.IndexOf("Haus", StringComparison.Ordinal)..];
        Assert.True(crumbs.IndexOf("Umzug", StringComparison.Ordinal) < crumbs.IndexOf("Kisten", StringComparison.Ordinal));
        Assert.Contains($"href=\"/Tasks/Edit?id={top}\"", html);
        Assert.Contains($"href=\"/Tasks/Edit?id={mid}\"", html);
        var form = PageForm.Read(html, "id=\"task-form\"");
        Assert.Equal(home.ToString(), form["ProjectId"]);

        // another section of the same project: it stands on its own there, its sub-task goes along
        form["SectionId"] = cellar.ToString();
        form["__RequestVerificationToken"] = Browser.Antiforgery(html);
        var saved = await browser.PostAsync($"/Tasks/Edit?id={leaf}", form);
        Assert.Equal(HttpStatusCode.Redirect, saved.StatusCode);
        var tasks = await TasksAsync(leaf, leafChild);
        Assert.Equal((null, cellar), (tasks[leaf].ParentId, tasks[leaf].SectionId));
        Assert.Equal((leaf, cellar), (tasks[leafChild].ParentId!.Value, tasks[leafChild].SectionId!.Value));

        // a sub-task into another project: it leaves its parent and its section, its own sub-tasks go along
        html = await (await browser.GetAsync($"/Tasks/Edit?id={mid}")).Content.ReadAsStringAsync();
        form = PageForm.Read(html, "id=\"task-form\"");
        form["ProjectId"] = garden.ToString();
        form["__RequestVerificationToken"] = Browser.Antiforgery(html);
        saved = await browser.PostAsync($"/Tasks/Edit?id={mid}", form);
        Assert.Equal(HttpStatusCode.Redirect, saved.StatusCode);
        Assert.Equal($"/Projects/View?id={garden}", Browser.PathOf(saved.Headers.Location!));
        tasks = await TasksAsync(mid, top);
        Assert.Equal((garden, (long?)null, (long?)null), (tasks[mid].ProjectId, tasks[mid].ParentId, tasks[mid].SectionId));
        Assert.Equal(home, tasks[top].ProjectId);
    }

    [DbFact]
    public async Task A_completed_task_is_reopened_from_its_page_also_without_a_check_off()
    {
        var (anna, browser) = await kit.PersonAsync("tp-anna2@example.com", "Anna");
        var task = await kit.WithAsync(async s =>
        {
            var db = s.GetRequiredService<MatDoDb>();
            var inbox = await s.GetRequiredService<ProjectService>().InboxAsync(anna);
            // completed by an old client: no TaskCompletion
            var t = new TaskItem { ProjectId = inbox.Id, Content = "Steuer", IsCompleted = true, CompletedDate = DateTime.UtcNow };
            db.Tasks.Add(t);
            await db.SaveChangesAsync();
            return t.Id;
        });

        var html = await (await browser.GetAsync($"/Tasks/Edit?id={task}")).Content.ReadAsStringAsync();
        Assert.Contains("handler=Reopen", html);
        var reopened = await browser.PostAsync($"/Tasks/Edit?id={task}&handler=Reopen", new Dictionary<string, string> { ["__RequestVerificationToken"] = Browser.Antiforgery(html) });
        Assert.Equal(HttpStatusCode.Redirect, reopened.StatusCode);
        Assert.False((await TasksAsync(task))[task].IsCompleted);
        html = await (await browser.GetAsync($"/Tasks/Edit?id={task}")).Content.ReadAsStringAsync();
        Assert.DoesNotContain("handler=Reopen", html);
        Assert.Contains("handler=Complete", html);
    }

    [DbFact]
    public async Task The_history_names_the_next_date_of_a_repeating_check_off()
    {
        var (anna, browser) = await kit.PersonAsync("tp-anna3@example.com", "Anna");
        var task = await kit.WithAsync(async s =>
        {
            var db = s.GetRequiredService<MatDoDb>();
            var inbox = await s.GetRequiredService<ProjectService>().InboxAsync(anna);
            var t = new TaskItem { ProjectId = inbox.Id, Content = "Blumen gießen", DueDate = Today, Recurrence = "w:1" };
            db.Tasks.Add(t);
            await db.SaveChangesAsync();
            return t.Id;
        });
        await kit.WithAsync(s => s.GetRequiredService<TaskService>().CompleteAsync(anna, task, Today));

        var html = await (await browser.GetAsync($"/Tasks/Edit?id={task}")).Content.ReadAsStringAsync();
        // "→ Fri 18 Dec" in the language of the page
        var text = WebUtility.HtmlDecode(html);
        var at = text.IndexOf("→ ", text.IndexOf("md-history__meta", StringComparison.Ordinal), StringComparison.Ordinal);
        Assert.True(at > 0, "no next date in the history");
        Assert.Contains(Today.AddDays(7).Day.ToString(System.Globalization.CultureInfo.InvariantCulture), text.Substring(at, 20));
    }

    [DbFact]
    public async Task A_comment_keeps_up_to_10000_characters_on_the_page_and_in_the_api()
    {
        var (anna, browser) = await kit.PersonAsync("tp-anna4@example.com", "Anna");
        var api = kit.Client(await kit.TokenAsync(browser, "thixdo", "ANNA-PC"));
        var task = await kit.WithAsync(async s =>
        {
            var db = s.GetRequiredService<MatDoDb>();
            var inbox = await s.GetRequiredService<ProjectService>().InboxAsync(anna);
            var t = new TaskItem { ProjectId = inbox.Id, Content = "Brief" };
            db.Tasks.Add(t);
            await db.SaveChangesAsync();
            return t.Id;
        });

        var response = await api.PostJsonAsync(AppKit.Prefix + $"tasks/{task}/comments", new { text = new string('a', 10000) });
        Assert.True(response.IsSuccessStatusCode, await response.Content.ReadAsStringAsync());
        var html = await (await browser.GetAsync($"/Tasks/Edit?id={task}")).Content.ReadAsStringAsync();
        Assert.Contains("maxlength=\"10000\"", html[html.IndexOf("name=\"CommentText\"", StringComparison.Ordinal)..][..300]);
        var posted = await browser.PostAsync($"/Tasks/Edit?id={task}&handler=Comment", new Dictionary<string, string>
        {
            ["__RequestVerificationToken"] = Browser.Antiforgery(html),
            ["CommentText"] = new string('b', 10500),
        });
        Assert.Equal(HttpStatusCode.Redirect, posted.StatusCode);
        var lengths = await kit.WithAsync(s => s.GetRequiredService<MatDoDb>().Comments.Where(c => c.TaskId == task).OrderBy(c => c.Id).Select(c => c.Text.Length).ToListAsync());
        Assert.Equal([10000, 10000], lengths);
    }

    [DbFact]
    public async Task What_was_done_stands_under_a_heading_for_each_day()
    {
        var (anna, browser) = await kit.PersonAsync("tp-anna5@example.com", "Anna");
        await kit.WithAsync(async s =>
        {
            var db = s.GetRequiredService<MatDoDb>();
            var inbox = await s.GetRequiredService<ProjectService>().InboxAsync(anna);
            var now = DateTime.UtcNow;
            foreach (var (name, at) in new[] { ("Gestern erledigt", now.AddDays(-1)), ("Heute erledigt", now), ("Vor einer Woche", now.AddDays(-8)) })
            {
                var t = new TaskItem { ProjectId = inbox.Id, Content = name, IsCompleted = true, CompletedDate = at };
                db.Tasks.Add(t);
                await db.SaveChangesAsync();
                db.TaskCompletions.Add(new TaskCompletion { TaskId = t.Id, UserId = anna, CompletedAt = at });
            }

            await db.SaveChangesAsync();
        });

        var html = await (await browser.GetAsync("/Tasks/Completed")).Content.ReadAsStringAsync();
        var today = html.IndexOf(">Today <", StringComparison.Ordinal);
        var yesterday = html.IndexOf(">Yesterday <", StringComparison.Ordinal);
        Assert.True(today > 0 && today < html.IndexOf("Heute erledigt", StringComparison.Ordinal), "today first");
        Assert.True(yesterday > html.IndexOf("Heute erledigt", StringComparison.Ordinal) && yesterday < html.IndexOf("Gestern erledigt", StringComparison.Ordinal));
        Assert.Equal(3, System.Text.RegularExpressions.Regex.Matches(html, "id=\"h-done-").Count);

        // sorted by name: one list without headings
        Assert.DoesNotContain("id=\"h-done-", await (await browser.GetAsync("/Tasks/Completed?sort=name")).Content.ReadAsStringAsync());
    }

    [DbFact]
    public async Task A_page_that_was_open_while_a_device_changed_the_task_merges_per_field()
    {
        var (_, browser) = await kit.PersonAsync("tp-anna6@example.com", "Anna");
        var api = kit.Client(await kit.TokenAsync(browser, "thixdo", "ANNA-PC"));
        var created = await AppKit.ReadAsync(await api.PostJsonAsync(AppKit.Prefix + "tasks", new { content = "Bericht schreiben", description = "Entwurf" }));
        var id = long.Parse((string)created["id"]!);

        // the page is open; meanwhile the PC changes the description
        var html = await (await browser.GetAsync($"/Tasks/Edit?id={id}")).Content.ReadAsStringAsync();
        var form = PageForm.Read(html, "id=\"task-form\"");
        Assert.True((await api.PatchJsonAsync(AppKit.Prefix + $"tasks/{id}", new { description = "vom PC" })).IsSuccessStatusCode);

        // the page changes the title and the priority: both changes are in, and the message says so
        form["Name"] = "Bericht fertig schreiben";
        form["Priority"] = "1";
        form["__RequestVerificationToken"] = Browser.Antiforgery(html);
        var saved = await browser.PostAsync($"/Tasks/Edit?id={id}", form);
        Assert.Equal(HttpStatusCode.Redirect, saved.StatusCode);
        var task = (await TasksAsync(id))[id];
        Assert.Equal(("Bericht fertig schreiben", 1, "vom PC"), (task.Content, task.Priority, task.Description));
        Assert.Contains("both changes are in", await (await browser.GetAsync(Browser.PathOf(saved.Headers.Location!))).Content.ReadAsStringAsync());

        // a field both changed: the page's change wins; the device's other change stays
        html = await (await browser.GetAsync($"/Tasks/Edit?id={id}")).Content.ReadAsStringAsync();
        form = PageForm.Read(html, "id=\"task-form\"");
        Assert.True((await api.PatchJsonAsync(AppKit.Prefix + $"tasks/{id}", new { priority = 2, dueDate = "2027-01-04" })).IsSuccessStatusCode);
        form["Priority"] = "3";
        form["__RequestVerificationToken"] = Browser.Antiforgery(html);
        await browser.PostAsync($"/Tasks/Edit?id={id}", form);
        task = (await TasksAsync(id))[id];
        Assert.Equal((3, new DateOnly(2027, 1, 4)), (task.Priority, task.DueDate!.Value));

        // nobody changed it meanwhile: a plain save, what the page posts is what is stored
        html = await (await browser.GetAsync($"/Tasks/Edit?id={id}")).Content.ReadAsStringAsync();
        form = PageForm.Read(html, "id=\"task-form\"");
        form["Description"] = string.Empty;
        form["__RequestVerificationToken"] = Browser.Antiforgery(html);
        saved = await browser.PostAsync($"/Tasks/Edit?id={id}", form);
        Assert.Null((await TasksAsync(id))[id].Description);
        Assert.DoesNotContain("both changes are in", await (await browser.GetAsync(Browser.PathOf(saved.Headers.Location!))).Content.ReadAsStringAsync());
    }

    [DbFact]
    public async Task The_pages_of_a_project_and_a_label_merge_per_field_too()
    {
        var (_, browser) = await kit.PersonAsync("tp-anna7@example.com", "Anna");
        var api = kit.Client(await kit.TokenAsync(browser, "thixdo", "ANNA-PC"));
        var project = (string)(await AppKit.ReadAsync(await api.PostJsonAsync(AppKit.Prefix + "projects", new { name = "Garten" })))["id"]!;
        var label = (string)(await AppKit.ReadAsync(await api.PostJsonAsync(AppKit.Prefix + "labels", new { name = "draussen" })))["id"]!;

        var html = await (await browser.GetAsync($"/Projects/Edit?id={project}")).Content.ReadAsStringAsync();
        var form = PageForm.Read(html, "name=\"Shown\"");
        Assert.True((await api.PatchJsonAsync(AppKit.Prefix + $"projects/{project}", new { name = "Garten 2027", view = "board" })).IsSuccessStatusCode);
        form["IsFavorite"] = "true";
        form["__RequestVerificationToken"] = Browser.Antiforgery(html);
        Assert.Equal(HttpStatusCode.Redirect, (await browser.PostAsync($"/Projects/Edit?id={project}", form)).StatusCode);
        var p = await kit.WithAsync(s => s.GetRequiredService<MatDoDb>().Projects.AsNoTracking().SingleAsync(x => x.Id == long.Parse(project)));
        Assert.Equal(("Garten 2027", "board", true), (p.Name, p.View, p.IsFavorite));

        html = await (await browser.GetAsync($"/Labels/Edit?id={label}")).Content.ReadAsStringAsync();
        form = PageForm.Read(html, "name=\"Shown\"");
        Assert.True((await api.PatchJsonAsync(AppKit.Prefix + $"labels/{label}", new { name = "garten" })).IsSuccessStatusCode);
        form["Color"] = "#299438";
        form["__RequestVerificationToken"] = Browser.Antiforgery(html);
        Assert.Equal(HttpStatusCode.Redirect, (await browser.PostAsync($"/Labels/Edit?id={label}", form)).StatusCode);
        var l = await kit.WithAsync(s => s.GetRequiredService<MatDoDb>().Labels.AsNoTracking().SingleAsync(x => x.Id == long.Parse(label)));
        Assert.Equal(("garten", "#299438"), (l.Name, l.Color));
    }

    private Task<Dictionary<long, TaskItem>> TasksAsync(params long[] ids)
        => kit.WithAsync(s => s.GetRequiredService<MatDoDb>().Tasks.AsNoTracking().Where(t => ids.Contains(t.Id)).ToDictionaryAsync(t => t.Id));
}
