using System.Globalization;
using MatDo.Domain.Calendar;
using Microsoft.AspNetCore.Html;

namespace MatDo.Services;

/// <summary>
/// The timeline of a day for the page (partial _Timeline): the tasks at their time as <see cref="DayPlan"/> lays them out, and beside them what still has no time.
/// The page may not carry inline styles (CSP) and its first frame is the finished one, so nothing is positioned: struts (<see cref="Strut"/>) of the right height
/// push the blocks down, and entries at the same time stand in columns beside each other.
/// </summary>
public sealed class DayTimeline
{
    public DayTimeline(IReadOnlyList<TaskRow> rows, DateOnly day, TimeOnly now, QuickAddModel editor, string returnUrl)
    {
        Day = day;
        Editor = editor;
        ReturnUrl = returnUrl;
        Now = DayPlan.MinuteOf(now);
        Overdue = rows.Where(r => r.DueDate < day).ToList();
        Open = rows.Where(r => r.DueDate == day && r.DueTime is null).ToList();
        Layout = DayPlan.Layout(rows.Where(r => r.DueDate == day && r.DueTime is not null).ToList(), r => new DaySpan(DayPlan.MinuteOf(r.DueTime!.Value), r.Minutes), Now, DayScale.Default);
        Groups = Split(Layout.Blocks);
    }

    public DateOnly Day { get; }

    /// <summary>The minute it is in the zone of the person.</summary>
    public int Now { get; }

    public DayLayout<TaskRow> Layout { get; }

    /// <summary>The entries that share the width, in the order of the day.</summary>
    public IReadOnlyList<IReadOnlyList<DayBlock<TaskRow>>> Groups { get; }

    public IReadOnlyList<TaskRow> Overdue { get; }

    /// <summary>Due on the day, without a time.</summary>
    public IReadOnlyList<TaskRow> Open { get; }

    public QuickAddModel Editor { get; }

    public string ReturnUrl { get; }

    /// <summary>The scale for the script (day.js): "minute:top" of every point.</summary>
    public string Points => string.Join(' ', Layout.Points.Select(p => p.Minute.ToString(CultureInfo.InvariantCulture) + ":" + Number(p.Top)));

    /// <summary>The free time that ends where a group begins.</summary>
    public DayGap? GapBefore(IReadOnlyList<DayBlock<TaskRow>> group) => Layout.Gaps.FirstOrDefault(g => g.End == group[0].Span.Start);

    /// <summary>An empty room of this height: an svg keeps its height attribute without a style.</summary>
    public static IHtmlContent Strut(double height)
        => new HtmlString($"<svg class=\"md-strut\" width=\"1\" height=\"{Number(Math.Max(0, height))}\" aria-hidden=\"true\" focusable=\"false\"></svg>");

    private static string Number(double value) => Math.Round(value, 2).ToString(CultureInfo.InvariantCulture);

    private static List<IReadOnlyList<DayBlock<TaskRow>>> Split(IReadOnlyList<DayBlock<TaskRow>> blocks)
    {
        var groups = new List<IReadOnlyList<DayBlock<TaskRow>>>();
        var group = new List<DayBlock<TaskRow>>();
        var end = 0;
        foreach (var block in blocks)
        {
            if (group.Count > 0 && block.Span.Start >= end)
            {
                groups.Add(group);
                group = [];
            }

            group.Add(block);
            end = Math.Max(end, block.Span.End);
        }

        if (group.Count > 0)
        {
            groups.Add(group);
        }

        return groups;
    }
}
