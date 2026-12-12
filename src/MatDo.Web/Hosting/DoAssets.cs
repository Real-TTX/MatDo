namespace MatDo.Hosting;

/// <summary>What a host puts into its pages for MatDo besides the partials: the icons of MatDo's own sprite (<c>&lt;use href="#mat-i-…"&gt;</c>, next to MatUi's).</summary>
public static class DoAssets
{
    private static readonly Lazy<string> Icons = new(() =>
    {
        using var stream = typeof(DoAssets).Assembly.GetManifestResourceStream("MatDo.Web.app-icons.svg")!;
        using var reader = new StreamReader(stream, System.Text.Encoding.UTF8);
        return reader.ReadToEnd();
    });

    /// <summary>MatDo's own icons (an inline SVG sprite of symbols <c>mat-i-…</c>).</summary>
    public static string AppIcons => Icons.Value;
}
