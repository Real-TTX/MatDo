using System.Globalization;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace MatDo.Domain.Tests;

/// <summary>
/// The rules of tasks against the shared fixtures (src/MatDo.Domain/Fixtures/taskrules.json): checking off (with sub-tasks, repetitions, end dates,
/// deadlines), taking a check-off back, and the merge per field of a save that meets a newer version (comments and check-offs by their ids). The records
/// are the format's JSON. MatDo for iOS passes the same file (DomainFixtureTests.swift). <c>MATDO_WRITE_FIXTURES=1 dotnet test --filter Fixture</c>
/// writes it anew.
/// </summary>
public sealed class TaskRulesFixtureTests
{
    private static readonly JsonSerializerOptions Write = new() { WriteIndented = true, Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    private const string Now = "2026-12-12T09:30:00+00:00";

    private const string Earlier = "2026-12-01T08:00:00+00:00";

    private sealed record CompleteCase(string Name, string Today, string TaskId, string Tasks);

    private sealed record ReopenCase(string Name, string Task);

    private sealed record MergeCase(string Name, string Original, string Mine, string Theirs, string[]? DropFromOriginal = null);

    private static readonly CompleteCase[] CompleteCases =
    [
        new("a task without repetition is completed", "2026-12-12", "a", """
            [{"id":"a","projectId":"p","content":"Einkaufen","dueDate":"2026-12-12"}]
            """),
        new("a completed task takes its open sub-tasks along, at any depth; a completed sub-task stays as it is", "2026-12-12", "a", """
            [
              {"id":"a","projectId":"p","content":"Umzug","dueDate":"2026-12-14"},
              {"id":"b","projectId":"p","parentId":"a","content":"Kartons","dueDate":"2026-12-13"},
              {"id":"c","projectId":"p","parentId":"b","content":"Klebeband"},
              {"id":"d","projectId":"p","parentId":"a","content":"Schon erledigt","isCompleted":true,"completedAt":"2026-12-01T08:00:00+00:00",
               "completions":[{"id":"d1","at":"2026-12-01T08:00:00+00:00","by":"Anna"}]},
              {"id":"e","projectId":"p","content":"Andere Aufgabe"}
            ]
            """),
        new("a repeating task moves on: its deadline keeps the distance, its completed sub-tasks open again", "2026-12-12", "a", """
            [
              {"id":"a","projectId":"p","content":"Müll","dueDate":"2026-12-10","recurrence":"w:1","deadlineDate":"2026-12-12",
               "completions":[{"id":"a1","at":"2026-12-03T08:00:00+00:00","by":"Anna","dueDate":"2026-12-03","nextDue":"2026-12-10"}]},
              {"id":"b","projectId":"p","parentId":"a","content":"Tonne raus","isCompleted":true,"completedAt":"2026-12-01T08:00:00+00:00"},
              {"id":"c","projectId":"p","parentId":"a","content":"Noch offen"}
            ]
            """),
        new("a repeating task without a date moves from today; its deadline stays", "2026-12-12", "a", """
            [{"id":"a","projectId":"p","content":"Gießen","recurrence":"d:3","deadlineDate":"2026-12-20"}]
            """),
        new("a repeating task counted from the check-off moves from today", "2026-12-12", "a", """
            [{"id":"a","projectId":"p","content":"Haare schneiden","dueDate":"2026-11-01","recurrence":"d:14;c"}]
            """),
        new("a repeating task past its end date is completed", "2026-12-12", "a", """
            [{"id":"a","projectId":"p","content":"Adventskalender","dueDate":"2026-12-24","recurrence":"d:1;u=2026-12-24"}]
            """),
        new("a task with a rule that is not valid is completed like any other", "2026-12-12", "a", """
            [{"id":"a","projectId":"p","content":"Kaputte Regel","dueDate":"2026-12-12","recurrence":"x:1"}]
            """),
        new("a completed task does not change", "2026-12-12", "a", """
            [{"id":"a","projectId":"p","content":"Fertig","isCompleted":true,"completedAt":"2026-12-01T08:00:00+00:00"},
             {"id":"b","projectId":"p","parentId":"a","content":"Offen"}]
            """),
    ];

    private static readonly ReopenCase[] ReopenCases =
    [
        new("a completed task opens; the check-off that completed it leaves the history", """
            {"id":"a","content":"x","dueDate":"2026-12-12","isCompleted":true,"completedAt":"2026-12-12T09:30:00+00:00",
             "completions":[{"id":"c2","at":"2026-12-12T09:30:00+00:00","by":"Anna","dueDate":"2026-12-12"},{"id":"c1","at":"2026-12-01T08:00:00+00:00","by":"Ben","dueDate":"2026-12-01","nextDue":"2026-12-12"}]}
            """),
        new("a completed task without a check-off opens", """
            {"id":"a","content":"x","isCompleted":true,"completedAt":"2026-12-12T09:30:00+00:00"}
            """),
        new("a completed task whose newest check-off moved it keeps its history", """
            {"id":"a","content":"x","dueDate":"2026-12-19","isCompleted":true,"completedAt":"2026-12-12T09:30:00+00:00",
             "completions":[{"id":"c1","at":"2026-12-12T09:30:00+00:00","by":"Anna","dueDate":"2026-12-12","nextDue":"2026-12-19"}]}
            """),
        new("a repeating task goes back to the date of its newest check-off, its deadline with it", """
            {"id":"a","content":"x","dueDate":"2026-12-17","recurrence":"w:1","deadlineDate":"2026-12-19",
             "completions":[{"id":"c2","at":"2026-12-12T09:30:00+00:00","by":"Anna","dueDate":"2026-12-10","nextDue":"2026-12-17"},{"id":"c1","at":"2026-12-03T08:00:00+00:00","by":"Ben","dueDate":"2026-12-03","nextDue":"2026-12-10"}]}
            """),
        new("a repeating task that was moved since its newest check-off stays", """
            {"id":"a","content":"x","dueDate":"2026-12-18","recurrence":"w:1",
             "completions":[{"id":"c1","at":"2026-12-12T09:30:00+00:00","by":"Anna","dueDate":"2026-12-10","nextDue":"2026-12-17"}]}
            """),
        new("a repeating task checked off without a date goes back to none; its deadline stays", """
            {"id":"a","content":"x","dueDate":"2026-12-15","recurrence":"d:3","deadlineDate":"2026-12-20",
             "completions":[{"id":"c1","at":"2026-12-12T09:30:00+00:00","by":"Anna","nextDue":"2026-12-15"}]}
            """),
        new("an open task without a check-off has nothing to take back", """
            {"id":"a","content":"x","dueDate":"2026-12-12"}
            """),
        new("an open task whose newest check-off did not move it has nothing to take back", """
            {"id":"a","content":"x","dueDate":"2026-12-12",
             "completions":[{"id":"c1","at":"2026-12-01T08:00:00+00:00","by":"Anna","dueDate":"2026-12-01"}]}
            """),
    ];

    private const string Base = """
        {"id":"t","revision":3,"updatedAt":"2026-12-10T10:00:00+00:00","updatedBy":"pc","createdAt":"2026-12-01T08:00:00+00:00","projectId":"p",
         "content":"Steuer","description":"Belege","priority":4,"dueDate":"2026-12-20","labels":["l1"],"sortOrder":2,
         "comments":[{"id":"k1","author":"Anna","text":"Erster","createdAt":"2026-12-02T08:00:00+00:00"},{"id":"k2","author":"Ben","text":"Zweiter","createdAt":"2026-12-03T08:00:00+00:00"}],
         "completions":[{"id":"c1","at":"2026-12-05T08:00:00+00:00","by":"Anna","dueDate":"2026-12-05","nextDue":"2026-12-20"}]}
        """;

    private static readonly MergeCase[] MergeCases =
    [
        new("what this save changed wins, every other field comes from the newer version",
            Base, With(Base, ("priority", 1)), With(Base, ("description", "Belege, Quittungen"), ("revision", 4), ("updatedAt", "2026-12-11T10:00:00+00:00"), ("updatedBy", "iphone"))),
        new("both changed the same field: this save wins",
            Base, With(Base, ("content", "Steuer 2026")), With(Base, ("content", "Steuererklärung"), ("revision", 4))),
        new("a field this save did not change takes the newer version, even back to empty",
            Base, With(Base, ("priority", 2)), With(Base, ("labels", new JsonArray()), ("description", null), ("revision", 4))),
        new("a list is one field: this save's labels win as a whole",
            Base, With(Base, ("labels", new JsonArray("l1", "l2"))), With(Base, ("labels", new JsonArray("l3")), ("revision", 4))),
        new("this save cleared a field: it stays cleared",
            Base, With(Base, ("description", null), ("dueDate", null)), With(Base, ("sortOrder", 5), ("revision", 4))),
        new("missing, null and an empty list are the same: an older record without labels, this save with none – the newer labels stay",
            Base, With(Base, ("labels", new JsonArray()), ("priority", 3)), With(Base, ("labels", new JsonArray("l1", "l9")), ("revision", 4)), ["labels"]),
        new("comments by their ids: removed here stays removed, added on both sides stays, an entry changed there comes from there",
            Base,
            With(Base, ("comments", Json("""[{"id":"k2","author":"Ben","text":"Zweiter","createdAt":"2026-12-03T08:00:00+00:00"},{"id":"k3","author":"Anna","text":"Von hier","createdAt":"2026-12-11T08:00:00+00:00"}]"""))),
            With(Base, ("comments", Json("""[{"id":"k1","author":"Anna","text":"Erster","createdAt":"2026-12-02T08:00:00+00:00"},{"id":"k2","author":"Ben","text":"Zweiter (bearbeitet)","createdAt":"2026-12-03T08:00:00+00:00"},{"id":"k4","author":"Ben","text":"Von dort","createdAt":"2026-12-10T08:00:00+00:00"}]""")), ("revision", 4))),
        new("an entry changed here comes from here; equal moments go by the id",
            Base,
            With(Base, ("comments", Json("""[{"id":"k1","author":"Anna","text":"Erster (bearbeitet)","createdAt":"2026-12-02T08:00:00+00:00"},{"id":"k2","author":"Ben","text":"Zweiter","createdAt":"2026-12-03T08:00:00+00:00"},{"id":"kb","author":"Anna","text":"Gleichzeitig b","createdAt":"2026-12-11T08:00:00+00:00"}]"""))),
            With(Base, ("comments", Json("""[{"id":"k1","author":"Anna","text":"Erster","createdAt":"2026-12-02T08:00:00+00:00"},{"id":"k2","author":"Ben","text":"Zweiter","createdAt":"2026-12-03T08:00:00+00:00"},{"id":"ka","author":"Ben","text":"Gleichzeitig a","createdAt":"2026-12-11T08:00:00+00:00"}]""")), ("revision", 4))),
        new("check-offs by their ids, newest first: one taken back here stays gone, one made there stays",
            Base,
            With(Base, ("completions", new JsonArray()), ("dueDate", "2026-12-05")),
            With(Base, ("completions", Json("""[{"id":"c2","at":"2026-12-11T08:00:00+00:00","by":"Ben","dueDate":"2026-12-20","nextDue":"2027-01-20"},{"id":"c1","at":"2026-12-05T08:00:00+00:00","by":"Anna","dueDate":"2026-12-05","nextDue":"2026-12-20"}]""")), ("dueDate", "2027-01-20"), ("revision", 4))),
        new("unknown properties of both sides are kept; this save's change of one wins",
            Base,
            With(Base, ("x-hier", "neu"), ("x-beide", "von hier")),
            With(Base, ("x-dort", Json("""{"a":1}""")), ("x-beide", "von dort"), ("revision", 4))),
    ];

    [Fact]
    public void Fixture_taskrules()
    {
        var expected = new JsonObject
        {
            ["about"] = "The rules of tasks of MatDo (MatDo.Domain TaskRules, as MatDo's server: TaskService.CompleteAsync/ReopenAsync): checking off, taking the " +
                        "newest check-off back, and the merge per field of a save (mine, made from original) that meets a newer version (theirs). Records are the " +
                        "format's JSON. complete/reopen answer the fields that changed of every task that changed (a check-off made here has no fixed id: its id is " +
                        "left out); merge answers the record, where a missing value and null are the same. Written by MatDo's tests (TaskRulesFixtureTests); " +
                        "every port must give the same answers.",
            ["now"] = Now,
            ["by"] = "Anna",
            ["complete"] = new JsonArray([.. CompleteCases.Select(Complete)]),
            ["reopen"] = new JsonArray([.. ReopenCases.Select(Reopen)]),
            ["merge"] = new JsonArray([.. MergeCases.Select(Merge)]),
        };

        var text = expected.ToJsonString(Write).Replace("\r\n", "\n", StringComparison.Ordinal) + "\n";
        if (Environment.GetEnvironmentVariable("MATDO_WRITE_FIXTURES") == "1")
        {
            File.WriteAllText(Path.Combine(SourceFolder(), "taskrules.json"), text);
            return;
        }

        var stored = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Fixtures", "taskrules.json")).Replace("\r\n", "\n", StringComparison.Ordinal);
        var storedCases = JsonNode.Parse(stored)!.AsObject();
        foreach (var key in new[] { "complete", "reopen", "merge" })
        {
            var list = expected[key]!.AsArray();
            var storedList = storedCases[key]!.AsArray();
            Assert.Equal(storedList.Count, list.Count);
            for (var i = 0; i < list.Count; i++)
            {
                Assert.True(JsonNode.DeepEquals(storedList[i], list[i]),
                    $"taskrules.json › {key}[{i}]: the file says\n{storedList[i]!.ToJsonString(Write)}\nthe package answers\n{list[i]!.ToJsonString(Write)}");
            }
        }

        Assert.Equal(stored, text);
    }

    /// <summary>The merge keeps the newest hundred check-offs (TaskItem.MaxCompletions), as a check-off does; too big for the shared file.</summary>
    [Fact]
    public void Merge_keeps_at_most_the_newest_hundred_check_offs()
    {
        static TaskCompletion At(int day, string id) => new() { Id = id, At = new DateTimeOffset(2026, 1, 1, 8, 0, 0, TimeSpan.Zero).AddDays(day), By = "Anna" };
        var original = new TaskItem { Id = "t", Content = "x", Completions = [.. Enumerable.Range(0, 99).Select(day => At(day, $"o{day:000}")).Reverse()] };
        var mine = original with { Completions = [At(200, "mine"), .. original.Completions] };
        var theirs = original with { Completions = [At(150, "theirs"), .. original.Completions] };

        var merged = TaskRules.Merge(original, mine, theirs);

        Assert.Equal(TaskItem.MaxCompletions, merged.Completions.Count);
        Assert.Equal(["mine", "theirs"], merged.Completions.Take(2).Select(c => c.Id));
        Assert.DoesNotContain(merged.Completions, c => c.Id == "o000");
    }

    // ---- the cases -----------------------------------------------------------------------------------------------------

    private static JsonNode Complete(CompleteCase c)
    {
        var tasks = Records(c.Tasks);
        var task = tasks.Single(t => t.Id == c.TaskId);
        var changed = TaskRules.Complete(task, tasks, Date(c.Today), DateTimeOffset.Parse(Now, CultureInfo.InvariantCulture), "Anna");
        return new JsonObject
        {
            ["name"] = c.Name,
            ["today"] = c.Today,
            ["taskId"] = c.TaskId,
            ["tasks"] = new JsonArray([.. tasks.Select(Node)]),
            ["changed"] = new JsonArray([.. changed.OrderBy(t => t.Id, StringComparer.Ordinal).Select(after => Changes(tasks.Single(t => t.Id == after.Id), after))]),
        };
    }

    private static JsonNode Reopen(ReopenCase c)
    {
        var task = Records($"[{c.Task}]")[0];
        var after = TaskRules.Reopen(task);
        return new JsonObject { ["name"] = c.Name, ["task"] = Node(task), ["expect"] = after is null ? null : Changes(task, after) };
    }

    private static JsonNode Merge(MergeCase c)
    {
        var original = Node(Records($"[{c.Original}]")[0]).AsObject();
        foreach (var key in c.DropFromOriginal ?? [])
        {
            original.Remove(key);
        }

        var mine = Node(Records($"[{c.Mine}]")[0]);
        var theirs = Node(Records($"[{c.Theirs}]")[0]);

        // the rules see the records as the file gives them
        var merged = TaskRules.Merge(Read(original), Read(mine), Read(theirs));
        return new JsonObject { ["name"] = c.Name, ["original"] = original, ["mine"] = mine, ["theirs"] = theirs, ["expect"] = Node(merged) };
    }

    /// <summary>The fields of a check-off or a reopen: the date, the deadline, done or not and when, the check-offs (with the ids they had before).</summary>
    private static JsonObject Changes(TaskItem before, TaskItem after)
    {
        var known = before.Completions.Select(c => c.Id).ToHashSet(StringComparer.Ordinal);
        var node = Node(after);
        return new JsonObject
        {
            ["id"] = after.Id,
            ["dueDate"] = node["dueDate"]?.DeepClone(),
            ["deadlineDate"] = node["deadlineDate"]?.DeepClone(),
            ["isCompleted"] = after.IsCompleted,
            ["completedAt"] = node["completedAt"]?.DeepClone(),
            ["completions"] = new JsonArray([.. after.Completions.Select(c => (JsonNode)new JsonObject
            {
                ["id"] = known.Contains(c.Id) ? c.Id : null,
                ["at"] = c.At.ToString("yyyy-MM-dd'T'HH:mm:sszzz", CultureInfo.InvariantCulture),
                ["by"] = c.By,
                ["dueDate"] = c.DueDate?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
                ["nextDue"] = c.NextDue?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
            })]),
        };
    }

    // ---- helpers -------------------------------------------------------------------------------------------------------

    private static string With(string record, params (string Key, JsonNode? Value)[] changes)
    {
        var node = JsonNode.Parse(record)!.AsObject();
        foreach (var (key, value) in changes)
        {
            node[key] = value;
        }

        return node.ToJsonString();
    }

    private static JsonNode Json(string text) => JsonNode.Parse(text)!;

    private static List<TaskItem> Records(string json) => JsonSerializer.Deserialize<List<TaskItem>>(json, RecordFormat.Options)!;

    private static TaskItem Read(JsonNode node) => node.Deserialize<TaskItem>(RecordFormat.Options)!;

    private static JsonNode Node(TaskItem task) => JsonSerializer.SerializeToNode(task, RecordFormat.Options)!;

    private static DateOnly Date(string text) => DateOnly.ParseExact(text, "yyyy-MM-dd", CultureInfo.InvariantCulture);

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
