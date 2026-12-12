using System.Globalization;
using System.Text.Json;

namespace MatDo.Services;

/// <summary>
/// The merge per field of a page that was open while a device (or another window) changed the record, as ThixDo's rule for conflicts (MatDo.Domain
/// <c>TaskRules.Merge</c> for the records): the page posts the values it showed (<see cref="Write"/>, a hidden field with JSON) and the record's
/// <c>UpdateDate</c> when it was drawn (<see cref="Stamp"/>, the base). When the record changed since, a field the person did not change takes what is
/// stored now – the device's change stays – and a field the person changed wins. Tasks/Edit, Projects/Edit and Labels/Edit use it; the flash message
/// says when both changes are in (<c>Common.SavedMerged</c>).
/// </summary>
public static class FieldMerge
{
    /// <summary>The values a page shows, for its hidden field.</summary>
    public static string Write(IReadOnlyDictionary<string, string> fields) => JsonSerializer.Serialize(fields);

    /// <summary>The base of a page: the record's change date as it was drawn.</summary>
    public static string Stamp(DateTime updateDate) => updateDate.Ticks.ToString(CultureInfo.InvariantCulture);

    /// <summary>
    /// The fields that keep the stored value: the person left them as shown (<paramref name="mine"/> = shown) while the record has another value now
    /// (<paramref name="current"/> ≠ shown). Empty when the record did not change since the page was drawn (the base is its <paramref name="updateDate"/>),
    /// or the page sent nothing it showed (an old page: what it posts wins). Values are compared without the outer blanks and with one kind of line end.
    /// </summary>
    public static IReadOnlyList<string> Theirs(string? shown, string? stamp, DateTime updateDate, IReadOnlyDictionary<string, string> mine, IReadOnlyDictionary<string, string> current)
    {
        if (string.IsNullOrEmpty(shown) || stamp == Stamp(updateDate))
        {
            return [];
        }

        Dictionary<string, string>? before;
        try
        {
            before = JsonSerializer.Deserialize<Dictionary<string, string>>(shown);
        }
        catch (JsonException)
        {
            return [];
        }

        if (before is null)
        {
            return [];
        }

        return current
            .Where(c => before.TryGetValue(c.Key, out var was) && mine.TryGetValue(c.Key, out var now) && Same(now, was) && !Same(c.Value, was))
            .Select(c => c.Key)
            .ToList();
    }

    /// <summary>A list of ids as one value: trimmed, without empty parts, sorted when the order means nothing (labels), else as given (a rotation).</summary>
    public static string Ids(string text, bool sorted)
    {
        var ids = text.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(x => long.TryParse(x, NumberStyles.Integer, CultureInfo.InvariantCulture, out var v) ? v : 0).Where(v => v > 0);
        return string.Join(',', sorted ? ids.Order() : ids);
    }

    private static bool Same(string a, string b) => string.Equals(a.ReplaceLineEndings("\n").Trim(), b.ReplaceLineEndings("\n").Trim(), StringComparison.Ordinal);
}
