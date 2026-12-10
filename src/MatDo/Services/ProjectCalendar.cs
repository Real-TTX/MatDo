namespace MatDo.Services;

/// <summary>One task on a day of the calendar of a project: the task itself on its due date, or a later occurrence of a repeating task (shown, not moved).</summary>
public sealed record CalendarItem(TaskRow Row, DateOnly Date, bool Occurrence);

/// <summary>A day of the calendar: its date, whether it belongs to the month shown, and the tasks on it (time first, then priority and order).</summary>
public sealed record CalendarDay(DateOnly Date, bool InPeriod, bool IsToday, IReadOnlyList<CalendarItem> Items);

/// <summary>
/// The calendar of a project (its view <c>calendar</c>): a month (the weeks that hold it, Monday first) or a week; the tasks by their due date, the later
/// occurrences of a repeating task rolled forward from its date (<see cref="Recurrence.Next(string, DateOnly, DateOnly)"/>, until its end date). A rule that
/// counts from the check-off has no later dates to show. Pure: the page reads the tasks, this places them.
/// </summary>
public static class ProjectCalendar
{
    public const string Month = "month";

    public const string Week = "week";

    /// <summary>At most this many occurrences of one task in a period (a daily task in a month is 31).</summary>
    private const int MaxOccurrences = 62;

    public static string ModeOf(string? value) => value == Week ? Week : Month;

    /// <summary>The first and the last day shown: the Monday before the first of the month to the Sunday after its last day, or the week (Monday to Sunday) of the day.</summary>
    public static (DateOnly From, DateOnly To) Range(string mode, DateOnly anchor)
    {
        if (mode == Week)
        {
            var monday = MondayOf(anchor);
            return (monday, monday.AddDays(6));
        }

        var first = new DateOnly(anchor.Year, anchor.Month, 1);
        var last = first.AddMonths(1).AddDays(-1);
        return (MondayOf(first), MondayOf(last).AddDays(6));
    }

    /// <summary>The day the previous or next page shows (a month or a week away; a month keeps the first of the month).</summary>
    public static DateOnly Step(string mode, DateOnly anchor, int by)
        => mode == Week ? anchor.AddDays(7 * by) : new DateOnly(anchor.Year, anchor.Month, 1).AddMonths(by);

    public static DateOnly MondayOf(DateOnly day) => day.AddDays(-(((int)day.DayOfWeek + 6) % 7));

    /// <summary>The ISO 8601 number of the week of a day (the week of its Thursday).</summary>
    public static int WeekNumber(DateOnly day) => System.Globalization.ISOWeek.GetWeekOfYear(day.ToDateTime(TimeOnly.MinValue));

    /// <summary>The later dates of a repeating task in [from, to] after its due date: rolled forward by the rule, never past its end, never for a rule that counts from the check-off.</summary>
    public static IReadOnlyList<DateOnly> Occurrences(string? rule, DateOnly? due, DateOnly from, DateOnly to)
    {
        var r = Recurrence.Parse(rule);
        if (r is null || due is not { } d || r.FromDone || d > to)
        {
            return [];
        }

        var result = new List<DateOnly>();
        var at = d;
        for (var i = 0; i < 2000 && result.Count < MaxOccurrences; i++)
        {
            DateOnly next;
            try
            {
                next = Recurrence.Next(r, at, at);
            }
            catch (FormatException)
            {
                break;
            }

            if (next <= at || next > to || (r.Until is { } until && next > until))
            {
                break;
            }

            if (next >= from)
            {
                result.Add(next);
            }

            at = next;
        }

        return result;
    }

    /// <summary>The days of the period with their tasks: each open task with a date on its day, and the later occurrences of the repeating ones.</summary>
    public static List<CalendarDay> Days(string mode, DateOnly anchor, DateOnly today, IReadOnlyList<TaskRow> rows)
    {
        var (from, to) = Range(mode, anchor);
        var items = new List<CalendarItem>();
        foreach (var row in rows)
        {
            if (row.DueDate is not { } due)
            {
                continue;
            }

            if (due >= from && due <= to)
            {
                items.Add(new CalendarItem(row, due, false));
            }

            foreach (var o in Occurrences(row.Recurrence, due, from, to))
            {
                items.Add(new CalendarItem(row, o, true));
            }
        }

        var byDay = items.GroupBy(i => i.Date).ToDictionary(g => g.Key, g => g
            .OrderBy(i => i.Row.DueTime is null ? 1 : 0).ThenBy(i => i.Row.DueTime)
            .ThenBy(i => i.Row.Priority).ThenBy(i => i.Row.SortOrder).ThenBy(i => i.Row.Id).ToList());
        var days = new List<CalendarDay>();
        for (var day = from; day <= to; day = day.AddDays(1))
        {
            var inPeriod = mode == Week || day.Month == anchor.Month;
            days.Add(new CalendarDay(day, inPeriod, day == today, byDay.GetValueOrDefault(day) ?? []));
        }

        return days;
    }
}
