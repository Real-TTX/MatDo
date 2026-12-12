using System.Net;
using MatDo.Data;
using MatDo.Services;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace MatDo.Tests.Platform;

/// <summary>
/// The quick add on a real database: an archived project as the default sends the task into the inbox, and the calendar of a project adds tasks on a day
/// without the script (the day's number is a link that opens the day's editor, which is open again after each task).
/// </summary>
public sealed class QuickAddFlowTests(MatDoFactory site) : IClassFixture<MatDoFactory>
{
    private readonly AppKit kit = new(site);

    [DbFact]
    public async Task An_archived_default_project_sends_the_task_into_the_inbox()
    {
        var (anna, browser) = await kit.PersonAsync("qa-anna1@example.com", "Anna");
        var (archived, open) = await kit.WithAsync(async s =>
        {
            var db = s.GetRequiredService<MatDoDb>();
            var a = new Project { OwnerId = anna, Name = "Alt", IsArchived = true };
            var o = new Project { OwnerId = anna, Name = "Neu" };
            db.Projects.AddRange(a, o);
            await db.SaveChangesAsync();
            return (a.Id, o.Id);
        });

        var (inArchived, inOpen) = await kit.WithAsync(async s =>
        {
            var quick = s.GetRequiredService<QuickAddService>();
            var person = await s.GetRequiredService<MatDoDb>().People.SingleAsync(p => p.Id == anna);
            var (a, _) = await quick.CreateAsync(person, new QuickAddInput { Text = "Akten sortieren", DefaultProjectId = archived });
            var (o, _) = await quick.CreateAsync(person, new QuickAddInput { Text = "Kisten kaufen", DefaultProjectId = open });
            return (a!, o!);
        });
        var inbox = await kit.WithAsync(s => s.GetRequiredService<ProjectService>().InboxAsync(anna));
        Assert.Equal(inbox.Id, inArchived.ProjectId);
        Assert.Equal(open, inOpen.ProjectId);

        // the page of an archived project offers the inbox as the default of its quick add dialog
        var html = await (await browser.GetAsync($"/Projects/View?id={archived}")).Content.ReadAsStringAsync();
        var dialog = html[html.IndexOf("id=\"md-qa-dialog\"", StringComparison.Ordinal)..];
        Assert.Contains($"name=\"DefaultProjectId\" value=\"{inbox.Id}\"", dialog);
    }

    [DbFact]
    public async Task The_calendar_adds_several_tasks_on_a_day_without_the_script()
    {
        var (anna, browser) = await kit.PersonAsync("qa-anna2@example.com", "Anna");
        var project = await kit.WithAsync(async s =>
        {
            var db = s.GetRequiredService<MatDoDb>();
            var p = new Project { OwnerId = anna, Name = "Urlaub", View = ProjectViews.Calendar };
            db.Projects.Add(p);
            await db.SaveChangesAsync();
            return p.Id;
        });
        var day = new DateOnly(2027, 3, 10);

        // the day's number is a link to the day with its editor
        var month = await (await browser.GetAsync($"/Projects/View?id={project}&cal=month&date=2027-03-01")).Content.ReadAsStringAsync();
        Assert.Contains($"href=\"/Projects/View?id={project}&amp;cal=month&amp;date=2027-03-01&amp;day=2027-03-10&amp;qa=qa-day#qa-day\" data-cal-day=\"2027-03-10\"", month);
        Assert.DoesNotContain("id=\"qa-day\"", month);

        var url = $"/Projects/View?id={project}&cal=month&date=2027-03-01&day=2027-03-10&qa=qa-day";
        for (var i = 1; i <= 2; i++)
        {
            var html = await (await browser.GetAsync(url)).Content.ReadAsStringAsync();
            var form = PageForm.Read(html, "id=\"qa-day-text\"");
            Assert.Equal("2027-03-10", form["DefaultDueDate"]);
            form["Text"] = $"Koffer {i}";
            form["__RequestVerificationToken"] = Browser.Antiforgery(html);
            var added = await browser.PostAsync("/Tasks/Add", form);
            Assert.Equal(HttpStatusCode.Redirect, added.StatusCode);
            url = Browser.PathOf(added.Headers.Location!);
            Assert.Contains("day=2027-03-10", url);
            Assert.Contains("qa=qa-day", url);
        }

        var dates = await kit.WithAsync(s => s.GetRequiredService<MatDoDb>().Tasks.Where(t => t.ProjectId == project).Select(t => t.DueDate).ToListAsync());
        Assert.Equal([day, day], dates);
    }
}
