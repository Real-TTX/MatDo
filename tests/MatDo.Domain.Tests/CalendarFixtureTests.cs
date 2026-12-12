using System.Globalization;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using MatDo.Domain.Calendar;

namespace MatDo.Domain.Tests;

/// <summary>
/// The calendar of a project against the shared fixtures (src/MatDo.Domain/Fixtures/calendar.json): the period of a month or a week, the paging, the
/// week numbers, the later dates of a repeating task and the days with their tasks (the tasks as records of the format). MatDo for iOS passes the same
/// file (DomainFixtureTests.swift). <c>MATDO_WRITE_FIXTURES=1 dotnet test --filter Fixture</c> writes it anew.
/// </summary>
public sealed class CalendarFixtureTests
{
    private static readonly JsonSerializerOptions Write = new() { WriteIndented = true, Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    private static readonly (string Mode, string Anchor)[] Periods =
    [
        ("month", "2026-12-10"), ("month", "2026-02-15"), ("month", "2027-03-31"), ("month", "2026-11-01"), ("week", "2026-12-10"), ("week", "2026-12-14"),
        ("week", "2027-01-03"), ("week", "2026-12-28"),
    ];

    private static readonly (string Mode, string Anchor, int By)[] Steps =
    [
        ("month", "2026-12-10", 1), ("month", "2026-12-31", -1), ("month", "2026-01-31", 1), ("week", "2026-12-10", 1), ("week", "2026-12-10", -2), ("year", "2026-12-10", 1),
    ];

    private static readonly string[] WeekDays = ["2026-12-07", "2026-12-28", "2027-01-03", "2027-01-04", "2026-01-01", "2020-12-31", "2021-01-03"];

    private static readonly (string? Rule, string? Due, string From, string To)[] Occurrence =
    [
        ("d:3", "2026-12-10", "2026-11-30", "2027-01-03"), ("w:1:2;u=2026-12-22", "2026-12-15", "2026-11-30", "2027-01-03"), ("d:3;c", "2026-12-10", "2026-12-10", "2027-01-03"),
        ("d:1", "2027-02-01", "2026-12-10", "2027-01-03"), (null, "2026-12-10", "2026-12-10", "2027-01-03"), ("w:1", "2026-11-25", "2026-11-30", "2027-01-03"),
        ("m:1:L", "2026-10-31", "2026-11-30", "2027-03-07"), ("wd", "2026-12-11", "2026-12-07", "2026-12-20"), ("d:1", "2026-12-01", "2026-12-01", "2027-03-31"),
        ("y:1", "2024-02-29", "2027-02-01", "2029-03-31"), ("m:1:1x1", "2026-12-07", "2026-11-30", "2027-03-07"), ("d:1", null, "2026-12-01", "2026-12-31"),
    ];

    /// <summary>The tasks of the days: open tasks of a project as records (with and without time, priorities, an order, rules, one without a date, one far away).</summary>
    private const string Tasks = """
        [
          {"id":"a","content":"Priorität 1","dueDate":"2026-12-10","priority":1,"sortOrder":3},
          {"id":"b","content":"Um neun","dueDate":"2026-12-10","dueTime":"09:00","priority":4,"sortOrder":5},
          {"id":"c","content":"Alle zwei Tage","dueDate":"2026-12-08","recurrence":"d:2","priority":4,"sortOrder":1},
          {"id":"d","content":"Ohne Datum","priority":4,"sortOrder":0},
          {"id":"e","content":"Im März","dueDate":"2027-03-01","priority":2,"sortOrder":0},
          {"id":"f","content":"Um neun, Priorität 2","dueDate":"2026-12-10","dueTime":"09:00","priority":2,"sortOrder":9},
          {"id":"g","content":"Gleich wie h","dueDate":"2026-12-11","priority":3,"sortOrder":2},
          {"id":"h","content":"Gleich wie g","dueDate":"2026-12-11","priority":3,"sortOrder":2},
          {"id":"i","content":"Jeden Montag bis Weihnachten","dueDate":"2026-11-30","recurrence":"w:1:1;u=2026-12-24","priority":4,"sortOrder":4},
          {"id":"j","content":"Ab Erledigung","dueDate":"2026-12-09","recurrence":"d:3;c","priority":4,"sortOrder":6},
          {"id":"k","content":"Monatsende","dueDate":"2026-11-30","dueTime":"18:30","recurrence":"m:1:L","priority":1,"sortOrder":7}
        ]
        """;

    private static readonly (string Mode, string Anchor, string Today)[] DayCases =
    [
        ("week", "2026-12-10", "2026-12-10"), ("month", "2026-12-10", "2026-12-10"), ("month", "2027-01-15", "2026-12-10"), ("week", "2026-12-28", "2026-12-31"),
    ];

    [Fact]
    public void Fixture_calendar()
    {
        var tasks = JsonSerializer.Deserialize<List<TaskItem>>(Tasks, RecordFormat.Options)!;
        var expected = new JsonObject
        {
            ["about"] = "The calendar of a project of MatDo (MatDo.Domain ProjectCalendar): the period of a month (the weeks that hold it, Monday first) or a week, " +
                        "the paging, ISO week numbers, the later dates of a repeating task in a period, and the days with their tasks (time first, then priority, " +
                        "the manual order, the id). The tasks are records of the format. Written by MatDo's tests (CalendarFixtureTests); every port must give the same answers.",
            ["periods"] = new JsonArray([.. Periods.Select(p =>
            {
                var (from, to) = ProjectCalendar.Range(p.Mode, Date(p.Anchor));
                return (JsonNode)new JsonObject { ["mode"] = p.Mode, ["anchor"] = p.Anchor, ["from"] = Iso(from), ["to"] = Iso(to) };
            })]),
            ["steps"] = new JsonArray([.. Steps.Select(s => (JsonNode)new JsonObject
            {
                ["mode"] = s.Mode, ["anchor"] = s.Anchor, ["by"] = s.By, ["modeOf"] = ProjectCalendar.ModeOf(s.Mode),
                ["expect"] = Iso(ProjectCalendar.Step(ProjectCalendar.ModeOf(s.Mode), Date(s.Anchor), s.By)),
            })]),
            ["weekNumbers"] = new JsonArray([.. WeekDays.Select(d => (JsonNode)new JsonObject
            {
                ["day"] = d, ["week"] = ProjectCalendar.WeekNumber(Date(d)), ["monday"] = Iso(ProjectCalendar.MondayOf(Date(d))),
            })]),
            ["occurrences"] = new JsonArray([.. Occurrence.Select(o => (JsonNode)new JsonObject
            {
                ["rule"] = o.Rule, ["due"] = o.Due, ["from"] = o.From, ["to"] = o.To,
                ["expect"] = new JsonArray([.. ProjectCalendar.Occurrences(o.Rule, o.Due is null ? null : Date(o.Due), Date(o.From), Date(o.To)).Select(d => (JsonNode)Iso(d))]),
            })]),
            ["tasks"] = JsonNode.Parse(Tasks),
            ["days"] = new JsonArray([.. DayCases.Select(c => (JsonNode)new JsonObject
            {
                ["mode"] = c.Mode, ["anchor"] = c.Anchor, ["today"] = c.Today,
                ["expect"] = new JsonArray([.. ProjectCalendar.Days(c.Mode, Date(c.Anchor), Date(c.Today), tasks, t => t).Select(d => (JsonNode)new JsonObject
                {
                    ["date"] = Iso(d.Date), ["inPeriod"] = d.InPeriod, ["isToday"] = d.IsToday,
                    ["items"] = new JsonArray([.. d.Items.Select(i => (JsonNode)new JsonObject { ["id"] = i.Row.Id, ["occurrence"] = i.Occurrence })]),
                })]),
            })]),
        };

        var text = expected.ToJsonString(Write).Replace("\r\n", "\n", StringComparison.Ordinal) + "\n";
        var source = Path.Combine(SourceFolder(), "calendar.json");
        if (Environment.GetEnvironmentVariable("MATDO_WRITE_FIXTURES") == "1")
        {
            File.WriteAllText(source, text);
            return;
        }

        Assert.Equal(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Fixtures", "calendar.json")).Replace("\r\n", "\n", StringComparison.Ordinal), text);
    }

    private static DateOnly Date(string text) => DateOnly.ParseExact(text, "yyyy-MM-dd", CultureInfo.InvariantCulture);

    private static string Iso(DateOnly date) => date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    private static string SourceFolder()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "MatDo.slnx")))
        {
            dir = dir.Parent;
        }

        return Path.Combine(dir?.FullName ?? throw new InvalidOperationException("MatDo.slnx not found"), "src", "MatDo.Domain", "Fixtures");
    }
}
