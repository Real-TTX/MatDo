using System.Globalization;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace MatDo.Domain.Tests;

/// <summary>
/// The shared fixtures (src/MatDo.Domain/Fixtures/*.json): the cases every port of the domain must pass – this package, and MatDo for iOS
/// (Real-TTX/MatDoMobile, Swift: <c>ios/Tests/DomainFixtureTests.swift</c>). Each answer of the package must be the one in the file. After a deliberate
/// change of the domain <c>MATDO_WRITE_FIXTURES=1 dotnet test --filter Fixture</c> writes the files anew; the Swift port then follows.
/// </summary>
public sealed class FixtureTests
{
    // Monday, 19 October 2026, 10:00 – the day of every test of the parser
    private static readonly DateOnly Today = new(2026, 10, 19);

    /// <summary>The context of the cases: projects, labels, sections and keywords of a person.</summary>
    internal static JsonObject DefaultContext() => new()
    {
        ["today"] = "2026-10-19",
        ["now"] = "10:00",
        ["projects"] = new JsonArray("EIMER", "Haus und Garten", "Arbeit", "Eingang"),
        ["labels"] = new JsonArray("einkauf", "telefon", "wichtig"),
        ["sections"] = new JsonObject { ["arbeit"] = new JsonArray("Planung", "In Arbeit"), [""] = new JsonArray() },
        ["keywords"] = new JsonObject
        {
            ["project"] = new JsonArray("Projekt", "Project"),
            ["label"] = new JsonArray("Label", "Etikett"),
            ["priority"] = new JsonArray("Priorität", "Priority"),
            ["section"] = new JsonArray("Abschnitt"),
            ["deadline"] = new JsonArray("Deadline", "Frist"),
            ["description"] = new JsonArray("Beschreibung", "Notiz"),
        },
        ["allowNewProjects"] = false,
        ["allowNewLabels"] = true,
    };

    private static readonly JsonSerializerOptions Write = new() { WriteIndented = true, Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    [Fact]
    public void Fixture_quickadd() => Check("quickadd.json", QuickAdd());

    [Fact]
    public void Fixture_recurrence() => Check("recurrence.json", Repetitions());

    // ---- the files -----------------------------------------------------------------------------------------------------

    private static JsonObject QuickAdd()
    {
        var cases = new JsonArray();
        foreach (var text in FixtureCases.Texts)
        {
            cases.Add(new JsonObject { ["text"] = text, ["expect"] = Expect(QuickAddParser.Parse(text, Context(null))) });
        }

        foreach (var (text, allowNew, now, disabled) in FixtureCases.Variants)
        {
            var overrides = new JsonObject();
            if (allowNew)
            {
                overrides["allowNewProjects"] = true;
            }

            if (now is not null)
            {
                overrides["now"] = now;
            }

            if (disabled.Length > 0)
            {
                overrides["disabled"] = new JsonArray([.. disabled.Select(kind => (JsonNode)kind)]);
            }

            cases.Add(new JsonObject { ["text"] = text, ["context"] = overrides, ["expect"] = Expect(QuickAddParser.Parse(text, Context(overrides))) });
        }

        return new JsonObject
        {
            ["about"] = "The quick add of MatDo (MatDo.Domain QuickAddParser): every case is a text read with the context (a case's \"context\" changes some of it); " +
                        "\"expect\" is the answer. Dates yyyy-MM-dd, times HH:mm, token positions in UTF-16 code units. Written by MatDo's tests (FixtureTests); " +
                        "every port must give the same answers.",
            ["context"] = DefaultContext(),
            ["cases"] = cases,
        };
    }

    private static JsonObject Repetitions()
    {
        var de = (Func<string, string> f, string rule) => Languages.In("de", () => f(rule));
        var en = (Func<string, string> f, string rule) => Languages.In("en", () => f(rule));
        return new JsonObject
        {
            ["about"] = "The rules of repeating tasks of MatDo (MatDo.Domain Recurrence): their next date on a check-off, their first date from a start, which " +
                        "rules are valid and how they read back and are described (German, English), the parts of a month a date can repeat on. Written by " +
                        "MatDo's tests (FixtureTests); every port must give the same answers.",
            ["nextDue"] = new JsonArray([.. FixtureCases.NextDue.Select(c => (JsonNode)new JsonObject
            {
                ["rule"] = c.Rule,
                ["due"] = c.Due,
                ["today"] = c.Today,
                ["expect"] = Iso(Recurrence.NextDue(c.Rule, Date(c.Due), Date(c.Today)!.Value)),
            })]),
            ["firstOnOrAfter"] = new JsonArray([.. FixtureCases.FirstOnOrAfter.Select(c => (JsonNode)new JsonObject
            {
                ["rule"] = c.Rule,
                ["start"] = c.Start,
                ["expect"] = Iso(Recurrence.FirstOnOrAfter(c.Rule, Date(c.Start)!.Value)),
            })]),
            ["rules"] = new JsonArray([.. FixtureCases.Rules.Select(rule => (JsonNode)new JsonObject
            {
                ["rule"] = rule,
                ["valid"] = Recurrence.IsValid(rule),
                ["text"] = Recurrence.Parse(rule)?.ToString(),
                ["de"] = Recurrence.IsValid(rule) ? de(Recurrence.Describe, rule) : null,
                ["en"] = Recurrence.IsValid(rule) ? en(Recurrence.Describe, rule) : null,
            })]),
            ["monthParts"] = new JsonArray([.. FixtureCases.MonthParts.Select(due => (JsonNode)new JsonObject
            {
                ["due"] = due,
                ["parts"] = new JsonArray([.. Recurrence.MonthParts(Date(due)!.Value).Select(part => (JsonNode)part.Part)]),
                ["de"] = new JsonArray([.. Languages.In("de", () => Recurrence.MonthParts(Date(due)!.Value)).Select(part => (JsonNode)part.Label)]),
            })]),
        };
    }

    // ---- reading a case ------------------------------------------------------------------------------------------------

    private static ParseContext Context(JsonObject? overrides)
    {
        var c = DefaultContext();
        foreach (var (key, value) in overrides ?? [])
        {
            c[key] = value?.DeepClone();
        }

        return new ParseContext
        {
            Today = Date((string?)c["today"])!.Value,
            Now = TimeOnly.ParseExact((string)c["now"]!, "HH:mm", CultureInfo.InvariantCulture),
            Projects = Strings(c["projects"]),
            Labels = Strings(c["labels"]),
            Sections = c["sections"]!.AsObject().ToDictionary(pair => pair.Key, pair => Strings(pair.Value)),
            Keywords = c["keywords"]!.AsObject().ToDictionary(pair => Enum.Parse<KeywordKind>(pair.Key, ignoreCase: true), pair => Strings(pair.Value)),
            AllowNewProjects = (bool)c["allowNewProjects"]!,
            AllowNewLabels = (bool)c["allowNewLabels"]!,
            Disabled = c["disabled"] is JsonArray disabled ? disabled.Select(kind => Enum.Parse<TokenKind>((string)kind!, ignoreCase: true)).ToHashSet() : [],
        };
    }

    private static JsonObject Expect(ParseResult r) => new()
    {
        ["title"] = r.Title,
        ["project"] = r.Project,
        ["projectIsNew"] = r.ProjectIsNew,
        ["section"] = r.Section,
        ["labels"] = new JsonArray([.. r.Labels.Select(label => (JsonNode)label)]),
        ["priority"] = r.Priority,
        ["dueDate"] = Iso(r.DueDate),
        ["dueTime"] = r.DueTime?.ToString("HH:mm", CultureInfo.InvariantCulture),
        ["durationMinutes"] = r.DurationMinutes,
        ["recurrence"] = r.Recurrence,
        ["recurrenceText"] = r.RecurrenceText,
        ["deadline"] = Iso(r.Deadline),
        ["description"] = r.Description,
        ["tokens"] = new JsonArray([.. r.Tokens.Select(t => (JsonNode)new JsonObject
        {
            ["kind"] = JsonNamingPolicy.CamelCase.ConvertName(t.Kind.ToString()),
            ["start"] = t.Start,
            ["length"] = t.Length,
            ["text"] = t.Text,
        })]),
    };

    // ---- the check -----------------------------------------------------------------------------------------------------

    /// <summary>The file must hold exactly the answers of the package (with MATDO_WRITE_FIXTURES=1: written anew).</summary>
    private static void Check(string name, JsonObject expected)
    {
        var text = expected.ToJsonString(Write).Replace("\r\n", "\n", StringComparison.Ordinal) + "\n";
        if (Environment.GetEnvironmentVariable("MATDO_WRITE_FIXTURES") == "1")
        {
            File.WriteAllText(Path.Combine(SourceFolder(), name), text);
            return;
        }

        var stored = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Fixtures", name)).Replace("\r\n", "\n", StringComparison.Ordinal);
        var storedCases = JsonNode.Parse(stored)!.AsObject();
        foreach (var (key, value) in expected)
        {
            if (value is JsonArray list && storedCases[key] is JsonArray storedList)
            {
                Assert.Equal(storedList.Count, list.Count);
                for (var i = 0; i < list.Count; i++)
                {
                    Assert.True(JsonNode.DeepEquals(storedList[i], list[i]),
                        $"{name} › {key}[{i}]: the file says\n{storedList[i]!.ToJsonString(Write)}\nthe package answers\n{list[i]!.ToJsonString(Write)}");
                }
            }
        }

        Assert.Equal(stored, text);
    }

    private static string SourceFolder()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "MatDo.slnx")))
        {
            dir = dir.Parent;
        }

        return Path.Combine(dir?.FullName ?? throw new InvalidOperationException("MatDo.slnx not found"), "src", "MatDo.Domain", "Fixtures");
    }

    private static IReadOnlyList<string> Strings(JsonNode? node) => node is JsonArray list ? [.. list.Select(item => (string)item!)] : [];

    private static DateOnly? Date(string? text) => text is null ? null : DateOnly.ParseExact(text, "yyyy-MM-dd", CultureInfo.InvariantCulture);

    private static string? Iso(DateOnly? date) => date?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
}
