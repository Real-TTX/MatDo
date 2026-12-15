using System.Net;
using System.Net.Http.Headers;
using System.Text.Json.Nodes;
using MatDo.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using AttachmentRules = MatDo.Domain.Records.AttachmentRules;

namespace MatDo.Tests.Platform;

/// <summary>
/// Attachments (ThixDo docs/ATTACHMENTS.md) on a real database: the API for apps takes the bytes of a file and answers the task with its attachments, the feed
/// carries them, a download is the same bytes as a download that never runs as a page, the limits answer 413/422/507, another person sees nothing (404), a
/// member of a team sees and downloads but removes only their own (403), <c>me</c> names the feature and the limits; the task page lists them, the browser API
/// takes a file and the page removes it.
/// </summary>
public sealed class AttachmentTests(MatDoFactory site) : IClassFixture<MatDoFactory>
{
    private readonly AppKit kit = new(site);

    private async Task<(long UserId, HttpClient Api, Browser Browser)> PersonAsync(string email, string name)
    {
        var (id, browser) = await kit.PersonAsync(email, name);
        var token = await kit.TokenAsync(browser, "thixdo", name.ToUpperInvariant() + "-PC");
        return (id, kit.Client(token), browser);
    }

    private static string P(string path) => AppKit.Prefix + path;

    private static async Task<JsonNode> OkAsync(HttpResponseMessage response, HttpStatusCode status = HttpStatusCode.OK)
    {
        var text = await response.Content.ReadAsStringAsync();
        Assert.True(response.StatusCode == status, $"{(int)response.StatusCode}: {text}");
        return JsonNode.Parse(text)!;
    }

    private static ByteArrayContent Bytes(byte[] bytes)
    {
        var content = new ByteArrayContent(bytes);
        content.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");
        return content;
    }

    private static Task<HttpResponseMessage> AttachAsync(HttpClient api, string taskId, string name, byte[] bytes)
        => api.PostAsync(P($"tasks/{taskId}/attachments?name={Uri.EscapeDataString(name)}"), Bytes(bytes));

    private static async Task FailsAsync(HttpResponseMessage response, HttpStatusCode status, string error, string? field = null)
    {
        var body = await OkAsync(response, status);
        Assert.Equal(error, (string)body["error"]!);
        if (field is not null)
        {
            Assert.Equal(field, (string)body["field"]!);
        }
    }

    [DbFact]
    public async Task A_file_goes_up_comes_back_in_the_feed_and_down_as_the_same_bytes_and_goes()
    {
        var (_, anna, _) = await PersonAsync("att-anna1@example.com", "Anna");
        var (_, ben, _) = await PersonAsync("att-ben1@example.com", "Ben");
        var me = await OkAsync(await anna.GetAsync(P("me")));
        Assert.Contains("attachments", me["features"]!.AsArray().Select(f => (string)f!));
        Assert.Equal(AttachmentRules.MaxBytes, (long)me["limits"]!["attachmentBytes"]!);
        Assert.Equal(AttachmentRules.MaxPerTask, (int)me["limits"]!["attachmentsPerTask"]!);

        var task = await OkAsync(await anna.PostJsonAsync(P("tasks"), new { content = "Angebot schreiben" }), HttpStatusCode.Created);
        var tid = (string)task["id"]!;
        Assert.Empty(task["attachments"]!.AsArray());
        var pdf = Enumerable.Range(0, 5000).Select(i => (byte)(i % 251)).ToArray();
        var withFile = await OkAsync(await AttachAsync(anna, tid, "Angebot: Becker.pdf", pdf), HttpStatusCode.Created);
        var attachment = withFile["attachments"]!.AsArray().Single()!;
        Assert.Equal("Angebot Becker.pdf", (string)attachment["name"]!);
        Assert.Equal(5000, (long)attachment["size"]!);
        Assert.Equal("application/pdf", (string)attachment["contentType"]!);
        Assert.Equal("Anna", (string)attachment["createdBy"]!);
        var aid = (string)attachment["id"]!;

        var feed = await OkAsync(await anna.GetAsync(P("changes")));
        Assert.Equal(aid, (string)feed["tasks"]!.AsArray().Single(t => (string)t!["id"]! == tid)!["attachments"]![0]!["id"]!);

        var download = await anna.GetAsync(P($"attachments/{aid}"));
        Assert.Equal(HttpStatusCode.OK, download.StatusCode);
        Assert.Equal(pdf, await download.Content.ReadAsByteArrayAsync());
        Assert.Equal("attachment", download.Content.Headers.ContentDisposition!.DispositionType);
        Assert.Equal("nosniff", download.Headers.GetValues("X-Content-Type-Options").Single());

        // a page never runs as one of MatDo
        var page = await OkAsync(await AttachAsync(anna, tid, "seite.html", "<script>alert(1)</script>"u8.ToArray()), HttpStatusCode.Created);
        var pageId = (string)page["attachments"]!.AsArray().Single(a => (string)a!["name"]! == "seite.html")!["id"]!;
        Assert.Equal("application/octet-stream", (await anna.GetAsync(P($"attachments/{pageId}"))).Content.Headers.ContentType!.MediaType);

        // another person: nothing
        Assert.Equal(HttpStatusCode.NotFound, (await ben.GetAsync(P($"attachments/{aid}"))).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await AttachAsync(ben, tid, "x.txt", [1])).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await ben.DeleteAsync(P($"attachments/{aid}"))).StatusCode);

        var removed = await OkAsync(await anna.DeleteAsync(P($"attachments/{aid}")));
        Assert.Single(removed["attachments"]!.AsArray());
        Assert.Equal(HttpStatusCode.NotFound, (await anna.GetAsync(P($"attachments/{aid}"))).StatusCode);
        Assert.False(await kit.WithAsync(s => s.GetRequiredService<MatDoDb>().AttachmentContents.AnyAsync(c => c.Id == long.Parse(aid))));
        var since = await OkAsync(await anna.GetAsync(P($"changes?since={Uri.EscapeDataString((string)feed["cursor"]!)}")));
        Assert.Single(since["tasks"]!.AsArray().Single(t => (string)t!["id"]! == tid)!["attachments"]!.AsArray());
    }

    [DbFact]
    public async Task The_limits_answer_with_their_reason()
    {
        var (annaId, anna, _) = await PersonAsync("att-anna2@example.com", "Anna");
        var tid = (string)(await OkAsync(await anna.PostJsonAsync(P("tasks"), new { content = "Belege" }), HttpStatusCode.Created))["id"]!;

        await FailsAsync(await AttachAsync(anna, tid, "setup.exe", [1, 2, 3]), HttpStatusCode.UnprocessableEntity, "invalid", "name");
        await FailsAsync(await AttachAsync(anna, tid, "leer.txt", []), HttpStatusCode.UnprocessableEntity, "invalid", "body");
        await FailsAsync(await AttachAsync(anna, tid, "Video.mp4", new byte[AttachmentRules.MaxBytes + 1]), HttpStatusCode.RequestEntityTooLarge, "too_large");

        // a task that carries the most already, a person whose attachments fill their room
        var task = long.Parse(tid);
        await kit.WithAsync(async s =>
        {
            var db = s.GetRequiredService<MatDoDb>();
            for (var i = 0; i < AttachmentRules.MaxPerTask; i++)
            {
                db.Attachments.Add(new TaskAttachment { TaskId = task, AuthorId = annaId, Name = $"{i}.txt", Size = 1, Content = new TaskAttachmentContent { Bytes = [1] } });
            }

            await db.SaveChangesAsync();
        });
        await FailsAsync(await AttachAsync(anna, tid, "noch eins.txt", [1]), HttpStatusCode.UnprocessableEntity, "invalid", "attachments");

        var other = (string)(await OkAsync(await anna.PostJsonAsync(P("tasks"), new { content = "Fotos" }), HttpStatusCode.Created))["id"]!;
        await kit.WithAsync(async s =>
        {
            var db = s.GetRequiredService<MatDoDb>();
            db.Attachments.Add(new TaskAttachment { TaskId = long.Parse(other), AuthorId = annaId, Name = "groß.bin", Size = AttachmentRules.MaxBytesPerPerson - 10, Content = new TaskAttachmentContent { Bytes = [1] } });
            await db.SaveChangesAsync();
        });
        var quota = await AttachAsync(anna, other, "Foto.jpg", new byte[100]);
        await FailsAsync(quota, HttpStatusCode.InsufficientStorage, "quota");
    }

    [DbFact]
    public async Task A_member_of_a_team_sees_and_downloads_but_removes_only_their_own()
    {
        var (_, anna, _) = await PersonAsync("att-anna3@example.com", "Anna");
        var (_, ben, _) = await PersonAsync("att-ben3@example.com", "Ben");
        var team = await OkAsync(await anna.PostJsonAsync(P("teams"), new { name = "Büro" }), HttpStatusCode.Created);
        await OkAsync(await anna.PostJsonAsync(P($"teams/{(string)team["id"]!}/members"), new { email = "att-ben3@example.com" }), HttpStatusCode.Created);
        var project = await OkAsync(await anna.PostJsonAsync(P("projects"), new { name = "Kunden", teamId = (string)team["id"]! }), HttpStatusCode.Created);
        var tid = (string)(await OkAsync(await anna.PostJsonAsync(P("tasks"), new { content = "Angebot", projectId = (string)project["id"]! }), HttpStatusCode.Created))["id"]!;

        var annas = (string)(await OkAsync(await AttachAsync(anna, tid, "Preise.xlsx", [1, 2]), HttpStatusCode.Created))["attachments"]![0]!["id"]!;
        var withBens = await OkAsync(await AttachAsync(ben, tid, "Skizze.png", [3, 4, 5]), HttpStatusCode.Created);
        var bens = (string)withBens["attachments"]!.AsArray().Single(a => (string)a!["name"]! == "Skizze.png")!["id"]!;

        Assert.Equal([1, 2], await (await ben.GetAsync(P($"attachments/{annas}"))).Content.ReadAsByteArrayAsync());
        await FailsAsync(await ben.DeleteAsync(P($"attachments/{annas}")), HttpStatusCode.Forbidden, "forbidden");
        var left = await OkAsync(await ben.DeleteAsync(P($"attachments/{bens}")));
        Assert.Equal(annas, (string)left["attachments"]!.AsArray().Single()!["id"]!);
    }

    [DbFact]
    public async Task The_task_page_lists_them_the_browser_api_takes_one_and_the_page_removes_it()
    {
        var (_, anna, browser) = await PersonAsync("att-anna4@example.com", "Anna");
        var tid = (string)(await OkAsync(await anna.PostJsonAsync(P("tasks"), new { content = "Reise planen" }), HttpStatusCode.Created))["id"]!;

        var empty = await (await browser.GetAsync($"/Tasks/Edit?id={tid}")).Content.ReadAsStringAsync();
        Assert.Contains($"data-attach-task=\"{tid}\"", empty, StringComparison.Ordinal);
        Assert.Contains("No attachment yet.", empty, StringComparison.Ordinal);

        var upload = new HttpRequestMessage(HttpMethod.Post, $"/api/app/tasks/{tid}/attachments?name=Tickets.pdf") { Content = Bytes([7, 7, 7]) };
        upload.Headers.Add("X-MatDo-Request", "1");
        var created = await OkAsync(await browser.SendAsync(upload), HttpStatusCode.Created);
        var aid = (long)created["id"]!;

        var forged = new HttpRequestMessage(HttpMethod.Post, $"/api/app/tasks/{tid}/attachments?name=x.txt") { Content = Bytes([1]) };
        Assert.Equal(HttpStatusCode.BadRequest, (await browser.SendAsync(forged)).StatusCode);

        var html = await (await browser.GetAsync($"/Tasks/Edit?id={tid}")).Content.ReadAsStringAsync();
        Assert.Contains("Tickets.pdf", html, StringComparison.Ordinal);
        var file = await browser.GetAsync($"/Tasks/Edit?id={tid}&handler=File&attachmentId={aid}");
        Assert.Equal([7, 7, 7], await file.Content.ReadAsByteArrayAsync());
        Assert.Equal("attachment", file.Content.Headers.ContentDisposition!.DispositionType);

        var removed = await browser.PostAsync($"/Tasks/Edit?id={tid}&handler=DeleteAttachment&attachmentId={aid}",
            new Dictionary<string, string> { ["__RequestVerificationToken"] = Browser.Antiforgery(html) });
        Assert.Equal(HttpStatusCode.Redirect, removed.StatusCode);
        Assert.Empty((await OkAsync(await anna.GetAsync(P("changes"))))["tasks"]!.AsArray().Single(t => (string)t!["id"]! == tid)!["attachments"]!.AsArray());
    }
}
