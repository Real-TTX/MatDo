using System.Globalization;

namespace MatDo.Localization;

/// <summary>
/// The languages of the interface: English and German. The host decides the language of a request (the standalone MatDo: the account, else the choice on the
/// sign-in page, else the browser, else English). Only the UI culture changes: the request culture stays invariant, so numbers and dates in
/// forms and query strings are always read the same way (the app formats dates itself, see <see cref="Dates"/>).
/// </summary>
public static class Languages
{
    public const string Default = "en";

    /// <summary>Code, short label, name in its own language.</summary>
    public static readonly IReadOnlyList<(string Code, string Label, string Name)> Supported = [("en", "EN", "English"), ("de", "DE", "Deutsch")];

    public static IReadOnlyList<string> Codes { get; } = [.. Supported.Select(s => s.Code)];

    public static bool IsSupported(string? code) => code is not null && Codes.Contains(code, StringComparer.OrdinalIgnoreCase);

    public static string Normalize(string? code)
    {
        var two = code is { Length: >= 2 } ? code[..2].ToLowerInvariant() : string.Empty;
        return IsSupported(two) ? two : Default;
    }

    /// <summary>The language of the current request ("en" or "de").</summary>
    public static string Current => Normalize(CultureInfo.CurrentUICulture.TwoLetterISOLanguageName is "iv" ? Default : CultureInfo.CurrentUICulture.TwoLetterISOLanguageName);

    public static bool IsGerman => Current == "de";

    public static CultureInfo UiCulture(string code) => CultureInfo.GetCultureInfo(Normalize(code));

    /// <summary>Runs <paramref name="action"/> in another language (the answer of the webhook is in the language of the owner of the token).</summary>
    public static T In<T>(string code, Func<T> action)
    {
        var before = CultureInfo.CurrentUICulture;
        CultureInfo.CurrentUICulture = UiCulture(code);
        try
        {
            return action();
        }
        finally
        {
            CultureInfo.CurrentUICulture = before;
        }
    }
}

/// <summary>The texts of the domain package (repetitions, dates in words) speak the language of the request, as MatDo's own texts do.</summary>
internal static class DomainLanguage
{
    // MatDo.Web is a library on purpose: the domain's texts follow the request's language as soon as MatDo is loaded, in any host.
#pragma warning disable CA2255
    [System.Runtime.CompilerServices.ModuleInitializer]
    internal static void Follow() => MatDo.Domain.Texts.Languages.Resolver = () => Languages.Current;
#pragma warning restore CA2255
}
