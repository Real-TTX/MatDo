using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization.Metadata;
using MatDo.Domain.Parsing;

namespace MatDo.Domain.Records;

/// <summary>
/// The rules of tasks that every folder and cloud list follows (a MatDo list: the server follows the same ones in its <c>TaskService</c>): checking off
/// and reopening (docs/FORMAT.md › Task), the sub-tasks that go along, and the merge per field when a save meets a newer version (docs/CONCEPT.md ›
/// Conflicts). Pure: no files, no clock – everything comes in.
/// </summary>
public static class TaskRules
{
    /// <summary>The fields a merge never takes from one side: the stamp of the record is made new by the save.</summary>
    private static readonly HashSet<string> StampFields = new(StringComparer.Ordinal) { "id", "revision", "updatedAt", "updatedBy" };

    /// <summary>The lists of a task merged by the ids of their entries.</summary>
    private static readonly HashSet<string> ListsById = new(StringComparer.Ordinal) { "comments", "completions", "attachments" };

    /// <summary>Every sub-task of a task, at any depth (open and completed).</summary>
    public static IReadOnlyList<TaskItem> DescendantsOf(string taskId, IEnumerable<TaskItem> tasks)
    {
        var byParent = tasks.Where(task => task.ParentId is not null).ToLookup(task => task.ParentId!, StringComparer.Ordinal);
        var result = new List<TaskItem>();
        var seen = new HashSet<string>(StringComparer.Ordinal) { taskId };
        var queue = new Queue<string>([taskId]);
        while (queue.Count > 0)
        {
            foreach (var child in byParent[queue.Dequeue()])
            {
                if (seen.Add(child.Id))
                {
                    result.Add(child);
                    queue.Enqueue(child.Id);
                }
            }
        }

        return result;
    }

    /// <summary>
    /// Checks a task off on <paramref name="today"/>, as MatDo's server does (<c>TaskService.CompleteAsync</c>): a task without a valid repetition is
    /// completed; a repeating one stays open and moves its date to <see cref="Recurrence.NextDue"/> (its deadline keeps the distance to the date – only
    /// when it had a date) and opens its sub-tasks again – past its end date it is completed. Every check-off adds a completion (newest first, at most
    /// <see cref="TaskItem.MaxCompletions"/>). A completed task takes its open sub-tasks along. Returns the task and every sub-task that changed.
    /// The shared cases are Fixtures/taskrules.json.
    /// </summary>
    public static IReadOnlyList<TaskItem> Complete(TaskItem task, IReadOnlyList<TaskItem> allTasks, DateOnly today, DateTimeOffset now, string by)
    {
        if (task.IsCompleted)
        {
            return [];
        }

        var next = Recurrence.IsValid(task.Recurrence) ? Recurrence.NextDue(task.Recurrence!, task.DueDate, today) : null;
        var completion = new TaskCompletion { Id = Guid.NewGuid().ToString("D"), At = now, By = by, DueDate = task.DueDate, NextDue = next };
        var changed = new List<TaskItem>();
        var descendants = DescendantsOf(task.Id, allTasks);
        if (next is { } nextDue)
        {
            changed.Add(task with
            {
                DueDate = nextDue,
                DeadlineDate = task.DeadlineDate is { } deadline && task.DueDate is { } old ? deadline.AddDays(nextDue.DayNumber - old.DayNumber) : task.DeadlineDate,
                Completions = Add(task.Completions, completion),
            });

            // the sub-tasks of a repeating task are done again with it
            changed.AddRange(descendants.Where(child => child.IsCompleted).Select(child => child with { IsCompleted = false, CompletedAt = null }));
            return changed;
        }

        changed.Add(task with { IsCompleted = true, CompletedAt = now, Completions = Add(task.Completions, completion) });
        changed.AddRange(descendants.Where(child => !child.IsCompleted).Select(child => child with
        {
            IsCompleted = true,
            CompletedAt = now,
            Completions = Add(child.Completions, new TaskCompletion { Id = Guid.NewGuid().ToString("D"), At = now, By = by, DueDate = child.DueDate }),
        }));
        return changed;
    }

    /// <summary>
    /// Takes back the newest check-off, as MatDo's server does (<c>TaskService.ReopenAsync</c>, <c>CanUndo</c>): a completed task opens again (the
    /// check-off that completed it leaves the history); a repeating task goes back to the date of that check-off (its deadline with it) as long as it still
    /// stands on the date the check-off moved it to – nobody moved it since. Null when there is nothing to take back.
    /// </summary>
    public static TaskItem? Reopen(TaskItem task)
    {
        var newest = task.Completions.FirstOrDefault();
        var rest = task.Completions.Skip(1).ToList();
        if (task.IsCompleted)
        {
            return task with { IsCompleted = false, CompletedAt = null, Completions = newest is { NextDue: null } ? rest : task.Completions };
        }

        if (newest?.NextDue is not { } after || task.DueDate != after)
        {
            return null;
        }

        var back = newest.DueDate;
        return task with
        {
            DueDate = back,
            DeadlineDate = task.DeadlineDate is { } deadline && back is { } before ? deadline.AddDays(before.DayNumber - after.DayNumber) : task.DeadlineDate,
            Completions = rest,
        };
    }

    private static List<TaskCompletion> Add(IReadOnlyList<TaskCompletion> completions, TaskCompletion completion)
        => [completion, .. completions.Take(TaskItem.MaxCompletions - 1)];

    // ---- The plan of the day -----------------------------------------------------------------------------------------

    /// <summary>
    /// The time of a task on its date: <paramref name="dueTime"/>, or for a repeating task the time this one occurrence was moved to
    /// (<paramref name="plannedAt"/>, only while its day is the date – a check-off, "tomorrow" or another date end it by themselves).
    /// </summary>
    public static TimeOnly? TimeOf(string? recurrence, DateOnly? dueDate, TimeOnly? dueTime, DateTime? plannedAt)
        => !string.IsNullOrEmpty(recurrence) && plannedAt is { } at && dueDate == DateOnly.FromDateTime(at) ? TimeOnly.FromDateTime(at) : dueTime;

    /// <summary>
    /// Where a task goes in the timeline of a day: its date is <paramref name="date"/>, its time <paramref name="time"/> (null: none). A repeating task keeps
    /// its own time and is moved only this once (<see cref="TaskItem.PlannedAt"/>); without a time it goes back to its own. The deadline stays.
    /// </summary>
    public static TaskItem Plan(TaskItem task, DateOnly date, TimeOnly? time)
    {
        var (dueTime, plannedAt) = Planned(task.IsRepeating, task.DueTime, date, time);
        return task with { DueDate = date, DueTime = dueTime, PlannedAt = plannedAt };
    }

    /// <summary>The time and the plan of <see cref="Plan"/> for an app that keeps its tasks otherwise (MatDo's server).</summary>
    public static (TimeOnly? DueTime, DateTime? PlannedAt) Planned(bool repeating, TimeOnly? dueTime, DateOnly date, TimeOnly? time)
        => !repeating ? (time, null) : time is { } at && at != dueTime ? (dueTime, date.ToDateTime(at)) : (dueTime, null);

    /// <summary>A length as it is kept: 1 minute to a day, anything else is none.</summary>
    public static int? Duration(int? minutes) => minutes is >= 1 and <= TaskItem.MaxDurationMinutes ? minutes : null;

    // ---- Merge -------------------------------------------------------------------------------------------------------

    /// <summary>
    /// Merges a save (<paramref name="mine"/>, made from <paramref name="original"/>) with the newer version <paramref name="theirs"/>: what this save changed
    /// wins, every other field comes from the newer version; when both changed a field, the later change (this save) wins. A missing value, null and an
    /// empty list are the same. Comments, attachments and check-offs are merged by their ids, entry by entry the same way (an entry this save removed stays removed,
    /// one the other side added stays, an entry both have comes from this save only when this save changed it); check-offs newest first (at most
    /// <see cref="TaskItem.MaxCompletions"/>), comments and attachments oldest first, the id deciding between equal moments. Unknown properties of both sides are kept.
    /// The result has the stamp of <paramref name="theirs"/>; the caller stamps the save. The shared cases are Fixtures/taskrules.json.
    /// </summary>
    public static T Merge<T>(T original, T mine, T theirs)
        where T : class
    {
        var o = ToObject(original);
        var m = ToObject(mine);
        var t = ToObject(theirs);
        var result = new JsonObject();
        foreach (var key in o.Select(pair => pair.Key).Concat(m.Select(pair => pair.Key)).Concat(t.Select(pair => pair.Key)).Distinct(StringComparer.Ordinal))
        {
            JsonNode? value;
            if (StampFields.Contains(key))
            {
                value = t[key];
            }
            else if (ListsById.Contains(key))
            {
                value = MergeById(key, o[key] as JsonArray, m[key] as JsonArray, t[key] as JsonArray);
            }
            else
            {
                value = Same(o[key], m[key]) ? t[key] : m[key];
            }

            if (value is not null)
            {
                result[key] = value.DeepClone();
            }
        }

        return result.Deserialize(TypeInfo<T>()) ?? theirs;
    }

    /// <summary>The fields two versions of a record differ in (for the history and the tests).</summary>
    public static IReadOnlyList<string> ChangedFields<T>(T before, T after)
        where T : class
    {
        var a = ToObject(before);
        var b = ToObject(after);
        return [.. a.Select(pair => pair.Key).Concat(b.Select(pair => pair.Key)).Distinct(StringComparer.Ordinal)
            .Where(key => !StampFields.Contains(key) && !Same(a[key], b[key]))];
    }

    private static JsonArray MergeById(string key, JsonArray? original, JsonArray? mine, JsonArray? theirs)
    {
        static string? IdOf(JsonNode? node) => node is JsonObject entry && entry["id"] is JsonValue id && id.TryGetValue<string>(out var text) ? text : null;
        static Dictionary<string, JsonNode> ById(JsonArray? list)
        {
            var result = new Dictionary<string, JsonNode>(StringComparer.Ordinal);
            foreach (var entry in list ?? [])
            {
                if (entry is not null && IdOf(entry) is { } id)
                {
                    result.TryAdd(id, entry);
                }
            }

            return result;
        }

        var originalById = ById(original);
        var mineById = ById(mine);
        var theirsById = ById(theirs);
        var merged = new List<(string Id, JsonNode Entry)>();
        foreach (var id in mineById.Keys.Concat(theirsById.Keys).Distinct(StringComparer.Ordinal))
        {
            var removedByMe = originalById.ContainsKey(id) && !mineById.ContainsKey(id);
            var removedByThem = originalById.ContainsKey(id) && !theirsById.ContainsKey(id);
            if (removedByMe || removedByThem)
            {
                continue;
            }

            // an entry both have: this save's only when it changed it
            var entry = mineById.TryGetValue(id, out var my) && theirsById.TryGetValue(id, out var their)
                ? (originalById.TryGetValue(id, out var before) && Same(before, my) ? their : my)
                : mineById.GetValueOrDefault(id) ?? theirsById[id];
            merged.Add((id, entry));
        }

        // check-offs newest first (at most MaxCompletions), comments and attachments oldest first; the id decides between equal moments
        var ordered = key == "completions"
            ? merged.OrderByDescending(item => Moment(item.Entry, "at") ?? DateTimeOffset.MinValue).ThenBy(item => item.Id, StringComparer.Ordinal).Take(TaskItem.MaxCompletions)
            : merged.OrderBy(item => Moment(item.Entry, "createdAt") ?? DateTimeOffset.MinValue).ThenBy(item => item.Id, StringComparer.Ordinal);
        var array = new JsonArray();
        foreach (var item in ordered)
        {
            array.Add(item.Entry.DeepClone());
        }

        return array;
    }

    private static DateTimeOffset? Moment(JsonNode entry, string key)
        => entry[key] is JsonValue value && value.TryGetValue<string>(out var text) && DateTimeOffset.TryParse(text, System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.None, out var moment) ? moment : null;

    private static JsonObject ToObject<T>(T value) => JsonSerializer.SerializeToNode(value, TypeInfo<T>()) as JsonObject ?? [];

    /// <summary>The JSON contract of a record from the format's source-generated context (no reflection: the apps publish trimmed).</summary>
    private static JsonTypeInfo<T> TypeInfo<T>() => (JsonTypeInfo<T>)RecordFormat.Options.GetTypeInfo(typeof(T));

    /// <summary>Equal JSON; a missing value and null are the same, so are an empty list and a missing one.</summary>
    private static bool Same(JsonNode? a, JsonNode? b)
    {
        static bool Empty(JsonNode? node) => node is null || (node is JsonArray { Count: 0 });
        if (Empty(a) && Empty(b))
        {
            return true;
        }

        return a is not null && b is not null && JsonNode.DeepEquals(a, b);
    }
}
