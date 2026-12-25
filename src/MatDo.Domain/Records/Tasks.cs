using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;
using MatDo.Domain.Parsing;

namespace MatDo.Domain.Records;

/// <summary>The kinds of records of a list (docs/FORMAT.md › Records).</summary>
public enum RecordKind
{
    Project = 0,
    Label = 1,
    Task = 2,
}

/// <summary>
/// One record of a list – a project, a label or a task – in the one JSON shape of every kind of list: a file of a folder list, an item of the MatCloud,
/// a body of MatDo's app API (docs/FORMAT.md). The identity is <see cref="Id"/> (a GUID in folder and cloud lists, MatDo's number as text), never a file
/// name. <see cref="Extra"/> keeps the properties this MatDo does not know, so a newer client's fields survive an older one.
/// </summary>
public interface ITaskRecord
{
    string Id { get; }

    /// <summary>Raised by every save (in a MatDo list: the server's).</summary>
    long Revision { get; }

    DateTimeOffset UpdatedAt { get; }

    /// <summary>The device or person that wrote it last.</summary>
    string UpdatedBy { get; }

    /// <summary>A record of a newer format (above <see cref="RecordFormat.FormatVersion"/>) is shown but not written.</summary>
    int? FormatVersion { get; }

    Dictionary<string, JsonElement>? Extra { get; }
}

/// <summary>A section of a project (a heading its tasks are grouped under).</summary>
public sealed record ProjectSection
{
    public string Id { get; set; } = "";

    public string Name { get; set; } = "";

    public int SortOrder { get; set; }

    [JsonExtensionData]
    public Dictionary<string, JsonElement>? Extra { get; set; }
}

/// <summary>A project with its sections. Exactly one project of a list is the inbox ("Eingang").</summary>
public sealed record TaskProject : ITaskRecord
{
    public string Id { get; set; } = "";

    public long Revision { get; set; }

    public DateTimeOffset UpdatedAt { get; set; }

    public string UpdatedBy { get; set; } = "";

    public int? FormatVersion { get; set; }

    public string Name { get; set; } = "";

    /// <summary>One of MatDo's palette (<see cref="Palette"/>).</summary>
    public string Color { get; set; } = "#808080";

    public string? ParentId { get; set; }

    public bool IsInbox { get; set; }

    public bool IsFavorite { get; set; }

    public bool IsArchived { get; set; }

    public int SortOrder { get; set; }

    public IReadOnlyList<ProjectSection> Sections { get; set; } = [];

    /// <summary>How the project is shown: <see cref="ProjectViews.List"/>, <see cref="ProjectViews.Board"/> or <see cref="ProjectViews.Calendar"/> (docs/FORMAT.md ›
    /// Project). The project's, not a device's: every device and every member of a MatDo team sees the same. A newer client's view is kept as it came and
    /// shown as the list (<see cref="ProjectViews.Of"/>).</summary>
    public string View { get; set; } = ProjectViews.List;

    /// <summary>The team of a MatDo project (read only, only from MatDo).</summary>
    public string? TeamId { get; set; }

    public string? TeamName { get; set; }

    [JsonExtensionData]
    public Dictionary<string, JsonElement>? Extra { get; set; }
}

/// <summary>The views of a project (<see cref="TaskProject.View"/>, the field <c>view</c> of the format and of MatDo's app API).</summary>
public static class ProjectViews
{
    public const string List = "list";

    public const string Board = "board";

    public const string Calendar = "calendar";

    /// <summary>The view a stored value is shown as: the board or the calendar, anything else (missing, a newer client's) the list.</summary>
    public static string Of(string? value) => value is Board or Calendar ? value : List;

    public static bool IsKnown(string? value) => value is List or Board or Calendar;
}

/// <summary>A label of tasks.</summary>
public sealed record TaskLabel : ITaskRecord
{
    public string Id { get; set; } = "";

    public long Revision { get; set; }

    public DateTimeOffset UpdatedAt { get; set; }

    public string UpdatedBy { get; set; } = "";

    public int? FormatVersion { get; set; }

    public string Name { get; set; } = "";

    public string Color { get; set; } = "#808080";

    public bool IsFavorite { get; set; }

    public int SortOrder { get; set; }

    [JsonExtensionData]
    public Dictionary<string, JsonElement>? Extra { get; set; }
}

/// <summary>A comment of a task.</summary>
public sealed record TaskComment
{
    public string Id { get; set; } = "";

    public string Author { get; set; } = "";

    public string Text { get; set; } = "";

    public DateTimeOffset CreatedAt { get; set; }

    [JsonExtensionData]
    public Dictionary<string, JsonElement>? Extra { get; set; }
}

/// <summary>
/// A file hung on a task (ThixDo docs/ATTACHMENTS.md): its name, size and type, who added it and when. The bytes are not in the record – a MatDo server
/// serves them at <c>attachments/{id}</c> of its app API; a folder list keeps the files in <c>Anhänge/&lt;task id&gt;/</c> and leaves this list empty.
/// </summary>
public sealed record TaskAttachment
{
    public string Id { get; set; } = "";

    public string Name { get; set; } = "";

    /// <summary>The size in bytes.</summary>
    public long Size { get; set; }

    /// <summary>The media type it came with (<c>application/pdf</c>), null when unknown.</summary>
    public string? ContentType { get; set; }

    public DateTimeOffset CreatedAt { get; set; }

    /// <summary>The name of the person or device that added it.</summary>
    public string CreatedBy { get; set; } = "";

    /// <summary>The MatDo user who added it (only they can remove it); folder lists leave it out.</summary>
    public string? CreatedById { get; set; }

    [JsonExtensionData]
    public Dictionary<string, JsonElement>? Extra { get; set; }
}

/// <summary>One check-off of a task: when, by whom, for which date, and the date a repeating task moved to.</summary>
public sealed record TaskCompletion
{
    public string Id { get; set; } = "";

    public DateTimeOffset At { get; set; }

    public string By { get; set; } = "";

    public DateOnly? DueDate { get; set; }

    public DateOnly? NextDue { get; set; }

    [JsonExtensionData]
    public Dictionary<string, JsonElement>? Extra { get; set; }
}

/// <summary>A task. Dates are "floating" (the person's day, no zone), like MatDo.</summary>
public sealed record TaskItem : ITaskRecord
{
    public string Id { get; set; } = "";

    public long Revision { get; set; }

    public DateTimeOffset UpdatedAt { get; set; }

    public string UpdatedBy { get; set; } = "";

    public int? FormatVersion { get; set; }

    public DateTimeOffset CreatedAt { get; set; }

    public string ProjectId { get; set; } = "";

    public string? SectionId { get; set; }

    public string? ParentId { get; set; }

    public string Content { get; set; } = "";

    public string? Description { get; set; }

    /// <summary>1 (highest) … 4 (none), as MatDo.</summary>
    public int Priority { get; set; } = 4;

    public DateOnly? DueDate { get; set; }

    [JsonConverter(typeof(ShortTimeConverter))]
    public TimeOnly? DueTime { get; set; }

    /// <summary>How long the task takes, in minutes (1 … <see cref="MaxDurationMinutes"/>); null: not said. It stands without a time too (a task still to be planned).</summary>
    public int? DurationMinutes { get; set; }

    /// <summary>
    /// Only for a repeating task: the time of this one occurrence (<c>yyyy-MM-ddTHH:mm</c>), when it was moved in the timeline of the day. It counts while
    /// its day is the <see cref="DueDate"/> – the check-off moves that on, so the next occurrence is at <see cref="DueTime"/> again. Read <see cref="Time"/>.
    /// </summary>
    [JsonConverter(typeof(ShortMomentConverter))]
    public DateTime? PlannedAt { get; set; }

    /// <summary>MatDo's rule (<c>d:1</c>, <c>w:1:1,4</c>, <c>m:1:L;c;u=2027-06-30</c>; <see cref="MatDo.Domain.Parsing.Recurrence"/>).</summary>
    public string? Recurrence { get; set; }

    public string? RecurrenceText { get; set; }

    public DateOnly? DeadlineDate { get; set; }

    /// <summary>The ids of the labels.</summary>
    public IReadOnlyList<string> Labels { get; set; } = [];

    public bool IsCompleted { get; set; }

    public DateTimeOffset? CompletedAt { get; set; }

    public int SortOrder { get; set; }

    public string? AssigneeId { get; set; }

    public string? AssigneeName { get; set; }

    /// <summary><c>App</c>, <c>Webhook</c>, <c>Offline</c>, <c>Mobile</c>.</summary>
    public string Source { get; set; } = TaskSources.App;

    public IReadOnlyList<TaskComment> Comments { get; set; } = [];

    /// <summary>The check-offs, newest first, at most <see cref="MaxCompletions"/>.</summary>
    public IReadOnlyList<TaskCompletion> Completions { get; set; } = [];

    /// <summary>
    /// The attachments, oldest first – null (not written) when there are none, so a record without attachments keeps the JSON it had. A MatDo list fills it;
    /// a folder list keeps its files in a folder and leaves it out.
    /// </summary>
    public IReadOnlyList<TaskAttachment>? Attachments { get; set; }

    [JsonExtensionData]
    public Dictionary<string, JsonElement>? Extra { get; set; }

    public const int MaxCompletions = 100;

    /// <summary>The longest duration of a task: a day.</summary>
    public const int MaxDurationMinutes = 1440;

    /// <summary>The time of the task on its date: its own, or the one this occurrence was moved to (<see cref="PlannedAt"/>).</summary>
    [JsonIgnore]
    public TimeOnly? Time => TaskRules.TimeOf(Recurrence, DueDate, DueTime, PlannedAt);

    [JsonIgnore]
    public bool IsRepeating => !string.IsNullOrEmpty(Recurrence);
}

/// <summary>Where a task came from.</summary>
public static class TaskSources
{
    public const string App = "App";
    public const string Webhook = "Webhook";
    public const string Offline = "Offline";
    public const string Mobile = "Mobile";
}

/// <summary>The settings of a list: the keywords of the quick add (<c>Einstellungen.json</c>; a MatDo list reads them from the server).</summary>
public sealed record ListSettings
{
    public const string SettingsId = "settings";

    public string Id { get; set; } = SettingsId;

    public long Revision { get; set; }

    public DateTimeOffset UpdatedAt { get; set; }

    public string UpdatedBy { get; set; } = "";

    /// <summary>The words per kind, by the camelCase name of <see cref="KeywordKind"/> (<c>project</c>, <c>label</c>, …).</summary>
    public Dictionary<string, List<string>> Keywords { get; set; } = new(StringComparer.OrdinalIgnoreCase);

    [JsonExtensionData]
    public Dictionary<string, JsonElement>? Extra { get; set; }

    /// <summary>MatDo's default keywords of a new person (German).</summary>
    public static ListSettings Default => new()
    {
        Keywords = new(StringComparer.OrdinalIgnoreCase)
        {
            ["project"] = ["Projekt"],
            ["label"] = ["Label"],
            ["priority"] = ["Priorität"],
            ["section"] = ["Abschnitt"],
            ["deadline"] = ["Frist"],
            ["description"] = ["Beschreibung"],
        },
    };

    /// <summary>The words of a kind.</summary>
    public IReadOnlyList<string> WordsOf(KeywordKind kind)
        => Keywords.TryGetValue(KeyOf(kind), out var words) ? words : [];

    public static string KeyOf(KeywordKind kind) => JsonNamingPolicy.CamelCase.ConvertName(kind.ToString());
}

/// <summary>MatDo's colours of projects and labels (<c>ProjectService.Colors</c>) with their German names.</summary>
public static class Palette
{
    public static IReadOnlyList<(string Hex, string Name)> Colors { get; } =
    [
        ("#d03d33", "Rot"), ("#eb8909", "Orange"), ("#c9a400", "Gelb"), ("#7ecc49", "Hellgrün"), ("#299438", "Grün"), ("#158fad", "Petrol"),
        ("#14aaf5", "Himmelblau"), ("#246fe0", "Blau"), ("#884dff", "Violett"), ("#af38eb", "Lila"), ("#e05194", "Pink"), ("#b8255f", "Beere"),
        ("#ff8d85", "Lachs"), ("#808080", "Grau"), ("#ccac93", "Taupe"),
    ];

    public static bool IsColor(string? hex) => hex is not null && Colors.Any(color => color.Hex.Equals(hex, StringComparison.OrdinalIgnoreCase));

    public static string NameOf(string hex) => Colors.FirstOrDefault(color => color.Hex.Equals(hex, StringComparison.OrdinalIgnoreCase)).Name ?? hex;
}

/// <summary>A day and a time without a zone as <c>yyyy-MM-ddTHH:mm</c> (FORMAT.md); reads seconds too, anything else is null.</summary>
public sealed class ShortMomentConverter : JsonConverter<DateTime?>
{
    public const string Format = "yyyy-MM-ddTHH:mm";

    public static DateTime? Parse(string? text)
        => DateTime.TryParseExact(text, [Format, "yyyy-MM-ddTHH:mm:ss"], CultureInfo.InvariantCulture, DateTimeStyles.None, out var moment) ? moment : null;

    public override DateTime? Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
        => reader.TokenType == JsonTokenType.Null ? null : Parse(reader.GetString());

    public override void Write(Utf8JsonWriter writer, DateTime? value, JsonSerializerOptions options)
    {
        if (value is { } moment)
        {
            writer.WriteStringValue(moment.ToString(Format, CultureInfo.InvariantCulture));
        }
        else
        {
            writer.WriteNullValue();
        }
    }
}

/// <summary>A time as <c>HH:mm</c> (FORMAT.md); reads <c>HH:mm:ss</c> too.</summary>
public sealed class ShortTimeConverter : JsonConverter<TimeOnly?>
{
    public override TimeOnly? Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        if (reader.TokenType == JsonTokenType.Null)
        {
            return null;
        }

        var text = reader.GetString();
        return TimeOnly.TryParseExact(text, ["HH:mm", "H:mm", "HH:mm:ss", "HH:mm:ss.FFFFFFF"], CultureInfo.InvariantCulture, DateTimeStyles.None, out var time)
            ? time
            : null;
    }

    public override void Write(Utf8JsonWriter writer, TimeOnly? value, JsonSerializerOptions options)
    {
        if (value is { } time)
        {
            writer.WriteStringValue(time.ToString("HH:mm", CultureInfo.InvariantCulture));
        }
        else
        {
            writer.WriteNullValue();
        }
    }
}
