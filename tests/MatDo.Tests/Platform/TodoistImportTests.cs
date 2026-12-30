using System.Net;
using System.Net.Http.Headers;
using System.Text;
using MatDo.Data;
using MatDo.Services.Import;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace MatDo.Tests.Platform;

/// <summary>The import from Todoist on a real database: the page takes the file, the projects come over, the page shows what to look at, nobody else sees it.</summary>
public sealed class TodoistImportTests(MatDoFactory site) : IClassFixture<MatDoFactory>
{
    private readonly AppKit kit = new(site);

    private static async Task<HttpResponseMessage> UploadAsync(Browser browser, string name, byte[] bytes)
    {
        var html = await (await browser.GetAsync("/Account/Import")).Content.ReadAsStringAsync();
        var file = new ByteArrayContent(bytes);
        file.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");
        return await browser.SendAsync(new HttpRequestMessage(HttpMethod.Post, "/Account/Import")
        {
            Content = new MultipartFormDataContent { { new StringContent(PageForm.Read(html, "id=\"import-form\"")["__RequestVerificationToken"]), "__RequestVerificationToken" }, { file, "upload", name } },
        });
    }

    [DbFact]
    public async Task A_backup_comes_over_with_everything_and_the_page_says_what_to_check()
    {
        var (anna, browser) = await kit.PersonAsync("ti-anna1@example.com", "Anna");
        await kit.WithAsync(async s =>
        {
            var db = s.GetRequiredService<MatDoDb>();
            var inbox = await db.Projects.SingleAsync(p => p.OwnerId == anna && p.IsInbox);
            db.Projects.Add(new Project { OwnerId = anna, Name = "haus" });
            db.Labels.Add(new Label { OwnerId = anna, Name = "Haushalt", Color = "#246fe0" });
            db.Sections.Add(new Section { ProjectId = inbox.Id, Name = "Später", SortOrder = 3 });
            db.Tasks.Add(new TaskItem { ProjectId = inbox.Id, Content = "War schon da", SortOrder = 7 });
            await db.SaveChangesAsync();
        });

        var inboxCsv = TodoistReaderTests.Header + "task,Milch,,4,1,,,every full moon,en,,,,,,\nsection,später,,,,,,,,,,,,,\ntask,Brot,,4,1,,,,,,,,,,\nsection,Neu,,,,,,,,,,,,,\n"
            + "note,Lang,,,,,,,,,,,,,\ntask,Lang,,4,1,,,,,,,,,,\nnote," + new string('x', 12000) + ",,,,Anna (1),,,,,,,,,\n";
        var done = await UploadAsync(browser, "backup.zip", TodoistReaderTests.Zip(("Haus [22].csv", TodoistReaderTests.Haus), ("Inbox [11].csv", inboxCsv), ("Fremd.csv", "a,b\n")));
        Assert.Equal(HttpStatusCode.Redirect, done.StatusCode);
        var address = Browser.PathOf(done.Headers.Location!);

        await kit.WithAsync(async s =>
        {
            var db = s.GetRequiredService<MatDoDb>();
            var haus = await db.Projects.SingleAsync(p => p.OwnerId == anna && p.Name == "Haus (2)");
            Assert.Equal("board", haus.View);
            var garden = await db.Sections.SingleAsync(x => x.ProjectId == haus.Id);
            var tasks = await db.Tasks.Include(t => t.Labels).ThenInclude(l => l.Label).Where(t => t.ProjectId == haus.Id).OrderBy(t => t.SortOrder).ToListAsync();
            Assert.Equal(["Müll rausbringen", "Beet", "Erde kaufen", "Säcke zählen", "Samen", "Versicherung"], tasks.Take(6).Select(t => t.Content));
            Assert.Equal(("w:1:1", new TimeOnly(19, 0), 1, 15), (tasks[0].Recurrence, tasks[0].DueTime!.Value, tasks[0].Priority, tasks[0].DurationMinutes!.Value));
            Assert.Equal(DayOfWeek.Monday, tasks[0].DueDate!.Value.DayOfWeek);
            Assert.Equal(["Draußen", "Haushalt"], tasks[0].Labels.Select(l => l.Label!.Name).Order());
            Assert.Equal((garden.Id, tasks[1].Id, tasks[2].Id, tasks[1].Id), (tasks[1].SectionId!.Value, tasks[2].ParentId!.Value, tasks[3].ParentId!.Value, tasks[4].ParentId!.Value));
            Assert.Equal((new DateOnly(2027, 3, 1), new DateOnly(2027, 3, 15)), (tasks[1].DueDate!.Value, tasks[1].DeadlineDate!.Value));
            Assert.Equal("y:1", tasks[5].Recurrence);
            Assert.All(tasks, t => Assert.Null(t.AssigneeId));

            // two people wrote: the comments name them; the project's own are at a task
            var bin = await db.Comments.Where(c => c.TaskId == tasks[0].Id).OrderBy(c => c.CreateDate).Select(c => c.Text).ToListAsync();
            Assert.Equal(["Anna: Siehe plan.pdf: https://files.example.com/plan.pdf", "Ben: Danke!"], bin);
            Assert.Equal("Anna: Alles rund ums Haus", (await db.Comments.SingleAsync(c => c.TaskId == tasks[6].Id)).Text);

            // the inbox is the person's, with the section it had, behind what is there; a comment too long for one is two
            var inbox = await db.Projects.SingleAsync(p => p.OwnerId == anna && p.IsInbox);
            Assert.Equal(["Später", "Neu"], await db.Sections.Where(x => x.ProjectId == inbox.Id).OrderBy(x => x.SortOrder).Select(x => x.Name).ToListAsync());
            var mine = await db.Tasks.Include(t => t.Section).Where(t => t.ProjectId == inbox.Id).OrderBy(t => t.SortOrder).ToListAsync();
            Assert.Equal([("War schon da", null), ("Milch", null), ("Brot", "Später"), ("Lang", "Neu")], mine.Take(4).Select(t => (t.Content, t.Section?.Name)));
            Assert.Null(mine[1].DueDate);
            Assert.Equal(12006, (await db.Comments.Where(c => c.TaskId == mine[3].Id).Select(c => c.Text.Length).ToListAsync()).Sum());
            Assert.Equal(2, await db.Labels.CountAsync(l => l.OwnerId == anna));
        });

        var page = await browser.GetAsync(address);
        Assert.Equal(HttpStatusCode.OK, page.StatusCode);
        var html = WebUtility.HtmlDecode(await page.Content.ReadAsStringAsync());
        Assert.Contains("every full moon", html);
        Assert.Contains("every year", html);
        Assert.Contains("Haus (2)", html);
        Assert.Contains("Fremd: ", html);

        // the result is the person's own
        var (_, ben) = await kit.PersonAsync("ti-ben1@example.com", "Ben");
        Assert.Equal(HttpStatusCode.NotFound, (await ben.GetAsync(address)).StatusCode);
    }

    [DbFact]
    public async Task What_is_no_export_is_refused_at_the_field_and_changes_nothing()
    {
        var (id, browser) = await kit.PersonAsync("ti-carl@example.com", "Carl");
        var before = await kit.WithAsync(s => s.GetRequiredService<MatDoDb>().Projects.CountAsync(p => p.OwnerId == id));
        foreach (var (name, bytes) in new[] { ("a.csv", Encoding.UTF8.GetBytes("Name;Datum\nx;y\n")), ("a.zip", Encoding.UTF8.GetBytes("PK no zip")), ("a.csv", []), ("a.csv", new byte[TodoistReader.MaxUpload + 1]) })
        {
            var refused = await UploadAsync(browser, name, bytes);
            Assert.Equal(HttpStatusCode.OK, refused.StatusCode);
            Assert.Contains("href=\"#upload\"", await refused.Content.ReadAsStringAsync());
        }

        await kit.WithAsync(async s =>
        {
            var db = s.GetRequiredService<MatDoDb>();
            Assert.Equal(before, await db.Projects.CountAsync(p => p.OwnerId == id));
            Assert.False(await db.Imports.AnyAsync(i => i.PersonId == id));
        });
    }

    [DbFact]
    public async Task The_same_file_twice_makes_projects_of_their_own_and_the_data_page_leads_here()
    {
        var (id, browser) = await kit.PersonAsync("ti-dora@example.com", "Dora");
        Assert.Contains("href=\"/Account/Import\"", await (await browser.GetAsync("/Account/Data")).Content.ReadAsStringAsync());
        for (var i = 0; i < 2; i++)
        {
            Assert.Equal(HttpStatusCode.Redirect, (await UploadAsync(browser, "Haus.csv", Encoding.UTF8.GetBytes(TodoistReaderTests.Haus))).StatusCode);
        }

        Assert.Equal(["Haus", "Haus (2)"], await kit.WithAsync(s => s.GetRequiredService<MatDoDb>().Projects.Where(p => p.OwnerId == id && !p.IsInbox).OrderBy(p => p.SortOrder).Select(p => p.Name).ToListAsync()));
    }
}
