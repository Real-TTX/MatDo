using System.Net;
using System.Text.Json.Nodes;

namespace MatDo.Tests.Platform;

/// <summary>
/// Teams in the API for apps on a real database: an owner makes a team, renames it (the projects bring the new name), adds a member by address, changes roles;
/// a member cannot manage it but can leave, the last owner cannot; a project goes into a team (<c>teamId</c>), its tasks are assigned and rotate (the
/// "Putzplan"), the plan of a week; a project that leaves the team loses assignees and rotation; deleting a team keeps its projects.
/// </summary>
public sealed class AppTeamsTests(MatDoFactory site) : IClassFixture<MatDoFactory>
{
    private readonly AppKit kit = new(site);

    private async Task<(long UserId, HttpClient Api)> PersonAsync(string email, string name)
    {
        var (id, browser) = await kit.PersonAsync(email, name);
        var token = await kit.TokenAsync(browser, "matdo-ios", name.ToUpperInvariant() + "-IPHONE");
        return (id, kit.Client(token));
    }

    private static string P(string path) => AppKit.Prefix + path;

    private static async Task<JsonNode> OkAsync(HttpResponseMessage response, HttpStatusCode status = HttpStatusCode.OK)
    {
        var text = await response.Content.ReadAsStringAsync();
        Assert.True(response.StatusCode == status, $"{(int)response.StatusCode}: {text}");
        return JsonNode.Parse(text)!;
    }

    private static async Task FailsAsync(HttpResponseMessage response, HttpStatusCode status, string? field = null)
    {
        var text = await response.Content.ReadAsStringAsync();
        Assert.True(response.StatusCode == status, $"{(int)response.StatusCode}: {text}");
        if (field is not null)
        {
            Assert.Equal(field, (string)JsonNode.Parse(text)!["field"]!);
        }
    }

    private static JsonNode Task(JsonNode feed, string id) => feed["tasks"]!.AsArray().Single(t => (string)t!["id"]! == id)!;

    [DbFact]
    public async Task An_owner_manages_a_team_and_its_members_and_a_member_can_only_leave()
    {
        var (annaId, anna) = await PersonAsync("t-anna1@example.com", "Anna");
        var (benId, ben) = await PersonAsync("t-ben1@example.com", "Ben");
        var (_, cleo) = await PersonAsync("t-cleo1@example.com", "Cleo");

        Assert.Contains("teamAdmin", (await OkAsync(await anna.GetAsync(P("me"))))["features"]!.AsArray().Select(f => (string)f!));
        var team = await OkAsync(await anna.PostJsonAsync(P("teams"), new { name = "WG", description = "Küche und Bad", color = "#299438" }), HttpStatusCode.Created);
        var tid = (string)team["id"]!;
        Assert.Equal("owner", (string)team["role"]!);
        Assert.Equal(1, (int)team["members"]!);
        await FailsAsync(await anna.PostJsonAsync(P("teams"), new { name = " " }), HttpStatusCode.UnprocessableEntity, "name");

        // the same answer for an address without an account and one already in the team
        await FailsAsync(await anna.PostJsonAsync(P($"teams/{tid}/members"), new { email = "nobody@example.com" }), HttpStatusCode.UnprocessableEntity, "email");
        var members = await OkAsync(await anna.PostJsonAsync(P($"teams/{tid}/members"), new { email = "t-ben1@example.com" }), HttpStatusCode.Created);
        Assert.Equal(2, members.AsArray().Count);
        await FailsAsync(await anna.PostJsonAsync(P($"teams/{tid}/members"), new { email = "t-ben1@example.com" }), HttpStatusCode.UnprocessableEntity, "email");

        var benMember = members.AsArray().Single(m => (string)m!["userId"]! == benId.ToString())!;
        var annaMember = members.AsArray().Single(m => (bool)m!["isMe"]!)!;
        Assert.Equal(annaId.ToString(), (string)annaMember["userId"]!);
        Assert.Equal("member", (string)benMember["role"]!);

        // Ben sees the team, Cleo does not; Ben may not manage it
        Assert.Equal("member", (string)(await OkAsync(await ben.GetAsync(P("teams")))).AsArray().Single()!["role"]!);
        Assert.Empty((await OkAsync(await cleo.GetAsync(P("teams")))).AsArray());
        await FailsAsync(await cleo.GetAsync(P($"teams/{tid}/members")), HttpStatusCode.NotFound);
        await FailsAsync(await cleo.PatchJsonAsync(P($"teams/{tid}"), new { name = "Meins" }), HttpStatusCode.NotFound);
        await FailsAsync(await ben.PatchJsonAsync(P($"teams/{tid}"), new { name = "Bens WG" }), HttpStatusCode.Forbidden);
        await FailsAsync(await ben.PostJsonAsync(P($"teams/{tid}/members"), new { email = "t-cleo1@example.com" }), HttpStatusCode.Forbidden);
        await FailsAsync(await ben.DeleteAsync(P($"teams/{tid}/members/{(string)annaMember["id"]!}")), HttpStatusCode.Forbidden);
        await FailsAsync(await ben.DeleteAsync(P($"teams/{tid}")), HttpStatusCode.Forbidden);

        // a project of the team: Ben sees it; a new name of the team comes with it
        var project = await OkAsync(await anna.PostJsonAsync(P("projects"), new { name = "Haushalt", teamId = tid }), HttpStatusCode.Created);
        Assert.Equal(tid, (string)project["teamId"]!);
        var benFeed = await OkAsync(await ben.GetAsync(P("changes")));
        Assert.Contains(benFeed["projects"]!.AsArray(), p => (string)p!["id"]! == (string)project["id"]!);
        var renamed = await OkAsync(await anna.PatchJsonAsync(P($"teams/{tid}"), new { name = "WG Lindenstraße" }));
        Assert.Equal("WG Lindenstraße", (string)renamed["name"]!);
        var since = await OkAsync(await ben.GetAsync(P("changes?since=" + Uri.EscapeDataString((string)benFeed["cursor"]!))));
        Assert.Equal("WG Lindenstraße", (string)since["projects"]!.AsArray().Single(p => (string)p!["id"]! == (string)project["id"]!)!["teamName"]!);

        // roles: the last owner cannot step down or leave
        await FailsAsync(await anna.PatchJsonAsync(P($"teams/{tid}/members/{(string)annaMember["id"]!}"), new { role = "member" }), HttpStatusCode.UnprocessableEntity, "role");
        await FailsAsync(await anna.DeleteAsync(P($"teams/{tid}/members/{(string)annaMember["id"]!}")), HttpStatusCode.Conflict);
        var promoted = await OkAsync(await anna.PatchJsonAsync(P($"teams/{tid}/members/{(string)benMember["id"]!}"), new { role = "owner" }));
        Assert.Equal("owner", (string)promoted.AsArray().Single(m => (string)m!["userId"]! == benId.ToString())!["role"]!);
        await FailsAsync(await anna.PatchJsonAsync(P($"teams/{tid}/members/{(string)benMember["id"]!}"), new { role = "king" }), HttpStatusCode.UnprocessableEntity, "role");

        // Anna leaves; Ben deletes the team and keeps its project
        Assert.Equal(HttpStatusCode.NoContent, (await anna.DeleteAsync(P($"teams/{tid}/members/{(string)annaMember["id"]!}"))).StatusCode);
        Assert.Empty((await OkAsync(await anna.GetAsync(P("teams")))).AsArray());
        Assert.Equal(HttpStatusCode.NoContent, (await ben.DeleteAsync(P($"teams/{tid}"))).StatusCode);
        var full = await OkAsync(await ben.GetAsync(P("changes")));
        var kept = full["projects"]!.AsArray().Single(p => (string)p!["id"]! == (string)project["id"]!)!;
        Assert.Null(kept["teamId"]?.GetValue<string>());
    }

    [DbFact]
    public async Task A_team_task_is_assigned_rotates_shows_in_the_plan_and_loses_both_when_its_project_leaves_the_team()
    {
        var (annaId, anna) = await PersonAsync("t-anna2@example.com", "Anna");
        var (benId, ben) = await PersonAsync("t-ben2@example.com", "Ben");
        var tid = (string)(await OkAsync(await anna.PostJsonAsync(P("teams"), new { name = "Familie" }), HttpStatusCode.Created))["id"]!;
        await OkAsync(await anna.PostJsonAsync(P($"teams/{tid}/members"), new { email = "t-ben2@example.com" }), HttpStatusCode.Created);

        // a personal project goes into the team (PATCH teamId); a team of others is not one to choose
        var pid = (string)(await OkAsync(await anna.PostJsonAsync(P("projects"), new { name = "Putzen" }), HttpStatusCode.Created))["id"]!;
        var personalTask = (string)(await OkAsync(await anna.PostJsonAsync(P("tasks"), new { content = "Fenster", projectId = pid }), HttpStatusCode.Created))["id"]!;
        await FailsAsync(await anna.PatchJsonAsync(P($"tasks/{personalTask}"), new { rotation = new[] { annaId.ToString() } }), HttpStatusCode.UnprocessableEntity, "rotation");
        await FailsAsync(await anna.PatchJsonAsync(P($"projects/{pid}"), new { teamId = "999999" }), HttpStatusCode.UnprocessableEntity, "teamId");
        Assert.Equal(tid, (string)(await OkAsync(await anna.PatchJsonAsync(P($"projects/{pid}"), new { teamId = tid })))["teamId"]!);
        var members = (await OkAsync(await anna.GetAsync(P($"projects/{pid}/members")))).AsArray();
        Assert.Equal(2, members.Count);

        // a weekly task that rotates: Anna, then Ben
        var monday = MatDo.Services.Apps.AppTeamService.MondayOf(DateOnly.FromDateTime(DateTime.UtcNow));
        var task = await OkAsync(await anna.PostJsonAsync(P("tasks"), new { content = "Bad putzen", projectId = pid, dueDate = monday.AddDays(2).ToString("yyyy-MM-dd"), recurrence = "w:1" }), HttpStatusCode.Created);
        var id = (string)task["id"]!;
        await FailsAsync(await anna.PatchJsonAsync(P($"tasks/{id}"), new { rotation = new[] { "999999" } }), HttpStatusCode.UnprocessableEntity, "rotation");
        var rotating = await OkAsync(await anna.PatchJsonAsync(P($"tasks/{id}"), new { rotation = new[] { annaId.ToString(), benId.ToString() } }));
        Assert.Equal([annaId.ToString(), benId.ToString()], rotating["rotation"]!.AsArray().Select(x => (string)x!));
        Assert.Equal(annaId.ToString(), (string)rotating["assigneeId"]!);
        Assert.Equal("Anna", (string)rotating["assigneeName"]!);

        // the plan of this week: Anna's turn; of next week: Ben's
        var plan = await OkAsync(await ben.GetAsync(P($"teams/{tid}/plan")));
        Assert.True((bool)plan["anyPlan"]!);
        Assert.Equal(monday.ToString("yyyy-MM-dd"), (string)plan["weekStart"]!);
        var slot = plan["entries"]!.AsArray().Single()!;
        Assert.Equal(annaId.ToString(), (string)slot["assigneeId"]!);
        Assert.True((bool)slot["isNext"]!);
        var next = await OkAsync(await ben.GetAsync(P($"teams/{tid}/plan?from={monday.AddDays(9):yyyy-MM-dd}")));
        Assert.Equal(benId.ToString(), (string)next["entries"]!.AsArray().Single()!["assigneeId"]!);
        await FailsAsync(await ben.GetAsync(P($"teams/{tid}/plan?from=morgen")), HttpStatusCode.UnprocessableEntity, "from");

        // checked off: Ben's turn, the history says who did it
        var done = await OkAsync(await ben.PostAsync(P($"tasks/{id}/complete"), null));
        Assert.Equal(benId.ToString(), (string)done["assigneeId"]!);
        Assert.Equal("Ben", (string)done["completions"]!.AsArray().First()!["by"]!);

        // comments name their author
        var commented = await OkAsync(await ben.PostJsonAsync(P($"tasks/{id}/comments"), new { text = "Erledigt, Spiegel auch" }));
        Assert.Equal(benId.ToString(), (string)commented["comments"]!.AsArray().Last()!["authorId"]!);

        // the project leaves the team: no assignee, no rotation – and the feed of Anna says so
        var feed = await OkAsync(await anna.GetAsync(P("changes")));
        await OkAsync(await anna.PatchJsonAsync(P($"projects/{pid}"), new { teamId = (string?)null }));
        var after = await OkAsync(await anna.GetAsync(P("changes?since=" + Uri.EscapeDataString((string)feed["cursor"]!))));
        var changed = Task(after, id);
        Assert.Null(changed["assigneeId"]?.GetValue<string>());
        Assert.Empty(changed["rotation"]!.AsArray());
    }
}
