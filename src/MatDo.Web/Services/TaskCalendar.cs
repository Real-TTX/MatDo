using MatDo.Domain.Calendar;

namespace MatDo.Services;

/// <summary>The calendar of a project for MatDo's rows: <see cref="ProjectCalendar"/> of the domain package with the fields of a <see cref="TaskRow"/>.</summary>
public static class TaskCalendar
{
    public static List<CalendarDay> Days(string mode, DateOnly anchor, DateOnly today, IReadOnlyList<TaskRow> rows)
        => ProjectCalendar.Days(mode, anchor, today, rows, Fields);

    /// <summary>What the calendar reads of a row; the number with 20 digits so the ordinal order is the order of the numbers.</summary>
    public static CalendarTask Fields(TaskRow row)
        => new(row.DueDate, row.DueTime, row.Recurrence, row.Priority, row.SortOrder, row.Id.ToString("D20", System.Globalization.CultureInfo.InvariantCulture));
}
