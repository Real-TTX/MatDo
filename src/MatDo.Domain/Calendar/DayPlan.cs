using MatDo.Domain.Records;

namespace MatDo.Domain.Calendar;

/// <summary>What stands in the timeline of a day: a start (minutes since midnight) and a length (null: not said, it is drawn as <see cref="DayPlan.DefaultMinutes"/>).</summary>
public readonly record struct DaySpan(int Start, int? Minutes)
{
    public int End => Math.Min(Start + Math.Max(Minutes ?? DayPlan.DefaultMinutes, 1), DayPlan.DayMinutes);
}

/// <summary>An entry with its place: from <see cref="Top"/>, <see cref="Height"/> high, in column <see cref="Column"/> of <see cref="Columns"/> (entries at the same time stand side by side).</summary>
public sealed record DayBlock<T>(T Row, DaySpan Span, double Top, double Height, int Column, int Columns);

/// <summary>Free time between two entries (at least <see cref="DayPlan.ShownGap"/> minutes).</summary>
public sealed record DayGap(int Start, int End, double Top, double Height)
{
    public int Minutes => End - Start;
}

/// <summary>A point of the scale: this minute of the day stands at this height.</summary>
public readonly record struct DayPoint(int Minute, double Top);

/// <summary>How high an hour is (in the units of the app: CSS pixels, points): where something is planned, where the day is free, and the least height of an entry (a finger).</summary>
public readonly record struct DayScale(double Hour, double FreeHour, double Entry)
{
    public static DayScale Default { get; } = new(64, 32, 44);
}

/// <summary>The timeline of a day, laid out.</summary>
public sealed record DayLayout<T>(int From, int To, double Height, IReadOnlyList<DayPoint> Points, IReadOnlyList<DayBlock<T>> Blocks, IReadOnlyList<DayGap> Gaps)
{
    /// <summary>Where a minute of the day stands (outside of the timeline: its edge).</summary>
    public double TopOf(int minute)
    {
        for (var i = 1; i < Points.Count; i++)
        {
            var (a, b) = (Points[i - 1], Points[i]);
            if (minute <= b.Minute)
            {
                return a.Top + ((b.Top - a.Top) * Math.Clamp(minute - a.Minute, 0, b.Minute - a.Minute) / (b.Minute - a.Minute));
            }
        }

        return Height;
    }

    /// <summary>The minute of the day at a height, on the nearest <paramref name="step"/> (a drop: 15).</summary>
    public int MinuteAt(double top, int step = DayPlan.Step)
    {
        double minute = To;
        for (var i = 1; i < Points.Count; i++)
        {
            var (a, b) = (Points[i - 1], Points[i]);
            if (top <= b.Top)
            {
                minute = a.Minute + ((b.Minute - a.Minute) * Math.Clamp(top - a.Top, 0, b.Top - a.Top) / (b.Top - a.Top));
                break;
            }
        }

        return Math.Clamp((int)Math.Floor((minute / step) + 0.5) * step, From, To);
    }
}

/// <summary>
/// The timeline of a day (the view of Today beside the list): the tasks of the day by their time, as long as they take. The scale is not even: an hour in
/// which something is planned is higher than a free one, so a day fits a phone and every entry is high enough to hold – and it never moves while a task is
/// dragged. Pure: the app reads the tasks, this places them. One code for MatDo's server, MatDo Desktop and MatCloud's module do; MatDo for iOS has a port
/// that passes the fixtures (Fixtures/dayplan.json).
/// </summary>
public static class DayPlan
{
    public const int DayMinutes = 1440;

    /// <summary>What a task without a length takes in the timeline.</summary>
    public const int DefaultMinutes = 30;

    /// <summary>A drop and a new length stand on quarters of an hour.</summary>
    public const int Step = 15;

    /// <summary>The least free time that is named ("2 Std. frei").</summary>
    public const int ShownGap = 60;

    /// <summary>An empty day goes from 6 to 23; entries (and the time it is now) before or after widen it to their full hour.</summary>
    public const int FirstMinute = 6 * 60;

    public const int LastMinute = 23 * 60;

    /// <summary>
    /// Is this open task on the day, and where? On its date by its time; without a time (and overdue, on today) it is still to be planned.
    /// </summary>
    public static DayPlace PlaceOf(string? recurrence, DateOnly? dueDate, TimeOnly? dueTime, DateTime? plannedAt, DateOnly day, DateOnly today)
    {
        if (dueDate is not { } due)
        {
            return DayPlace.None;
        }

        if (due == day)
        {
            return TaskRules.TimeOf(recurrence, dueDate, dueTime, plannedAt) is null ? DayPlace.Open : DayPlace.Timed;
        }

        return due < day && day == today ? DayPlace.Open : DayPlace.None; // overdue: to be planned anew
    }

    public static DayPlace PlaceOf(TaskItem task, DateOnly day, DateOnly today) => PlaceOf(task.Recurrence, task.DueDate, task.DueTime, task.PlannedAt, day, today);

    public static int MinuteOf(TimeOnly time) => (time.Hour * 60) + time.Minute;

    public static TimeOnly TimeAt(int minute) => new(Math.Clamp(minute, 0, DayMinutes - 1) / 60, Math.Clamp(minute, 0, DayMinutes - 1) % 60);

    /// <summary>
    /// Lays the entries out, in the order of their start. <paramref name="now"/> (the minute it is, only on today): the timeline holds it, and free time that
    /// is over is not named.
    /// </summary>
    public static DayLayout<T> Layout<T>(IReadOnlyList<T> rows, Func<T, DaySpan> span, int? now, DayScale scale)
    {
        var entries = rows.Select((row, index) => (Row: row, Span: span(row), Index: index))
            .OrderBy(e => e.Span.Start).ThenByDescending(e => e.Span.End).ThenBy(e => e.Index).ToList();
        var from = Math.Min(FirstMinute, FullHour(Math.Min(entries.Count == 0 ? FirstMinute : entries[0].Span.Start, now ?? FirstMinute), up: false));
        var to = Math.Max(LastMinute, FullHour(Math.Max(entries.Count == 0 ? LastMinute : entries.Max(e => e.Span.End), (now ?? 0) + 1), up: true));

        // the scale: between two edges an hour is high where an entry stands and low where the day is free; a short entry stretches its part
        var edges = entries.SelectMany(e => new[] { e.Span.Start, e.Span.End }).Append(from).Append(to).Distinct().Order().ToList();
        var heights = new double[edges.Count - 1];
        for (var i = 0; i < heights.Length; i++)
        {
            var taken = entries.Any(e => e.Span.Start < edges[i + 1] && edges[i] < e.Span.End);
            heights[i] = (edges[i + 1] - edges[i]) / 60.0 * (taken ? scale.Hour : scale.FreeHour);
        }

        foreach (var e in entries.OrderBy(e => e.Span.End - e.Span.Start).ThenBy(e => e.Span.Start).ThenBy(e => e.Index))
        {
            var (first, last) = (edges.IndexOf(e.Span.Start), edges.IndexOf(e.Span.End));
            var height = heights[first..last].Sum();
            if (height < scale.Entry)
            {
                for (var i = first; i < last; i++)
                {
                    heights[i] *= scale.Entry / height;
                }
            }
        }

        var points = new List<DayPoint> { new(from, 0) };
        for (var i = 0; i < heights.Length; i++)
        {
            points.Add(new DayPoint(edges[i + 1], Math.Round(points[i].Top + heights[i], 2)));
        }

        double At(int minute) => points[edges.IndexOf(minute)].Top;

        // side by side: entries that touch each other in time share the width, each in the first column that is free
        var blocks = new List<DayBlock<T>>();
        var group = new List<(T Row, DaySpan Span, int Column)>();
        var ends = new List<int>();
        void Close()
        {
            blocks.AddRange(group.Select(g => new DayBlock<T>(g.Row, g.Span, At(g.Span.Start), Math.Round(At(g.Span.End) - At(g.Span.Start), 2), g.Column, ends.Count)));
            group.Clear();
            ends.Clear();
        }

        var gaps = new List<DayGap>();
        var busyUntil = -1;
        foreach (var e in entries)
        {
            if (e.Span.Start >= busyUntil)
            {
                Close();
                var free = Math.Max(busyUntil, now ?? 0);
                if (busyUntil >= 0 && e.Span.Start - free >= ShownGap)
                {
                    gaps.Add(new DayGap(free, e.Span.Start, At(busyUntil), Math.Round(At(e.Span.Start) - At(busyUntil), 2)));
                }
            }

            var column = ends.FindIndex(end => end <= e.Span.Start);
            if (column < 0)
            {
                column = ends.Count;
                ends.Add(0);
            }

            ends[column] = e.Span.End;
            group.Add((e.Row, e.Span, column));
            busyUntil = Math.Max(busyUntil, e.Span.End);
        }

        Close();
        return new DayLayout<T>(from, to, points[^1].Top, points, blocks, gaps);
    }

    private static int FullHour(int minute, bool up) => Math.Clamp((up ? (minute + 59) / 60 : minute / 60) * 60, 0, DayMinutes);
}

/// <summary>Where a task stands on a day (<see cref="DayPlan.PlaceOf(TaskItem, DateOnly, DateOnly)"/>).</summary>
public enum DayPlace
{
    /// <summary>Not on this day.</summary>
    None,

    /// <summary>In the timeline, at its time.</summary>
    Timed,

    /// <summary>Due without a time (on today: overdue too): beside the timeline, to be dragged into it.</summary>
    Open,
}
