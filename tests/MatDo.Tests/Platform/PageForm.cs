using System.Net;
using System.Text.RegularExpressions;

namespace MatDo.Tests.Platform;

/// <summary>
/// The fields a form of a page would post as a browser sends it: its inputs (a checkbox or radio only when checked, the first value of a name wins, as
/// the model binding takes it) and its textareas. The form is the one around <c>marker</c> (e.g. <c>id="task-form"</c>).
/// </summary>
public static partial class PageForm
{
    public static Dictionary<string, string> Read(string html, string marker)
    {
        var at = html.IndexOf(marker, StringComparison.Ordinal);
        Assert.True(at >= 0, "No form with " + marker);
        var start = html.LastIndexOf("<form", at, StringComparison.Ordinal);
        var end = html.IndexOf("</form>", at, StringComparison.Ordinal);
        var form = html[start..end];
        var fields = new Dictionary<string, string>();
        foreach (Match input in InputRegex().Matches(form))
        {
            var tag = input.Value;
            var name = Attr(tag, "name");
            var type = Attr(tag, "type") ?? "text";
            if (name is null || fields.ContainsKey(name) || ((type is "checkbox" or "radio") && !tag.Contains(" checked", StringComparison.Ordinal)))
            {
                continue;
            }

            fields[name] = Attr(tag, "value") ?? (type == "checkbox" ? "on" : string.Empty);
        }

        foreach (Match area in TextareaRegex().Matches(form))
        {
            if (Attr(area.Groups[1].Value, "name") is { } name && !fields.ContainsKey(name))
            {
                fields[name] = WebUtility.HtmlDecode(area.Groups[2].Value);
            }
        }

        return fields;
    }

    private static string? Attr(string tag, string name)
    {
        var m = Regex.Match(tag, @"\s" + name + @"=""([^""]*)""");
        return m.Success ? WebUtility.HtmlDecode(m.Groups[1].Value) : null;
    }

    [GeneratedRegex(@"<input\b[^>]*>")]
    private static partial Regex InputRegex();

    [GeneratedRegex(@"<textarea\b([^>]*)>(.*?)</textarea>", RegexOptions.Singleline)]
    private static partial Regex TextareaRegex();
}
