using System.Text.RegularExpressions;
using MatDo.Localization;

namespace MatDo.Tests;

/// <summary>The catalog of the interface texts: complete in English and German, one place per key, and every key the code asks for is there.</summary>
public sealed partial class TextCatalogTests
{
    // the shell's texts (sign-in, settings of the account, administration) come with its assembly, as Program adds them
    static TextCatalogTests() => TextCatalog.AddSource(typeof(Program).Assembly);

    [Fact]
    public void Every_key_has_english_and_german()
    {
        var missing = TextCatalog.Files()
            .Where(f => Languages.Codes.Any(code => !f.Texts.TryGetValue(code, out var text) || string.IsNullOrWhiteSpace(text)))
            .Select(f => $"{f.File}: {f.Key}")
            .ToList();
        Assert.Empty(missing);
    }

    [Fact]
    public void Every_key_lives_in_one_file()
    {
        var twice = TextCatalog.Files().GroupBy(f => f.Key).Where(g => g.Count() > 1).Select(g => g.Key).ToList();
        Assert.Empty(twice);
    }

    [Fact]
    public void Placeholders_are_the_same_in_both_languages()
    {
        var wrong = TextCatalog.Files()
            .Where(f => Placeholders(f.Texts["en"]) != Placeholders(f.Texts["de"]))
            .Select(f => f.Key)
            .ToList();
        Assert.Empty(wrong);
    }

    [Fact]
    public void Every_key_of_the_code_is_in_the_catalog()
    {
        var missing = UsedKeys("MatDo").Concat(UsedKeys("MatDo.Web")).Where(k => !k.EndsWith('.') && !TextCatalog.Entries.ContainsKey(k)).Distinct().ToList();
        Assert.Empty(missing);
    }

    /// <summary>MatDo.Web is hosted by MatCloud too: every text it asks for is in its own files, never only in the standalone shell's.</summary>
    [Fact]
    public void Every_key_of_the_product_is_in_its_own_catalog()
    {
        var own = TextCatalog.Files(typeof(TextCatalog).Assembly).Select(f => f.Key).ToHashSet(StringComparer.Ordinal);
        var missing = UsedKeys("MatDo.Web").Where(k => !k.EndsWith('.') && !own.Contains(k)).ToList();
        Assert.Empty(missing);
    }

    private static SortedSet<string> UsedKeys(string project)
    {
        var source = Path.Combine(FindRoot(), "src", project);
        var files = Directory.EnumerateFiles(source, "*.*", SearchOption.AllDirectories)
            .Where(f => (f.EndsWith(".cs", StringComparison.Ordinal) || f.EndsWith(".cshtml", StringComparison.Ordinal) || f.EndsWith(".js", StringComparison.Ordinal))
                        && !f.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.Ordinal)
                        && !f.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}", StringComparison.Ordinal)
                        && !f.Contains("matui", StringComparison.Ordinal));
        var used = new SortedSet<string>(StringComparer.Ordinal);
        foreach (var file in files)
        {
            var text = File.ReadAllText(file);
            foreach (Match m in KeyRegex().Matches(text))
            {
                used.Add(m.Groups["key"].Value);
            }
        }

        return used;
    }

    [Theory]
    [InlineData("Keywords.Kind.Project")]
    [InlineData("Keywords.Kind.Description.Example")]
    [InlineData("Errors.NotFound.Title")]
    [InlineData("Token.Recurrence")]
    [InlineData("Color.Berry")]
    [InlineData("Js.Kind.manuallabel")]
    public void Keys_built_at_run_time_exist(string key) => Assert.True(TextCatalog.Entries.ContainsKey(key), key);

    [Fact]
    public void The_language_changes_the_text()
    {
        Assert.Equal("Today", Languages.In("en", () => Text.T("Today.Title")));
        Assert.Equal("Heute", Languages.In("de", () => Text.T("Today.Title")));
        Assert.Equal("Mindestens 10 Zeichen.", Languages.In("de", () => Text.T("Account.Password.Hint", 10)));
    }

    private static string Placeholders(string text)
        => string.Join(',', PlaceholderRegex().Matches(text).Select(m => m.Value).Distinct().Order(StringComparer.Ordinal));

    // L["Key"], L["Key", ...], Text.T("Key"), t('Js.Key'), and the keys written as plain strings in a ternary (L[x ? "A.B" : "C.D"]): every quoted Area.Thing of the catalog's areas
    [GeneratedRegex("""["'](?<key>(Common|Shell|Menu|Settings|Password|Admin|Account|Tasks|Priority|QuickAdd|Today|Upcoming|Filter|Completed|Comments|Recurrence|Project|Projects|Sections|Labels|Teams|Keywords|Webhooks|Webhook|Users|System|Lists|Landing|Errors|Js)\.[A-Za-z0-9.]+)["']""")]
    private static partial Regex KeyRegex();

    [GeneratedRegex(@"\{\d+\}")]
    private static partial Regex PlaceholderRegex();

    private static string FindRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "MatDo.slnx")))
        {
            dir = dir.Parent;
        }

        return dir?.FullName ?? throw new InvalidOperationException("MatDo.slnx not found.");
    }
}
