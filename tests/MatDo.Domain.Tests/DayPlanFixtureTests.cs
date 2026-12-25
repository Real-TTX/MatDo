using System.Globalization;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using MatDo.Domain.Calendar;

namespace MatDo.Domain.Tests;

/// <summary>
/// The timeline of a day against the shared fixtures (src/MatDo.Domain/Fixtures/dayplan.json): where a task stands on a day, moving it (a repeating one only
/// this once), the layout (scale, columns, free time) and the words of a length. MatDo for iOS passes the same file. <c>MATDO_WRITE_FIXTURES=1 dotnet test
/// --filter Fixture</c> writes it anew.
/// </summary>
public sealed class DayPlanFixtureTests
{
    private static readonly JsonSerializerOptions Write = new() { WriteIndented = true, Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    private const string Today = "2026-12-25";

    private static readonly (string Name, string? Rule, string? Due, string? Time, string? PlannedAt, string Day)[] Places =
    [
        ("a time on the day", null, "2026-12-25", "09:00", null, "2026-12-25"),
        ("no time: to be planned", null, "2026-12-25", null, null, "2026-12-25"),
        ("overdue: to be planned on today, whatever its time was", null, "2026-12-20", "09:00", null, "2026-12-25"),
        ("overdue is not on tomorrow", null, "2026-12-20", "09:00", null, "2026-12-26"),
        ("another day", null, "2026-12-27", "09:00", null, "2026-12-25"),
        ("no date", null, null, null, null, "2026-12-25"),
        ("a repeating task moved this once", "d:1", "2026-12-25", "08:00", "2026-12-25T14:00", "2026-12-25"),
        ("a repeating task without a time, planned this once", "d:1", "2026-12-25", null, "2026-12-25T14:00", "2026-12-25"),
        ("its plan of another day does not count", "d:1", "2026-12-25", "08:00", "2026-12-24T14:00", "2026-12-25"),
        ("a task that does not repeat has no plan", null, "2026-12-25", "08:00", "2026-12-25T14:00", "2026-12-25"),
        ("a repeating task stands on its date only", "d:1", "2026-12-25", "08:00", "2026-12-25T14:00", "2026-12-26"),
    ];

    private static readonly (string Name, string? Rule, string? Due, string? Time, string? PlannedAt, string Day, string? To)[] Moves =
    [
        ("a task gets its time", null, "2026-12-25", null, null, "2026-12-25", "10:30"),
        ("an overdue task comes to the day", null, "2026-12-20", "09:00", null, "2026-12-25", "10:30"),
        ("a task loses its time", null, "2026-12-25", "09:00", null, "2026-12-25", null),
        ("a repeating task moves only this once", "d:1", "2026-12-25", "08:00", null, "2026-12-25", "14:00"),
        ("back to its own time: no plan left", "d:1", "2026-12-25", "08:00", "2026-12-25T14:00", "2026-12-25", "08:00"),
        ("taken out of the timeline: its own time again", "d:1", "2026-12-25", "08:00", "2026-12-25T14:00", "2026-12-25", null),
        ("a repeating task without a time", "d:1", "2026-12-25", null, null, "2026-12-25", "14:00"),
    ];

    private static readonly (string Name, (int Start, int? Minutes)[] Rows, int? Now)[] Layouts =
    [
        ("an empty day", [], null),
        ("an empty day at night", [], 1410),
        ("one hour, half an hour, a short one", [(540, 90), (660, 60), (1080, 15)], null),
        ("free time that is over is not named, the rest from now on", [(480, 30), (540, 60), (900, 30)], 720),
        ("side by side", [(540, 120), (570, 30), (600, 90), (690, 30)], null),
        ("the same start: the longer one first", [(540, 30), (540, 60), (540, 60)], null),
        ("without a length half an hour", [(960, null)], 975),
        ("an early and a late one widen the day", [(330, 45), (1380, 120)], null),
        ("a short one in a long one stretches its part", [(540, 180), (600, 5)], null),
    ];

    private static readonly int[] Lengths = [5, 45, 60, 90, 120, 725];

    [Fact]
    public void Fixture_dayplan()
    {
        var expected = new JsonObject
        {
            ["about"] = "The timeline of a day of MatDo (MatDo.Domain DayPlan and TaskRules.Plan). places: where a task stands on a day (none, timed, open) and its " +
                        "time. moves: a task dragged to a time of the day (to: null = taken out of the timeline). layouts: the scale (an hour with entries 64, a free one 32, " +
                        "an entry at least 44 high), the columns of entries at the same time and the free time between them (from an hour); rows and gaps in minutes since " +
                        "midnight, a row without minutes counts 30; at: the minute of a drop at a height. lengths: the words of a length. Written by MatDo's tests " +
                        "(DayPlanFixtureTests); every port must give the same answers.",
            ["today"] = Today,
            ["places"] = new JsonArray([.. Places.Select(Place)]),
            ["moves"] = new JsonArray([.. Moves.Select(Move)]),
            ["layouts"] = new JsonArray([.. Layouts.Select(Layout)]),
            ["lengths"] = new JsonArray([.. Lengths.Select(m => (JsonNode)new JsonObject
            {
                ["minutes"] = m,
                ["de"] = Languages.In("de", () => Dates.Duration(m)),
                ["en"] = Languages.In("en", () => Dates.Duration(m)),
            })]),
        };

        var text = expected.ToJsonString(Write).Replace("\r\n", "\n", StringComparison.Ordinal) + "\n";
        if (Environment.GetEnvironmentVariable("MATDO_WRITE_FIXTURES") == "1")
        {
            File.WriteAllText(Path.Combine(SourceFolder(), "dayplan.json"), text);
            return;
        }

        Assert.Equal(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Fixtures", "dayplan.json")).Replace("\r\n", "\n", StringComparison.Ordinal), text);
    }

    [Fact]
    public void A_check_off_ends_the_plan_of_the_day_and_taking_it_back_brings_it_back()
    {
        var task = new TaskItem { Id = "a", Content = "Tabletten", DueDate = Date(Today), DueTime = new TimeOnly(8, 0), Recurrence = "d:1" };
        var moved = TaskRules.Plan(task, Date(Today)!.Value, new TimeOnly(14, 0));
        Assert.Equal(new TimeOnly(14, 0), moved.Time);
        Assert.Equal(new TimeOnly(8, 0), moved.DueTime);

        var next = TaskRules.Complete(moved, [moved], Date(Today)!.Value, DateTimeOffset.UnixEpoch, "Anna")[0];
        Assert.Equal(Date("2026-12-26"), next.DueDate);
        Assert.Equal(new TimeOnly(8, 0), next.Time);

        Assert.Equal(new TimeOnly(14, 0), TaskRules.Reopen(next)!.Time);
    }

    [Fact]
    public void Heights_and_minutes_go_there_and_back()
    {
        var layout = DayPlan.Layout<DaySpan>([new(540, 90), new(1080, 15)], span => span, 600, DayScale.Default);
        for (var minute = layout.From; minute <= layout.To; minute += DayPlan.Step)
        {
            Assert.Equal(minute, layout.MinuteAt(layout.TopOf(minute)));
        }

        Assert.Equal(layout.From, layout.MinuteAt(-50));
        Assert.Equal(layout.To, layout.MinuteAt(layout.Height + 50));
    }

    [Fact]
    public void The_plan_and_the_length_are_written_and_read_in_the_format()
    {
        var task = new TaskItem { Id = "a", Content = "x", DurationMinutes = 45, PlannedAt = new DateTime(2026, 12, 25, 14, 0, 0) };
        var json = JsonSerializer.Serialize(task, RecordFormat.Options);
        Assert.Contains("\"durationMinutes\": 45", json, StringComparison.Ordinal);
        Assert.Contains("\"plannedAt\": \"2026-12-25T14:00\"", json, StringComparison.Ordinal);
        Assert.DoesNotContain("\"time\"", json, StringComparison.Ordinal);
        var read = JsonSerializer.Deserialize<TaskItem>(json, RecordFormat.Options)!;
        Assert.Equal((task.DurationMinutes, task.PlannedAt), (read.DurationMinutes, read.PlannedAt));
        Assert.DoesNotContain("plannedAt", JsonSerializer.Serialize(new TaskItem { Id = "b" }, RecordFormat.Options), StringComparison.Ordinal);
    }

    // ---- the cases -----------------------------------------------------------------------------------------------------

    private static JsonNode Place((string Name, string? Rule, string? Due, string? Time, string? PlannedAt, string Day) c)
    {
        var place = DayPlan.PlaceOf(c.Rule, Date(c.Due), Time(c.Time), ShortMomentConverter.Parse(c.PlannedAt), Date(c.Day)!.Value, Date(Today)!.Value);
        return new JsonObject
        {
            ["name"] = c.Name, ["recurrence"] = c.Rule, ["dueDate"] = c.Due, ["dueTime"] = c.Time, ["plannedAt"] = c.PlannedAt, ["day"] = c.Day,
            ["place"] = JsonNamingPolicy.CamelCase.ConvertName(place.ToString()),
            ["time"] = Clock(TaskRules.TimeOf(c.Rule, Date(c.Due), Time(c.Time), ShortMomentConverter.Parse(c.PlannedAt))),
        };
    }

    private static JsonNode Move((string Name, string? Rule, string? Due, string? Time, string? PlannedAt, string Day, string? To) c)
    {
        var task = new TaskItem { Id = "a", Recurrence = c.Rule, DueDate = Date(c.Due), DueTime = Time(c.Time), PlannedAt = ShortMomentConverter.Parse(c.PlannedAt) };
        var after = TaskRules.Plan(task, Date(c.Day)!.Value, Time(c.To));
        return new JsonObject
        {
            ["name"] = c.Name, ["recurrence"] = c.Rule, ["dueDate"] = c.Due, ["dueTime"] = c.Time, ["plannedAt"] = c.PlannedAt, ["day"] = c.Day, ["to"] = c.To,
            ["expect"] = new JsonObject
            {
                ["dueDate"] = after.DueDate?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
                ["dueTime"] = Clock(after.DueTime),
                ["plannedAt"] = after.PlannedAt?.ToString(ShortMomentConverter.Format, CultureInfo.InvariantCulture),
            },
        };
    }

    private static JsonNode Layout((string Name, (int Start, int? Minutes)[] Rows, int? Now) c)
    {
        var layout = DayPlan.Layout([.. Enumerable.Range(0, c.Rows.Length)], i => new DaySpan(c.Rows[i].Start, c.Rows[i].Minutes), c.Now, DayScale.Default);
        var heights = Enumerable.Range(0, 5).Select(i => Math.Round(layout.Height * i / 4, 2));
        return new JsonObject
        {
            ["name"] = c.Name,
            ["rows"] = new JsonArray([.. c.Rows.Select(row => (JsonNode)new JsonObject { ["start"] = row.Start, ["minutes"] = row.Minutes })]),
            ["now"] = c.Now,
            ["expect"] = new JsonObject
            {
                ["from"] = layout.From, ["to"] = layout.To, ["height"] = layout.Height,
                ["blocks"] = new JsonArray([.. layout.Blocks.Select(b => (JsonNode)new JsonObject
                {
                    ["row"] = b.Row, ["start"] = b.Span.Start, ["end"] = b.Span.End, ["top"] = b.Top, ["height"] = b.Height, ["column"] = b.Column, ["columns"] = b.Columns,
                })]),
                ["gaps"] = new JsonArray([.. layout.Gaps.Select(g => (JsonNode)new JsonObject { ["start"] = g.Start, ["end"] = g.End, ["top"] = g.Top, ["height"] = g.Height })]),
                ["at"] = new JsonArray([.. heights.Select(top => (JsonNode)new JsonObject { ["top"] = top, ["minute"] = layout.MinuteAt(top) })]),
            },
        };
    }

    private static DateOnly? Date(string? text) => Dates.ParseIso(text);

    private static TimeOnly? Time(string? text) => Dates.ParseTime(text);

    private static string? Clock(TimeOnly? time) => time is { } t ? Dates.Time(t) : null;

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
