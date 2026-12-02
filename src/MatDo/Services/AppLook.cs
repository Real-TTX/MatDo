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
}
