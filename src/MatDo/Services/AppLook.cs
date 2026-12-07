namespace MatDo.Services;

/// <summary>
/// The look of MatUi for the whole installation (COLOR-12: <c>data-look</c> on <c>&lt;html&gt;</c>, the app's choice, not the user's): kept in
/// <see cref="Data.SystemSetting.Look"/>, chosen on the admin page System. A singleton holds it in memory, so a page does not ask the database for it;
/// <see cref="InstanceService"/> fills it at the first need and sets it when it is saved (one instance of the app, like <c>LiveService</c>).
/// </summary>
public sealed class AppLook
{
    /// <summary>The look of a new installation and of one that never chose: airy (the tinted page, fewer lines).</summary>
    public const string Default = "airy";

    /// <summary>The looks, in the order of the admin page: the flat look of before, depth, airy.</summary>
    public static IReadOnlyList<string> All { get; } = ["standard", "depth", "airy"];

    private volatile string? _value;

    /// <summary>The look in force, null until <see cref="InstanceService"/> has read it.</summary>
    public string? Value => _value;

    public void Set(string? look) => _value = Normalize(look);

    /// <summary>A known look, else the default.</summary>
    public static string Normalize(string? look) => look is not null && All.Contains(look) ? look : Default;

    /// <summary>The attribute of <c>&lt;html&gt;</c>: <c>data-look="..."</c>, or nothing for the flat look.</summary>
    public static string Attribute(string look) => Normalize(look) is "standard" ? string.Empty : $" data-look=\"{Normalize(look)}\"";

    /// <summary>
    /// The colour of a phone's status bar (<c>theme-color</c>) under a look, light and dark: the top of the page, which matui.js writes into the meta once it runs
    /// (COLOR-12, MatUi 0.13.1). Written by the server it is right from the first frame, so the bar does not flash in the accent on every page. Null for the flat look:
    /// there the toolkit leaves the accent of the app. The values are what the toolkit computes for MatDo's accent (measured, like offline.html); if a new MatUi changes
    /// them, the script still corrects the bar after the start.
    /// </summary>
    public static (string Light, string Dark)? BarColours(string look, string? scheme) => (Normalize(look), scheme) switch
    {
        ("standard", _) => null,
        (_, "paper") => ("#f3eee3", "#1b1814"),
        (_, "contrast") => ("#ffffff", "#000000"),
        ("airy", "oled") => ("#eee6e7", "#000000"),
        ("airy", _) => ("#eee6e7", "#1a1315"),
        (_, "oled") => ("#fafafa", "#000000"),
        _ => ("#fafafa", "#0c0c0e"),
    };

    /// <summary>
    /// The <c>theme-color</c> metas of a page: the accent for the flat look; under a look the colour of the page, one for a person who chose light or dark,
    /// two (by <c>prefers-color-scheme</c>) for the system's choice and for the pages without a person.
    /// </summary>
    public static string ThemeColorMetas(string look, string? scheme, string? theme)
    {
        if (BarColours(look, scheme) is not { } bar)
        {
            return $"<meta name=\"theme-color\" content=\"{Ui.Accent}\" />";
        }

        return theme switch
        {
            "light" => $"<meta name=\"theme-color\" content=\"{bar.Light}\" />",
            "dark" => $"<meta name=\"theme-color\" content=\"{bar.Dark}\" />",
            _ => $"<meta name=\"theme-color\" media=\"(prefers-color-scheme: light)\" content=\"{bar.Light}\" />"
                 + $"\n    <meta name=\"theme-color\" media=\"(prefers-color-scheme: dark)\" content=\"{bar.Dark}\" />",
        };
    }
}
