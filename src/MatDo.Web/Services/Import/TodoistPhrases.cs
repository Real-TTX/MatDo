using System.Globalization;
using System.Text.RegularExpressions;

namespace MatDo.Services.Import;

/// <summary>
/// The repeats people write in Todoist and the quick add of MatDo does not read, or reads as something else: "every 3rd friday" (the third Friday of a month),
/// "every jan 27", "every last day", "every quarter", "every 2nd day", "every weekend", "every morning"; in English and German. Only the start of the words is
/// looked at; what follows (a time, a start) is for the parser of the quick add.
/// </summary>
internal static partial class TodoistPhrases
{
    /// <param name="Day">The day and month of a yearly repeat.</param>
    /// <param name="Time">The time a part of the day stands for in Todoist.</param>
    public sealed record Phrase(string Rule, string Rest, (int Month, int Day)? Day = null, TimeOnly? Time = null)
    {
        /// <summary>The first time on or after a day.</summary>
        public DateOnly First(DateOnly from)
        {
            if (Day is not { } md)
            {
                return Recurrence.FirstOnOrAfter(Rule, from);
            }

            // 29 February: in the next year that has one
            var year = from.Year;
            while (md.Day > DateTime.DaysInMonth(year, md.Month) || new DateOnly(year, md.Month, md.Day) < from)
            {
                year++;
            }

            return new DateOnly(year, md.Month, md.Day);
        }
    }

    private const string Every = @"^(?:every|each|jede[nrs]?)\s+";
    private const string End = @"(?![\p{L}\p{N}])\.?";
    private const string Weekday = "(?<w>mon(?:day|tag)?|mo|tue(?:s(?:day)?)?|di(?:enstag)?|wed(?:nesday)?|mi(?:ttwoch)?|thu(?:rs(?:day)?)?|do(?:nnerstag)?|fri(?:day)?|fr(?:eitag)?|sat(?:urday)?|sa(?:mstag)?|sonnabend|sun(?:day)?|so(?:nntag)?)";
    private const string Month = "(?<m>jan(?:uary|uar)?|jänner|feb(?:ruary|ruar)?|mar(?:ch)?|märz?|mrz|apr(?:il)?|may|mai|june?|juni?|july?|juli?|aug(?:ust)?|sept?(?:ember)?|o[ck]t(?:ober)?|nov(?:ember)?|de[cz](?:ember)?)";
    private const string Number = @"(?<n>\d{1,2})(?:st|nd|rd|th|\.)";
    private const RegexOptions Opt = RegexOptions.IgnoreCase | RegexOptions.CultureInvariant;

    public static Phrase? Read(string words)
    {
        if (NthWeekday().Match(words) is { Success: true } nth && NumberOf(nth) is >= 1 and <= 4 and var k)
        {
            return new Phrase($"m:1:{k}x{WeekdayOf(nth.Groups["w"].Value)}", words[nth.Length..]);
        }

        foreach (var regex in new[] { DayMonth(), MonthDay() })
        {
            // a list of days ("every 14 jan, 14 apr") is no rule of MatDo: the rest is not understood then
            if (regex.Match(words) is { Success: true } date && MonthOf(date.Groups["m"].Value) is var month && NumberOf(date) is >= 1 and var day && day <= DateTime.DaysInMonth(2028, month))
            {
                return new Phrase("y:1", words[date.Length..], (month, day));
            }
        }

        if (NthUnit().Match(words) is { Success: true } unit && NumberOf(unit) is >= 2 and var every)
        {
            return new Phrase($"{UnitOf(unit.Groups["u"].Value)}:{every}", words[unit.Length..]);
        }

        if (Special().Match(words) is not { Success: true } special)
        {
            return null;
        }

        var rest = words[special.Length..];
        return special.Groups["s"].Value.ToLowerInvariant() switch
        {
            "last day" or "letzten tag" => new Phrase("m:1:L", rest),
            "weekend" or "wochenende" => new Phrase("w:1:6", rest),
            "wochentag" => new Phrase("wd", rest),
            "quarter" or "quartal" => new Phrase("m:3", rest),
            "morning" or "morgen" => new Phrase("d:1", rest, Time: new TimeOnly(9, 0)),
            "afternoon" or "nachmittag" => new Phrase("d:1", rest, Time: new TimeOnly(12, 0)),
            "evening" or "abend" => new Phrase("d:1", rest, Time: new TimeOnly(19, 0)),
            _ => new Phrase("d:1", rest, Time: new TimeOnly(22, 0)),
        };
    }

    private static int NumberOf(Match m) => int.Parse(m.Groups["n"].Value, CultureInfo.InvariantCulture);

    private static int WeekdayOf(string name) => name[..2].ToLowerInvariant() switch
    {
        "mo" => 1,
        "tu" or "di" => 2,
        "we" or "mi" => 3,
        "th" or "do" => 4,
        "fr" => 5,
        "sa" => 6,
        _ => name.StartsWith("sonna", StringComparison.OrdinalIgnoreCase) ? 6 : 7,
    };

    private static int MonthOf(string name) => name[..3].ToLowerInvariant() switch
    {
        "jan" or "jän" => 1,
        "feb" => 2,
        "mar" or "mär" or "mrz" => 3,
        "apr" => 4,
        "may" or "mai" => 5,
        "jun" => 6,
        "jul" => 7,
        "aug" => 8,
        "sep" => 9,
        "oct" or "okt" => 10,
        "nov" => 11,
        _ => 12,
    };

    private static char UnitOf(string name) => char.ToLowerInvariant(name[0]) switch
    {
        't' => 'd',
        'j' => 'y',
        var c => c,
    };

    [GeneratedRegex(Every + Number + @"\s+" + Weekday + End, Opt)]
    private static partial Regex NthWeekday();

    [GeneratedRegex(Every + @"(?<n>\d{1,2})(?:st|nd|rd|th|\.)?\s+" + Month + End, Opt)]
    private static partial Regex DayMonth();

    [GeneratedRegex(Every + Month + @"\.?\s+(?<n>\d{1,2})(?:st|nd|rd|th)?" + End, Opt)]
    private static partial Regex MonthDay();

    [GeneratedRegex(Every + Number + @"\s+(?<u>day|week|month|year|tag|woche|monat|jahr)" + End, Opt)]
    private static partial Regex NthUnit();

    [GeneratedRegex(Every + "(?<s>last day|letzten tag|weekend|wochenende|wochentag|quarter|quartal|morning|morgen|afternoon|nachmittag|evening|abend|night|nacht)" + End, Opt)]
    private static partial Regex Special();
}
