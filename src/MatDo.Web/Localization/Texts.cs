using System.Collections.Frozen;
using System.Globalization;
using System.Reflection;
using System.Text.Json;
using Microsoft.Extensions.Localization;

namespace MatDo.Localization;

/// <summary>The marker type of the interface texts: <c>IStringLocalizer&lt;SharedResource&gt;</c>, injected into every view as <c>L</c>.</summary>
public sealed class SharedResource;

/// <summary>
/// The texts of the interface, English and German side by side, from the JSON files in <c>Resources/Texts</c> (embedded in MatDo.Web, and in a host that adds its
/// own with <see cref="AddSource"/>: the standalone MatDo's sign-in and administration).
/// One file per area; a key is <c>Area.Thing</c> and lives in exactly one file: <c>{ "Today.Title": { "en": "Today", "de": "Heute" } }</c>.
/// Placeholders are <c>{0}</c>, <c>{1}</c> (string.Format). A missing key comes back as the key itself, which a test catches before it ships.
/// </summary>
public static class TextCatalog
{
    private static readonly List<Assembly> Sources = [typeof(TextCatalog).Assembly];
    private static readonly Lock Gate = new();
    private static FrozenDictionary<string, FrozenDictionary<string, string>>? _all;

    public static FrozenDictionary<string, FrozenDictionary<string, string>> Entries
    {
        get
        {
            var all = _all;
            if (all is not null)
            {
                return all;
            }

            lock (Gate)
            {
                return _all ??= Load();
            }
        }
    }

    /// <summary>The assemblies the texts come from: MatDo.Web first, then the host's.</summary>
    public static IReadOnlyList<Assembly> Assemblies
    {
        get
        {
            lock (Gate)
            {
                return [.. Sources];
            }
        }
    }

    /// <summary>Adds the texts of a host's assembly (its <c>Resources/Texts/*.json</c>); a key lives in one file of all of them.</summary>
    public static void AddSource(Assembly assembly)
    {
        lock (Gate)
        {
            if (!Sources.Contains(assembly))
            {
                Sources.Add(assembly);
                _all = null;
            }
        }
    }

    public static string? Find(string key, string language)
    {
        if (!Entries.TryGetValue(key, out var texts))
        {
            return null;
        }

        return texts.TryGetValue(language, out var text) ? text : texts.GetValueOrDefault(Languages.Default);
    }

    /// <summary>Every file and its keys (the tests check that each key has every language and lives in one file only).</summary>
    public static IEnumerable<(string File, string Key, IReadOnlyDictionary<string, string> Texts)> Files() => Assemblies.SelectMany(Files);

    /// <summary>The files and keys of one assembly.</summary>
    public static IEnumerable<(string File, string Key, IReadOnlyDictionary<string, string> Texts)> Files(Assembly assembly)
    {
        foreach (var name in assembly.GetManifestResourceNames().Where(IsText).Order(StringComparer.Ordinal))
        {
            foreach (var (key, texts) in Read(assembly, name))
            {
                yield return (name, key, texts);
            }
        }
    }

    private static bool IsText(string resource) => resource.Contains(".Resources.Texts.", StringComparison.Ordinal) && resource.EndsWith(".json", StringComparison.Ordinal);

    private static FrozenDictionary<string, FrozenDictionary<string, string>> Load()
    {
        var result = new Dictionary<string, FrozenDictionary<string, string>>(StringComparer.Ordinal);
        foreach (var (_, key, texts) in Files())
        {
            result[key] = texts.ToFrozenDictionary(StringComparer.Ordinal);
        }

        return result.ToFrozenDictionary(StringComparer.Ordinal);
    }

    private static Dictionary<string, Dictionary<string, string>> Read(Assembly assembly, string resource)
    {
        using var stream = assembly.GetManifestResourceStream(resource)!;
        return JsonSerializer.Deserialize<Dictionary<string, Dictionary<string, string>>>(stream, new JsonSerializerOptions { ReadCommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true })
               ?? [];
    }
}

/// <summary>Reads <see cref="TextCatalog"/> in the language of the current request (<see cref="CultureInfo.CurrentUICulture"/>).</summary>
public sealed class CatalogLocalizer : IStringLocalizer
{
    public LocalizedString this[string name]
    {
        get
        {
            var text = TextCatalog.Find(name, Languages.Current);
            return new LocalizedString(name, text ?? name, resourceNotFound: text is null);
        }
    }

    public LocalizedString this[string name, params object[] arguments]
    {
        get
        {
            var found = this[name];
            return new LocalizedString(name, string.Format(CultureInfo.InvariantCulture, found.Value, arguments), found.ResourceNotFound);
        }
    }

    public IEnumerable<LocalizedString> GetAllStrings(bool includeParentCultures) => TextCatalog.Entries.Keys.Select(k => this[k]);
}

public sealed class CatalogLocalizer<T> : IStringLocalizer<T>
{
    private readonly CatalogLocalizer _inner = new();

    public LocalizedString this[string name] => _inner[name];

    public LocalizedString this[string name, params object[] arguments] => _inner[name, arguments];

    public IEnumerable<LocalizedString> GetAllStrings(bool includeParentCultures) => _inner.GetAllStrings(includeParentCultures);
}

/// <summary>Every localizer of the application reads the one catalog.</summary>
public sealed class CatalogLocalizerFactory : IStringLocalizerFactory
{
    private static readonly CatalogLocalizer Shared = new();

    public IStringLocalizer Create(Type resourceSource) => Shared;

    public IStringLocalizer Create(string baseName, string location) => Shared;
}

/// <summary>The texts for code without injection at hand (services, static helpers, tag helpers): <c>Text.T("Tasks.Added", name)</c>.</summary>
public static class Text
{
    public static IStringLocalizer L { get; } = new CatalogLocalizer();

    public static string T(string key, params object[] arguments) => arguments.Length == 0 ? L[key].Value : L[key, arguments].Value;
}
