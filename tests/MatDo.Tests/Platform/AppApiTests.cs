using System.Net;
using System.Text.Json.Nodes;
using MatDo.Data;
using MatDo.Services;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace MatDo.Tests.Platform;

/// <summary>
/// The calls of the API for apps on a real database: what another person sees is 404, the change feed (full, incremental, deleted, a changed set of projects), the
/// clientId of an offline queue, the quick add with the person's keywords, checking off a repeating task, the partial change of a task, comments, labels, sections.
/// </summary>
public sealed class AppApiTests(MatDoFactory site) : IClassFixture<MatDoFactory>
{
    private readonly AppKit kit = new(site);

    private async Task<(long UserId, HttpClient Api, Browser Browser)> PersonAsync(string email, string name, string client = "thixdo")
    {
        var (id, browser) = await kit.PersonAsync(email, name);
        var token = await kit.TokenAsync(browser, client, name.ToUpperInvariant() + "-PC");
        return (id, kit.Client(token), browser);
    }

    private static string P(string path) => AppKit.Prefix + path;

    private static async Task<JsonNode> OkAsync(HttpResponseMessage response, HttpStatusCode status = HttpStatusCode.OK)
    {
        var text = await response.Content.ReadAsStringAsync();
        Assert.True(response.StatusCode == status, $"{(int)response.StatusCode}: {text}");
        return JsonNode.Parse(text)!;
    }

    [DbFact]
    public async Task What_another_person_has_is_not_found()
    {
        var (_, anna, _) = await PersonAsync("anna1@example.com", "Anna");
        var (_, ben, _) = await PersonAsync("ben1@example.com", "Ben");

        var project = await OkAsync(await anna.PostJsonAsync(P("projects"), new { name = "Geheim", color = "#299438" }), HttpStatusCode.Created);
        var task = await OkAsync(await anna.PostJsonAsync(P("tasks"), new { content = "Nur Anna", projectId = (string)project["id"]! }), HttpStatusCode.Created);
        var pid = (string)project["id"]!;
        var tid = (string)task["id"]!;

        Assert.Equal(HttpStatusCode.NotFound, (await ben.PatchJsonAsync(P($"tasks/{tid}"), new { content = "Ben war hier" })).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await ben.PostAsync(P($"tasks/{tid}/complete"), null)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await ben.DeleteAsync(P($"tasks/{tid}"))).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await ben.PostJsonAsync(P($"tasks/{tid}/comments"), new { text = "Hallo" })).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await ben.PatchJsonAsync(P($"projects/{pid}"), new { name = "Meins" })).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await ben.DeleteAsync(P($"projects/{pid}"))).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await ben.GetAsync(P($"projects/{pid}/members"))).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await ben.PostJsonAsync(P($"projects/{pid}/sections"), new { name = "X" })).StatusCode);
        var wrong = await ben.PostJsonAsync(P("tasks"), new { content = "In Annas Projekt", projectId = pid });
        Assert.Equal(HttpStatusCode.UnprocessableEntity, wrong.StatusCode);
        Assert.Equal("projectId", (string)(await AppKit.ReadAsync(wrong))["field"]!);

        var feed = await OkAsync(await ben.GetAsync(P("changes")));
        Assert.DoesNotContain(feed["tasks"]!.AsArray(), t => (string)t!["id"]! == tid);
        Assert.DoesNotContain(feed["projects"]!.AsArray(), p => (string)p!["id"]! == pid);
        Assert.Equal("Nur Anna", (string)(await OkAsync(await anna.GetAsync(P("changes"))))["tasks"]!.AsArray().Single(t => (string)t!["id"]! == tid)!["content"]!);
    }

    [DbFact]
    public async Task The_change_feed_is_full_then_incremental_with_deleted_records_and_full_again_when_the_projects_change()
    {
        var (annaId, anna, _) = await PersonAsync("anna2@example.com", "Anna");
        var (benId, _, _) = await PersonAsync("ben2@example.com", "Ben");
        var bens = await kit.WithAsync(async s =>
        {
            var db = s.GetRequiredService<AppDbContext>();
            var project = new Project { OwnerId = benId, Name = "Haushalt" };
            db.Projects.Add(project);
            await db.SaveChangesAsync();
            db.Tasks.Add(new TaskItem { ProjectId = project.Id, Content = "Müll rausbringen" });
            await db.SaveChangesAsync();
            return project.Id;
        });

        var full = await OkAsync(await anna.GetAsync(P("changes")));
        Assert.True((bool)full["full"]!);
        var inbox = full["projects"]!.AsArray().Single(p => (bool)p!["isInbox"]!)!;
        Assert.Empty(full["deleted"]!.AsArray());
        Assert.NotNull(full["settings"]!["keywords"]!["project"]);
        var cursor = (string)full["cursor"]!;

        var label = await OkAsync(await anna.PostJsonAsync(P("labels"), new { name = "wichtig", color = "#d03d33" }), HttpStatusCode.Created);
        var task = await OkAsync(await anna.PostJsonAsync(P("tasks"), new { content = "Steuer", dueDate = "2026-12-20" }), HttpStatusCode.Created);
        var gone = await OkAsync(await anna.PostJsonAsync(P("tasks"), new { content = "Weg damit" }), HttpStatusCode.Created);
        Assert.Equal((string)inbox["id"]!, (string)task["projectId"]!);
        Assert.Equal(HttpStatusCode.NoContent, (await anna.DeleteAsync(P($"tasks/{(string)gone["id"]!}"))).StatusCode);

        var changes = await OkAsync(await anna.GetAsync(P("changes?since=" + Uri.EscapeDataString(cursor))));
        Assert.False((bool)changes["full"]!);
        Assert.Contains(changes["tasks"]!.AsArray(), t => (string)t!["id"]! == (string)task["id"]!);
        Assert.Contains(changes["labels"]!.AsArray(), l => (string)l!["id"]! == (string)label["id"]!);
        Assert.Contains(changes["deleted"]!.AsArray(), d => (string)d!["kind"]! == "task" && (string)d["id"]! == (string)gone["id"]!);
        Assert.DoesNotContain(changes["tasks"]!.AsArray(), t => (string)t!["id"]! == (string)gone["id"]!);

        // a label, a comment and a check-off raise the revision of the task
        var revision = (long)task["revision"]!;
        await Task.Delay(5);
        await kit.WithAsync(async s =>
        {
            var tasks = s.GetRequiredService<TaskService>();
            await tasks.SetOwnLabelsAsync(long.Parse((string)task["id"]!), annaId, [long.Parse((string)label["id"]!)]);
        });
        var labelled = (await OkAsync(await anna.GetAsync(P("changes?since=" + Uri.EscapeDataString(cursor)))))["tasks"]!.AsArray().Single(t => (string)t!["id"]! == (string)task["id"]!)!;
        Assert.True((long)labelled["revision"]! > revision);
        Assert.Equal((string)label["id"]!, (string)labelled["labels"]![0]!);

        await Task.Delay(5);
        var commented = await OkAsync(await anna.PostJsonAsync(P($"tasks/{(string)task["id"]!}/comments"), new { text = "Belege suchen" }));
        Assert.True((long)commented["revision"]! > (long)labelled["revision"]!);
        Assert.Equal("Belege suchen", (string)commented["comments"]![0]!["text"]!);

        // a deleted label and project are listed
        var project = await OkAsync(await anna.PostJsonAsync(P("projects"), new { name = "Umzug", sections = new[] { "Packen", "Ummelden" } }), HttpStatusCode.Created);
        Assert.Equal(2, project["sections"]!.AsArray().Count);
        var cursor2 = (string)(await OkAsync(await anna.GetAsync(P("changes?since=" + Uri.EscapeDataString(cursor)))))["cursor"]!;
        Assert.Equal(HttpStatusCode.NoContent, (await anna.DeleteAsync(P($"projects/{(string)project["id"]!}"))).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await anna.DeleteAsync(P($"labels/{(string)label["id"]!}"))).StatusCode);
        var afterDelete = await OkAsync(await anna.GetAsync(P("changes?since=" + Uri.EscapeDataString(cursor2))));
        // a project made or deleted is a change, not a new set of projects
        Assert.False((bool)afterDelete["full"]!);
        Assert.Contains(afterDelete["deleted"]!.AsArray(), d => (string)d!["kind"]! == "project" && (string)d["id"]! == (string)project["id"]!);
        Assert.Contains(afterDelete["deleted"]!.AsArray(), d => (string)d!["kind"]! == "label" && (string)d["id"]! == (string)label["id"]!);
        Assert.DoesNotContain(afterDelete["projects"]!.AsArray(), p => (string)p!["id"]! == (string)project["id"]!);
        var made = await OkAsync(await anna.PostJsonAsync(P("projects"), new { name = "Neu" }), HttpStatusCode.Created);
        var labelGone = await OkAsync(await anna.GetAsync(P("changes?since=" + Uri.EscapeDataString((string)afterDelete["cursor"]!))));
        Assert.False((bool)labelGone["full"]!);
        Assert.Contains(labelGone["projects"]!.AsArray(), p => (string)p!["id"]! == (string)made["id"]!);

        // Ben shares his project (older than the cursor, with its task) with Anna in a team: her set of projects changed, the next answer is full
        await kit.WithAsync(async s =>
        {
            var db = s.GetRequiredService<AppDbContext>();
            var team = new Team { Name = "WG" };
            db.Teams.Add(team);
            await db.SaveChangesAsync();
            db.TeamMembers.AddRange(new TeamMember { TeamId = team.Id, UserId = benId, Role = TeamRole.Owner }, new TeamMember { TeamId = team.Id, UserId = annaId });
            await db.SaveChangesAsync();
            await db.Projects.Where(p => p.Id == bens).ExecuteUpdateAsync(x => x.SetProperty(p => p.TeamId, team.Id));
        });
        var shared = await OkAsync(await anna.GetAsync(P("changes?since=" + Uri.EscapeDataString((string)labelGone["cursor"]!))));
        Assert.True((bool)shared["full"]!);
        var haushalt = shared["projects"]!.AsArray().Single(p => (string)p!["name"]! == "Haushalt")!;
        Assert.Equal("WG", (string)haushalt["teamName"]!);
        Assert.Contains(shared["tasks"]!.AsArray(), t => (string)t!["content"]! == "Müll rausbringen");
        var members = await OkAsync(await anna.GetAsync(P($"projects/{(string)haushalt["id"]!}/members")));
        Assert.Equal(2, members.AsArray().Count);

        // a cursor that is not one answers everything
        Assert.True((bool)(await OkAsync(await anna.GetAsync(P("changes?since=nonsense"))))["full"]!);
    }

    [DbFact]
    public async Task The_same_client_id_gives_the_same_task()
    {
        var (_, api, _) = await PersonAsync("anna3@example.com", "Anna");
        var clientId = Guid.NewGuid().ToString();
        var first = await OkAsync(await api.PostJsonAsync(P("tasks"), new { content = "Brot", clientId }), HttpStatusCode.Created);
        var second = await OkAsync(await api.PostJsonAsync(P("tasks"), new { content = "Brot", clientId }));
        Assert.Equal((string)first["id"]!, (string)second["id"]!);

        var quickId = Guid.NewGuid().ToString();
        var q1 = await OkAsync(await api.PostJsonAsync(P("tasks/quick"), new { text = "Milch morgen", clientId = quickId }), HttpStatusCode.Created);
        var q2 = await OkAsync(await api.PostJsonAsync(P("tasks/quick"), new { text = "Milch morgen", clientId = quickId }));
        Assert.Equal((string)q1["id"]!, (string)q2["id"]!);

        var all = await OkAsync(await api.GetAsync(P("changes")));
        Assert.Single(all["tasks"]!.AsArray(), t => (string)t!["content"]! == "Brot");
        Assert.Single(all["tasks"]!.AsArray(), t => (string)t!["content"]! == "Milch");

        // a deleted one is gone for the queue too
        Assert.Equal(HttpStatusCode.NoContent, (await api.DeleteAsync(P($"tasks/{(string)first["id"]!}"))).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await api.PostJsonAsync(P("tasks"), new { content = "Brot", clientId })).StatusCode);
    }

    [DbFact]
    public async Task The_quick_add_reads_the_keywords_of_the_person_and_the_phone_is_mobile()
    {
        var (userId, browser) = await kit.PersonAsync("anna4@example.com", "Anna");
        var api = kit.Client(await kit.TokenAsync(browser, "thixdo-ios", "Annas iPhone"));
        await kit.WithAsync(async s =>
        {
            var db = s.GetRequiredService<AppDbContext>();
            db.Keywords.Add(new UserKeyword { UserId = userId, Kind = KeywordKind.Project, Word = "Projekt" });
            db.Projects.Add(new Project { OwnerId = userId, Name = "EIMER" });
            await db.SaveChangesAsync();
        });

        var me = await OkAsync(await api.GetAsync(P("me")));
        Assert.Equal("Projekt", (string)me["keywords"]!["project"]![0]!);
        Assert.Contains("quick", me["features"]!.AsArray().Select(f => (string)f!));
        var today = DateOnly.Parse((string)me["today"]!, System.Globalization.CultureInfo.InvariantCulture);

        var parse = await OkAsync(await api.PostJsonAsync(P("parse"), new { text = "Projekt EIMER Angebot schreiben morgen p1" }));
        Assert.Equal("Angebot schreiben", (string)parse["content"]!);
        Assert.Equal("EIMER", (string)parse["projectName"]!);
        Assert.Contains(parse["marks"]!.AsArray(), m => (string)m!["kind"]! == "project" && (int)m["start"]! == 0);
        Assert.Contains(parse["marks"]!.AsArray(), m => (string)m!["kind"]! == "priority");

        var task = await OkAsync(await api.PostJsonAsync(P("tasks/quick"), new { text = "Projekt EIMER Angebot schreiben morgen p1" }), HttpStatusCode.Created);
        Assert.Equal("Angebot schreiben", (string)task["content"]!);
        Assert.Equal((string)parse["projectId"]!, (string)task["projectId"]!);
        Assert.Equal(1, (int)task["priority"]!);
        Assert.Equal(today.AddDays(1).ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture), (string)task["dueDate"]!);
        Assert.Equal("Mobile", (string)task["source"]!);

        // the defaults lose against the text
        var inbox = (string)(await OkAsync(await api.GetAsync(P("changes"))))["projects"]!.AsArray().Single(p => (bool)p!["isInbox"]!)!["id"]!;
        var other = await OkAsync(await api.PostJsonAsync(P("tasks/quick"), new { text = "Projekt EIMER Rechnung", projectId = inbox, dueDate = "2026-12-24" }), HttpStatusCode.Created);
        Assert.Equal((string)parse["projectId"]!, (string)other["projectId"]!);
        Assert.Equal("2026-12-24", (string)other["dueDate"]!);

        var empty = await api.PostJsonAsync(P("tasks/quick"), new { text = "  " });
        Assert.Equal(HttpStatusCode.UnprocessableEntity, empty.StatusCode);
        Assert.Equal("text", (string)(await AppKit.ReadAsync(empty))["field"]!);
    }

    [DbFact]
    public async Task Checking_off_a_repeating_task_moves_it_and_reopen_takes_it_back()
    {
        var (_, api, _) = await PersonAsync("anna5@example.com", "Anna");
        var me = await OkAsync(await api.GetAsync(P("me")));
        var today = DateOnly.Parse((string)me["today"]!, System.Globalization.CultureInfo.InvariantCulture);
        var iso = (DateOnly d) => d.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture);

        var task = await OkAsync(await api.PostJsonAsync(P("tasks"), new { content = "Blumen gießen", dueDate = iso(today), recurrence = "d:2", deadlineDate = iso(today.AddDays(1)) }), HttpStatusCode.Created);
        Assert.Equal("d:2", (string)task["recurrence"]!);
        Assert.False(string.IsNullOrEmpty((string?)task["recurrenceText"]));
        var id = (string)task["id"]!;

        var done = await OkAsync(await api.PostAsync(P($"tasks/{id}/complete"), null));
        Assert.False((bool)done["isCompleted"]!);
        Assert.Equal(iso(today.AddDays(2)), (string)done["dueDate"]!);
        Assert.Equal(iso(today.AddDays(3)), (string)done["deadlineDate"]!);
        var completion = Assert.Single(done["completions"]!.AsArray());
        Assert.Equal(iso(today), (string)completion!["dueDate"]!);
        Assert.Equal(iso(today.AddDays(2)), (string)completion["nextDue"]!);

        var back = await OkAsync(await api.PostAsync(P($"tasks/{id}/reopen"), null));
        Assert.Equal(iso(today), (string)back["dueDate"]!);
        Assert.Empty(back["completions"]!.AsArray());

        // a plain task is completed, with its sub-task
        var plain = await OkAsync(await api.PostJsonAsync(P("tasks"), new { content = "Koffer" }), HttpStatusCode.Created);
        var sub = await OkAsync(await api.PostJsonAsync(P("tasks"), new { content = "Socken", parentId = (string)plain["id"]! }), HttpStatusCode.Created);
        Assert.Equal((string)plain["id"]!, (string)sub["parentId"]!);
        var completed = await OkAsync(await api.PostAsync(P($"tasks/{(string)plain["id"]!}/complete"), null));
        Assert.True((bool)completed["isCompleted"]!);
        Assert.NotNull(completed["completedAt"]);
        var feed = await OkAsync(await api.GetAsync(P("changes")));
        Assert.True((bool)feed["tasks"]!.AsArray().Single(t => (string)t!["id"]! == (string)sub["id"]!)!["isCompleted"]!);

        var older = await OkAsync(await api.GetAsync(P("tasks/completed?before=" + Uri.EscapeDataString(DateTimeOffset.UtcNow.AddMinutes(1).ToString("O")))));
        Assert.Contains(older.AsArray(), t => (string)t!["id"]! == (string)plain["id"]!);

        // reopen of what cannot be taken back
        Assert.Equal(HttpStatusCode.Conflict, (await api.PostAsync(P($"tasks/{id}/reopen"), null)).StatusCode);
    }

    [DbFact]
    public async Task A_patch_changes_only_what_it_names_and_null_clears()
    {
        var (_, api, _) = await PersonAsync("anna6@example.com", "Anna");
        var project = await OkAsync(await api.PostJsonAsync(P("projects"), new { name = "Garten", sections = new[] { new { name = "Beet" } } }), HttpStatusCode.Created);
        var section = (string)project["sections"]![0]!["id"]!;
        var label = await OkAsync(await api.PostJsonAsync(P("labels"), new { name = "draußen" }), HttpStatusCode.Created);
        var task = await OkAsync(await api.PostJsonAsync(P("tasks"), new
        {
            content = "Rasen mähen", description = "vorne und hinten", priority = 2, dueDate = "2026-12-12", dueTime = "09:30", recurrence = "w:1",
            labels = new[] { (string)label["id"]! },
        }), HttpStatusCode.Created);
        var id = (string)task["id"]!;
        Assert.Equal("09:30", (string)task["dueTime"]!);
        Assert.Single(task["labels"]!.AsArray());

        var moved = await OkAsync(await api.PatchJsonAsync(P($"tasks/{id}"), new { projectId = (string)project["id"]!, sectionId = section, description = (string?)null }));
        Assert.Equal((string)project["id"]!, (string)moved["projectId"]!);
        Assert.Equal(section, (string)moved["sectionId"]!);
        Assert.Null(moved["description"]);
        Assert.Equal("Rasen mähen", (string)moved["content"]!);
        Assert.Equal(2, (int)moved["priority"]!);
        Assert.Equal("w:1", (string)moved["recurrence"]!);
        Assert.Single(moved["labels"]!.AsArray());

        var cleared = await OkAsync(await api.PatchJsonAsync(P($"tasks/{id}"), new { dueDate = (string?)null, labels = Array.Empty<string>(), labelNames = new[] { "neu" } }));
        Assert.Null(cleared["dueDate"]);
        Assert.Null(cleared["dueTime"]);
        Assert.Null(cleared["recurrence"]);
        var newLabel = Assert.Single(cleared["labels"]!.AsArray());
        Assert.NotEqual((string)label["id"]!, (string)newLabel!);

        var bad = await api.PatchJsonAsync(P($"tasks/{id}"), new { priority = 7 });
        Assert.Equal(HttpStatusCode.UnprocessableEntity, bad.StatusCode);
        var error = await AppKit.ReadAsync(bad);
        Assert.Equal("invalid", (string)error["error"]!);
        Assert.Equal("priority", (string)error["field"]!);
        Assert.False(string.IsNullOrEmpty((string?)error["message"]));
        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await api.PatchJsonAsync(P($"tasks/{id}"), new { content = "" })).StatusCode);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await api.PatchJsonAsync(P($"tasks/{id}"), new { sectionId = "999999" })).StatusCode);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await api.PatchJsonAsync(P($"tasks/{id}"), new { dueDate = "morgen" })).StatusCode);

        // unknown fields are ignored, the section goes and its tasks stay
        var renamed = await OkAsync(await api.PatchJsonAsync(P($"tasks/{id}"), new { content = "Rasen mähen!", formatVersion = 1, somethingNew = new { a = 1 } }));
        Assert.Equal("Rasen mähen!", (string)renamed["content"]!);
        var afterSection = await OkAsync(await api.DeleteAsync(P($"sections/{section}")));
        Assert.Empty(afterSection["sections"]!.AsArray());
        var feed = await OkAsync(await api.GetAsync(P("changes")));
        var still = feed["tasks"]!.AsArray().Single(t => (string)t!["id"]! == id)!;
        Assert.Null(still["sectionId"]);

        // the inbox stays
        var inbox = feed["projects"]!.AsArray().Single(p => (bool)p!["isInbox"]!)!;
        var deleteInbox = await api.DeleteAsync(P($"projects/{(string)inbox["id"]!}"));
        Assert.Equal(HttpStatusCode.Conflict, deleteInbox.StatusCode);
        Assert.Equal("inbox", (string)(await AppKit.ReadAsync(deleteInbox))["error"]!);

        // reorder and delete with sub-tasks
        var a = await OkAsync(await api.PostJsonAsync(P("tasks"), new { content = "A" }), HttpStatusCode.Created);
        var b = await OkAsync(await api.PostJsonAsync(P("tasks"), new { content = "B" }), HttpStatusCode.Created);
        var child = await OkAsync(await api.PostJsonAsync(P("tasks"), new { content = "B1", parentId = (string)b["id"]! }), HttpStatusCode.Created);
        Assert.Equal(HttpStatusCode.NoContent, (await api.PostJsonAsync(P("tasks/reorder"), new { ids = new[] { (string)b["id"]!, (string)a["id"]! } })).StatusCode);
        var ordered = (await OkAsync(await api.GetAsync(P("changes"))))["tasks"]!.AsArray();
        Assert.True((int)ordered.Single(t => (string)t!["id"]! == (string)b["id"]!)!["sortOrder"]! < (int)ordered.Single(t => (string)t!["id"]! == (string)a["id"]!)!["sortOrder"]!);
        Assert.Equal(HttpStatusCode.NoContent, (await api.DeleteAsync(P($"tasks/{(string)b["id"]!}"))).StatusCode);
        Assert.DoesNotContain((await OkAsync(await api.GetAsync(P("changes"))))["tasks"]!.AsArray(), t => (string)t!["id"]! == (string)child["id"]!);
    }

    [DbFact]
    public async Task An_app_hears_a_change_made_elsewhere()
    {
        var (userId, browser) = await kit.PersonAsync("anna7@example.com", "Anna");
        var listener = kit.Client(await kit.TokenAsync(browser, "thixdo", "LISTENER"));
        var writer = kit.Client(await kit.TokenAsync(browser, "thixdo-ios", "WRITER"));

        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        using var response = await listener.SendAsync(new HttpRequestMessage(HttpMethod.Get, P("events")), HttpCompletionOption.ResponseHeadersRead, cts.Token);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("text/event-stream", response.Content.Headers.ContentType?.MediaType);
        using var reader = new StreamReader(await response.Content.ReadAsStreamAsync(cts.Token));
        Assert.Equal("retry: 5000", await reader.ReadLineAsync(cts.Token));

        await OkAsync(await writer.PostJsonAsync(P("tasks"), new { content = "Neu vom Handy" }), HttpStatusCode.Created);
        string? line;
        do
        {
            line = await reader.ReadLineAsync(cts.Token);
        }
        while (line is not null && !line.StartsWith("event:", StringComparison.Ordinal));

        Assert.Equal("event: changed", line);
        Assert.True(userId > 0);
    }
}
