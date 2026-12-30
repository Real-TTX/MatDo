using System.Globalization;
using System.IO.Compression;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace MatDo.Services.Import;

/// <summary>Why a file (or one CSV of a backup) cannot be imported; the page has the words (<c>Import.Problem.*</c>).</summary>
public enum TodoistProblem
{
    Empty,
    NotTodoist,
    TooLarge,
    BadZip,
    NoCsv,
    Unreadable,
}

/// <summary>What the words of a date in the file mean: the day (of a repeating task the first one), the time, the rule.</summary>
/// <param name="StartGuessed">The rule needs a start the file does not have: Todoist leaves it out ("every year starting January 31" becomes "every year").</param>
public sealed record TodoistDate(DateOnly Due, TimeOnly? Time, string? Rule, string? RuleText, bool StartGuessed);

public sealed record TodoistComment(string? Author, string Text);

public sealed class TodoistTask
{
    public required string Content { get; init; }

    public string? Description { get; init; }

    public IReadOnlyList<string> Labels { get; init; } = [];

    /// <summary>1 (highest) to 4 (none), the same numbers as MatDo's (the API of Todoist counts the other way round, its files do not).</summary>
    public int Priority { get; init; } = 4;

    public string? Section { get; init; }

    public TodoistTask? Parent { get; init; }

    public TodoistDate? Date { get; init; }

    /// <summary>The words of a date nobody could read (another language, a rule MatDo does not have).</summary>
    public string? UnreadDate { get; init; }

    public DateOnly? Deadline { get; init; }

    public string? UnreadDeadline { get; init; }

    public int? DurationMinutes { get; init; }

    public bool IsAssigned { get; init; }

    public List<TodoistComment> Comments { get; } = [];
}

/// <summary>One CSV of Todoist: one project.</summary>
public sealed class TodoistProject
{
    public required string Name { get; init; }

    /// <summary>The inbox of the person in Todoist: its tasks go into the inbox of MatDo.</summary>
    public bool IsInbox { get; init; }

    public string View { get; set; } = Data.ProjectViews.List;

    public List<string> Sections { get; } = [];

    public List<TodoistTask> Tasks { get; } = [];

    /// <summary>Comments that belong to no task (the project's own).</summary>
    public List<TodoistComment> Comments { get; } = [];

    /// <summary>Links to files in comments (the files themselves are not in the CSV).</summary>
    public int Files { get; set; }

    /// <summary>Tasks beyond <see cref="TodoistReader.MaxTasks"/>.</summary>
    public int TooMany { get; set; }
}

public sealed record TodoistSkipped(string Name, TodoistProblem Problem);

/// <summary>What was read from an uploaded file: its projects and the files of a backup that were left out, or why nothing could be read.</summary>
public sealed record TodoistFile(IReadOnlyList<TodoistProject> Projects, IReadOnlyList<TodoistSkipped> Skipped, TodoistProblem? Problem = null);

/// <summary>
/// Reads what Todoist exports: the CSV of a project ("Export to CSV") or a backup (a ZIP with one CSV per project). Pure: no database, today comes from outside.
/// The columns are found by their names (older files have fewer): TYPE (task, section, note, meta), CONTENT, DESCRIPTION, PRIORITY, INDENT, AUTHOR, RESPONSIBLE,
/// DATE, DATE_LANG, DURATION, DURATION_UNIT, DEADLINE, DEADLINE_LANG. A note belongs to the task above it, INDENT makes sub-tasks, <c>@name</c> in the content
/// is a label. The words of a date go through the parser of the quick add. The limits keep a hostile file (a ZIP bomb, millions of rows) from hurting the server.
/// </summary>
public static partial class TodoistReader
{
    /// <summary>The largest upload.</summary>
    public const long MaxUpload = 25L * 1024 * 1024;

    /// <summary>Tasks per project (Todoist itself allows 300).</summary>
    public const int MaxTasks = 5000;

    public const int MaxProjects = 500;

    private const int MaxRows = 50_000;
    private const long MaxFile = 10L * 1024 * 1024;
    private const long MaxUnpacked = 100L * 1024 * 1024;

    /// <summary>Reads an upload; whether it is a ZIP says its content, not its name.</summary>
    public static async Task<TodoistFile> ReadAsync(string fileName, Stream upload, DateOnly today, TimeOnly now, CancellationToken ct = default)
    {
        var bytes = await ReadBytesAsync(upload, MaxUpload, ct);
        if (bytes is null)
        {
            return new TodoistFile([], [], TodoistProblem.TooLarge);
        }

        if (bytes.Length == 0)
        {
            return new TodoistFile([], [], TodoistProblem.Empty);
        }

        if (bytes is [(byte)'P', (byte)'K', ..])
        {
            return await ReadZipAsync(bytes, today, now, ct);
        }

        var (project, problem) = ReadCsv(fileName, Decode(bytes), today, now);
        return project is null ? new TodoistFile([], [], problem) : new TodoistFile([project], []);
    }

    private static async Task<TodoistFile> ReadZipAsync(byte[] bytes, DateOnly today, TimeOnly now, CancellationToken ct)
    {
        ZipArchive zip;
        try
        {
            zip = new ZipArchive(new MemoryStream(bytes), ZipArchiveMode.Read);
        }
        catch (InvalidDataException)
        {
            return new TodoistFile([], [], TodoistProblem.BadZip);
        }

        using (zip)
        {
            // what macOS adds when it packs a folder again is no project
            var entries = zip.Entries
                .Where(e => e.Name.EndsWith(".csv", StringComparison.OrdinalIgnoreCase) && !e.Name.StartsWith("._", StringComparison.Ordinal)
                            && !e.FullName.StartsWith("__MACOSX", StringComparison.OrdinalIgnoreCase))
                .OrderBy(e => e.FullName, StringComparer.OrdinalIgnoreCase)
                .ToList();
            if (entries.Count == 0)
            {
                return new TodoistFile([], [], TodoistProblem.NoCsv);
            }

            var projects = new List<TodoistProject>();
            var skipped = new List<TodoistSkipped>();
            var left = MaxUnpacked;
            foreach (var entry in entries)
            {
                if (projects.Count >= MaxProjects || left <= 0)
                {
                    skipped.Add(new TodoistSkipped(NameOf(entry.Name), TodoistProblem.TooLarge));
                    continue;
                }

                byte[]? csv;
                try
                {
                    // counted while unpacking: the size in the directory of a ZIP can lie
                    await using var stream = entry.Open();
                    csv = await ReadBytesAsync(stream, Math.Min(MaxFile, left), ct);
                }
                catch (Exception e) when (e is InvalidDataException or NotSupportedException or IOException)
                {
                    skipped.Add(new TodoistSkipped(NameOf(entry.Name), TodoistProblem.Unreadable));
                    continue;
                }

                if (csv is null)
                {
                    left -= MaxFile;
                    skipped.Add(new TodoistSkipped(NameOf(entry.Name), TodoistProblem.TooLarge));
                    continue;
                }

                left -= csv.Length;
                var (project, problem) = ReadCsv(entry.Name, Decode(csv), today, now);
                if (project is null)
                {
                    skipped.Add(new TodoistSkipped(NameOf(entry.Name), problem));
                }
                else
                {
                    projects.Add(project);
                }
            }

            return new TodoistFile(projects, skipped, projects.Count == 0 ? TodoistProblem.NotTodoist : null);
        }
    }

    /// <summary>Reads one CSV; null with the reason when it is none of Todoist.</summary>
    public static (TodoistProject? Project, TodoistProblem Problem) ReadCsv(string fileName, string text, DateOnly today, TimeOnly now)
    {
        var rows = Rows(text);
        if (rows.Count == 0)
        {
            return (null, TodoistProblem.Empty);
        }

        var columns = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        for (var i = 0; i < rows[0].Length; i++)
        {
            columns.TryAdd(rows[0][i].Trim(), i);
        }

        if (!columns.ContainsKey("TYPE") || !columns.ContainsKey("CONTENT"))
        {
            return (null, TodoistProblem.NotTodoist);
        }

        var name = NameOf(fileName);
        var project = new TodoistProject { Name = name, IsInbox = name.Equals("Inbox", StringComparison.OrdinalIgnoreCase) || name.Equals("Eingang", StringComparison.OrdinalIgnoreCase) };
        string? section = null;
        TodoistTask? last = null;
        var above = new Stack<(int Indent, TodoistTask Task)>();
        foreach (var row in rows.Skip(1))
        {
            string Get(string column) => columns.TryGetValue(column, out var i) && i < row.Length ? row[i].Trim() : string.Empty;
            var content = Get("CONTENT");
            switch (Get("TYPE").ToLowerInvariant())
            {
                case "meta" when content.StartsWith("view_style=", StringComparison.OrdinalIgnoreCase):
                    project.View = Data.ProjectViews.Of(content["view_style=".Length..].Trim().ToLowerInvariant());
                    break;

                case "section":
                    // two sections of one name become one: MatDo has a name once per project
                    section = content.Length == 0 ? null : project.Sections.FirstOrDefault(s => s.Equals(content, StringComparison.OrdinalIgnoreCase)) ?? content;
                    if (section is not null && !project.Sections.Contains(section))
                    {
                        project.Sections.Add(section);
                    }

                    last = null;
                    above.Clear();
                    break;

                case "note" when content.Length > 0:
                    var (note, files) = WithLinks(content);
                    project.Files += files;
                    (last?.Comments ?? project.Comments).Add(new TodoistComment(PersonOf(Get("AUTHOR")), note));
                    break;

                case "task" when content.Length > 0:
                    if (project.Tasks.Count >= MaxTasks)
                    {
                        // its comments must not end up at the task before it
                        project.TooMany++;
                        last = new TodoistTask { Content = content };
                        break;
                    }

                    var indent = int.TryParse(Get("INDENT"), NumberStyles.None, CultureInfo.InvariantCulture, out var n) && n > 0 ? n : 1;
                    while (above.Count > 0 && above.Peek().Indent >= indent)
                    {
                        above.Pop();
                    }

                    last = ReadTask(content, Get, section, above.Count > 0 ? above.Peek().Task : null, today, now);
                    project.Tasks.Add(last);
                    above.Push((indent, last));
                    break;
            }
        }

        return (project, default);
    }

    private static TodoistTask ReadTask(string content, Func<string, string> get, string? section, TodoistTask? parent, DateOnly today, TimeOnly now)
    {
        var labels = new List<string>();
        var title = Spaces().Replace(LabelToken().Replace(content, m =>
        {
            labels.Add(m.Groups[1].Value);
            return " ";
        }), " ").Trim();

        var dateWords = get("DATE");
        var date = ReadDate(dateWords, get("DATE_LANG"), today, now);
        var deadlineWords = get("DEADLINE");
        var deadline = ReadDate(deadlineWords, get("DEADLINE_LANG"), today, now);
        return new TodoistTask
        {
            Content = title.Length > 0 ? title : content,
            Labels = [.. labels.Distinct(StringComparer.OrdinalIgnoreCase)],
            Description = get("DESCRIPTION") is { Length: > 0 } description ? description : null,
            Priority = int.TryParse(get("PRIORITY"), NumberStyles.None, CultureInfo.InvariantCulture, out var p) && p is >= 1 and <= 4 ? p : 4,
            Section = section,
            Parent = parent,
            Date = date,
            UnreadDate = date is null && dateWords.Length > 0 ? dateWords : null,
            Deadline = deadline?.Rule is null ? deadline?.Due : null,
            UnreadDeadline = (deadline is null || deadline.Rule is not null) && deadlineWords.Length > 0 ? deadlineWords : null,
            DurationMinutes = Minutes(get("DURATION"), get("DURATION_UNIT")),
            IsAssigned = get("RESPONSIBLE").Length > 0,
        };
    }

    /// <summary>
    /// The words of DATE: a written date (2026-12-31, with a time), or what a person types ("every monday at 9:00", "31. Dez."), read by the parser of the quick add
    /// in German and English. All of the words must be understood: half a rule would be a wrong one. Other languages only as a plain date.
    /// </summary>
    public static TodoistDate? ReadDate(string words, string language, DateOnly today, TimeOnly now)
    {
        words = words.Trim();
        if (words.Length is 0 or > 200)
        {
            return null;
        }

        DateOnly? start = null;
        TimeOnly? time = null;
        var rest = words;
        if (IsoDate().Match(words) is { Success: true } iso)
        {
            if (!DateOnly.TryParseExact(iso.Groups["d"].Value, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var day))
            {
                return null;
            }

            start = day;
            if (iso.Groups["t"].Success)
            {
                if (!TimeOnly.TryParseExact(iso.Groups["t"].Value, ["HH:mm", "H:mm"], CultureInfo.InvariantCulture, DateTimeStyles.None, out var at))
                {
                    return null;
                }

                time = at;
            }

            rest = words[iso.Length..].Trim();
            if (rest.Length == 0)
            {
                return new TodoistDate(day, time, null, null, false);
            }
        }

        // "every! month" and "after 3 days" count from the check-off
        rest = Short().Replace(rest, "every");
        var fromDone = FromDone().IsMatch(rest);
        rest = FromDone().Replace(rest, m => m.Value.StartsWith("after", StringComparison.OrdinalIgnoreCase) ? "every " : m.Groups[1].Value + " ");
        var phrase = TodoistPhrases.Read(rest);
        if (phrase is not null)
        {
            // what follows a phrase of Todoist (a time, a start, an end) is read as if it stood behind a plain rule
            rest = "every day" + phrase.Rest;
        }

        var parse = QuickAddParser.Parse(rest, new ParseContext { Today = today, Now = now, AllowNewLabels = false });
        if (Joiners().Replace(parse.Title, " ").Trim().Length > 0 || parse.Tokens.Any(t => t.Kind is not (TokenKind.Date or TokenKind.Time or TokenKind.Recurrence)))
        {
            return start is null ? ReadForeign(words, language) : null;
        }

        if ((phrase?.Rule ?? parse.Recurrence) is { } text && Recurrence.Parse(text) is { } read)
        {
            var hasDate = parse.Tokens.Any(t => t.Kind == TokenKind.Date);

            // a day beside a rule is where it starts only when the words say so: otherwise the rule was read wrong ("every 3rd friday" is not the 3rd)
            if (hasDate && !StartWord().IsMatch(rest))
            {
                return null;
            }

            var rule = (read with { FromDone = read.FromDone || fromDone, Until = Recurrence.Until(parse.Recurrence) }).ToString();
            var from = start ?? (hasDate ? parse.DueDate : null);
            time ??= parse.DueTime ?? phrase?.Time;

            // an unknown start is today (or the first day that fits), also when its time has passed: a whole year later would be a worse guess
            var guessed = from is null && phrase?.Day is null && NeedsStart(rule);
            var due = guessed ? Recurrence.FirstOnOrAfter(rule, today)
                : phrase is not null ? phrase.First(from ?? today)
                : start is { } s ? Recurrence.FirstOnOrAfter(rule, s)
                : parse.DueDate ?? Recurrence.FirstOnOrAfter(rule, today);
            if (!guessed && from is null && due == today && time <= now)
            {
                due = Recurrence.Next(rule, due, today);
            }

            return new TodoistDate(due, time, rule, words, guessed);
        }

        return start is null && !fromDone && parse.DueDate is { } date ? new TodoistDate(date, parse.DueTime, null, null, false) : null;
    }

    /// <summary>Is the day of the first time open: a month or a year without its day, a week without its weekday, or every n-th of anything.</summary>
    private static bool NeedsStart(string rule)
        => Recurrence.Parse(rule) is { } r && (r.Every > 1 || r.Kind switch
        {
            'y' => true,
            'm' => r.MonthDay is null && !r.LastDay && r.Nth is null,
            'w' => r.Days.Count == 0,
            _ => false,
        });

    /// <summary>A plain date in the language the file names ("15 janv. 2027"), with its year: without one it would be a guess.</summary>
    private static TodoistDate? ReadForeign(string words, string language)
    {
        if (language.Length is 0 or > 8 || !Year().IsMatch(words))
        {
            return null;
        }

        try
        {
            return DateTime.TryParse(words, CultureInfo.GetCultureInfo(language.Replace('_', '-')), DateTimeStyles.None, out var at)
                ? new TodoistDate(DateOnly.FromDateTime(at), words.Contains(':', StringComparison.Ordinal) ? TimeOnly.FromDateTime(at) : null, null, null, false)
                : null;
        }
        catch (CultureNotFoundException)
        {
            return null;
        }
    }

    private static int? Minutes(string duration, string unit)
        => int.TryParse(duration, NumberStyles.None, CultureInfo.InvariantCulture, out var n) && n is > 0 and <= 1440
            ? Domain.Records.TaskRules.Duration(unit.StartsWith("day", StringComparison.OrdinalIgnoreCase) ? n * 1440 : n)
            : null;

    /// <summary>An attachment is written into the text of a comment as <c>[[file {json}]]</c>: its name and its address instead.</summary>
    private static (string Text, int Files) WithLinks(string text)
    {
        var files = 0;
        var result = FileToken().Replace(text, m =>
        {
            try
            {
                using var json = JsonDocument.Parse(m.Groups[1].Value);
                string? Get(string key) => json.RootElement.TryGetProperty(key, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
                var url = Get("file_url") ?? Get("url");
                var link = string.Join(": ", new[] { Get("file_name") ?? Get("title"), url }.Where(p => !string.IsNullOrWhiteSpace(p)));
                if (link.Length == 0)
                {
                    return m.Value;
                }

                files++;
                return link;
            }
            catch (JsonException)
            {
                return m.Value;
            }
        });
        return (result.Trim(), files);
    }

    /// <summary>"Evan (14781400)" is Evan.</summary>
    private static string? PersonOf(string author) => PersonId().Replace(author, string.Empty).Trim() is { Length: > 0 } name ? name : null;

    /// <summary>The name of the project from the name of its file: "Haus [2203306141].csv" of a backup is Haus.</summary>
    private static string NameOf(string fileName)
    {
        var name = fileName.Replace('\\', '/');
        name = name[(name.LastIndexOf('/') + 1)..];
        name = name.EndsWith(".csv", StringComparison.OrdinalIgnoreCase) ? name[..^4] : name;
        name = ProjectId().Replace(name, string.Empty).Trim();
        return name.Length == 0 ? "Todoist" : name;
    }

    private static async Task<byte[]?> ReadBytesAsync(Stream stream, long max, CancellationToken ct)
    {
        using var all = new MemoryStream();
        var buffer = new byte[81920];
        int read;
        while ((read = await stream.ReadAsync(buffer, ct)) > 0)
        {
            if (all.Length + read > max)
            {
                return null;
            }

            all.Write(buffer, 0, read);
        }

        return all.ToArray();
    }

    private static string Decode(byte[] bytes)
    {
        using var reader = new StreamReader(new MemoryStream(bytes), Encoding.UTF8, detectEncodingFromByteOrderMarks: true);

        // PostgreSQL takes no NUL in a text
        return reader.ReadToEnd().Replace("\0", string.Empty, StringComparison.Ordinal);
    }

    /// <summary>The rows of a CSV (RFC 4180: quotes, commas and line breaks inside them, doubled quotes); empty rows are left out. A German Excel saves it with semicolons.</summary>
    private static List<string[]> Rows(string text)
    {
        var firstLine = text.AsSpan(0, text.AsSpan().IndexOfAny('\r', '\n') is >= 0 and var end ? end : text.Length);
        var separator = firstLine.Count(';') > firstLine.Count(',') ? ';' : ',';
        var rows = new List<string[]>();
        var row = new List<string>();
        var field = new StringBuilder();
        var quoted = false;

        void EndRow()
        {
            row.Add(field.ToString());
            field.Clear();
            if (row.Any(f => !string.IsNullOrWhiteSpace(f)))
            {
                rows.Add([.. row]);
            }

            row.Clear();
        }

        for (var i = 0; i < text.Length && rows.Count < MaxRows; i++)
        {
            var c = text[i];
            if (quoted)
            {
                if (c != '"')
                {
                    field.Append(c);
                }
                else if (i + 1 < text.Length && text[i + 1] == '"')
                {
                    field.Append('"');
                    i++;
                }
                else
                {
                    quoted = false;
                }
            }
            else if (c == '"')
            {
                quoted = true;
            }
            else if (c == separator)
            {
                row.Add(field.ToString());
                field.Clear();
            }
            else if (c is '\r' or '\n')
            {
                EndRow();
            }
            else
            {
                field.Append(c);
            }
        }

        if (field.Length > 0 || row.Count > 0)
        {
            EndRow();
        }

        return rows;
    }

    // a label starts with a letter: "@30min" and the @ of an address stay in the title
    [GeneratedRegex(@"(?<=^|\s)@(\p{L}[\p{L}\p{N}_-]*)")]
    private static partial Regex LabelToken();

    [GeneratedRegex(@"\s{2,}")]
    private static partial Regex Spaces();

    [GeneratedRegex(@"^(?<d>\d{4}-\d{2}-\d{2})(?:[T ](?<t>\d{1,2}:\d{2})(?::\d{2}(?:\.\d+)?)?(?:Z|[+-]\d{2}:?\d{2})?)?(?=\s|$)")]
    private static partial Regex IsoDate();

    // the words between the parts of a date that say nothing themselves
    [GeneratedRegex(@"\b(?:at|on|from|starting|beginnend|um|am|ab|den|uhr)\b|[,.;]", RegexOptions.IgnoreCase)]
    private static partial Regex Joiners();

    [GeneratedRegex(@"^ev(?=!|\s)", RegexOptions.IgnoreCase)]
    private static partial Regex Short();

    [GeneratedRegex(@"^(?:(every|jede[nrs]?|alle)\s*!\s*|after\s+(?=\d))", RegexOptions.IgnoreCase)]
    private static partial Regex FromDone();

    [GeneratedRegex(@"\b(?:starting|from|ab|beginnend)\b", RegexOptions.IgnoreCase)]
    private static partial Regex StartWord();

    [GeneratedRegex(@"(?<!\d)\d{4}(?!\d)")]
    private static partial Regex Year();

    [GeneratedRegex(@"\[\[file\s+(\{.*?\})\s*\]\]", RegexOptions.Singleline)]
    private static partial Regex FileToken();

    [GeneratedRegex(@"\s*\(\d+\)\s*$")]
    private static partial Regex PersonId();

    [GeneratedRegex(@"\s*\[\d+\]\s*$")]
    private static partial Regex ProjectId();
}
