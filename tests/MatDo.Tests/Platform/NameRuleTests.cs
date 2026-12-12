using System.Net;
using System.Text.Json.Nodes;
using MatDo.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace MatDo.Tests.Platform;

/// <summary>
/// Names on a real database: a second project of the same name (case-insensitive) is refused among a person's own projects and within a team, on the page
/// and in the API for apps (422, field <c>name</c>); a second section of the same name in a project too; the order of the sections moves up and down.
/// </summary>
public sealed class NameRuleTests(MatDoFactory site) : IClassFixture<MatDoFactory>
{
    private readonly AppKit kit = new(site);

    private static string P(string path) => AppKit.Prefix + path;

    private static async Task<JsonNode> OkAsync(HttpResponseMessage response, HttpStatusCode status = HttpStatusCode.OK)
    {
        var text = await response.Content.ReadAsStringAsync();
        Assert.True(response.StatusCode == status, $"{(int)response.StatusCode}: {text}");
        return JsonNode.Parse(text)!;
    }

    private static async Task<string> FieldOf422Async(HttpResponseMessage response)
    {
        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
        return (string)(await AppKit.ReadAsync(response))["field"]!;
    }

    [DbFact]
    public async Task A_second_project_of_the_same_name_is_refused_among_the_own_ones_and_within_a_team()
    {
        var (_, browser) = await kit.PersonAsync("nr-anna1@example.com", "Anna");
        var api = kit.Client(await kit.TokenAsync(browser, "thixdo", "ANNA-PC"));
        var (_, benBrowser) = await kit.PersonAsync("nr-ben1@example.com", "Ben");
        var ben = kit.Client(await kit.TokenAsync(benBrowser, "thixdo", "BEN-PC"));

        var garden = (string)(await OkAsync(await api.PostJsonAsync(P("projects"), new { name = "Garten" }), HttpStatusCode.Created))["id"]!;
        Assert.Equal("name", await FieldOf422Async(await api.PostJsonAsync(P("projects"), new { name = "garten" })));
        var house = (string)(await OkAsync(await api.PostJsonAsync(P("projects"), new { name = "Haus" }), HttpStatusCode.Created))["id"]!;
        Assert.Equal("name", await FieldOf422Async(await api.PatchJsonAsync(P($"projects/{house}"), new { name = "GARTEN" })));
        await OkAsync(await api.PatchJsonAsync(P($"projects/{garden}"), new { name = "Garten", color = "#299438" }));   // its own name again
        await OkAsync(await ben.PostJsonAsync(P("projects"), new { name = "Garten" }), HttpStatusCode.Created);           // another person's

        // a team: the same name as a personal project is fine, twice in the team is not
        var team = (string)(await OkAsync(await api.PostJsonAsync(P("teams"), new { name = "WG" }), HttpStatusCode.Created))["id"]!;
        await OkAsync(await api.PostJsonAsync(P($"teams/{team}/members"), new { email = "nr-ben1@example.com" }), HttpStatusCode.Created);
        await OkAsync(await api.PostJsonAsync(P("projects"), new { name = "Garten", teamId = team }), HttpStatusCode.Created);
        Assert.Equal("name", await FieldOf422Async(await ben.PostJsonAsync(P("projects"), new { name = "garten", teamId = team })));
        Assert.Equal("name", await FieldOf422Async(await api.PatchJsonAsync(P($"projects/{house}"), new { teamId = team, name = "Garten" })));

        // the page: the message at the field of the name, nothing made
        var html = await (await browser.GetAsync("/Projects/Edit")).Content.ReadAsStringAsync();
        var form = PageForm.Read(html, "name=\"Name\"");
        form["Name"] = " GARTEN ";
        form["__RequestVerificationToken"] = Browser.Antiforgery(html);
        var refused = await browser.PostAsync("/Projects/Edit", form);
        Assert.Equal(HttpStatusCode.OK, refused.StatusCode);
        Assert.Contains("Garten", System.Net.WebUtility.HtmlDecode(await refused.Content.ReadAsStringAsync()));
        Assert.Equal(1, await kit.WithAsync(s => s.GetRequiredService<MatDoDb>().Projects.CountAsync(p => p.Name.ToLower() == "garten" && p.TeamId == null && p.Owner!.Email == "nr-anna1@example.com")));
    }

    [DbFact]
    public async Task A_second_section_of_the_same_name_is_refused_and_the_order_moves_up_and_down()
    {
        var (_, browser) = await kit.PersonAsync("nr-anna2@example.com", "Anna");
        var api = kit.Client(await kit.TokenAsync(browser, "thixdo", "ANNA-PC"));
        Assert.Equal("sections", await FieldOf422Async(await api.PostJsonAsync(P("projects"), new { name = "Doppelt", sections = new[] { "A", "a" } })));
        var project = await OkAsync(await api.PostJsonAsync(P("projects"), new { name = "Küche", sections = new[] { "Offen", "Fertig", "Später" } }), HttpStatusCode.Created);
        var pid = (string)project["id"]!;
        var open = (string)project["sections"]![0]!["id"]!;
        Assert.Equal("name", await FieldOf422Async(await api.PostJsonAsync(P($"projects/{pid}/sections"), new { name = "offen" })));
        Assert.Equal("name", await FieldOf422Async(await api.PatchJsonAsync(P($"sections/{open}"), new { name = "FERTIG" })));
        await OkAsync(await api.PatchJsonAsync(P($"sections/{open}"), new { name = "OFFEN" }));    // its own name, written otherwise

        // the project page: a new section of a name the project has is not made
        var view = await (await browser.GetAsync($"/Projects/View?id={pid}")).Content.ReadAsStringAsync();
        await browser.PostAsync($"/Projects/View?id={pid}&handler=AddSection", new Dictionary<string, string> { ["__RequestVerificationToken"] = Browser.Antiforgery(view), ["SectionName"] = "später" });
        Assert.Equal(3, await kit.WithAsync(s => s.GetRequiredService<MatDoDb>().Sections.CountAsync(x => x.ProjectId == long.Parse(pid))));

        // the page of a section: a taken name stays at the field; the order moves one step at a time
        var html = await (await browser.GetAsync($"/Sections/Edit?id={open}")).Content.ReadAsStringAsync();
        Assert.DoesNotContain("name=\"SortOrder\"", html);
        var refused = await browser.PostAsync($"/Sections/Edit?id={open}", new Dictionary<string, string> { ["__RequestVerificationToken"] = Browser.Antiforgery(html), ["Name"] = "fertig" });
        Assert.Equal(HttpStatusCode.OK, refused.StatusCode);

        var moved = await browser.PostAsync($"/Sections/Edit?id={open}&handler=Move", new Dictionary<string, string> { ["__RequestVerificationToken"] = Browser.Antiforgery(html), ["by"] = "1" });
        Assert.Equal(HttpStatusCode.Redirect, moved.StatusCode);
        Assert.Equal(["Fertig", "OFFEN", "Später"], await NamesAsync(pid));
        await browser.PostAsync($"/Sections/Edit?id={open}&handler=Move", new Dictionary<string, string> { ["__RequestVerificationToken"] = Browser.Antiforgery(html), ["by"] = "1" });
        await browser.PostAsync($"/Sections/Edit?id={open}&handler=Move", new Dictionary<string, string> { ["__RequestVerificationToken"] = Browser.Antiforgery(html), ["by"] = "1" });
        Assert.Equal(["Fertig", "Später", "OFFEN"], await NamesAsync(pid));
        await browser.PostAsync($"/Sections/Edit?id={open}&handler=Move", new Dictionary<string, string> { ["__RequestVerificationToken"] = Browser.Antiforgery(html), ["by"] = "-1" });
        Assert.Equal(["Fertig", "OFFEN", "Später"], await NamesAsync(pid));
    }

    private Task<List<string>> NamesAsync(string projectId) => kit.WithAsync(s => s.GetRequiredService<MatDoDb>().Sections
        .Where(x => x.ProjectId == long.Parse(projectId)).OrderBy(x => x.SortOrder).ThenBy(x => x.Id).Select(x => x.Name).ToListAsync());
}
