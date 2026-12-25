using System.Globalization;

namespace MatDo.Domain.Texts;

/// <summary>
/// The language of the texts of the domain (names of repetitions, dates in words): German or English. An app sets <see cref="Current"/> (the desktop
/// app, MatCloud) or a <see cref="Resolver"/> (MatDo's server: the language of the request); <see cref="In{T}"/> runs a piece of code in another one.
/// </summary>
public static class Languages
{
    private static readonly AsyncLocal<string?> Scoped = new();

    /// <summary>The language of the app (<c>de</c> or <c>en</c>) when no <see cref="Resolver"/> answers.</summary>
    public static string Current { get; set; } = "de";

    /// <summary>The language of the moment (e.g. the UI culture of a request); null = <see cref="Current"/>.</summary>
    public static Func<string?>? Resolver { get; set; }

    public static bool IsGerman => (Scoped.Value ?? Resolver?.Invoke() ?? Current) != "en";

    /// <summary>Runs <paramref name="action"/> in a language (tests, the list of an English person, the answer of a webhook).</summary>
    public static T In<T>(string language, Func<T> action)
    {
        var before = Scoped.Value;
        Scoped.Value = language;
        try
        {
            return action();
        }
        finally
        {
            Scoped.Value = before;
        }
    }
}

/// <summary>
/// The texts of the domain, English and German: the same as in MatDo's catalog (<c>Resources/Texts</c> › Recurrence.*, Common.Date.*, Keywords.Kind.*;
/// MatDo's test <c>DomainTextTests</c> holds them together).
/// </summary>
public static class Text
{
    private static readonly Dictionary<string, (string En, string De)> Catalog = new(StringComparer.Ordinal)
    {
        ["Common.Date.Today"] = ("Today", "Heute"),
        ["Common.Date.Tomorrow"] = ("Tomorrow", "Morgen"),
        ["Common.Date.DayAfterTomorrow"] = ("Day after tomorrow", "Übermorgen"),
        ["Common.Date.Yesterday"] = ("Yesterday", "Gestern"),
        ["Common.Duration.Minutes"] = ("{0} min", "{0} Min."),
        ["Common.Duration.Hours"] = ("{0} h", "{0} Std."),
        ["Common.Duration.HoursMinutes"] = ("{0} h {1} min", "{0} Std. {1} Min."),
        ["Recurrence.Daily"] = ("Every day", "Jeden Tag"),
        ["Recurrence.EveryNDays"] = ("Every {0} days", "Alle {0} Tage"),
        ["Recurrence.Weekdays"] = ("Every weekday", "Jeden Werktag"),
        ["Recurrence.WeekdaysMonFri"] = ("Every weekday (Mon–Fri)", "Jeden Werktag (Mo–Fr)"),
        ["Recurrence.Weekly"] = ("Every week", "Jede Woche"),
        ["Recurrence.WeeklyOn"] = ("Every {0}", "Jeden {0}"),
        ["Recurrence.EveryNWeeks"] = ("Every {0} weeks", "Alle {0} Wochen"),
        ["Recurrence.EveryNWeeksOn"] = ("Every {0} weeks on {1}", "Alle {0} Wochen am {1}"),
        ["Recurrence.Monthly"] = ("Every month", "Jeden Monat"),
        ["Recurrence.MonthlyOn"] = ("Every month on the {0}.", "Jeden Monat am {0}."),
        ["Recurrence.EveryNMonths"] = ("Every {0} months", "Alle {0} Monate"),
        ["Recurrence.EveryNMonthsOn"] = ("Every {0} months on the {1}.", "Alle {0} Monate am {1}."),
        ["Recurrence.Yearly"] = ("Every year", "Jedes Jahr"),
        ["Recurrence.EveryNYears"] = ("Every {0} years", "Alle {0} Jahre"),
        ["Recurrence.MonthlyLast"] = ("Every month on the last day", "Jeden Monat am letzten Tag"),
        ["Recurrence.EveryNMonthsLast"] = ("Every {0} months on the last day", "Alle {0} Monate am letzten Tag"),
        ["Recurrence.MonthlyNth"] = ("Every {0} {1} of the month", "Jeden {0} {1} im Monat"),
        ["Recurrence.EveryNMonthsNth"] = ("Every {0} months on the {1} {2}", "Alle {0} Monate am {1} {2}"),
        ["Recurrence.Ord.1"] = ("first", "ersten"),
        ["Recurrence.Ord.2"] = ("second", "zweiten"),
        ["Recurrence.Ord.3"] = ("third", "dritten"),
        ["Recurrence.Ord.4"] = ("fourth", "vierten"),
        ["Recurrence.Ord.L"] = ("last", "letzten"),
        ["Recurrence.And"] = ("{0} and {1}", "{0} und {1}"),
        ["Recurrence.FromDone"] = ("{0} after completion", "{0} ab Erledigung"),
        ["Recurrence.Until"] = ("{0} until {1}", "{0} bis {1}"),
        ["Keywords.Kind.Project"] = ("Project", "Projekt"),
        ["Keywords.Kind.Label"] = ("Label", "Label"),
        ["Keywords.Kind.Priority"] = ("Priority", "Priorität"),
        ["Keywords.Kind.Section"] = ("Section", "Abschnitt"),
        ["Keywords.Kind.Deadline"] = ("Deadline", "Frist"),
        ["Keywords.Kind.Description"] = ("Description", "Beschreibung"),
    };

    /// <summary>Every key of the domain's texts (for the test that compares them with MatDo's catalog).</summary>
    public static IEnumerable<(string Key, string En, string De)> All => Catalog.Select(pair => (pair.Key, pair.Value.En, pair.Value.De));

    /// <summary>The text of a key in the current language, with its placeholders filled; the key itself when it is unknown.</summary>
    public static string T(string key, params object[] args)
    {
        if (!Catalog.TryGetValue(key, out var text))
        {
            return key;
        }

        var format = Languages.IsGerman ? text.De : text.En;
        return args.Length == 0 ? format : string.Format(CultureInfo.InvariantCulture, format, args);
    }
}
