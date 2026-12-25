using System.Globalization;
using System.Net;
using System.Text.Json.Nodes;
using MatDo.Data;
using MatDo.Services;
using MatDo.Services.Notifications;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace MatDo.Tests.Platform;

/// <summary>
/// The length of a task and the timeline of the day on a real database: the fields <c>durationMinutes</c> and <c>plannedAt</c> of the API for apps, a task
/// dragged to a time and out of the day (<c>/api/app/tasks/{id}/plan</c>) – a repeating one just this once, one of a team nobody has taken becomes the
/// person's –, its length (<c>/duration</c>), the page Today as a timeline, the page of a task, and the reminder before the time of just this occurrence.
/// </summary>
public sealed class DayTimelineTests(MatDoFactory site) : IClassFixture<MatDoFactory>
{
    private readonly AppKit kit = new(site);

    private static readonly DateOnly Today = Dates.Today("Europe/Berlin");

    private static string P(string path) => AppKit.Prefix + path;

    private static string Iso(DateOnly date) => date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    private static async Task<JsonNode> OkAsync(HttpResponseMessage response, HttpStatusCode status = HttpStatusCode.OK)
    {
        var text = await response.Content.ReadAsStringAsync();
        Assert.True(response.StatusCode == status, $"{(int)response.StatusCode}: {text}");
        return JsonNode.Parse(text)!;
    }

    private static Task<HttpResponseMessage> PostAppAsync(Browser browser, string path, object body)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, "/api/app/" + path) { Content = AppKit.Json(body) };
        request.Headers.Add("X-MatDo-Request", "1");
        return browser.SendAsync(request);
    }

    private Task<TaskItem> AddAsync(long person, TaskItem task, long? project = null) => kit.WithAsync(async s =>
    {
        var db = s.GetRequiredService<MatDoDb>();
        task.ProjectId = project ?? (await s.GetRequiredService<ProjectService>().InboxAsync(person)).Id;
        db.Tasks.Add(task);
        await db.SaveChangesAsync();
        return task;
    });

    private Task<TaskItem> ReadAsync(long id) => kit.WithAsync(s => s.GetRequiredService<MatDoDb>().Tasks.AsNoTracking().SingleAsync(t => t.Id == id));

    [DbFact]
    public async Task The_api_keeps_the_length_and_the_plan_of_just_this_occurrence()
    {
        var (_, browser) = await kit.PersonAsync("day-anna1@example.com", "Anna");
        var api = kit.Client(await kit.TokenAsync(browser, "thixdo", "ANNA-PC"));
        Assert.Contains("duration", (await OkAsync(await api.GetAsync(P("me"))))["features"]!.AsArray().Select(f => (string)f!));

        // a free time of the timeline is a default: the text wins with a time or a day of its own
        foreach (var (text, due, time) in new[] { ("Lesen", "2030-05-06", "14:00"), ("Lesen um 15 Uhr", null, "15:00"), ("Lesen am 7.5.2030", "2030-05-07", null) })
        {
            var free = await OkAsync(await api.PostJsonAsync(P("tasks/quick"), new { text, dueDate = "2030-05-06", dueTime = "14:00" }), HttpStatusCode.Created);
            Assert.Equal(time, free["dueTime"]?.GetValue<string>());
            if (due is not null)
            {
                Assert.Equal(due, free["dueDate"]?.GetValue<string>());
            }
        }

        var quick = await OkAsync(await api.PostJsonAsync(P("tasks/quick"), new { text = "Bericht heute 9-10:30" }), HttpStatusCode.Created);
        Assert.Contains("\"durationMinutes\":90", quick.ToJsonString());
        var parse = await OkAsync(await api.PostJsonAsync(P("parse"), new { text = "Telefonat 45 Min." }));
        Assert.Equal(45, (int)parse["durationMinutes"]!);
        Assert.Equal("Telefonat", (string)parse["content"]!);

        var task = await OkAsync(await api.PostJsonAsync(P("tasks"), new { content = "Laufen", dueDate = Iso(Today), dueTime = "07:00", recurrence = "d:1", durationMinutes = 30 }), HttpStatusCode.Created);
        var id = (string)task["id"]!;
        Assert.Equal(30, (int)task["durationMinutes"]!);
        Assert.Null(task["plannedAt"]);

        // moved just this once; another change leaves it, the feed names both
        var moved = await OkAsync(await api.PatchJsonAsync(P($"tasks/{id}"), new { plannedAt = Iso(Today) + "T18:15" }));
        Assert.Equal((Iso(Today) + "T18:15", "07:00"), ((string)moved["plannedAt"]!, (string)moved["dueTime"]!));
        moved = await OkAsync(await api.PatchJsonAsync(P($"tasks/{id}"), new { content = "Laufen im Park", durationMinutes = 45 }));
        Assert.Equal((Iso(Today) + "T18:15", 45), ((string)moved["plannedAt"]!, (int)moved["durationMinutes"]!));
        var feed = await OkAsync(await api.GetAsync(P("changes")));
        Assert.Equal(Iso(Today) + "T18:15", (string)feed["tasks"]!.AsArray().Single(t => (string)t!["id"]! == id)!["plannedAt"]!);

        // another date ends the plan; the length can be taken away; a task that does not repeat has no plan of its own
        moved = await OkAsync(await api.PatchJsonAsync(P($"tasks/{id}"), new { dueDate = Iso(Today.AddDays(1)), durationMinutes = (int?)null }));
        Assert.Null(moved["plannedAt"]);
        Assert.Null(moved["durationMinutes"]);
        var once = await OkAsync(await api.PostJsonAsync(P("tasks"), new { content = "Einmal", dueDate = Iso(Today), plannedAt = Iso(Today) + "T10:00" }), HttpStatusCode.Created);
        Assert.Null(once["plannedAt"]);

        foreach (var (field, body) in new (string, object)[]
        {
            ("durationMinutes", new { durationMinutes = 0 }), ("durationMinutes", new { durationMinutes = 1441 }), ("plannedAt", new { plannedAt = "18:15" }),
        })
        {
            var bad = await api.PatchJsonAsync(P($"tasks/{id}"), body);
            Assert.Equal(HttpStatusCode.UnprocessableEntity, bad.StatusCode);
            Assert.Equal(field, (string)(await AppKit.ReadAsync(bad))["field"]!);
        }
    }

    [DbFact]
    public async Task A_task_dragged_into_the_day_gets_the_time_and_a_repeating_one_only_this_once()
    {
        var (anna, browser) = await kit.PersonAsync("day-anna2@example.com", "Anna");
        var once = await AddAsync(anna, new TaskItem { Content = "Steuer", DueDate = Today.AddDays(-3), DurationMinutes = 60 });
        var daily = await AddAsync(anna, new TaskItem { Content = "Laufen", DueDate = Today, DueTime = new TimeOnly(7, 0), Recurrence = "d:1" });

        // an overdue one is on today then
        var planned = await OkAsync(await PostAppAsync(browser, $"tasks/{once.Id}/plan", new { date = Iso(Today), time = "14:30" }));
        Assert.Equal(("14:30", false, false), ((string)planned["time"]!, (bool)planned["once"]!, (bool)planned["taken"]!));
        Assert.Contains("14:30–15:30", (string)planned["dueText"]!);
        var row = await ReadAsync(once.Id);
        Assert.Equal((Today, new TimeOnly(14, 30), null), (row.DueDate!.Value, row.DueTime!.Value, row.PlannedAt));

        planned = await OkAsync(await PostAppAsync(browser, $"tasks/{daily.Id}/plan", new { date = Iso(Today), time = "18:15" }));
        Assert.True((bool)planned["once"]!);
        row = await ReadAsync(daily.Id);
        Assert.Equal((new TimeOnly(7, 0), new TimeOnly(18, 15)), (row.DueTime!.Value, row.Time!.Value));

        // the length, and out of the day again: the one has no time, the repeating one its own
        Assert.Equal(45, (int)(await OkAsync(await PostAppAsync(browser, $"tasks/{daily.Id}/duration", new { minutes = 45 })))["minutes"]!);
        Assert.Equal(HttpStatusCode.NotFound, (await PostAppAsync(browser, $"tasks/{daily.Id}/duration", new { minutes = 0 })).StatusCode);
        Assert.Null((await OkAsync(await PostAppAsync(browser, $"tasks/{once.Id}/plan", new { date = Iso(Today), time = (string?)null })))["time"]);
        Assert.Null((await ReadAsync(once.Id)).DueTime);

        // checked off: the next date is at its own time, taken back this one is at the planned time again
        await kit.WithAsync(s => s.GetRequiredService<TaskService>().CompleteAsync(anna, daily.Id, Today));
        row = await ReadAsync(daily.Id);
        Assert.Equal((Today.AddDays(1), new TimeOnly(7, 0)), (row.DueDate!.Value, row.Time!.Value));
        await kit.WithAsync(s => s.GetRequiredService<TaskService>().ReopenAsync(anna, daily.Id));
        Assert.Equal(new TimeOnly(18, 15), (await ReadAsync(daily.Id)).Time);
        planned = await OkAsync(await PostAppAsync(browser, $"tasks/{daily.Id}/plan", new { date = Iso(Today), time = (string?)null }));
        Assert.Equal(("07:00", false), ((string)planned["time"]!, (bool)planned["once"]!));

        foreach (var body in new object[] { new { date = "heute", time = "10:00" }, new { date = Iso(Today), time = "zehn" } })
        {
            Assert.Equal(HttpStatusCode.BadRequest, (await PostAppAsync(browser, $"tasks/{once.Id}/plan", body)).StatusCode);
        }

        var (_, ben) = await kit.PersonAsync("day-ben2@example.com", "Ben");
        Assert.Equal(HttpStatusCode.NotFound, (await PostAppAsync(ben, $"tasks/{once.Id}/plan", new { date = Iso(Today), time = "10:00" })).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await PostAppAsync(ben, $"tasks/{once.Id}/duration", new { minutes = 30 })).StatusCode);
    }

    [DbFact]
    public async Task A_free_task_of_a_team_becomes_the_task_of_who_plans_it()
    {
        var (_, anna) = await kit.PersonAsync("day-anna3@example.com", "Anna");
        var (benId, ben) = await kit.PersonAsync("day-ben3@example.com", "Ben");
        var api = kit.Client(await kit.TokenAsync(anna, "thixdo", "ANNA-PC"));
        var team = await OkAsync(await api.PostJsonAsync(P("teams"), new { name = "WG" }), HttpStatusCode.Created);
        await OkAsync(await api.PostJsonAsync(P($"teams/{(string)team["id"]!}/members"), new { email = "day-ben3@example.com" }), HttpStatusCode.Created);
        var project = await OkAsync(await api.PostJsonAsync(P("projects"), new { name = "Haushalt", teamId = (string)team["id"]! }), HttpStatusCode.Created);
        var task = await AddAsync(benId, new TaskItem { Content = "Küche", DueDate = Today }, long.Parse((string)project["id"]!, CultureInfo.InvariantCulture));

        // beside the day it stays everybody's
        await OkAsync(await PostAppAsync(ben, $"tasks/{task.Id}/plan", new { date = Iso(Today), time = (string?)null }));
        Assert.Null((await ReadAsync(task.Id)).AssigneeId);
        Assert.True((bool)(await OkAsync(await PostAppAsync(ben, $"tasks/{task.Id}/plan", new { date = Iso(Today), time = "17:00" })))["taken"]!);
        Assert.Equal(benId, (await ReadAsync(task.Id)).AssigneeId);
        Assert.False((bool)(await OkAsync(await PostAppAsync(anna, $"tasks/{task.Id}/plan", new { date = Iso(Today), time = "18:00" })))["taken"]!);
        Assert.Equal(benId, (await ReadAsync(task.Id)).AssigneeId);
    }

    [DbFact]
    public async Task Today_is_a_list_or_the_timeline_of_the_day()
    {
        var (anna, browser) = await kit.PersonAsync("day-anna4@example.com", "Anna");
        var open = await AddAsync(anna, new TaskItem { Content = "Einkaufen", DueDate = Today, DurationMinutes = 20 });
        var late = await AddAsync(anna, new TaskItem { Content = "Rechnung", DueDate = Today.AddDays(-1), DueTime = new TimeOnly(9, 0) });
        var timed = await AddAsync(anna, new TaskItem { Content = "Bericht", DueDate = Today, DueTime = new TimeOnly(9, 0), DurationMinutes = 90 });
        var beside = await AddAsync(anna, new TaskItem { Content = "Anruf", DueDate = Today, DueTime = new TimeOnly(9, 30) });
        await AddAsync(anna, new TaskItem { Content = "Übermorgen", DueDate = Today.AddDays(2), DueTime = new TimeOnly(9, 0) });

        var html = await (await browser.GetAsync("/Today")).Content.ReadAsStringAsync();
        Assert.DoesNotContain("data-timeline", html);
        Assert.Contains("09:00–10:30", WebUtility.HtmlDecode(html));
        var switched = await browser.PostAsync("/Today?handler=View", new Dictionary<string, string>
        {
            ["__RequestVerificationToken"] = Browser.Antiforgery(html),
            ["view"] = "timeline",
            ["returnUrl"] = "/Today",
        });
        Assert.Equal(HttpStatusCode.Redirect, switched.StatusCode);

        html = await (await browser.GetAsync("/Today")).Content.ReadAsStringAsync();
        var day = html[html.IndexOf("data-timeline=\"" + Iso(Today), StringComparison.Ordinal)..];
        var track = day.IndexOf("data-day-track", StringComparison.Ordinal);
        int At(long id) => day.IndexOf($"data-task=\"{id}\"", StringComparison.Ordinal);
        Assert.InRange(At(late.Id), 1, At(open.Id));
        Assert.InRange(At(open.Id), 1, track);
        Assert.InRange(track, 1, At(timed.Id));
        Assert.InRange(At(timed.Id), 1, At(beside.Id));
        Assert.DoesNotContain("Übermorgen", WebUtility.HtmlDecode(day));
        Assert.DoesNotContain("style=", day[..day.IndexOf("md-day__now", StringComparison.Ordinal)]); // the content security policy would drop it
    }

    [DbFact]
    public async Task The_page_of_a_task_keeps_the_plan_until_its_date_changes()
    {
        var (anna, browser) = await kit.PersonAsync("day-anna5@example.com", "Anna");
        var task = await AddAsync(anna, new TaskItem { Content = "Laufen", DueDate = Today, DueTime = new TimeOnly(7, 0), Recurrence = "d:1", PlannedAt = Today.ToDateTime(new TimeOnly(18, 15)) });

        async Task<string> SaveAsync(params (string Field, string Value)[] changes)
        {
            var html = await (await browser.GetAsync($"/Tasks/Edit?id={task.Id}")).Content.ReadAsStringAsync();
            var form = PageForm.Read(html, "id=\"task-form\"");
            form["__RequestVerificationToken"] = Browser.Antiforgery(html);
            foreach (var (field, value) in changes)
            {
                form[field] = value;
            }

            Assert.Equal(HttpStatusCode.Redirect, (await browser.PostAsync($"/Tasks/Edit?id={task.Id}", form)).StatusCode);
            return html;
        }

        Assert.Contains("18:15", await SaveAsync(("Name", "Laufen im Park"), ("Duration", "45")));
        var row = await ReadAsync(task.Id);
        Assert.Equal(("Laufen im Park", 45, new TimeOnly(18, 15)), (row.Content, row.DurationMinutes!.Value, row.Time!.Value));
        await SaveAsync(("DueTime", "08:00"));
        row = await ReadAsync(task.Id);
        Assert.Equal((null, new TimeOnly(8, 0), 45), (row.PlannedAt, row.Time!.Value, row.DurationMinutes!.Value));

        // the length in words, beside the date
        await SaveAsync(("DueText", "morgen 10-11 Uhr"));
        row = await ReadAsync(task.Id);
        Assert.Equal((Today.AddDays(1), new TimeOnly(10, 0), 60), (row.DueDate!.Value, row.DueTime!.Value, row.DurationMinutes!.Value));
    }

    [DbFact]
    public async Task A_reminder_comes_before_the_time_of_just_this_occurrence()
    {
        var (anna, _) = await kit.PersonAsync("day-anna6@example.com", "Anna");
        var daily = await AddAsync(anna, new TaskItem { Content = "Laufen", DueDate = Today, DueTime = new TimeOnly(7, 0), Recurrence = "d:1", PlannedAt = Today.ToDateTime(new TimeOnly(18, 15)) });
        var noTime = await AddAsync(anna, new TaskItem { Content = "Blumen", DueDate = Today, Recurrence = "d:1", PlannedAt = Today.ToDateTime(new TimeOnly(18, 15)) });
        await kit.WithAsync(async s =>
        {
            var db = s.GetRequiredService<MatDoDb>();
            db.PushDevices.Add(new PushDevice { UserId = anna, Endpoint = "https://push.example.com/x", P256dh = "x", Auth = "x", Name = "Test" });
            var person = await db.People.SingleAsync(p => p.Id == anna);
            (person.TimeZone, person.ReminderMinutes, person.DigestTime) = ("Europe/Berlin", 10, null);
            await db.SaveChangesAsync();
        });

        var service = ActivatorUtilities.CreateInstance<NotificationService>(site.Services);
        var moment = TimeZoneInfo.ConvertTimeToUtc(Today.ToDateTime(new TimeOnly(18, 15)), Dates.Zone("Europe/Berlin"));
        await service.RunOnceAsync(TimeZoneInfo.ConvertTimeToUtc(Today.ToDateTime(new TimeOnly(7, 0)), Dates.Zone("Europe/Berlin")), CancellationToken.None);
        Assert.Null((await ReadAsync(daily.Id)).RemindedFor);
        // the moment is kept before it is sent; the device of this test has no key, so every sending fails and the next round goes on
        for (var round = 0; round < 2; round++)
        {
            Assert.IsType<FormatException>(await Record.ExceptionAsync(() => service.RunOnceAsync(moment.AddMinutes(-9), CancellationToken.None)));
        }

        Assert.Equal(moment, (await ReadAsync(daily.Id)).RemindedFor);
        Assert.Equal(moment, (await ReadAsync(noTime.Id)).RemindedFor);
    }
}
