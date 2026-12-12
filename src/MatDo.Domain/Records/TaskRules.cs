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
    private static readonly HashSet<string> ListsById = new(StringComparer.Ordinal) { "comments", "completions" };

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
    /// Checks a task off on <paramref name="today"/>: a task without repetition is completed; a repeating one stays open and moves its date (and its deadline
    /// by the same number of days) to <see cref="Recurrence.NextDue"/> and opens its sub-tasks again – past its end date it is completed. Every check-off
    /// adds a completion (newest first, at most <see cref="TaskItem.MaxCompletions"/>). A completed task takes its open sub-tasks along.
    /// Returns the task and every sub-task that changed.
    /// </summary>
    public static IReadOnlyList<TaskItem> Complete(TaskItem task, IReadOnlyList<TaskItem> allTasks, DateOnly today, DateTimeOffset now, string by)
    {
        if (task.IsCompleted)
        {
            return [];
        }

        var next = task.IsRepeating ? Recurrence.NextDue(task.Recurrence!, task.DueDate, today) : null;
        var completion = new TaskCompletion { Id = Guid.NewGuid().ToString("D"), At = now, By = by, DueDate = task.DueDate, NextDue = next };
        var changed = new List<TaskItem>();
        var descendants = DescendantsOf(task.Id, allTasks);
        if (next is { } nextDue)
        {
            var shift = nextDue.DayNumber - (task.DueDate ?? today).DayNumber;
            changed.Add(task with
            {
                DueDate = nextDue,
                DeadlineDate = task.DeadlineDate?.AddDays(shift),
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
    /// Takes back the newest check-off: a completed task opens again; a repeating task that moved goes back to the date it had (and its deadline with it).
    /// Null when there is nothing to take back.
    /// </summary>
    public static TaskItem? Reopen(TaskItem task)
    {
        var newest = task.Completions.FirstOrDefault();
        if (!task.IsCompleted && newest?.NextDue is null)
        {
            return null;
        }

        var rest = task.Completions.Skip(1).ToList();
        if (task.IsCompleted)
        {
            return task with { IsCompleted = false, CompletedAt = null, Completions = newest is null ? task.Completions : rest };
        }

        var back = newest!.DueDate;
        var shift = back is { } date && task.DueDate is { } due ? date.DayNumber - due.DayNumber : 0;
        return task with { DueDate = back, DeadlineDate = task.DeadlineDate?.AddDays(shift), Completions = rest };
    }

    private static List<TaskCompletion> Add(IReadOnlyList<TaskCompletion> completions, TaskCompletion completion)
        => [completion, .. completions.Take(TaskItem.MaxCompletions - 1)];

    // ---- Merge -------------------------------------------------------------------------------------------------------

    /// <summary>
    /// Merges a save (<paramref name="mine"/>, made from <paramref name="original"/>) with the newer version <paramref name="theirs"/>: what this save changed
    /// wins, every other field comes from the newer version; when both changed a field, the later change (this save) wins. Comments and check-offs are
    /// merged by their ids (an entry this save removed stays removed, one the other side added stays). Unknown properties of both sides are kept.
    /// The result has the stamp of <paramref name="theirs"/>; the caller stamps the save.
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
                value = MergeById(o[key] as JsonArray, m[key] as JsonArray, t[key] as JsonArray);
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

    private static JsonArray? MergeById(JsonArray? original, JsonArray? mine, JsonArray? theirs)
    {
        static string? IdOf(JsonNode? node) => node is JsonObject entry && entry["id"] is JsonValue id && id.TryGetValue<string>(out var text) ? text : null;

        var originalIds = (original ?? []).Select(IdOf).OfType<string>().ToHashSet(StringComparer.Ordinal);
        var mineIds = (mine ?? []).Select(IdOf).OfType<string>().ToHashSet(StringComparer.Ordinal);
        var theirIds = (theirs ?? []).Select(IdOf).OfType<string>().ToHashSet(StringComparer.Ordinal);
        var merged = new List<JsonNode>();
        var taken = new HashSet<string>(StringComparer.Ordinal);

        // the entries of both, minus what one side removed; mine first where both have it (the order of the newer side otherwise)
        foreach (var entry in (mine ?? []).Concat(theirs ?? []))
        {
            if (entry is null || IdOf(entry) is not { } id || !taken.Add(id))
            {
                continue;
            }

            var removedByMe = originalIds.Contains(id) && !mineIds.Contains(id);
            var removedByThem = originalIds.Contains(id) && !theirIds.Contains(id);
            if (!removedByMe && !removedByThem)
            {
                merged.Add(entry);
            }
        }

        // newest first when the entries carry a moment (check-offs: at, comments: createdAt)
        var ordered = merged
            .OrderByDescending(entry => Moment(entry, "at") ?? Moment(entry, "createdAt") ?? DateTimeOffset.MinValue)
            .ToList();
        if (merged.Any(entry => entry["createdAt"] is not null) && merged.All(entry => entry["at"] is null))
        {
            ordered.Reverse(); // comments read oldest first
        }

        var array = new JsonArray();
        foreach (var entry in ordered.Take(TaskItem.MaxCompletions * 10))
        {
            array.Add(entry.DeepClone());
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
